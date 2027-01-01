using System.Text.Json;
using System.Text.Json.Nodes;
using MiniRP.Protocol;

namespace MiniRP.Core;

internal sealed partial class ChatsLibrary
{
    internal static LibraryChangeFeed? ReadObservation(string path)
    {
        if (!File.Exists(path)) return null;
        using var db = new LibraryDb(path, false);
        return db.ReadObservation();
    }

    internal static void ResetObservation(string path)
    {
        using var db = new LibraryDb(path, true);
        db.ResetObservation();
        db.Host(() =>
        {
            db.Begin([ObservationsStore], "readwrite");
            if (db.Get(ObservationsStore, ObservationsKey) is not null) db.Delete(ObservationsStore, ObservationsKey);
            db.Commit();
        });
    }

    internal void Capture(string versionPath)
    {
        if (!File.Exists(FilePath)) return;
        var snapshot = versionPath + ".tmp";
        try
        {
            using (var database = MemoryDb.ReadOnly(FilePath)) database.Snapshot(snapshot);
            using var input = File.OpenRead(snapshot);
            VersionBlocks.Save(versionPath, input);
        }
        finally { File.Delete(snapshot); }
    }

    private List<string> CaptureAndUpdateObservations(LibraryDb db, string revision)
    {
        var rows = db.Host(() => db.Get(ObservationsStore, ObservationsKey)?.DeepClone()) as JsonObject ?? new();
        var scopes = new List<(string Id, JsonObject Row, RoomChatScope Scope)>();
        foreach (var (id, node) in rows.ToArray())
        {
            if (node is not JsonObject row) { rows.Remove(id); continue; }
            try
            {
                var scope = RoomChatScope.Read(row.GetObject("scope"));
                if (scope.Id != id || row.GetString("digest") is not { Length: 64 } digest ||
                    !digest.All(char.IsAsciiHexDigit) || row["grants"] is not JsonArray ||
                    row["events"] is not JsonArray || !WorkspaceIds.IsValid(row.GetString("epoch")))
                { rows.Remove(id); continue; }
                scopes.Add((id, row, scope));
            }
            catch { rows.Remove(id); }
        }
        if (scopes.Count == 0)
        {
            if (rows.Count == 0) return [];
            db.Host(() => db.Put(ObservationsStore, ObservationsKey, rows));
            return [];
        }
        var changed = new List<string>();
        var root = db.Host(() => db.Get(Store, RootKey)?.DeepClone()) as JsonObject
            ?? throw new InvalidDataException("Missing chats root record.");
        var state = root.GetObject("state");
        var ids = scopes.Where(scope => scope.Scope.Chat.Length > 0)
            .Select(scope => scope.Scope.Chat).ToHashSet(StringComparer.Ordinal);
        var messages = new Dictionary<string, JsonArray?>(StringComparer.Ordinal);
        var blocks = new Dictionary<string, JsonArray?>(StringComparer.Ordinal);
        foreach (var id in ids)
        {
            if (db.Host(() => db.Get(MessagesStore, id)?.DeepClone()) is JsonArray m) messages[id] = m;
            if (db.Host(() => db.Get(BlocksStore, id)?.DeepClone()) is JsonArray b) blocks[id] = b;
        }
        var room = new JsonObject
        {
            ["id"] = roomId,
            ["mode"] = "ensemble",
            ["ensemble"] = RoomFromState(state, loadedChats: ids, messages: messages, blocks: blocks)
        };
        AgentMessageAttachments.MigrateStoredRoom(room);
        foreach (var (id, row, scope) in scopes)
        {
            var snapshot = new RoomChatProjection(room, roomId, scope.Audience, scope.Member).Capture(scope);
            var oldGrants = row.GetArray("grants").Select(item => JsonValues.GetText(item)).ToArray();
            if (snapshot is null || oldGrants.Except(snapshot.Grants, StringComparer.Ordinal).Any())
            {
                rows.Remove(id);
                changed.Add(id);
                continue;
            }
            if (snapshot.Digest == row.GetString("digest")) continue;
            row["digest"] = snapshot.Digest;
            row["grants"] = new JsonArray(snapshot.Grants.Select(grant => (JsonNode?)JsonValue.Create(grant)).ToArray());
            row["events"] = LibraryChangeFeed.Read(row.GetString("epoch"), row["events"]).Append(revision);
            changed.Add(id);
        }
        db.Host(() => db.Put(ObservationsStore, ObservationsKey, rows));
        return changed;
    }

    internal static string? RegisterObservation(string roomRoot, string roomId, RoomChatScope scope, object gate)
    {
        var library = new ChatsLibrary(roomRoot, roomId);
        lock (gate)
        {
            library.EnsureMigrated();
            if (!File.Exists(library.FilePath)) return null;
            using var db = new LibraryDb(library.FilePath, true);
            db.ObserveCommits(_ => { });
            db.Begin([ObservationsStore, Store, MessagesStore, BlocksStore], "readwrite");
            try
            {
                var rows = db.Host(() => db.Get(ObservationsStore, ObservationsKey)?.DeepClone()) as JsonObject ?? new();
                var id = scope.Id;
                if (rows[id] is JsonObject existing && existing.GetString("epoch") is { Length: > 0 } epoch &&
                    WorkspaceIds.IsValid(epoch))
                {
                    db.Commit();
                    return epoch;
                }
                var root = db.Host(() => db.Get(Store, RootKey)?.DeepClone()) as JsonObject
                    ?? throw new InvalidDataException("Missing chats root record.");
                var state = root.GetObject("state");
                var ids = new HashSet<string>(StringComparer.Ordinal) { scope.Chat };
                var messages = new Dictionary<string, JsonArray?>(StringComparer.Ordinal);
                var blocks = new Dictionary<string, JsonArray?>(StringComparer.Ordinal);
                if (scope.Chat.Length > 0)
                {
                    if (db.Host(() => db.Get(MessagesStore, scope.Chat)?.DeepClone()) is JsonArray m) messages[scope.Chat] = m;
                    if (db.Host(() => db.Get(BlocksStore, scope.Chat)?.DeepClone()) is JsonArray b) blocks[scope.Chat] = b;
                }
                var room = new JsonObject
                {
                    ["id"] = roomId,
                    ["mode"] = "ensemble",
                    ["ensemble"] = RoomFromState(state, loadedChats: ids, messages: messages, blocks: blocks)
                };
                AgentMessageAttachments.MigrateStoredRoom(room);
                var snapshot = new RoomChatProjection(room, roomId, scope.Audience, scope.Member).Capture(scope) ??
                    throw new UnauthorizedAccessException("This chat observation is unavailable.");
                var createdEpoch = WorkspaceIds.New();
                rows[id] = new JsonObject
                {
                    ["scope"] = scope.Describe(), ["epoch"] = createdEpoch, ["digest"] = snapshot.Digest,
                    ["grants"] = new JsonArray(snapshot.Grants.Select(grant => (JsonNode?)JsonValue.Create(grant)).ToArray()),
                    ["events"] = new JsonArray()
                };
                db.Host(() => db.Put(ObservationsStore, ObservationsKey, rows));
                db.Commit();
                return createdEpoch;
            }
            catch { db.Abort(); throw; }
        }
    }

    internal static RoomLibrary.ChatObservation? ReadObservationForRoom(string roomRoot, string roomId, string id)
    {
        if (!File.Exists(Location(roomRoot))) return null;
        var library = new ChatsLibrary(roomRoot, roomId);
        library.EnsureMigrated();
        using var db = OpenRead(library.FilePath);
        db.Begin([ObservationsStore], "readonly");
        try
        {
            var rows = db.Host(() => db.Get(ObservationsStore, ObservationsKey)?.DeepClone()) as JsonObject;
            if (rows?[id] is not JsonObject row)
            {
                db.Commit();
                return null;
            }
            var scope = RoomChatScope.Read(row.GetObject("scope"));
            if (scope.Id != id || row.GetString("digest") is not { Length: 64 } digest || !digest.All(char.IsAsciiHexDigit) ||
                row["grants"] is not JsonArray || row["events"] is not JsonArray)
                throw new InvalidDataException("Invalid chat observation identity or journal.");
            var feed = LibraryChangeFeed.Read(row.GetString("epoch"), row["events"]);
            db.Commit();
            return new RoomLibrary.ChatObservation(scope, feed);
        }
        catch (ArgumentException error)
        {
            db.Abort();
            throw new InvalidDataException("Invalid chat observation.", error);
        }
        catch { db.Abort(); throw; }
    }
}
