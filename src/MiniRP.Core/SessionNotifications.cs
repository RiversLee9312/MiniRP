using System.Text.Json.Nodes;

namespace MiniRP.Core;

internal static class SessionNotifications
{
    private const string PendingSystemPrefix = "_context/inbox/";
    internal const string NotificationPrefix = "_context/notifications/";
    private const string PendingSteerPrefix = "_context/steer/";

    internal static JsonObject SystemMessage(string id, string text) => new() { ["role"] = "system", ["content"] = text, ["_inbox_id"] = id };

    internal static void Migrate(MemoryDb db)
    {
        foreach (var row in db.Query("SELECT key,content FROM entries WHERE key GLOB ? OR key GLOB ? ORDER BY rowid",
            PendingSteerPrefix + "*", PendingSystemPrefix + "*"))
        {
            var key = row["key"];
            var steer = key.StartsWith(PendingSteerPrefix, StringComparison.Ordinal);
            var id = key[(steer ? PendingSteerPrefix.Length : PendingSystemPrefix.Length)..];
            Store(db, id, steer ? JsonValues.ParseObject(row["content"]) : SystemMessage(id, row["content"]));
            db.WriteInternal((key, null));
        }
    }

    internal static bool HasPending(MemoryDb db) => db.Query(
        "SELECT key FROM entries WHERE key GLOB ? OR key GLOB ? OR key GLOB ? LIMIT 1", NotificationPrefix + "*",
        PendingSystemPrefix + "*", PendingSteerPrefix + "*").Any();

    internal static void Store(MemoryDb db, string id, JsonObject input, string? watchKey = null)
    {
        var notification = Prepare(input);
        db.Execute("""
            INSERT OR IGNORE INTO entries(key, content, revision, updated_at)
            SELECT ?, ?, 1, strftime('%Y-%m-%dT%H:%M:%fZ', 'now')
            WHERE NOT EXISTS (SELECT 1 FROM entries WHERE key = ?)
            AND (? IS NULL OR EXISTS (SELECT 1 FROM entries WHERE key = ?))
            """, NotificationPrefix + id, JsonValues.Serialize(notification), "_inbox/" + id, watchKey, watchKey);
    }

    internal static void StoreAccepted(MemoryDb db, string id, JsonObject input, string plan)
    {
        // This id is newly allocated for this input. Publishing both records in
        // one transaction preserves order relative to other notifications.
        db.WriteInternal((InteractiveRun.Pending, plan), (NotificationPrefix + id, JsonValues.Serialize(Prepare(input))));
    }

    private static JsonObject Prepare(JsonObject input)
    {
        var notification = (JsonObject)input.DeepClone();
        notification["_notification_type"] ??= input.ContainsKey("_agent_message") ? "agent_message" :
            input.ContainsKey("_room_chat") ? "chat_message" : input.GetString("role") == "system" ? "system" : "steer";
        return notification;
    }

    internal static IEnumerable<(string Id, JsonObject Input)> Pending(MemoryDb db) =>
        db.Query("SELECT key, content FROM entries WHERE key GLOB ? ORDER BY rowid", NotificationPrefix + "*")
            .Select(row => (row["key"][NotificationPrefix.Length..], JsonValues.ParseObject(row["content"])));

    internal static IEnumerable<(string Id, string Run, string Sender, string Text)> SubagentMessages(MemoryDb db) => db.Query("""
        SELECT key, json_extract(content, '$._subagent_run') AS run, json_extract(content, '$._agent_message.sender') AS sender,
            json_extract(content, '$._agent_message.text') AS text FROM entries WHERE key GLOB ?
            AND json_extract(content, '$._notification_type') = 'agent_message'
            AND json_extract(content, '$._subagent_run') IS NOT NULL
        ORDER BY rowid DESC LIMIT 128
        """, NotificationPrefix + "*").AsEnumerable().Reverse()
        .Select(row => (row["key"][NotificationPrefix.Length..], row["run"], row["sender"], row["text"]));

    internal static void Discard(MemoryDb db, string id) => db.WriteInternal((NotificationPrefix + id, null), ("_inbox/" + id, "1"));

    internal static IEnumerable<(string Key, string? Content)> Complete(IReadOnlyList<string> deliveries) =>
        deliveries.Select(id => ("_inbox/" + id, (string?)"1"))
            .Concat(deliveries.Select(id => (NotificationPrefix + id, (string?)null)))
            .Concat(deliveries.Select(id => (PendingSteerPrefix + id, (string?)null)))
            .Concat(deliveries.Select(id => (PendingSystemPrefix + id, (string?)null)));
}
