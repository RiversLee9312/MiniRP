using System.Text;
using System.Text.Json.Nodes;

namespace MiniRP.Core;

internal static class AnthropicRequest
{
    internal static JsonObject Encode(Provider provider, JsonArray messages, JsonArray tools,
        Dictionary<JsonNode, List<MessageAttachments.Media>> media)
    {
        var (system, converted) = ConvertMessages(messages, media, provider.Protocol);
        var body = new JsonObject
        {
            ["model"] = provider.Model, ["system"] = system, ["messages"] = converted,
            ["max_tokens"] = provider.MaxOutput, ["stream"] = true
        };
        if (tools.Count > 0)
            body["tools"] = new JsonArray(tools.Select(tool => ConvertTool(tool.GetObject("function"))).ToArray());
        ConfigureThinking(body, provider);
        return body;
    }

    private static (string System, JsonArray Messages) ConvertMessages(JsonArray messages,
        Dictionary<JsonNode, List<MessageAttachments.Media>> media, string protocol)
    {
        var system = new StringBuilder();
        var converted = new JsonArray();
        foreach (var message in messages)
        {
            var role = message.GetString("role");
            if (role == "system")
            {
                system.AppendLine(MessageAttachments.RequestText(message));
                continue;
            }
            var parts = ConvertContent(message, role, media, protocol);
            if (parts.Count == 0) continue;
            var targetRole = role == "assistant" ? "assistant" : "user";
            if (converted.LastOrDefault() is JsonObject previous && previous.GetString("role") == targetRole)
            {
                var previousParts = previous.GetArray("content");
                foreach (var part in parts)
                    previousParts.AddNode(JsonValues.Clone(part));
            }
            else converted.AddNode(new JsonObject { ["role"] = targetRole, ["content"] = parts });
        }
        return (system.ToString(), converted);
    }

    private static JsonArray ConvertContent(JsonNode? message, string role,
        Dictionary<JsonNode, List<MessageAttachments.Media>> media, string protocol)
    {
        if (role == "tool")
            return new(new JsonObject { ["type"] = "tool_result", ["tool_use_id"] = message.GetString("tool_call_id"),
                ["content"] = message.GetString("content") });
        var text = MessageAttachments.RequestText(message);
        JsonArray parts;
        if (message is not null && media.TryGetValue(message, out var attachments))
            parts = MessageAttachments.Parts(protocol, text, attachments);
        else
        {
            parts = new(message.GetArray("anthropic_thinking").Select(JsonValues.Clone).ToArray());
            if (text.Length > 0) parts.AddNode(new JsonObject { ["type"] = "text", ["text"] = text });
        }
        foreach (var call in message.GetArray("tool_calls"))
        {
            var function = call.GetObject("function");
            parts.AddNode(new JsonObject { ["type"] = "tool_use", ["id"] = call.GetString("id"),
                ["name"] = function.GetString("name"), ["input"] = JsonValues.ParseObject(function.GetString("arguments", "{}")) });
        }
        return parts;
    }

    private static JsonObject ConvertTool(JsonObject function) => new()
    {
        ["name"] = function.GetString("name"), ["description"] = function.GetString("description"),
        ["input_schema"] = JsonValues.Clone(function["parameters"])
    };

    private static void ConfigureThinking(JsonObject body, Provider p)
    {
        if (p.ReasoningEffort == "none" && ((Uri.TryCreate(p.Url, UriKind.Absolute, out var effortEndpoint) &&
            effortEndpoint.Host is "api.deepseek.com" or "openrouter.ai") ||
            ProviderPlans.Find(p)?.Wire == ProviderPlans.Gateway.OpenCodeGo))
            body["thinking"] = new JsonObject { ["type"] = "disabled" };
        else if (p.Thinking)
        {
            var manual = p.Model.Contains("4-5", StringComparison.Ordinal) || p.Model.Contains("4-1", StringComparison.Ordinal) || p.Model.Contains("4-20", StringComparison.Ordinal) || p.Model.Contains("3-7", StringComparison.Ordinal);
            body["thinking"] = manual
                ? p.MaxOutput <= 1024 ? new JsonObject { ["type"] = "disabled" }
                    : new JsonObject { ["type"] = "enabled", ["budget_tokens"] = Math.Min(2048, p.MaxOutput - 1) }
                : new JsonObject { ["type"] = "adaptive" };
        }
        if (p.ReasoningEffort.Length > 0 && body["thinking"].GetString("type") != "disabled")
            body["output_config"] = new JsonObject { ["effort"] = p.ReasoningEffort };
    }
}
