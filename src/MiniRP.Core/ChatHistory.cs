using System.Text.Json.Nodes;

namespace MiniRP.Core;

internal static class ChatHistory
{
    public static JsonObject Read(string chat, IEnumerable<JsonObject> messages, JsonObject args, CancellationToken ct)
    {
        var visible = messages.Where(EnsembleConversation.IsMessage).ToArray();
        var before = args.GetInt32("before", visible.Length);
        if (before < 0 || before > visible.Length)
            throw new ArgumentException("Use next_before from an earlier page of this chat.");
        var limit = Math.Clamp(args.GetInt32("limit", 12), 1, 30);
        var query = args.GetString("query").Trim();
        var matches = new List<JsonObject>(limit);
        int? nextBefore = null;
        // Index the visible messages from the start so new posts cannot shift an older-page cursor.
        for (var index = before - 1; index >= 0; index--)
        {
            ct.ThrowIfCancellationRequested();
            var message = visible[index];
            var content = message.GetString("content");
            if (!content.Contains(query, StringComparison.OrdinalIgnoreCase)) continue;
            if (matches.Count == limit)
            {
                nextBefore = index + 1;
                break;
            }
            matches.Add(Entry(message));
        }
        matches.Reverse();
        return new()
        {
            ["chat"] = chat,
            ["messages"] = new JsonArray(matches.ToArray()),
            ["next_before"] = nextBefore
        };
    }

    internal static JsonObject Entry(JsonObject message)
    {
        var item = new JsonObject { ["role"] = message.GetString("role"), ["content"] = message.GetString("content") };
        foreach (var key in new[] { "id", "participant", "speaker", "sent_at_ms", "asset_urls" })
            if (message[key] is { } value) item[key] = value.DeepClone();
        return item;
    }
}
