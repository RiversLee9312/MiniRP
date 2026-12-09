using System.Globalization;
using System.Text.Json.Nodes;

namespace MiniRP.Core;

internal static class CompactionPlan
{
    internal static (JsonObject Edit, JsonObject[] Removed) Plan(JsonArray history, JsonObject input,
        JsonObject request, IEnumerable<JsonObject> interruptions, int budget, Func<JsonObject, int> messageCost, bool mustFit)
    {
        var indices = Enumerable.Range(0, history.Count)
            .Where(index => history[index] is JsonObject && !SessionInstructions.IsFrame(history[index])).ToArray();
        var messages = indices.Select(index => (JsonObject)history[index]!).ToArray();
        var sizes = messages.Select(messageCost).ToArray();
        var keep = new bool[messages.Length];
        var pinned = new HashSet<JsonObject>(ReferenceEqualityComparer.Instance) { input, request };
        pinned.UnionWith(interruptions);
        var inputBudget = Math.Max(128, budget / pinned.Count);
        var edits = new JsonObject();
        for (var i = 0; i < messages.Length; i++)
        {
            var message = messages[i];
            if (!pinned.Contains(message)) continue;
            keep[i] = true;
            if (mustFit && sizes[i] > inputBudget)
            {
                var preview = ShortenInput(message, inputBudget);
                if (preview is not null)
                {
                    edits[Index(indices[i])] = preview;
                    sizes[i] = messageCost(preview);
                }
            }
            budget -= sizes[i];
        }

        var newestToolStep = Array.FindLastIndex(messages, message => message.GetArray("tool_calls").Count > 0);
        // Walk backward at message boundaries. A model step and all of its tool results
        // (including any media samples) are one group on the provider wire.
        for (var end = messages.Length; end > 0;)
        {
            var start = GroupStart(messages, end);
            var size = 0;
            for (var i = start; i < end; i++)
                if (!keep[i]) size += sizes[i];
            var room = Math.Max(0, budget);
            if (size > room && start == newestToolStep &&
                FitToolResults(messages, sizes, indices, edits, start, end, size, room, messageCost) is { } fitted)
                size = fitted;
            if (size > Math.Max(0, room)) break;
            Array.Fill(keep, true, start, end - start);
            budget -= size;
            end = start;
        }

        var removed = new List<JsonObject>();
        for (var i = 0; i < messages.Length; i++)
        {
            var index = Index(indices[i]);
            if (!keep[i]) edits[index] = null;
            if (edits.ContainsKey(index)) removed.Add(messages[i]);
        }
        return (new() { ["edits"] = edits }, [.. removed]);
    }

    private static int? FitToolResults(JsonObject[] messages, int[] sizes, int[] indices, JsonObject edits,
        int start, int end, int size, int room, Func<JsonObject, int> messageCost)
    {
        var outputs = Enumerable.Range(start, end - start).Where(i => messages[i].GetString("role") == "tool").ToArray();
        if (outputs.Length == 0) return null;
        size -= outputs.Sum(i => sizes[i]);
        var perOutput = (room - size) / outputs.Length;
        if (perOutput < 128) return null;

        var previews = new JsonObject();
        foreach (var i in outputs)
        {
            if (sizes[i] <= perOutput)
            {
                size += sizes[i];
                continue;
            }
            var message = messages[i];
            var preview = (JsonObject)message.DeepClone();
            preview["content"] = FitText(message.GetString("content"), perOutput - 32, ArchiveExcerpt);
            size += messageCost(preview);
            previews[Index(indices[i])] = preview;
        }
        if (size > room) return null;
        foreach (var (index, preview) in previews) edits[index] = JsonValues.Clone(preview);
        return size;
    }

    public static string Index(int index) => index.ToString(CultureInfo.InvariantCulture);
    public static JsonArray CopyPrefix(JsonArray history, int count) => new(history.Take(count).Select(JsonValues.Clone).ToArray());

    public static JsonArray Preview(JsonArray history, JsonObject edit)
    {
        var result = new JsonArray();
        var changes = edit.GetObject("edits");
        for (var i = 0; i < history.Count; i++)
        {
            if (!changes.TryGetPropertyValue(Index(i), out var change)) result.AddNode(JsonValues.Clone(history[i]));
            else if (change is not null) result.AddNode(change.DeepClone());
        }
        return result;
    }

    private static int GroupStart(JsonObject[] messages, int end)
    {
        var start = end - 1;
        if (messages[start].GetBoolean("_harness_asset") && start > 0 && messages[start - 1].GetString("role") == "tool")
            start--;
        while (start > 0 && messages[start].GetString("role") == "tool")
            start--;
        return start;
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
