using System.Text.Json.Nodes;

namespace MiniRP.Core;

internal sealed class PluginEventBridge(PluginRuntime plugins, Func<string> currentPreset, Func<string, JsonObject> environment)
{
    public void Publish(JsonObject item, SessionModelInfo? sessionInfo)
    {
        if (item.GetString("private_participant").Length > 0) return;
        var name = item.GetString("kind") switch
        {
            "ensemble_message" => item.GetObject("item").GetString("role") switch
                { "user" => "message.user", "system" => "message.system", _ => "message.completed" },
            "loaded" when item["ensemble_chats"] is JsonArray => "room.loaded",
            "loaded" => "chat.loaded",
            "ensemble_chat_loaded" when item.GetString("conversation").Length > 0 => "chat.loaded",
            "library_changed" => "library.changed",
            "title" => item.GetBoolean("ensemble") ? "room.title" : "chat.title",
            "user" => "message.user", "system" => "message.system", "completed" => "message.completed",
            "turn_start" => "turn.started", "delta" when item.GetString("type") == "content" => "turn.delta",
            "turn_end" => "turn.finished", "cancelled" => "turn.cancelled",
            "tool_start" => "tool.started", "tool_end" => "tool.finished", "compacted" => "context.compacted",
            "skill_activated" => "skill.activated",
            "world_changed" => "world.changed", "preset_config" => "preset.changed", "home" => "chat.changed",
            _ => ""
        };
        if (name.Length == 0) return;
        var role = item.GetString("agent") switch
        {
            "ChatAgent" => "chat", "EnvAgent" => "env", "PresetAgent" => "preset",
            "SearchAgent" => "search", "BrowserAgent" or "FetchAgent" => "fetch", var agent => agent
        };
        var payload = item.GetString("kind") switch
        {
            "delta" => new JsonObject { ["block"] = item.GetString("block"), ["text"] = item.GetString("text") },
            "tool_start" or "tool_end" => ToolTrace.RawEvent(item),
            "ensemble_message" => new JsonObject { ["agent"] = "chat", ["room"] = item.GetString("chat"),
                ["chat"] = item.GetString("conversation"), ["block"] = item.GetObject("item").GetString("id"),
                ["participant"] = JsonValues.Clone(item.GetObject("item")["participant"]),
                ["text"] = item.GetObject("item").GetString("content") },
            "ensemble_chat_loaded" => new JsonObject { ["room"] = item.GetString("chat"), ["chat"] = item.GetString("conversation"),
                ["preset"] = currentPreset() },
            "loaded" when name == "room.loaded" => new JsonObject { ["room"] = item.GetObject("chat").GetString("id"),
                ["preset"] = item.GetString("preset"), ["config"] = JsonValues.Clone(item["config"]),
                ["chats"] = new JsonArray(item.GetArray("ensemble_chats")
                    .Where(chat => chat.GetString("group") != EnsembleConversation.PrivateGroup).Select(JsonValues.Clone).ToArray()) },
            _ => item
        };
        var context = environment(role);
        if (item.GetString("kind") == "ensemble_message")
        {
            context["agent"] = "chat";
            context["participant"] = JsonValues.Clone(payload["participant"]);
            var speaker = payload.GetString("participant");
            if (speaker.Length > 0) context["session"] = "chat-" + item.GetString("chat") + "-" + speaker;
        }
        if (item.GetString("preset") is { Length: > 0 } targetPreset) context["preset"] = targetPreset;
        if (name is "room.title" or "chat.title")
        {
            context["room"] = item.GetString("id");
            context["chat"] = item.GetBoolean("ensemble") ? null : item.GetString("id");
            context["_ensemble"] = item.GetBoolean("ensemble");
        }
        if (item.GetString("session") is { Length: > 0 } session) context["session"] = session;
        if (item.GetString("conversation") is { Length: > 0 } conversation) context["chat"] = conversation;
        if (item.GetString("participant") is { Length: > 0 } participant) context["participant"] = participant;
        plugins.Publish(name, payload, PluginRuntime.WithSessionInfo(context, sessionInfo));
    }
}
