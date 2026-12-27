using System.Text.Json.Nodes;

namespace MiniRP.Core;

internal static partial class RoomLibrary
{
    private const string ChatObservations = "chatObservations";
    internal sealed record ChatObservation(RoomChatScope Scope, LibraryChangeFeed Feed);

    internal static string ChatObservationPath(string roomRoot, string id) => Path.Combine(roomRoot, "chats-library", id);

    private static JsonObject ChatObservationRows(LibraryDb db) => db.Get("head", ChatObservations) switch
    {
        null => new(),
        JsonObject rows => rows,
        _ => throw new InvalidDataException("Invalid chat observation registry.")
    };

    private static ChatObservation DecodeChatObservation(string id, JsonObject row)
    {
        var scope = RoomChatScope.Read(row.GetObject("scope"));
        if (scope.Id != id || row.Count != 5 || row.GetString("digest") is not { Length: 64 } digest || !digest.All(char.IsAsciiHexDigit) ||
            row["grants"] is not JsonArray grants || grants.Any(value => value is not JsonValue grant || !grant.TryGetValue<string>(out _)) ||
            row["events"] is not JsonArray)
            throw new InvalidDataException("Invalid chat observation identity or journal.");
        return new(scope, LibraryChangeFeed.Read(row.GetString("epoch"), row["events"]));
    }

    internal static ChatObservation? ReadChatObservation(string roomRoot, string id)
    {
        if (ChatsLibrary.Exists(roomRoot))
            return ChatsLibrary.ReadObservationForRoom(roomRoot, Path.GetFileName(roomRoot), id);
        using var db = new LibraryDb(roomRoot + ".library", false);
        Begin(db);
        return ChatObservationRows(db)[id] is JsonObject row ? DecodeChatObservation(id, row) : null;
    }

    internal static string RegisterChatObservation(string roomRoot, RoomChatScope scope)
    {
        if (ChatsLibrary.Exists(roomRoot))
            return ChatsLibrary.RegisterObservation(roomRoot, Path.GetFileName(roomRoot), scope, new object()) ??
                throw new UnauthorizedAccessException("This chat observation is unavailable.");
        using var db = new LibraryDb(roomRoot + ".library", true);
        Begin(db, true);
        var observations = ChatObservationRows(db);
        var id = scope.Id;
        if (observations[id] is JsonObject existing)
            return DecodeChatObservation(id, existing).Feed.Epoch;
        var head = Head(db);
        var room = head.GetObject("room");
        if (scope.Audience == ChatAudience.Single && scope.Chat.Length != 0)
            room["messages"] = Join(db, "messages", Count(head, "messages"));
        AgentMessageAttachments.MigrateStoredRoom(room);
        var snapshot = new RoomChatProjection(room, Path.GetFileName(roomRoot), scope.Audience, scope.Member).Capture(scope) ??
            throw new UnauthorizedAccessException("This chat observation is unavailable.");
        var epoch = WorkspaceIds.New();
        observations[id] = new JsonObject
        {
            ["scope"] = scope.Describe(), ["epoch"] = epoch, ["digest"] = snapshot.Digest,
            ["grants"] = new JsonArray(snapshot.Grants.Select(grant => (JsonNode?)JsonValue.Create(grant)).ToArray()),
            ["events"] = new JsonArray()
        };
        db.Put("head", ChatObservations, observations);
        db.Commit();
        return epoch;
    }

    // Journal only scopes that have actually been watched. The room document,
    // exports and branch snapshots omit this runtime-owned registry.
    private static string[] CommitChatChanges(LibraryDb db, JsonObject room, string revision)
    {
        var observations = ChatObservationRows(db);
        if (observations.Count == 0) return [];
        var changed = new List<string>();
        foreach (var (id, value) in observations.ToArray())
        {
            if (value is not JsonObject row) throw new InvalidDataException("Invalid chat observation.");
            var (scope, feed) = DecodeChatObservation(id, row);
            var snapshot = new RoomChatProjection(room, room.GetString("id"), scope.Audience, scope.Member).Capture(scope);
            if (snapshot is null || row.GetArray("grants").Select(value => JsonValues.GetText(value)).Except(snapshot.Grants, StringComparer.Ordinal).Any())
            {
                observations.Remove(id);
                changed.Add(id);
                continue;
            }
            if (snapshot.Digest == row.GetString("digest")) continue;
            row["digest"] = snapshot.Digest;
            row["grants"] = new JsonArray(snapshot.Grants.Select(grant => (JsonNode?)JsonValue.Create(grant)).ToArray());
            row["events"] = feed.Append(revision);
            changed.Add(id);
        }
        if (changed.Count > 0) db.Put("head", ChatObservations, observations);
        return changed.ToArray();
    }
}
