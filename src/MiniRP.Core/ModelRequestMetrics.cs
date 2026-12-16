using System.Diagnostics;
using System.Text.Json.Nodes;

namespace MiniRP.Core;

internal sealed class ModelRequestMetrics(Provider provider, int estimatedInput)
{
    private readonly long queued = Stopwatch.GetTimestamp();
    private long? sent;
    private long? finished;
    private long? firstReasoning;
    private long? firstText;

    public ModelUsage Usage { get; set; }
    public int? HttpStatus { get; set; }
    private string? finishReason;

    public void Dispatch() => sent = Stopwatch.GetTimestamp();
    public void EndRequest(string? reason = null)
    {
        finished = Stopwatch.GetTimestamp();
        // Providers can put arbitrary content in a reason. Only protocol codes
        // belong in the durable execution log and the usage event.
        finishReason = reason switch
        {
            null or "" => null,
            "stop" or "length" or "content_filter" or "tool_calls" or "function_call" or "unload" or
            "end_turn" or "tool_use" or "max_tokens" or "stop_sequence" or "pause_turn" or "refusal" or
            "model_context_window_exceeded" or "completed" or "failed" or "cancelled" or "incomplete" or
            "max_output_tokens" or "STOP" or "MAX_TOKENS" or "SAFETY" or "RECITATION" or "LANGUAGE" or
            "BLOCKLIST" or "PROHIBITED_CONTENT" or "SPII" or "MALFORMED_FUNCTION_CALL" or "OTHER" => reason,
            _ => "other"
        };
    }

    public void Reasoning(string delta)
    {
        if (firstReasoning is null && !string.IsNullOrWhiteSpace(delta)) firstReasoning = Stopwatch.GetTimestamp();
    }

    public void VisibleText(string delta)
    {
        if (firstText is null && !string.IsNullOrWhiteSpace(delta)) firstText = Stopwatch.GetTimestamp();
    }

    public JsonObject Describe(string outcome)
    {
        var now = Stopwatch.GetTimestamp();
        return new()
        {
            ["protocol"] = provider.Protocol, ["model"] = provider.Model, ["outcome"] = outcome,
            ["http_status"] = HttpStatus, ["finish_reason"] = finishReason,
            ["context_window"] = provider.ContextWindow, ["estimated_input_tokens"] = estimatedInput, ["usage"] = Usage.Describe(),
            ["dispatch_wait_ms"] = Milliseconds(queued, sent),
            ["first_reasoning_ms"] = Milliseconds(sent, firstReasoning),
            ["first_text_ms"] = Milliseconds(sent, firstText),
            ["request_ms"] = Milliseconds(sent, finished),
            ["attempt_ms"] = Milliseconds(queued, now)
        };
    }

    private static long? Milliseconds(long? from, long? to) => from is long start && to is long end
        ? (long)Stopwatch.GetElapsedTime(start, end).TotalMilliseconds : null;
}
