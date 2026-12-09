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

    public void Dispatch() => sent = Stopwatch.GetTimestamp();
    public void EndRequest() => finished = Stopwatch.GetTimestamp();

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
            ["http_status"] = HttpStatus,
            ["estimated_input_tokens"] = estimatedInput, ["usage"] = Usage.Describe(),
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
