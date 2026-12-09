using System.Text.Json.Nodes;

namespace MiniRP.Protocol;

/// <summary>A user-facing message key with the original diagnostic retained in the payload.</summary>
public sealed class InterfaceError(string key, string diagnostic, params string[] arguments) : InvalidOperationException(diagnostic)
{
    public string Key { get; } = key;
    private string[] Arguments { get; } = arguments;

    public static void Describe(JsonObject target, Exception? error = null, string field = "message")
    {
        if (target.ContainsKey("message_key")) return;
        var detail = error?.Message ?? target.GetString(field);
        if (detail.Length == 0) return;
        var key = error is InterfaceError known ? known.Key : KeyFor(detail);
        target["message_key"] = key;
        if (error is InterfaceError { Arguments.Length: > 0 } translated)
            target["message_args"] = new JsonArray(translated.Arguments.Select(value => (JsonNode?)JsonValue.Create(value)).ToArray());
    }

    private static string KeyFor(string detail) => detail switch
    {
        "The conversation has changed." or "That conversation is no longer generating." => "core_error_conversation_changed",
        "Choose a chat first." => "core_error_choose_chat",
        "The preset has changed." => "core_error_preset_changed",
        "Select a preset first." => "core_error_choose_preset",
        "There is no interrupted run to resume." => "core_error_no_run",
        "The model finished without a visible reply." or "Copilot finished without replying." => "core_error_empty_reply",
        "A supported agent and up to 16,000 characters are required." => "core_error_prompt",
        "A message must contain text or supported attachments." => "core_error_empty_message",
        "Copilot is unavailable." => "core_error_copilot_unavailable",
        "The interactive reply is no longer available." or "This chat's interactive reply is unavailable." => "core_error_interaction_unavailable",
        "The interactive reply data is too large." => "core_error_interaction_size",
        "Finish setting up the preset with PresetAgent before starting a chat." => "core_error_preset_setup",
        "Choose up to 20 files with a combined size of 16 MB." => "core_error_attachment_limit",
        "This file request has expired." or "This request has expired." => "core_error_request_expired",
        "Choose a display language." => "core_error_language",
        _ when detail.StartsWith("HTTP 401", StringComparison.Ordinal) || detail.StartsWith("HTTP 403", StringComparison.Ordinal) =>
            "provider_authorization_failed",
        _ => "core_error_operation"
    };
}
