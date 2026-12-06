using System.Text.Json.Nodes;

namespace MiniRP.Core;

internal static class ModelEffort
{
    private static readonly string[] OpenRouterLevels = ["none", "minimal", "low", "medium", "high", "xhigh", "max"];

    // A missing declaration leaves earlier settings intact. An explicit empty one supersedes them.
    internal static JsonArray? Read(JsonObject model, Provider provider, ProviderPlans.Gateway gateway)
    {
        var capabilities = model.GetObject("capabilities");
        var protocol = provider.Protocol switch
        {
            "responses" => "responses", "anthropic" => "messages", "gemini" => "generate-content", _ => "chat-completions"
        };
        var api = model.GetObject("api").GetObject(protocol).GetObject("capabilities");
        var reasoning = model.GetObject("reasoning");
        var mandatory = reasoning.GetBoolean("mandatory");
        var levels = model["effort_levels"] as JsonArray ??
            FromCapabilities(api, gateway) ?? FromCapabilities(capabilities, gateway) ??
            reasoning["supported_efforts"] as JsonArray ??
            model.GetObject("effort")["supported_levels"] as JsonArray ??
            model.GetObject("thinking")["values"] as JsonArray ??
            ReasoningOptions(model["reasoning_options"]);

        var host = Uri.TryCreate(provider.Url, UriKind.Absolute, out var endpoint) ? endpoint.Host : "";
        if (levels is null && host == "openrouter.ai" && reasoning.ContainsKey("supported_efforts") &&
            reasoning["supported_efforts"] is null)
            levels = new JsonArray(OpenRouterLevels.Select(level => (JsonNode?)JsonValue.Create(level)).ToArray());
        var id = model.GetString("id", provider.Model);
        if (levels is null && provider.Protocol == "ollama" && model.GetObject("details").GetString("family") == "gptoss")
            levels = new("low", "medium", "high");
        levels ??= DocumentedLevels(host, provider.Protocol, id);
        return levels is null ? null : new JsonArray(levels.OfType<JsonValue>()
            .Select(value => value.TryGetValue<string>(out var level) ? level.Trim() : "")
            .Where(level => level.Length > 0 && level != "default" && (!mandatory || level != "none"))
            .Distinct(StringComparer.Ordinal).Select(level => (JsonNode?)JsonValue.Create(level)).ToArray());
    }

    private static JsonArray? FromCapabilities(JsonObject capabilities, ProviderPlans.Gateway gateway)
    {
        var reasoning = capabilities.GetObject("reasoning");
        if (reasoning["supported"] is JsonValue supported && supported.TryGetValue<bool>(out var enabled) && !enabled)
            return new();
        if (reasoning["effort"] is JsonArray levels)
        {
            var choices = (JsonArray)levels.DeepClone();
            if (gateway == ProviderPlans.Gateway.OpenCodeGo && reasoning.GetBoolean("toggle")) choices.AddNode(JsonValue.Create("none"));
            return choices;
        }
        var effort = capabilities.GetObject("effort");
        if (effort["supported"] is not JsonValue support || !support.TryGetValue<bool>(out var configurable)) return null;
        return configurable ? new JsonArray(effort.Where(pair => pair.Value.GetBoolean("supported"))
            .Select(pair => (JsonNode?)JsonValue.Create(pair.Key)).ToArray()) : new();
    }

    private static JsonArray? ReasoningOptions(JsonNode? options)
    {
        if (options is JsonArray array)
            return array.OfType<JsonObject>().FirstOrDefault(option => option.GetString("type") == "effort")?["values"] as JsonArray;
        return options.GetString("type") == "effort" ? (options as JsonObject)?["values"] as JsonArray : null;
    }

    private static JsonArray? DocumentedLevels(string host, string protocol, string id)
    {
        // These model APIs also return minimal catalog entries with no reasoning metadata.
        if (host == "generativelanguage.googleapis.com" && protocol == "gemini")
            return id switch
            {
                "gemini-4-carbon" or "gemini-4-argon" or "gemini-3.8-flash" or "gemini-3.1-pro-preview" or
                    "gemini-2.5-flash-lite" => new("low", "medium", "high"),
                "gemini-4-neon" or "gemini-4-hydrogen" => new("low", "medium", "high", "xhigh"),
                "gemini-3.6-flash" or "gemini-3.5-flash-lite" or "gemini-3.1-flash-lite" or "gemini-3-flash-preview" or
                    "gemini-robotics-er-2-preview" => new("minimal", "low", "medium", "high"),
                "gemini-3-pro-preview" => new("low", "high"),
                _ => null,
            };
        if (host == "api.deepseek.com" && protocol is "openai" or "responses" or "anthropic" &&
            id is "deepseek-flash" or "deepseek-v4-flash" or "deepseek-v4-flash-vision-exp" or "deepseek-v4-pro")
            return new("none", "low", "high", "max");
        if (host == "api.groq.com" && protocol == "openai")
            return id switch
            {
                "openai/gpt-oss-20b" or "openai/gpt-oss-120b" => new("low", "medium", "high"),
                "qwen/qwen3.8-27b" => new("none", "low", "medium", "high"),
                "meta-models/muse-spark-open" => new("low", "medium", "high", "xhigh"),
                _ => null,
            };
        if (host == "api.openai.com" && protocol is "openai" or "responses")
            return id switch
            {
                "gpt-5" or "gpt-5-mini" or "gpt-5-nano" => new("minimal", "low", "medium", "high"),
                "gpt-5.1" or "gpt-5.1-2025-11-13" => new("none", "low", "medium", "high"),
                "gpt-5.2" or "gpt-5.4" or "gpt-5.4-2026-03-05" => new("none", "low", "medium", "high", "xhigh"),
                "gpt-5.6-sol" or "gpt-5.6-terra" or "gpt-5.6-luna" or "gpt-6-sol" or "gpt-6-luna" =>
                    new("none", "low", "medium", "high", "xhigh", "max"),
                "o3" or "o3-mini" or "o4-mini" => new("low", "medium", "high"),
                _ => null,
            };
        return null;
    }
}
