using System.Text;
using System.Text.Json.Nodes;

namespace MiniRP.Core;

// Tracks the text already emitted for each part so completion and replay cannot duplicate a delta.
internal sealed class ResponsesText(Action<string, string> delta, Func<IOException>? incompleteCheckpoint)
{
    private readonly StringBuilder content = new();
    private readonly StringBuilder reasoning = new();
    private readonly Dictionary<(string Kind, int Output, int Part), StringBuilder> parts = new();

    public string Content => content.ToString();
    public string Reasoning => reasoning.ToString();

    public void Read(string type, int index, JsonObject item)
    {
        switch (type)
        {
            case "response.output_text.delta":
            case "response.output_text.done":
                FeedPart("content", index, item.GetInt32("content_index"), item.GetString("delta", item.GetString("text")),
                    complete: type == "response.output_text.done");
                break;
            case "response.refusal.delta":
            case "response.refusal.done":
                if (incompleteCheckpoint is not null) throw incompleteCheckpoint();
                FeedPart("refusal", index, item.GetInt32("content_index"), item.GetString("delta", item.GetString("refusal")),
                    complete: type == "response.refusal.done");
                break;
            case "response.reasoning_summary_text.delta":
            case "response.reasoning_summary_text.done":
            case "response.reasoning_summary_part.done":
                if (!parts.Keys.Any(part => part.Output == index && part.Kind == "reasoning-text"))
                    FeedPart("summary", index, item.GetInt32("summary_index"),
                        item.GetString("delta", item.GetString("text", item.GetObject("part").GetString("text"))),
                        complete: type != "response.reasoning_summary_text.delta");
                break;
            case "response.reasoning_text.delta":
            case "response.reasoning_text.done":
                if (!parts.Keys.Any(part => part.Output == index && part.Kind == "summary"))
                    FeedPart("reasoning-text", index, item.GetInt32("content_index"),
                        item.GetString("delta", item.GetString("text")), complete: type == "response.reasoning_text.done");
                break;
        }
    }

    public void Replay(JsonObject item, int index)
    {
        var summary = item.GetArray("summary");
        if (summary.Count > 0 && !parts.Keys.Any(part => part.Output == index && part.Kind == "reasoning-text"))
        {
            for (var part = 0; part < summary.Count; part++)
                FeedPart("summary", index, part, summary[part].GetString("text"), complete: true);
        }
        var contentParts = item.GetArray("content");
        for (var part = 0; part < contentParts.Count; part++)
        {
            var block = contentParts[part];
            if (block.GetString("type") == "output_text")
                FeedPart("content", index, part, block.GetString("text"), complete: true);
            else if (block.GetString("type") == "refusal")
            {
                if (incompleteCheckpoint is not null) throw incompleteCheckpoint();
                FeedPart("refusal", index, part, block.GetString("refusal"), complete: true);
            }
            else if (summary.Count == 0 && item.GetString("type") == "reasoning" &&
                     !parts.Keys.Any(part => part.Output == index && part.Kind == "summary"))
                FeedPart("reasoning-text", index, part, block.GetString("text"), complete: true);
        }
    }

    private void Feed(string kind, string text)
    {
        if (text.Length == 0)
        {
            return;
        }

        (kind == "reasoning" ? reasoning : content).Append(text);
        delta(kind, text);
    }

    private void FeedPart(string kind, int index, int part, string text, bool complete = false)
    {
        if (text.Length == 0) return;
        var key = (kind, index, part);
        if (!parts.TryGetValue(key, out var seen)) parts[key] = seen = new();
        if (complete)
        {
            if (!text.StartsWith(seen.ToString(), StringComparison.Ordinal)) return;
            text = text[seen.Length..];
        }
        seen.Append(text);
        Feed(kind is "content" or "refusal" ? "content" : "reasoning", text);
    }
}
