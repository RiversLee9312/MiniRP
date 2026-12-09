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
    private static readonly object[] Gates = Enumerable.Range(0, 64).Select(_ => new object()).ToArray();
    private object Gate => Gates[(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal)
        .GetHashCode(path) & (Gates.Length - 1)];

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
            foreach (var key in new[] { "_visit", "_trace_order", "sent_at_ms" })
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
                try { record = JsonNode.Parse(line) as JsonObject; }
                catch (JsonException) { continue; } // The last write may have been interrupted.
                if (record is not null) yield return record;
            }
    }

    internal void Restore(JsonNode snapshot)
    {
        var records = ReadRecords(path).ToList();
        var positions = records.Select((record, index) => (record.GetString("position"), index))
            .Where(item => item.Item1.Length > 0).ToDictionary(item => item.Item1, item => item.index, StringComparer.Ordinal);
        var destinations = new Dictionary<JsonArray, Dictionary<string, JsonObject>>(ReferenceEqualityComparer.Instance);
        for (var index = 0; index < records.Count; index++)
        {
            var record = records[index];
            if (record["event"] is not JsonObject item || item.GetString("block") is not { Length: > 0 } id ||
                Resolve(snapshot, record.GetArray("path")) is not { } destination) continue;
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
            foreach (var (key, value) in record.GetObject("metadata")) updated[key] = JsonValues.Clone(value);
        }
        FinishInterrupted(snapshot);
    }

    private static JsonArray? Resolve(JsonNode root, JsonArray location)
    {
        JsonNode? current = root;
        for (var i = 0; i < location.Count; i++)
        {
            if (location[i] is JsonValue scalar && current is JsonObject owner)
            {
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
        var database = Path.Combine(workspaceRoot, relative);
        if (!File.Exists(database)) return false;
        try
        {
            using var db = MemoryDb.ReadOnly(database);
            if (db.Get(AgentRun.Calls + call) is not { } record) return false;
            var result = JsonValues.ParseObject(record);
            if (result.GetString("status") is not ("completed" or "failed" or "cancelled")) return false;
            block["result"] = result.GetString("result");
            block[ToolTrace.ResultPlain] = result.GetBoolean("plain");
            return true;
        }
        catch (Exception error) when (error is InvalidOperationException or JsonException or IOException)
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
            foreach (var record in ReadRecords(path))
                if (record["event"] is JsonObject item)
                    latest[(record.GetArray("path").ToJsonString(), item.GetString("block"))] = record.GetString("position");
            var positions = latest.Values.ToHashSet(StringComparer.Ordinal);
            void Included(JsonNode? node)
            {
                if (node is JsonArray array)
                    foreach (var item in array) Included(item);
                else if (node is JsonObject obj)
                {
                    if (obj[Position] is JsonValue value) positions.Remove(value.GetValue<string>());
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
