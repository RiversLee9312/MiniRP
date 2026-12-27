using System.Buffers;
using System.IO.Hashing;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace MiniRP.Core;

internal sealed record SessionModelInfo(string Model, string Provider, int ContextWindow, int UsedTokens)
{
    public JsonObject Describe() => new()
    {
        ["model"] = Model, ["provider"] = Provider, ["contextWindow"] = ContextWindow,
        ["usedTokens"] = UsedTokens, ["remainingTokens"] = Math.Max(0, ContextWindow - UsedTokens)
    };
}

/// <summary>Measures the model prompt, after the protocol adapter has removed storage-only fields.</summary>
internal sealed class ContextBudget(Provider provider, bool deferCheckpoint = false)
{
    public int Capacity { get; } = Limit(provider, provider.ContextWindow);
    public int Hard { get; } = Limit(provider, provider.CompactAtPercent is { } percent
        ? provider.ContextWindow * (long)percent / 100
        : provider.CompactAt > 0 ? provider.CompactAt : provider.ContextWindow * 80L / 100);
    public int Soft { get; } = Limit(provider, provider.ContextWindow * (long)provider.BackgroundCompactAtPercent / 100);
    public int SafetyThreshold { get; } = Limit(provider, provider.ContextWindow * 95L / 100);
    public bool Background => provider.BackgroundCompaction && Soft < Hard;
    public bool PrepareAfterReply => Background && deferCheckpoint;
    public int BlockingThreshold => Background ? Math.Max(Hard, SafetyThreshold) : Hard;

    public static int MinimumOutput(Provider provider) => provider.Protocol == "responses" ? ResponsesRequest.MinimumOutputTokens : 1;

    private static int Limit(Provider provider, long tokens) =>
        (int)Math.Clamp(tokens, 1, Math.Max(1, provider.ContextWindow - MinimumOutput(provider)));

    public void EnsureFits(int used)
    {
        if (used > Capacity)
            throw new InvalidOperationException($"The current prompt, tools and active input exceed the model's input budget (about {used} tokens, {Capacity} available). Reduce the input or select a model with a larger context window.");
    }

    public static int Estimate(JsonObject body)
    {
        var count = 4;
        foreach (var key in new[] { "system", "systemInstruction", "instructions", "messages", "contents", "input" })
            count += Count(body[key]);
        return count + Count(body["tools"], inSchema: true);
    }

    private static int Count(JsonNode? node, bool inSchema = false) => node switch
    {
        JsonObject obj => (!inSchema ? Media(obj) : null) ?? (3 + obj.Sum(pair => pair.Key switch
        {
            // Provider bookkeeping and opaque replay handles have no text representation in the prompt.
            "id" or "call_id" or "tool_call_id" or "tool_use_id" or "encrypted_content" or
                "signature" or "thoughtSignature" or "status" when !inSchema => 0,
            "images" when !inSchema && pair.Value is JsonArray images => images.Count * 1024,
            _ => Text(pair.Key) + Count(pair.Value, inSchema || pair.Key is "input" or "args" or "response")
        })),
        JsonArray items => items.Sum(item => Count(item, inSchema)),
        JsonValue value => Text(JsonValues.GetText(value)),
        _ => 0
    };

    private static int? Media(JsonObject part)
    {
        if (part["inlineData"] is JsonObject inline)
            return inline.GetString("mimeType").StartsWith("image/", StringComparison.Ordinal) ? 1024 : 4096;
        return part.GetString("type") switch
        {
            "input_image" or "image_url" or "image" => 1024,
            "document" or "file" or "input_file" or "input_audio" => 4096,
            _ => null
        };
    }

    // A local fallback for models that do not expose token counts. Count decoded UTF-8
    // rather than escaped JSON or base64.
    internal static int Text(string text) => (Encoding.UTF8.GetByteCount(text) + 2) / 3;
}

/// <summary>Reuses provider usage only while the priced prefix and routing still match.</summary>
internal sealed class ContextUsage(MemoryDb db)
{
    private const string Key = "_context/usage-anchor";
    private JsonObject? anchor = Read(db);

    private static JsonObject? Read(MemoryDb db)
    {
        try { return JsonNode.Parse(db.Get(Key) ?? "null") as JsonObject; }
        catch (JsonException) { return null; }
    }

    public int Forecast(ModelClient model, JsonArray messages, JsonArray tools, int estimate)
    {
        if (anchor is null) return estimate;
        var count = anchor.GetInt32("count");
        if (count <= 0 || count > messages.Count || anchor.GetString("route") != Route(model.SelectedProvider) ||
            // New attachments can displace older files from the adapter's upload budget.
            messages.Skip(count).Any(message => message.GetArray("attachments").Count > 0) ||
            anchor.GetString("prefix") != Prefix(messages, tools, count))
            return estimate;
        var previousEstimate = anchor.GetInt32("estimate");
        var actual = anchor.GetInt32("actual");
        var growth = Math.Max(0, estimate - previousEstimate);
        var capacity = model.SelectedProvider.ContextWindow;
        if (growth > 0 && previousEstimate >= 2048 && actual > 0 && (long)estimate * 10 < capacity * 8L &&
            anchor.GetBoolean("text_only"))
        {
            // Rate new text using this provider's own count. Leave a margin for a change
            // in language or content, and keep the full estimate when close to capacity.
            var scale = Math.Clamp(1.10 * actual / previousEstimate, 0.75, 1.25);
            growth = (int)Math.Ceiling(growth * scale);
        }
        return (int)Math.Min(int.MaxValue, (long)actual + growth);
    }

    public void Observe(ModelClient model, JsonArray messages, JsonArray tools, int estimate, int actual)
    {
        anchor = new()
        {
            ["route"] = Route(model.SelectedProvider), ["prefix"] = Prefix(messages, tools, messages.Count),
            ["count"] = messages.Count, ["estimate"] = estimate, ["actual"] = actual,
            ["text_only"] = messages.All(message => message.GetArray("attachments").Count == 0)
        };
    }

    public void Invalidate() => anchor = null;
    public (string, string) Record() => (Key, JsonValues.Serialize(anchor));

    internal static string Route(Provider provider) => Fingerprint(JsonValues.Serialize(new JsonArray(provider.Id,
        provider.Protocol, provider.Url, provider.Model, provider.Thinking, provider.ReasoningEffort,
        provider.ContextWindow, provider is { Protocol: "responses", UseProviderOutputDefault: true }
            ? null : JsonValue.Create(provider.MaxOutput))));

    internal static string Fingerprint(string text) => Convert.ToHexString(XxHash128.Hash(Encoding.UTF8.GetBytes(text)));

    private static string Prefix(JsonArray messages, JsonArray tools, int count)
    {
        var hash = new XxHash128();
        var buffer = new ArrayBufferWriter<byte>();
        var options = new JsonWriterOptions { Encoder = JsonValues.Options.Encoder };
        using (var writer = new Utf8JsonWriter(buffer, options)) tools.WriteTo(writer, JsonValues.Options);
        hash.Append(buffer.WrittenSpan);
        hash.Append("\n"u8);
        buffer.Clear();
        using (var writer = new Utf8JsonWriter(buffer, options))
        {
            writer.WriteStartArray();
            foreach (var message in messages.Take(count))
                if (message is null) writer.WriteNullValue();
                else message.WriteTo(writer, JsonValues.Options);
            writer.WriteEndArray();
        }
        hash.Append(buffer.WrittenSpan);
        return Convert.ToHexString(hash.GetCurrentHash());
    }
}
