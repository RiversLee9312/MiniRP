using System.Text.Json.Nodes;

namespace MiniRP.Core;

internal sealed partial class AgentHookJournal
{
    // Shell jobs are execution-owned Flows; they never have durable Inbox
    // subscriptions. Retire old persisted subscriptions and discard their
    // prepared notifications so reopening a session cannot replay them.
    internal static void RetireLegacyShellFlows(MemoryDb db)
    {
        var removals = new HashSet<(string Key, string? Content)>();
        foreach (var row in db.Query("SELECT key,content FROM entries WHERE key GLOB ?", Subscriptions + "*"))
        {
            var key = row["key"];
            if (!key.StartsWith(Subscriptions, StringComparison.Ordinal) ||
                !WorkspaceIds.IsValid(key[Subscriptions.Length..])) continue;
            try
            {
                var cursor = JsonValues.ParseObject(row["content"]);
                if (cursor.GetInt32("version") != 3 || cursor["source"] is not JsonObject { Count: 2 } source ||
                    source.GetString("type") != "shellJob") continue;
            }
            catch (Exception error) when (error is ArgumentException or System.Text.Json.JsonException or InvalidOperationException)
            {
                continue;
            }
            var id = key[Subscriptions.Length..];
            removals.Add((key, null));
            foreach (var related in db.Query(
                "SELECT key FROM entries WHERE key GLOB ? OR key GLOB ? OR key GLOB ?",
                SessionNotifications.NotificationPrefix + "flow-" + id + "-*",
                "_context/inbox/flow-" + id + "-*",
                "_context/steer/flow-" + id + "-*"))
                removals.Add((related["key"], null));
        }
        foreach (var row in db.Query("SELECT key,content FROM entries WHERE key GLOB ?",
            SessionNotifications.NotificationPrefix + "flow-*"))
        {
            var key = row["key"];
            try
            {
                var input = JsonValues.ParseObject(row["content"]);
                var content = input.GetString("content");
                var separator = content.IndexOf('\n');
                if (separator < 0 || !content.StartsWith("Flow notification.", StringComparison.Ordinal)) continue;
                if (JsonNode.Parse(content[(separator + 1)..]) is not JsonObject payload ||
                    payload["source"] is not JsonObject source || source.GetString("type") != "shellJob") continue;
            }
            catch (Exception error) when (error is ArgumentException or System.Text.Json.JsonException or InvalidOperationException)
            {
                continue;
            }
            var id = key[SessionNotifications.NotificationPrefix.Length..];
            removals.Add((key, null));
            removals.Add(("_context/inbox/" + id, null));
            removals.Add(("_context/steer/" + id, null));
        }
        if (removals.Count > 0) db.WriteInternal(removals.ToArray());
    }
}
