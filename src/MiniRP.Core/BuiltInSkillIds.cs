namespace MiniRP.Core;

internal static class BuiltInSkillIds
{
    internal const string PluginDev = "PluginDev";
    internal const string PluginDevService = "plugin-dev";

    internal static string Current(string id) => id switch
    {
        "browser" => "Browser",
        "browser-fetch-workflow" => "BrowserFetchWorkflow",
        "browser-search-workflow" => "BrowserSearchWorkflow",
        "search-workflow" => "SearchWorkflow",
        "room-loading" => "RoomLoading",
        "ensemble-chats" => "EnsembleChats",
        "ensemble-management" => "EnsembleManagement",
        "copilot-readiness" => "CopilotReadiness",
        "chat-agent-lifecycle" => "ChatAgentLifecycle",
        "room-decisions" => "RoomDecisions",
        "base-plugin-development" or "plugin-development" or "subagent" or "subagents" => "Subagents",
        "base-plugin-project" or "plugin-project" or "project_assets" or "plugin-dev" => PluginDev,
        "Search" or "SearchFull" or "search-full" or "search" or "web-research" or "research" or "direct-research" => "Search",
        "library" or "base-plugin-docs" or "base-preset-docs" or "preset-docs" or "plugin-docs" => AgentLibrary.Name,
        "world-state" => "WorldState",
        "preset-editing" => "PresetEditing",
        "codemode" => CodeMode.Skill,
        "asset_storage" or "view_asset" or "edit_asset" or "assets" => AgentAssetStorage.SkillId,
        _ => id
    };

    // Old IDs are used for saved traces. Only current IDs are offered to models.
    internal static string Tool(string id)
    {
        const string prefix = "plugin_base_";
        if (id.StartsWith(prefix, StringComparison.Ordinal)) id = id[prefix.Length..];
        return id switch
        {
            "room_progress" => "roomProgress",
            "real_search" or "realSearch" => "search",
            "real_fetch" or "realFetch" => "openUrl",
            "open_url" or "openUrl" => "openUrl",
            "view_image" => "viewImage",
            "view_video_frame" => "viewVideoFrame",
            "view_video" => "viewVideo",
            "view_video_audio_clip" => "viewVideoAudioClip",
            "view_audio" => "viewAudio",
            "view_pdf_page" => "viewPdfPage",
            "view_pdf_metadata" => "viewPdfMetadata",
            "view_image_metadata" => "viewImageMetadata",
            "view_video_metadata" => "viewVideoMetadata",
            "view_url_metadata" => "viewUrlMetadata",
            "subagent_spawn" => "subagentSpawn",
            "subagent_list" => "subagentList",
            "subagent_archive" => "subagentArchive",
            "subagent_resume" => "subagentResume",
            "plugin_debug" => "pluginDebug",
            "plugin_publish" => "pluginPublish",
            "plugin_verify" => "pluginVerify",
            "plugin_uninstall" => "pluginUninstall",
            "browser_navigate" => "browserNavigate",
            "browser_snapshot" => "browserSnapshot",
            "browser_click" => "browserClick",
            "browser_type" => "browserType",
            "browser_press_key" => "browserPressKey",
            "browser_scroll" => "browserScroll",
            "browser_wait" => "browserWait",
            "capture_page" => "capturePage",
            "finish_fetch" => "finishFetch",
            "finish_search" => "finishSearch",
            "fail_request" => "failRequest",
            "submit_search_results" => "submitSearchResults",
            "submit_page" => "submitPage",
            "chat_send" => "chatSend",
            "send_message" => "sendMessage",
            "chat_join" => "chatJoin",
            "chat_leave" => "chatLeave",
            "show_chat" => "showChat",
            "update_copilot_status" => "updateCopilotStatus",
            "resume_room" => "resumeRoom",
            "disable_chat_agent" => "disableChatAgent",
            "enable_chat_agent" => "enableChatAgent",
            "confirm_chat_agent_enabled" => "confirmChatAgentEnabled",
            "confirm_chat_agent_stopped" => "confirmChatAgentStopped",
            "ready_for_copilot" => "readyForCopilot",
            "ask_question" => "askQuestion",
            "preset_docs" or "plugin_docs" => "read_manual",
            "plugin_spawn" => "subagentSpawn",
            "plugin_list" => "subagentList",
            "plugin_archive" => "subagentArchive",
            "plugin_resume" => "subagentResume",
            "project_debug" => "pluginDebug",
            "project_publish" => "pluginPublish",
            "project_verify" => "pluginVerify",
            "project_card_catalog" or "plugin_card_catalog" => "catalog",
            "project_card_preview" or "plugin_card_preview" => "preview",
            "project_remove" => "pluginUninstall",
            "project_asset_list" => "entries",
            "project_asset_add" => "getFile",
            "project_asset_remove" => "remove",
            _ => id
        };
    }
}
