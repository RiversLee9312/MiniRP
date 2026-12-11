using System.Text.Json.Nodes;

namespace MiniRP.Core;

internal static class CompactionPlan
{
    internal static Dictionary<int, JsonObject?> KeepPending(JsonArray history, IEnumerable<JsonObject> pending,
        int budget, bool mustFit)
    {
        // A retained index with no preview keeps the original message and its attachments.
        var retained = new Dictionary<int, JsonObject?>();
        foreach (var message in pending)
            if (history.IndexOf(message) is >= 0 and var index)
                retained.TryAdd(index, null);
        if (mustFit && retained.Count > 0)
        {
            var perMessage = Math.Max(128, budget / retained.Count);
            foreach (var index in retained.Keys.ToArray())
                retained[index] = ShortenInput((JsonObject)history[index]!, perMessage);
        }
        return retained;
    }

    internal static JsonArray CopyPrefix(JsonArray history, int count) =>
        new(history.Take(count).Select(JsonValues.Clone).ToArray());

    internal static JsonArray Preview(JsonArray history, int cut, IReadOnlyDictionary<int, JsonObject?>? pending)
    {
        var result = new JsonArray();
        for (var index = 0; index < history.Count; index++)
        {
            if (index >= cut) result.AddNode(JsonValues.Clone(history[index]));
            else if (pending is not null && pending.TryGetValue(index, out var preview))
                result.AddNode(JsonValues.Clone(preview ?? history[index]));
        }
        return result;
    }

    private const string ArchiveExcerpt = "\n[Full text is in the history archive listed in the context summary.]\n";

    private static JsonObject? ShortenInput(JsonObject message, int budget)
    {
        var text = message.GetString("content");
        var attachments = message.GetArray("attachments");
        if (ContextBudget.Text(MessageAttachments.Text(message)) <= budget) return null;

        var preview = (JsonObject)message.DeepClone();
        var perPart = Math.Max(64, (budget - 32) / (1 + attachments.Count(file => file.GetString("text").Length > 0)));
        preview["content"] = FitText(text, perPart, ArchiveExcerpt);
        foreach (var file in preview.GetArray("attachments").OfType<JsonObject>())
            if (file.GetString("text") is { Length: > 0 } value) file["text"] = FitText(value, perPart, ArchiveExcerpt);
        return JsonNode.DeepEquals(preview, message) ? null : preview;
    }

    public static string FitText(string text, int budget, string marker)
    {
        if (ContextBudget.Text(text) <= budget) return text;
        var limit = Math.Min(text.Length, budget * 3);
        var preview = Excerpt(text, limit, marker);
        while (ContextBudget.Text(preview) > budget && limit > marker.Length + 4)
        {
            limit = Math.Max(marker.Length + 4, limit * 3 / 4);
            preview = Excerpt(text, limit, marker);
        }
        return preview;
    }

    private static string Excerpt(string text, int limit, string marker)
    {
        var available = Math.Clamp(limit - marker.Length, 2, text.Length);
        var head = available / 2;
        var tail = text.Length - (available - head);
        if (tail <= head) return text;
        if (char.IsHighSurrogate(text[head - 1])) head--;
        if (char.IsLowSurrogate(text[tail])) tail++;
        return text[..head] + marker + text[tail..];
    }
}
