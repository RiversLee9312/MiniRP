using System.Text.Json.Nodes;

namespace MiniRP.Core;

internal static class TranscriptTrace
{
    internal static bool Record(JsonObject item, Dictionary<string, JsonObject> blocks, JsonArray destination,
        RunTraceJournal? journal = null, Action<JsonObject>? initialize = null)
    {
        var kind = item.GetString("kind");
        var id = item.GetString("block");
        if (id.Length == 0) return false;
        var first = !blocks.TryGetValue(id, out var existing);
        if (kind is not ("delta" or "tool_start" or "tool_end" or "context_trace" or "open_ui_delta" or "open_ui_card" or "plugin_agent_status") &&
            item["asset_links"] is not JsonObject && (first || kind is not ("turn_end" or "open_ui_end")))
            return false;
        var block = existing ?? new JsonObject();
        if (first)
        {
            block = new()
            {
                ["id"] = id,
                ["agent"] = item.GetString("agent"),
                ["speaker"] = JsonValues.Clone(item["speaker"]),
                ["chat"] = JsonValues.Clone(item["chat"]),
                ["conversation"] = JsonValues.Clone(item["conversation"]),
                ["content"] = "",
                ["reasoning"] = ""
            };
            if (item["_request_block"] is { } request) block["_request_block"] = request.DeepClone();
            if (item.ContainsKey("plugin_agent"))
                foreach (var key in new[] { "plugin_agent", "plugin_agent_name", "plugin_run" })
                    block[key] = JsonValues.Clone(item[key]);
            if (item["parent_agent"] is { } parent) block["parent_agent"] = parent.DeepClone();
            if (item["participant"] is { } participant)
            {
                block["participant"] = participant.DeepClone();
                if (item["session"] is { } session) block["session"] = session.DeepClone();
            }
            blocks[id] = block;
            destination.AddNode(block);
            initialize?.Invoke(block);
        }
        if (kind is "turn_end" or "open_ui_end")
        {
            block.Remove(RunTraceJournal.Streaming);
            if (item.GetBoolean("interrupted")) block["interrupted"] = true;
            if (item.GetBoolean("retrying")) block["retrying"] = true;
        }
        else if (kind == "open_ui_card")
        {
            foreach (var key in new[] { "open_ui", "open_ui_title", "open_ui_state", "open_ui_revision", "open_ui_host_action", "plugin_card" })
                block[key] = JsonValues.Clone(item[key]);
        }
        else if (kind == "open_ui_delta")
        {
            block[RunTraceJournal.Streaming] = true;
            if (item.GetBoolean("open_ui_collapsed")) block["open_ui_collapsed"] = true;
            block["open_ui"] = block.GetString("open_ui") + item.GetString("text");
        }
        else if (kind == "delta")
        {
            block[RunTraceJournal.Streaming] = true;
            var type = item.GetString("type");
            block[type] = block.GetString(type) + item.GetString("text");
        }
        else if (kind == "context_trace")
        {
            block["compaction"] = true;
            block["running"] = item.GetBoolean("running");
            block["result"] = item.GetString("text");
            block["compaction_failed"] = item.GetBoolean("compaction_failed");
        }
        else if (kind == "plugin_agent_status")
        {
            block["plugin_status"] = item.GetString("status");
            block["content"] = item.GetString("text");
        }
        else if (kind is "tool_start" or "tool_end")
        {
            block["tool"] = item.GetString("name");
            block["running"] = kind == "tool_start" && !block.ContainsKey("result");
            if (kind == "tool_start" && item[RunTraceJournal.Database] is { } database)
            {
                block[RunTraceJournal.Database] = database.DeepClone();
                block[RunTraceJournal.Call] = JsonValues.Clone(item[RunTraceJournal.Call]);
            }
            if (kind == "tool_start" && item.GetBoolean(ToolTrace.ExecutionOwned)) block[ToolTrace.ExecutionOwned] = true;
            block[kind == "tool_start" ? "arguments" : "result"] = kind == "tool_start" ? item.GetString("arguments") : item.GetString("text");
            var phase = kind == "tool_start" ? ToolPresentation.Arguments : ToolPresentation.Result;
            var referenceKey = ToolPresentation.ReferenceKey(phase);
            if (item[ToolTrace.Source] is JsonObject source) block[ToolTrace.Source] = source.DeepClone();
            if (kind == "tool_end" && item[ToolTrace.ResultPlain] is { } plain) block[ToolTrace.ResultPlain] = plain.DeepClone();
            if (item[referenceKey] is JsonObject reference) block[referenceKey] = reference.DeepClone();
            else block.Remove(referenceKey);
        }
        // A request can produce prose and several tools, or only a tool. Preserve
        // the request identity so the details projection counts it exactly once.
        if ((kind == "turn_end" ? item["metrics"] : item["_measurement"]) is JsonObject measurement)
            block["_measurement"] = measurement.DeepClone();
        if (item["asset_links"] is JsonObject links) block["asset_links"] = links.DeepClone();
        if (item.ContainsKey("plugin_sequence")) block["plugin_sequence"] = JsonValues.Clone(item["plugin_sequence"]);
        journal?.Append(destination, item, block, first);
        return true;
    }
}
