using System.Text.Json.Nodes;

namespace MiniRP.Core;

internal static class ChatCompletionRequest
{
    internal static JsonObject Encode(Provider provider, JsonArray messages, JsonArray tools,
        Dictionary<JsonNode, List<MessageAttachments.Media>> media)
    {
        var gateway = ProviderPlans.Find(provider)?.Wire ?? ProviderPlans.Gateway.Standard;
        var normalized = new JsonArray(messages.Select(message => ConvertMessage(message, provider, media, gateway)).ToArray());
        var body = new JsonObject { ["model"] = provider.Model, ["messages"] = normalized, ["stream"] = true };
        if (tools.Count > 0) body["tools"] = tools.DeepClone();
        ConfigureProvider(body, provider, gateway);
        return body;
    }

    private static JsonObject ConvertMessage(JsonNode? source, Provider provider,
        Dictionary<JsonNode, List<MessageAttachments.Media>> media, ProviderPlans.Gateway gateway)
    {
        var text = MessageAttachments.RequestText(source);
        var converted = new JsonObject { ["role"] = source.GetString("role"), ["content"] = text };
        if (source is not null && media.TryGetValue(source, out var attachments) && attachments.Count > 0)
            converted["content"] = MessageAttachments.Parts(provider.Protocol, text, attachments);
        foreach (var key in new[] { "tool_call_id", "name" })
            if (source?[key] is not null) converted[key] = JsonValues.Clone(source[key]);
        if (source?["reasoning_content"] is { } thinking && CanReplayReasoning(provider, gateway, source))
            converted["reasoning_content"] = thinking.DeepClone();
        if (source?["tool_calls"] is JsonArray calls)
            converted["tool_calls"] = new JsonArray(calls.Select(call => new JsonObject
            {
                ["id"] = call.GetString("id"), ["type"] = "function", ["function"] = JsonValues.Clone(call?["function"])
            }).ToArray());
        return converted;
    }

    private static bool CanReplayReasoning(Provider provider, ProviderPlans.Gateway gateway, JsonNode source) =>
        gateway == ProviderPlans.Gateway.KimiCode && source.GetArray("tool_calls").Count > 0 ||
        provider.Url.Contains("deepseek", StringComparison.OrdinalIgnoreCase) ||
        provider.Model.Contains("deepseek", StringComparison.OrdinalIgnoreCase);

    private static void ConfigureProvider(JsonObject open, Provider p, ProviderPlans.Gateway gateway)
    {
        var effort = p.ReasoningEffort;
        var reasoningHost = Uri.TryCreate(p.Url, UriKind.Absolute, out var reasoningEndpoint) ? reasoningEndpoint.Host : "";
        var deepSeek = reasoningHost == "api.deepseek.com";
        if (deepSeek)
        {
            var thinking = effort.Length == 0 ? p.Thinking : effort != "none";
            open["thinking"] = new JsonObject { ["type"] = thinking ? "enabled" : "disabled" };
        }
        if (effort.Length > 0 && (!deepSeek || effort != "none"))
        {
            if (reasoningHost == "openrouter.ai")
                open["reasoning"] = new JsonObject { ["effort"] = effort };
            else
                open["reasoning_effort"] = effort;
        }
        var modelName = p.Model.AsSpan(p.Model.LastIndexOf('/') + 1);
        var modernOpenAi = modelName.StartsWith("gpt-5", StringComparison.Ordinal) || modelName.StartsWith("gpt-6", StringComparison.Ordinal) ||
            (modelName.Length > 1 && modelName[0] == 'o' && char.IsAsciiDigit(modelName[1]));
        var officialOpenAi = Uri.TryCreate(p.Url, UriKind.Absolute, out var endpoint) && endpoint.Host == "api.openai.com";
        open[officialOpenAi || modernOpenAi || gateway == ProviderPlans.Gateway.MiniMax ? "max_completion_tokens" : "max_tokens"] = p.MaxOutput;
        if (gateway == ProviderPlans.Gateway.MiniMax) open["reasoning_split"] = true;
        if (gateway == ProviderPlans.Gateway.CommandCode || officialOpenAi)
            open["stream_options"] = new JsonObject { ["include_usage"] = true };

    }
}
