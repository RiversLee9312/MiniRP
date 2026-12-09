using System.Text.Json.Nodes;
using MiniRP.Protocol;

namespace MiniRP.Cli;

internal sealed partial class MainWindow
{
    private void Receive(JsonObject item)
    {
        var kind = item.GetString("kind");
        try
        {
            if (TryReceiveWorkspace(item, kind) || TryReceiveRoom(item, kind) || TryReceiveNotice(item, kind)) return;
            ReceiveTrace(item, kind);
        }
        catch (DesktopCommandException error) { main.Notice(language.Error(error.Error)); }
    }

    private bool TryReceiveWorkspace(JsonObject item, string kind)
    {
        switch (kind)
        {
            case "ready":
                Ready = (JsonObject)item.DeepClone();
                room.SelectPreset(item.GetString("preset"));
                providerTemplates = (JsonArray)item.GetArray("catalog").DeepClone();
                foreach (var template in providerTemplates.OfType<JsonObject>()) template["id"] = template.GetString("name");
                SendCommand(new() { ["op"] = "plugin_locale" });
                SendCommand(new() { ["op"] = "list_presets" });
                return true;
            case "presets":
                presetItems = item.GetArray("items");
                ShowPresets();
                return true;
            case "chats":
                if (item.GetBoolean("setup_pending"))
                {
                    SendCommand(new() { ["op"] = "home", ["preset"] = item.GetString("preset") });
                    return true;
                }
                CloseSidebar("preset");
                room.SelectPreset(item.GetString("preset"));
                ShowChoices(language.Text("conversations"), item.GetArray("items"), id => SendCommand(new() { ["op"] = "select_chat", ["preset"] = room.Preset, ["id"] = id }), true);
                return true;
            case "home":
                CloseSidebar("preset");
                room.OpenHome(item.GetString("preset"));
                UpdateTitle();
                loadedBlocks = [];
                main.Load([]);
                foreach (var panel in agentPanes.Values) panel.Load([]);
                return true;
            case "loaded":
                LoadConversation(item);
                return true;
            case "preset_opened":
                if (item.GetBoolean("created") || item.GetBoolean("selected"))
                {
                    room.OpenHome(item.GetString("preset"));
                    UpdateTitle();
                    main.Load([]);
                }
                OpenSidebar("preset");
                GetAgentPane("preset").Load(item.GetArray("blocks").OfType<JsonObject>());
                return true;
            default:
                return false;
        }
    }

    private bool TryReceiveRoom(JsonObject item, string kind)
    {
        switch (kind)
        {
            case "room_question":
                if (room.ApplyQuestion(item) && item["question"] is JsonObject roomQuestion)
                    main.Notice(item.GetString("speaker") + " · " + roomQuestion.GetString("question") + " · " +
                        string.Join(" / ", roomQuestion.GetArray("options").Select((option, index) => $"{index + 1}. {option.GetString("label")}")));
                return true;
            case "copilot_state":
                UpdateCopilot(item);
                return true;
            case "ensemble_chats":
                room.RefreshScenes(item);
                return true;
            case "room_loading":
                roomLoading.Update(item);
                return true;
            case "ensemble_chat_loaded":
                if (!room.OpenScene(item)) return true;
                main.Load(item.GetArray("blocks").OfType<JsonObject>());
                main.FocusInput();
                return true;
            case "ensemble_message":
                ReceiveEnsembleMessage(item);
                return true;
            case "generating":
                room.SetGenerating(item);
                return true;
            case "steer_queued":
                if (!room.Matches(item)) return true;
                var queuedConversation = item.GetString("conversation");
                if (queuedConversation.Length > 0 && queuedConversation != room.Scene) return true;
                var queued = item.GetObject("item");
                var queuedText = queued.GetString("content");
                if (queuedConversation.Length == 0 && queued.GetString("kind") == "system") queuedText = language.LabelValue(language.Text("system_message"), queuedText);
                GetAgentPane(Route(queued.GetString("agent"))).Receive(new() { ["kind"] = "user", ["block"] = queued.GetString("id"),
                    ["agent"] = queued.GetString("agent"), ["text"] = queuedText });
                return true;
            case "system":
                GetAgentPane(Route(item.GetString("agent"))).Receive(new() { ["kind"] = "user", ["block"] = item.GetString("block"),
                    ["agent"] = item.GetString("agent"), ["speaker"] = item.GetString("speaker", language.Text("system_message")), ["text"] = item.GetString("text") });
                return true;
            default:
                return false;
        }
    }

    private bool TryReceiveNotice(JsonObject item, string kind)
    {
        switch (kind)
        {
            case "plugins":
                main.Notice(string.Join(", ", item.GetArray("items").Select(plugin => plugin.GetString("id"))));
                return true;
            case "plugin":
                pluginInstall.Confirm(item, App);
                return true;
            case "plugin_error":
                main.Notice(language.LabelValue(item.GetString("plugin"), language.Error(item)));
                return true;
            case "error":
                pluginInstall.Reject(item.GetString("request"));
                main.Notice(language.Error(item));
                return true;
            case "archive_exported":
                main.Notice(language.Text("terminal_file_exported"));
                return true;
            case "archive_imported":
                main.Notice(language.Text("terminal_file_imported"));
                return true;
            case "busy":
                room.Busy = item.GetBoolean("value");
                UpdateTitle();
                return true;
            case "models":
                ShowChoices(language.Text("models"), item.GetArray("items"), id => { settings["DEEPSEEK_MODEL"] = id; _ = SaveSettings(); });
                return true;
            case "memory":
                main.Notice(JsonValues.Serialize(item["result"]));
                return true;
            default:
                return false;
        }
    }

    private void UpdateTitle() => Title = language.LabelValue("MiniRP", room.Busy ? language.Text("running") : room.Title);

    private static string Route(string agent) => agent is "env" or "EnvAgent" ? "env" : agent is "preset" or "PresetAgent" or "PluginAgent" ? "preset" : "chat";

    private void LoadConversation(JsonObject item)
    {
        room.Load(item);
        UpdateTitle();
        var blocks = item.GetObject("chat").GetArray("blocks").OfType<JsonObject>().ToArray();
        loadedBlocks = blocks;
        main.Load(blocks.Where(block => Route(block.GetString("agent")) == "chat"));
        foreach (var panel in agentPanes)
        {
            panel.Value.Load(blocks.Where(block => Route(block.GetString("agent")) == panel.Key));
        }
        main.FocusInput();
        if (room.CopilotEnabled && room.Ensemble) ShowCopilot();
        else if (room.Ensemble) PickEnsembleChat();
    }

    private void UpdateCopilot(JsonObject item)
    {
        if (!room.ApplyCopilot(item, out var question)) return;
        if (question is not null)
        {
            main.Notice(question.GetString("question"));
            var choices = question.GetArray("options");
            for (var index = 0; index < choices.Count; index++)
                main.Notice($"{index + 1}. {choices[index].GetString("label")}");
        }
        if (item.GetString("notice").Length > 0) main.Notice(language.Error(item, "notice"));
    }

    private void ReceiveEnsembleMessage(JsonObject item)
    {
        if (item.GetString("conversation") != room.Scene || !room.Matches(item)) return;
        var message = item.GetObject("item");
        var speaker = message.GetString("speaker");
        if (message.GetString("role") == "assistant")
        {
            main.Receive(new() { ["kind"] = "ensemble_assistant", ["item"] = message });
            return;
        }
        main.Receive(new() { ["kind"] = "user", ["block"] = message.GetString("id"),
            ["speaker"] = speaker, ["text"] = message.GetString("content") });
    }

    private void ReceiveTrace(JsonObject item, string kind)
    {
        if (item.GetString("conversation") is { Length: > 0 } targetRoom && targetRoom != room.Scene) return;
        var role = Route(item.GetString("agent"));
        if (kind == "tool_trace_update" &&
            (item.GetString("preset") is { Length: > 0 } tracePreset && tracePreset != room.Preset ||
             role != "preset" && item.GetString("chat") is { Length: > 0 } traceRoom && traceRoom != room.Chat)) return;
        if (role != "chat")
        {
            GetAgentPane(role).Receive(item);
        }
        else
        {
            main.Receive(item);
        }
    }
}
