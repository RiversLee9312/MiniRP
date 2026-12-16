using System.Text.Json.Nodes;

namespace MiniRP.Core;

internal sealed class EngineCommand(JsonObject input)
{
    internal enum Lane { Workspace, Transport, RoomControl, Generation, Model, Read }

    internal JsonObject Input => input;
    internal string Name { get; } = input.GetString("op");
    internal string Agent => input.GetString("agent", "chat");
    internal string Request => input.GetString("request");
    internal string? Locale => AgentLanguage.Normalize(input.GetString("locale"));
    internal string? WebClient => input.GetString("_web_client") is { Length: > 0 } client ? client : null;

    internal Lane DispatchLane(bool canReadBuiltInSettings) => Name switch
    {
        "io_reply" or "agent_foreground" or "interaction_open" => Lane.Transport,
        "copilot_input" or "copilot_history" or "answer_room_question" or "set_room_paused" or
            "retry_room_network" or "retry_copilot_readiness" or "room_reading_speed" => Lane.RoomControl,
        "cancel" or "steer" => Lane.Generation,
        "system_message" when input.GetArray("attachments").Count > 0 => Lane.Generation,
        "configure" or "models" or "model_effort_levels" or
            "model_help_send" or "model_help_stop" or "model_help_close" => Lane.Model,
        "library_page" or "search_chats" or "transcript_page" or "conversation_details" or "preset_activity" or "ensemble_archive" or
            "asset_open" or "display_asset_open" or "preset_background_open" or "preset_avatar_open" or "chat_avatar_open" or
            "asset_pull" or "asset_close" => Lane.Read,
        "plugin_page" when canReadBuiltInSettings && input.GetString("id") == "base" && !input.ContainsKey("_plugin") => Lane.Read,
        _ => Lane.Workspace
    };

    internal bool RedispatchAfterScopeChange => !input.GetBoolean("_web_dispatch") && Name is
        ("copilot_input" or "copilot_history" or "answer_room_question" or "set_room_paused" or
         "retry_room_network" or "retry_copilot_readiness");

    internal bool ModifiesChat => Name is "message" or "resume_run" or "system_message" or "start_chat" or
        "branch" or "save_prompt" or "save_search_mode" or "reset_world" ||
        Name == "select_chat" && input.GetString("id").Length == 0;

    internal bool ShowsBusy(bool ensemble) => Name is "select_chat" or "create_preset" or "delete_chat" or "delete_preset" or "rename" ||
        ModifiesChat && !(ensemble && Name is ("message" or "system_message") && Agent == "chat");

    internal bool SavesPresetTrace => Name is ("message" or "resume_run" or "_preset_interview") && Agent == "preset";

    // Quick replies target an explicit scene without changing the active tab, room or scene.
    internal bool ClaimsWebClient => WebClient is not null &&
        !(Name == "message" && Input.GetBoolean("quick_reply")) && Name is
        ("home" or "select_chat" or "start_chat" or "create_preset" or "open_preset" or "branch" or "archive_import" or
         "message" or "system_message" or "resume_run" or "select_ensemble_chat" or "open_ensemble_dm" or
         "show_copilot" or "copilot_input" or "copilot_history" or "answer_room_question" or "set_room_paused" or
         "retry_room_network" or "retry_copilot_readiness" or "rename" or "set_chat_avatar" or "rename_ensemble_chat" or "generate_title" or
         "save_prompt" or "save_search_mode" or "reset_world" or "set_ensemble_presence" or "resume_preset_interview");

    internal bool ActivatesWebScope => Name is not ("home" or "select_chat" or "start_chat" or "create_preset" or "archive_import");

    internal JsonObject Failure(Exception error)
    {
        var result = new JsonObject
        {
            ["kind"] = "error", ["request"] = Request, ["web_client"] = WebClient, ["agent"] = Agent,
            ["model_turn"] = Name is "message" or "resume_run" or "_preset_interview" or "_preset_inbox" or "start_chat" or "greet_chat",
            ["message"] = error.Message
        };
        if (Name == "_preset_interview") result["preset_interview"] = true;
        InterfaceError.Describe(result, error);
        return result;
    }
}
