using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace MiniRP.Core;

/// <summary>Durable trace deltas between atomic transcript snapshots.</summary>
internal sealed class RunTraceJournal(string path, string workspaceRoot)
{
    internal const string Position = "_run_trace_position";
    internal const string Streaming = "_run_trace_streaming";
    internal const string Database = "_run_trace_database";
    internal const string Call = "_run_trace_call";
    private static readonly string[] MetadataKeys = ["_visit", "_trace_order", "sent_at_ms"];
    private static readonly object[] Gates = Enumerable.Range(0, 64).Select(_ => new object()).ToArray();
    // Case aliases must share a lock on case-insensitive volumes on any OS.
    // The lock stripe never determines file identity.
    private object Gate => Gates[StringComparer.OrdinalIgnoreCase.GetHashCode(path) & (Gates.Length - 1)];

    internal void Append(JsonArray destination, JsonObject item, JsonObject block, bool first)
    {
        var location = new JsonArray();
        for (JsonNode node = destination; node.Parent is { } parent; node = parent)
        {
            if (parent is JsonObject) location.Insert(0, JsonValue.Create(node.GetPropertyName()));
            else location.Insert(0, new JsonObject { ["id"] = node.GetString("id") });
        }
        var position = WorkspaceIds.New();
        var record = new JsonObject { ["position"] = position, ["path"] = location, ["event"] = item.DeepClone() };
        if (first)
        {
            var metadata = new JsonObject();
            foreach (var key in MetadataKeys)
                if (block[key] is { } value) metadata[key] = value.DeepClone();
            if (metadata.Count != 0) record["metadata"] = metadata;
        }

        lock (Gate)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            using var file = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);
            // A leading newline isolates a partially written final record after a process crash.
            file.Write(Encoding.UTF8.GetBytes("\n" + JsonValues.Serialize(record) + "\n"));
            file.Flush(flushToDisk: true);
            block[Position] = position;
        }
    }

    internal const string FileName = "run-trace.jsonl";

    internal static IEnumerable<JsonObject> ReadRecords(string path)
    {
        FileStream file;
        try { file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete); }
        catch (FileNotFoundException) { yield break; }
        catch (DirectoryNotFoundException) { yield break; }
        using (file)
        using (var reader = new StreamReader(file))
            while (reader.ReadLine() is { } line)
            {
                if (line.Length == 0) continue;
                JsonObject? record;
                try { record = StrictJson.Parse(line) as JsonObject; }
                catch (JsonException) { continue; } // The last write may have been interrupted.
                if (record is not null) yield return record;
            }
    }

    internal void Restore(JsonNode snapshot)
    {
        var records = new List<JsonObject>();
        var positions = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var record in ReadRecords(path))
            if (IsTraceRecord(record, out var position) && positions.TryAdd(position, records.Count))
                records.Add(record);
        var destinations = new Dictionary<JsonArray, Dictionary<string, JsonObject>>(ReferenceEqualityComparer.Instance);
        for (var index = 0; index < records.Count; index++)
        {
            var record = records[index];
            var location = record.GetArray("path");
            if (Resolve(snapshot, location) is not { } destination) continue;
            var item = record["event"]!.AsObject();
            var id = item.GetString("block");
            if (!destinations.TryGetValue(destination, out var blocks))
            {
                blocks = new(StringComparer.Ordinal);
                foreach (var block in destination.OfType<JsonObject>()) blocks.TryAdd(block.GetString("id"), block);
                destinations.Add(destination, blocks);
            }
            if (blocks.TryGetValue(id, out var saved) &&
                positions.TryGetValue(saved.GetString(Position), out var savedIndex) && savedIndex >= index) continue;
            if (!TranscriptTrace.Record(item, blocks, destination)) continue;
            var updated = blocks[id];
            updated[Position] = record.GetString("position");
            // A legacy Copilot completion can carry placement metadata as if it
            // were a new block. Replay the result without moving the original row.
            var splitCopilotResult = saved is not null && location.Count == 2 &&
                location[0]?.GetValue<string>() == "_copilot" && item.GetString("kind") == "tool_end";
            if (!splitCopilotResult && record["metadata"] is JsonObject metadata)
                foreach (var key in MetadataKeys)
                    if (metadata[key] is { } value) updated[key] = value.DeepClone();
        }
        FinishInterrupted(snapshot);
    }

    // Validate before indexing positions. A damaged line must not shadow a later
    // valid record or create arbitrary objects in the saved world.
    private static bool IsTraceRecord(JsonObject record, out string position)
    {
        position = record.GetString("position");
        if (position.Length == 0 || record["event"] is not JsonObject item ||
            item.GetString("block").Length == 0 || record["path"] is not JsonArray path ||
            item.GetString("kind") == "delta" && item.GetString("type") is not ("content" or "reasoning"))
            return false;
        string Key(int index) => path[index] is JsonValue value && value.TryGetValue<string>(out var key) ? key : "";
        return path.Count switch
        {
            0 => true, // Preset transcript
            1 => Key(0) == "blocks",
            2 => Key(0) == "_copilot" && Key(1) == "trace",
            3 => Key(0) == "ensemble" && Key(1) == "room_traces" && Key(2).Length > 0,
            4 => Key(0) == "ensemble" && Key(1) is "chats" or "archived_chats" &&
                 path[2].GetString("id").Length > 0 && Key(3) == "blocks",
            _ => false
        };
    }

    private static JsonArray? Resolve(JsonNode root, JsonArray location)
    {
        JsonNode? current = root;
        for (var i = 0; i < location.Count; i++)
        {
            if (location[i] is JsonValue scalar && current is JsonObject owner)
            {
                // IsTraceRecord already validated every scalar segment before replay.
                var key = scalar.GetValue<string>();
                current = owner[key] ??= i + 1 == location.Count || location[i + 1] is JsonObject ? new JsonArray() : new JsonObject();
            }
            else if (location[i] is JsonObject member && current is JsonArray list)
                current = list.FirstOrDefault(entry => entry.GetString("id") == member.GetString("id"));
            else return null;
        }
        return current as JsonArray;
    }

    private void FinishInterrupted(JsonNode? node)
    {
        if (node is JsonArray array)
        {
            foreach (var item in array) FinishInterrupted(item);
        }
        else if (node is JsonObject obj)
        {
            if (obj.ContainsKey(Position))
            {
                if (obj.GetBoolean(Streaming) || obj.GetBoolean("running"))
                {
                    if (!RecoverOutcome(obj)) obj["interrupted"] = true;
                    obj["running"] = false;
                    obj.Remove(Streaming);
                }
                if (obj.GetString("plugin_status") == "running") obj["plugin_status"] = "interrupted";
                return;
            }
            foreach (var (_, value) in obj) FinishInterrupted(value);
        }
    }

    private bool RecoverOutcome(JsonObject block)
    {
        var relative = block.GetString(Database);
        var call = block.GetString(Call);
        if (!WorkspaceIds.IsValid(call) || relative.Length == 0 || Path.IsPathRooted(relative)) return false;
        var segments = relative.Split('/');
        if (segments.Length < 2 || segments[0] is not ("conversations" or "preset_sessions") ||
            segments.Any(segment => segment is "" or "." or ".." || segment.Contains('\\'))) return false;
        // An inherited trace can name its parent. Never consult a different branch's live Outbox.
        var owner = Path.GetRelativePath(workspaceRoot, Path.GetDirectoryName(path)!)
            .Replace(Path.DirectorySeparatorChar, '/') + "/";
        if (!relative.StartsWith(owner, StringComparison.Ordinal) ||
            !relative.EndsWith(".sqlite", StringComparison.Ordinal) || relative.Contains(':')) return false;
        var database = Path.Combine(workspaceRoot, relative);
        if (!File.Exists(database)) return false;
        try
        {
            WorkspaceTransfer.EnsureUnlinked(database, workspaceRoot);
            using var db = MemoryDb.ReadOnly(database);
            if (db.Get(AgentRun.Calls + call) is not { } record) return false;
            var result = JsonValues.ParseObject(record);
            if (result.GetString("status") is not ("completed" or "failed" or "cancelled")) return false;
            block["result"] = result.GetString("result");
            block[ToolTrace.ResultPlain] = result.GetBoolean("plain");
            return true;
        }
        catch (Exception error) when (error is InvalidOperationException or JsonException or IOException or InvalidDataException or UnauthorizedAccessException)
        {
            // An unavailable Outbox must not hide the rest of the trace.
            return false;
        }
    }

    internal void SnapshotWritten(JsonNode snapshot)
    {
        lock (Gate)
        {
            if (!File.Exists(path)) return;
            var latest = new Dictionary<(string Location, string Block), string>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var record in ReadRecords(path))
                if (IsTraceRecord(record, out var position) && seen.Add(position))
                    latest[(record.GetArray("path").ToJsonString(), record["event"].GetString("block"))] = position;
            var positions = latest.Values.ToHashSet(StringComparer.Ordinal);
            void Included(JsonNode? node)
            {
                if (node is JsonArray array)
                    foreach (var item in array) Included(item);
                else if (node is JsonObject obj)
                {
                    if (obj[Position] is JsonValue value && value.TryGetValue<string>(out var saved)) positions.Remove(saved);
                    else foreach (var (_, child) in obj) Included(child);
                }
            }
            Included(snapshot);
            if (positions.Count != 0) return;
            try { File.Delete(path); }
            catch (IOException) { /* The snapshot is saved; replay can deduplicate a retained journal. */ }
            catch (UnauthorizedAccessException) { }
        }
    }
}
