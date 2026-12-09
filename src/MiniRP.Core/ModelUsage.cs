using System.Text.Json.Nodes;

namespace MiniRP.Core;

internal readonly record struct ModelUsage(int? Input = null, int? Cached = null, int? CacheWrite = null,
    int? Output = null, int? Reasoning = null)
{
    internal ModelUsage Observe(string protocol, JsonObject frame)
    {
        if (protocol == "ollama")
            return this with
            {
                Input = Count(frame, "prompt_eval_count") ?? Input,
                Output = Count(frame, "eval_count") ?? Output
            };
        var usage = protocol == "gemini" ? frame["usageMetadata"] as JsonObject : frame["usage"] as JsonObject;
        if (protocol == "anthropic" && usage is not { Count: > 0 })
            usage = (frame["message"] as JsonObject)?["usage"] as JsonObject;
        if (usage is null || usage.Count == 0) return this;
        return protocol switch
        {
            "anthropic" => Anthropic(usage),
            "gemini" => Gemini(usage),
            "responses" => this with
            {
                Input = Count(usage, "input_tokens") ?? Input,
                Cached = Count(usage.GetObject("input_tokens_details"), "cached_tokens") ?? Cached,
                Output = Count(usage, "output_tokens") ?? Output,
                Reasoning = Count(usage.GetObject("output_tokens_details"), "reasoning_tokens") ?? Reasoning
            },
            _ => this with
            {
                Input = Count(usage, "prompt_tokens") ?? Input,
                Cached = Count(usage.GetObject("prompt_tokens_details"), "cached_tokens") ?? Count(usage, "prompt_cache_hit_tokens") ?? Cached,
                Output = Count(usage, "completion_tokens") ?? Output,
                Reasoning = Count(usage.GetObject("completion_tokens_details"), "reasoning_tokens") ?? Reasoning
            }
        };
    }

    private ModelUsage Anthropic(JsonObject usage)
    {
        var cached = Count(usage, "cache_read_input_tokens") ?? Cached;
        var writes = Count(usage, "cache_creation_input_tokens") ?? CacheWrite;
        var regular = Count(usage, "input_tokens") ??
            (Input is int previous ? previous - (Cached ?? 0) - (CacheWrite ?? 0) : null);
        var breakdown = usage.GetObject("output_tokens_details");
        return new(regular is int input ? input + (cached ?? 0) + (writes ?? 0) : Input,
            cached, writes, Count(usage, "output_tokens") ?? Output,
            Count(breakdown, "reasoning_tokens") ?? Count(breakdown, "thinking_tokens") ?? Reasoning);
    }

    private ModelUsage Gemini(JsonObject usage)
    {
        var thoughts = Count(usage, "thoughtsTokenCount") ?? Reasoning;
        var candidates = Count(usage, "candidatesTokenCount") ??
            (Output is int previous ? previous - (Reasoning ?? 0) : null);
        return this with
        {
            Input = Count(usage, "promptTokenCount") ?? Input,
            Cached = Count(usage, "cachedContentTokenCount") ?? Cached,
            Output = candidates is int output ? output + (thoughts ?? 0) : Output,
            Reasoning = thoughts
        };
    }

    private static int? Count(JsonObject usage, string key) =>
        usage.GetInt32(key, -1) is >= 0 and var count ? count : null;

    internal JsonObject Describe() => new()
    {
        ["input_tokens"] = Input, ["cached_input_tokens"] = Cached, ["cache_write_input_tokens"] = CacheWrite,
        ["output_tokens"] = Output, ["reasoning_tokens"] = Reasoning
    };
}
