using System.Text.Json.Nodes;
using MiniRP.Protocol;

namespace MiniRP.Desktop;

internal sealed class WebReplayJournal(Action requestCheckpoint)
{
    private readonly List<JsonObject> journal = [];

    public JsonObject[] Snapshot() => journal.ToArray();

    public void Record(JsonObject item)
    {
        // A reconnect requests its own display projections after replaying the shared transcript.
        if (item.ContainsKey("web_locale")) return;
        var kind = item.GetString("kind");
        if (kind is "model_help_delta" or "model_help_done") return;
        if (kind == "transcript_checkpoint")
        {
            RetainTranscriptCheckpoint(item);
            return;
        }
        if (IsTrace(item) || kind == "ensemble_message") RequestTranscriptCheckpoint();
        switch (kind)
        {
            case "home" or "loaded":
            case "preset_opened" when item.GetBoolean("selected") || item.GetBoolean("created"):
                journal.RemoveAll(entry => entry.GetString("kind") is not ("storage_migration" or "ready" or "presets" or "plugins" or "busy"));
                break;
            case "preset_opened":
                journal.RemoveAll(entry => entry.GetString("kind") == "preset_opened" || IsTrace(entry) &&
                    entry.GetString("agent") is "preset" or "PresetAgent" or "PluginAgent");
                break;
            case "ensemble_chat_loaded":
                journal.RemoveAll(entry => entry.GetString("kind") is "ensemble_chat_loaded" or "ensemble_message" ||
                    IsTrace(entry) && entry.GetString("conversation").Length > 0);
                break;
            case "chat_avatar_changed":
                journal.RemoveAll(entry => entry.GetString("kind") == kind &&
                    entry.GetString("preset") == item.GetString("preset") && entry.GetString("chat") == item.GetString("chat") &&
                    entry.GetString("conversation") == item.GetString("conversation"));
                break;
            case "ensemble_activity":
                journal.RemoveAll(entry => entry.GetString("kind") == kind &&
                    entry.GetString("preset") == item.GetString("preset") && entry.GetString("chat") == item.GetString("chat") &&
                    entry.GetString("conversation") == item.GetString("conversation") && entry.GetString("participant") == item.GetString("participant"));
                break;
            case "ready":
                journal.RemoveAll(entry => entry.GetString("kind") is "ready" or "storage_migration");
                break;
            case "plugin_projects":
                journal.RemoveAll(entry => entry.GetString("kind") == kind &&
                    entry.GetString("preset") == item.GetString("preset"));
                break;
            case "storage_migration" or "presets" or "chats" or "plugins" or "plugin_settings" or "preset_config" or
                "ensemble_chats" or "world_changed" or "title" or "busy" or "copilot_state" or "room_pause":
                journal.RemoveAll(entry => entry.GetString("kind") == kind);
                break;
            case "generating":
                journal.RemoveAll(entry => entry.GetString("kind") == kind && entry.GetString("agent") == item.GetString("agent"));
                if (!item.GetBoolean("value")) return;
                break;
            case "room_loading":
                journal.RemoveAll(entry => entry.GetString("kind") == kind);
                if (!item.GetBoolean("value")) return;
                break;
            case "delta" or "open_ui_delta":
                if (journal.LastOrDefault() is { } previous && previous.GetString("kind") == kind &&
                    previous.GetString("block") == item.GetString("block") && previous.GetString("type") == item.GetString("type"))
                {
                    var joined = (JsonObject)previous.DeepClone();
                    joined["text"] = previous.GetString("text") + item.GetString("text");
                    journal[^1] = joined;
                    return;
                }
                break;
            case "error" or "plugin_error" or "library_changed" or "message_accepted" or "plugin_action" or "deleted" or
                "archive_imported" or "archive_exported" or "models" or "memory":
                return;
        }
        journal.Add(item);
    }

    private static bool IsTrace(JsonObject item) => item.GetString("kind") is "user" or "system" or "delta" or
        "turn_start" or "turn_end" or "steer_queued" or "context_trace" or "tool_start" or "tool_end" or "tool_trace_update" or
        "open_ui_delta" or "open_ui_end" or "open_ui_card" or "open_ui_card_update" or "plugin_agent_status" or "reply_end";

    private int transcriptUpdates;
    private bool transcriptCheckpointPending;

    private void RequestTranscriptCheckpoint()
    {
        if (transcriptCheckpointPending || ++transcriptUpdates < 256) return;
        transcriptCheckpointPending = true;
        requestCheckpoint();
    }

    private void RetainTranscriptCheckpoint(JsonObject checkpoint)
    {
        transcriptCheckpointPending = false;
        transcriptUpdates = 0;
        if (checkpoint["panes"] is not JsonObject panes || checkpoint["history"] is not JsonObject history) return;
        var preset = checkpoint.GetString("preset");
        var room = checkpoint.GetString("chat");
        var conversation = checkpoint.GetString("conversation");
        var loaded = journal.FindLastIndex(item => item.GetString("kind") == "loaded" &&
            item.GetString("preset") == preset && item["chat"].GetString("id") == room);
        var presetOpened = journal.FindLastIndex(item => item.GetString("kind") == "preset_opened" && item.GetString("preset") == preset);
        var ensembleLoaded = journal.FindLastIndex(item => item.GetString("kind") == "ensemble_chat_loaded" &&
            item.GetString("chat") == room && item.GetString("conversation") == conversation);

        var replaced = new HashSet<string>(StringComparer.Ordinal);
        JsonArray Replace(JsonObject item, params string[] names)
        {
            var updatedHistory = new JsonObject();
            var subagents = new JsonObject();
            var rulers = new JsonObject();
            var blocks = new JsonArray();
            foreach (var pane in names)
            {
                if (panes[pane] is not JsonArray source) continue;
                var entries = source.ToArray();
                source.Clear();
                foreach (var block in entries) blocks.AddNode(block);
                updatedHistory[pane] = JsonValues.Clone(history[pane]);
                if (history["_subagents"]?[pane] is { } summary) subagents[pane] = summary.DeepClone();
                if (history["_ruler"]?[pane] is { } ruler) rulers[pane] = ruler.DeepClone();
                replaced.Add(pane);
            }
            updatedHistory["_subagents"] = subagents;
            updatedHistory["_ruler"] = rulers;
            item["history"] = updatedHistory;
            return blocks;
        }

        if (loaded >= 0 && panes["chat"] is JsonArray && panes["env"] is JsonArray)
        {
            var original = journal[loaded];
            var updated = CloneExcept(original, "chat", "history");
            var chat = CloneExcept(original.GetObject("chat"), "blocks");
            chat["blocks"] = presetOpened > loaded
                ? Replace(updated, "chat", "env")
                : Replace(updated, "chat", "env", "preset");
            if (presetOpened > loaded) updated.GetObject("history")["preset"] = null;
            updated["chat"] = chat;
            journal[loaded] = updated;
        }
        if (presetOpened >= 0 && panes["preset"] is JsonArray)
        {
            var updated = CloneExcept(journal[presetOpened], "blocks", "history");
            updated["blocks"] = Replace(updated, "preset");
            journal[presetOpened] = updated;
        }
        if (ensembleLoaded >= 0 && panes["ensemble"] is JsonArray)
        {
            var updated = CloneExcept(journal[ensembleLoaded], "blocks", "history");
            updated["blocks"] = Replace(updated, "ensemble");
            journal[ensembleLoaded] = updated;
        }
        journal.RemoveAll(item =>
        {
            if (!IsTrace(item) && item.GetString("kind") != "ensemble_message") return false;
            if (item.GetString("preset") is { Length: > 0 } owner && owner != preset) return false;
            if (item.GetString("chat") is { Length: > 0 } target && target != room) return false;
            if (item.GetString("conversation") is { Length: > 0 } selected)
                return selected == conversation && replaced.Contains("ensemble");
            return replaced.Contains(item.GetString("agent") switch
            {
                "env" or "EnvAgent" => "env",
                "preset" or "PresetAgent" or "plugin" or "PluginAgent" => "preset",
                _ => "chat"
            });
        });
    }

    private static JsonObject CloneExcept(JsonObject item, params string[] excluded) => new(
        item.Where(field => !excluded.Contains(field.Key))
            .Select(field => new KeyValuePair<string, JsonNode?>(field.Key, JsonValues.Clone(field.Value))));
}
