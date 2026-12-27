using System.Text.Json.Nodes;

namespace MiniRP.Core;

internal sealed class CopilotHistory(Workspace world, EnsembleConversation? ensemble, JsonObject state,
    Func<JsonObject, string, string, JsonObject> loadBlock)
{
    private readonly Dictionary<string, JsonObject> traceById = IndexTrace(state.GetArray("trace"));
    private readonly HashSet<string> currentTurnTrace = new(StringComparer.Ordinal);
    private bool traceChanged;

    private static Dictionary<string, JsonObject> IndexTrace(JsonArray trace)
    {
        var blocks = new Dictionary<string, JsonObject>(StringComparer.Ordinal);
        foreach (var block in trace.OfType<JsonObject>())
            if (block.GetString("id") is { Length: > 0 } id)
                blocks.TryAdd(id, block);
        return blocks;
    }

    internal static void RepairSplitToolResults(JsonObject room)
    {
        if (room["_copilot"] is not JsonObject state || state["trace"] is not JsonArray trace) return;
        var tools = new Dictionary<string, JsonObject>(StringComparer.Ordinal);
        for (var index = 0; index < trace.Count; index++)
        {
            if (trace[index] is not JsonObject row || row.GetString("tool") is not { Length: > 0 } tool ||
                row.GetString("id") is not { Length: > 0 } id) continue;
            if (row.ContainsKey("arguments"))
            {
                tools.TryAdd(id, row);
                continue;
            }
            if (!row.ContainsKey("result") || !tools.TryGetValue(id, out var start) ||
                start.GetString("tool") != tool) continue;

            // Older turns could write a detached tool's result as a new row.
            // Keep the start's arguments and placement, and fold in the completion.
            foreach (var key in new[] { "result", ToolTrace.ResultPlain, ToolPresentation.ReferenceKey(ToolPresentation.Result) })
            {
                if (row.TryGetPropertyValue(key, out var value)) start[key] = JsonValues.Clone(value);
                else start.Remove(key);
            }
            foreach (var key in new[] { RunTraceJournal.Position, ToolTrace.Source, "_measurement", "asset_links", "plugin_sequence" })
                if (row.TryGetPropertyValue(key, out var value)) start[key] = JsonValues.Clone(value);
            start["running"] = false;
            start.Remove("interrupted");
            trace.RemoveAt(index);
            index--;
        }
    }

    public string RecordStatus(string text, string style)
    {
        var trace = state.GetArray("trace");
        if (trace.Parent is null) state["trace"] = trace;
        var id = WorkspaceIds.New();
        var entry = new JsonObject { ["id"] = id, ["kind"] = "copilot_status", ["text"] = text, ["style"] = style,
            ["_visit"] = state.GetArray("visits").LastOrDefault().GetString("id") };
        Workspace.StampMessage(entry);
        trace.AddNode(entry);
        return id;
    }

    public void RecordView(string chat, string kind)
    {
        var visits = state.GetArray("visits");
        if (visits.Parent is null) state["visits"] = visits;
        var entry = new JsonObject
        {
            ["id"] = WorkspaceIds.New(), ["kind"] = kind, ["scene"] = chat,
            ["name"] = ensemble is not null && chat.Length > 0 ? ensemble.Name(chat) : world.Chat.GetString("name"),
            ["sequence"] = ensemble?.MessageSequence ?? 0,
            ["locations"] = new JsonArray((ensemble?.PlayerLocations() ??
                (world.Chat.GetString("name") is { Length: > 0 } title ? [title] : Array.Empty<string>()))
                .Select(name => (JsonNode?)JsonValue.Create(name)).ToArray())
        };
        if (chat.Length == 0) entry.Remove("name");
        Workspace.StampMessage(entry);
        visits.AddNode(entry);
    }

    public void RecordTrace(JsonObject item, Func<bool> closed)
    {
        if (item.GetString("block") is not { Length: > 0 } id) return;
        lock (world.RoomGate)
        {
            if (closed()) return;
            var trace = state.GetArray("trace");
            if (trace.Parent is null) state["trace"] = trace;
            // Detached tools can finish after the foreground turn that started them.
            if (!TranscriptTrace.Record(item, traceById, trace, world.TraceJournal, block =>
            {
                Workspace.StampMessage(block);
                block["_visit"] = state.GetArray("visits").LastOrDefault().GetString("id");
            })) return;
            currentTurnTrace.Add(id);
            traceChanged = true;
        }
    }

    public void FinishTurn()
    {
        try
        {
            if (traceChanged)
            {
                world.Save();
                traceChanged = false;
            }
        }
        finally { currentTurnTrace.Clear(); }
    }

    public JsonObject ReadPage(JsonObject command, string locale, bool working)
    {
        var trace = command.GetBoolean("trace");
        var rows = HistoryRows(trace).ToArray();
        var end = Math.Clamp(command.GetInt32("before", rows.Length), 0, rows.Length);
        var start = Math.Max(0, end - 60);
        var items = new JsonArray();
        foreach (var (entry, conversation) in rows[start..end])
        {
            if (entry.GetString("kind") is "copilot_scene" or "copilot_location")
                items.AddNode(entry.DeepClone());
            else if (entry.GetString("kind") == "copilot_status")
            {
                var status = (JsonObject)entry.DeepClone();
                status.Remove("_visit");
                items.AddNode(status);
            }
            else
            {
                var block = loadBlock(entry, conversation, locale);
                block.Remove("_visit");
                block["running"] = working && currentTurnTrace.Contains(entry.GetString("id")) && entry.GetBoolean("running");
                var row = new JsonObject { ["id"] = block.GetString("id"), ["kind"] = "block", ["block"] = block };
                if (conversation.Length > 0 && EnsembleConversation.IsMessage(entry) && entry.GetString("version").Length > 0)
                    row["branch_conversation"] = conversation;
                items.AddNode(row);
            }
        }
        return new() { ["kind"] = "copilot_history", ["request"] = command.GetString("request"),
            ["chat"] = world.ChatId, ["items"] = items, ["before"] = start == 0 ? null : start };
    }

    private IEnumerable<(JsonObject Entry, string Conversation)> HistoryRows(bool trace)
    {
        var visits = state.GetArray("visits").OfType<JsonObject>().ToArray();
        var traces = state.GetArray("trace").OfType<JsonObject>()
            .Where(block => trace || block.GetString("kind") == "copilot_status")
            .ToLookup(block => block.GetString("_visit"));
        foreach (var block in traces[""]) yield return (block, "");
        var seen = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var index = 0; index < visits.Length; index++)
        {
            var visit = visits[index];
            var scene = visit.GetString("scene");
            yield return (visit, "");
            IEnumerable<JsonObject> messages = [];
            if (scene.Length > 0)
            {
                if (ensemble is null)
                    messages = world.Chat.GetArray("blocks").OfType<JsonObject>().Where(block =>
                        ToolTrace.Role(block.GetString("agent")) is "chat" or "" &&
                        (block.GetString("content").Length > 0 || block.GetArray("attachments").Count > 0 ||
                         block.GetString("open_ui").Length > 0));
                else
                {
                    var through = index + 1 < visits.Length ? visits[index + 1].GetInt32("sequence") : ensemble.MessageSequence;
                    var after = seen.GetValueOrDefault(scene, -1);
                    messages = ensemble.PreviouslyDisplayedBlocks(scene).OfType<JsonObject>().Where(block =>
                        EnsembleConversation.IsMessage(block) && block.GetInt32("sequence") > after &&
                        block.GetInt32("sequence") <= through);
                    seen[scene] = through;
                }
            }
            var conversation = ensemble is null ? "" : scene;
            foreach (var (block, _) in Stamps(messages).Concat(Stamps(traces[visit.GetString("id")]))
                .OrderBy(item => item.Stamp)) yield return (block, conversation);
        }
    }

    private static IEnumerable<(JsonObject Block, long Stamp)> Stamps(IEnumerable<JsonObject> blocks)
    {
        var last = 0L;
        foreach (var block in blocks)
        {
            last = Math.Max(last, block["sent_at_ms"]?.GetValue<long>() ?? 0);
            yield return (block, last);
        }
    }
}
