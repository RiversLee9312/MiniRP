using System.Text.Json;
using System.Text.Json.Nodes;

namespace MiniRP.Core;

internal static class OllamaRequest
{
    internal static JsonObject Encode(Provider provider, JsonArray messages, JsonArray tools,
        Dictionary<JsonNode, List<MessageAttachments.Media>> media)
    {
        var toolNames = new Dictionary<string, string>(StringComparer.Ordinal);
        var normalized = new JsonArray(messages.Select(message => ConvertMessage(message, media, toolNames)).ToArray());
        var body = new JsonObject { ["model"] = provider.Model, ["messages"] = normalized, ["stream"] = true };
        if (tools.Count > 0) body["tools"] = tools.DeepClone();
        body["think"] = provider.ReasoningEffort.Length > 0 ? JsonValue.Create(provider.ReasoningEffort) : JsonValue.Create(provider.Thinking);
        body["options"] = new JsonObject { ["num_ctx"] = provider.ContextWindow, ["num_predict"] = provider.MaxOutput };
        return body;
    }

    private static JsonObject ConvertMessage(JsonNode? source, Dictionary<JsonNode, List<MessageAttachments.Media>> media,
        Dictionary<string, string> toolNames)
    {
        var role = source.GetString("role");
        var converted = new JsonObject { ["role"] = role, ["content"] = MessageAttachments.RequestText(source) };
        if (source is not null && media.TryGetValue(source, out var attachments))
            converted["images"] = new JsonArray(attachments.Select(file => (JsonNode?)JsonValue.Create(file.Data)).ToArray());
        if (role == "tool")
            converted["tool_name"] = toolNames.GetValueOrDefault(source.GetString("tool_call_id"), source.GetString("name"));
        if (role == "assistant" && source?["reasoning_content"] is { } thinking)
            converted["thinking"] = thinking.DeepClone();
        if (source?["tool_calls"] is JsonArray calls)
            converted["tool_calls"] = new JsonArray(calls.Select((call, index) => ConvertCall(call, index, toolNames)).ToArray());
        return converted;
    }

    private static JsonObject ConvertCall(JsonNode? call, int index, Dictionary<string, string> toolNames)
    {
        var function = call.GetObject("function");
        var name = function.GetString("name");
        toolNames[call.GetString("id")] = name;
        JsonObject arguments;
        try { arguments = JsonValues.ParseObject(function.GetString("arguments", "{}")); }
        catch (Exception error) when (error is JsonException or InvalidOperationException) { arguments = new(); }
        return new()
        {
            ["type"] = "function",
            ["function"] = new JsonObject { ["index"] = index, ["name"] = name, ["arguments"] = arguments }
        };
    }
}
