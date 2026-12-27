using System.Text;
using System.Text.Json.Nodes;

namespace MiniRP.Core;

internal static class ResponsesRequest
{
    internal const int MinimumOutputTokens = 16;

    internal static JsonObject Encode(Provider provider, JsonArray messages, JsonArray tools,
        Dictionary<JsonNode, List<MessageAttachments.Media>> media)
    {
        var (instructions, input) = ConvertMessages(messages, media, provider.Protocol);
        var body = new JsonObject
        {
            ["model"] = provider.Model, ["instructions"] = instructions, ["input"] = input,
            ["stream"] = true, ["store"] = false, ["include"] = new JsonArray("reasoning.encrypted_content")
        };
        if (!provider.UseProviderOutputDefault)
            body["max_output_tokens"] = provider.MaxOutput;
        if (tools.Count > 0)
            body["tools"] = new JsonArray(tools.Select(tool => ConvertTool(tool.GetObject("function"))).ToArray());
        if (provider.Thinking || provider.ReasoningEffort.Length > 0)
        {
            var reasoning = new JsonObject();
            if (provider.ReasoningEffort.Length > 0) reasoning["effort"] = provider.ReasoningEffort;
            if (!provider.Url.Contains("deepseek", StringComparison.OrdinalIgnoreCase) && provider.ReasoningEffort != "none")
                reasoning["summary"] = "auto";
            body["reasoning"] = reasoning;
        }
        return body;
    }

    private static (string Instructions, JsonArray Input) ConvertMessages(JsonArray messages,
        Dictionary<JsonNode, List<MessageAttachments.Media>> media, string protocol)
    {
        var input = new JsonArray();
        var instructions = new StringBuilder();
        foreach (var message in messages)
        {
            var text = MessageAttachments.RequestText(message);
            switch (message.GetString("role"))
            {
                case "system" when ReferenceEquals(message, messages[0]) || message.GetBoolean(ContextCheckpoint.ReminderMarker):
                    instructions.AppendLine(text);
                    break;
                case "system": input.AddNode(new JsonObject { ["role"] = "developer", ["content"] = text }); break;
                case "tool": input.AddNode(new JsonObject { ["type"] = "function_call_output",
                    ["call_id"] = message.GetString("tool_call_id"), ["output"] = message.GetString("content") }); break;
                case "assistant": ReplayAssistant(message, input); break;
                default: input.AddNode(new JsonObject { ["role"] = "user",
                    ["content"] = message is not null && media.TryGetValue(message, out var attachments)
                        ? MessageAttachments.Parts(protocol, text, attachments) : JsonValue.Create(text) }); break;
            }
        }
        return (instructions.ToString(), input);
    }

    private static void ReplayAssistant(JsonNode? message, JsonArray input)
    {
        if (message is JsonObject assistant && assistant["response_items"] is JsonArray items)
        {
            foreach (var item in items) input.AddNode(JsonValues.Clone(item));
            return;
        }
        var text = message.GetString("content");
        if (text.Length > 0) input.AddNode(new JsonObject { ["role"] = "assistant", ["content"] = text });
        foreach (var call in message.GetArray("tool_calls"))
        {
            var function = call.GetObject("function");
            input.AddNode(new JsonObject { ["type"] = "function_call", ["call_id"] = call.GetString("id"),
                ["name"] = function.GetString("name"), ["arguments"] = function.GetString("arguments") });
        }
    }

    private static JsonObject ConvertTool(JsonObject function) => new()
    {
        ["type"] = "function", ["name"] = function.GetString("name"), ["description"] = function.GetString("description"),
        ["parameters"] = JsonValues.Clone(function["parameters"]), ["strict"] = false
    };
}
