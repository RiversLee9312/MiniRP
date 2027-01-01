using System.Text.Json;
using System.Text.Json.Nodes;
using MiniRP.Protocol;

namespace MiniRP.Core;

internal sealed partial class ChatsLibrary
{
    private static LibraryDb OpenRead(string path)
    {
        LibraryDb db;
        try { db = new LibraryDb(path, false); }
        catch (InvalidOperationException error) { throw new InvalidDataException("Invalid chats Library.", error); }
        catch (InvalidDataException error) { throw new InvalidDataException("Invalid chats Library.", error); }
        if (db.Version != 1)
        {
            db.Dispose();
            throw new InvalidDataException("Unsupported chats Library version.");
        }
        var schema = db.Schema().GetObject("stores");
        var expected = new HashSet<string>(StringComparer.Ordinal)
            { Store, MessagesStore, BlocksStore, ContextStore, ObservationsStore };
        if (schema.Count != expected.Count || schema.Any(pair => !expected.Contains(pair.Key)))
        {
            db.Dispose();
            throw new InvalidDataException("Invalid chats Library schema.");
        }
        if (db.ReadObservation() is null)
        {
            db.Dispose();
            throw new InvalidDataException("Missing chats Library observation journal.");
        }
        return db;
    }

    private static readonly HashSet<string> NoChats = new(StringComparer.Ordinal);

    private static JsonObject ReadRootAndContext(LibraryDb db, out JsonObject context,
        out Dictionary<string, JsonArray?> messages, out Dictionary<string, JsonArray?> blocks,
        out JsonObject observations, IReadOnlySet<string>? loadChats = null)
    {
        var root = db.Host(() => db.Get(Store, RootKey)?.DeepClone()) as JsonObject
            ?? throw new InvalidDataException("Missing chats root record.");
        ValidateRoot(root);
        context = db.Host(() => db.Get(ContextStore, ContextKey)?.DeepClone()) as JsonObject
            ?? throw new InvalidDataException("Missing chats context record.");
        observations = db.Host(() => db.Get(ObservationsStore, ObservationsKey)?.DeepClone()) as JsonObject ?? new();
        messages = new Dictionary<string, JsonArray?>(StringComparer.Ordinal);
        blocks = new Dictionary<string, JsonArray?>(StringComparer.Ordinal);
        var state = root.GetObject("state");
        foreach (var collection in ChatCollections)
            if (state[collection] is JsonArray chats)
                foreach (var chat in chats.OfType<JsonObject>())
                {
                    var id = chat.GetString("id");
                    if (!WorkspaceIds.IsValid(id)) throw new InvalidDataException("Invalid chats record key.");
                    if (loadChats is not null && !loadChats.Contains(id)) continue;
                    if (db.Host(() => db.Get(MessagesStore, id)?.DeepClone()) is { } m)
                    {
                        if (m is not JsonArray marray) throw new InvalidDataException("Invalid chat messages record.");
                        messages[id] = marray;
                    }
                    if (db.Host(() => db.Get(BlocksStore, id)?.DeepClone()) is { } b)
                    {
                        if (b is not JsonArray barray) throw new InvalidDataException("Invalid chat blocks record.");
                        blocks[id] = barray;
                    }
                }
        return root;
    }

    internal static JsonObject ReadRecordFile(string path, out JsonObject context)
    {
        using var db = OpenRead(path);
        db.Begin([Store, MessagesStore, BlocksStore, ContextStore, ObservationsStore], "readonly");
        try
        {
            var root = ReadRootAndContext(db, out context, out _, out _, out _, NoChats);
            db.Commit();
            return root;
        }
        catch (ArgumentException error)
        {
            db.Abort();
            throw new InvalidDataException("Invalid chats Library.", error);
        }
        catch { db.Abort(); throw; }
    }

    internal static void ValidateFile(string path)
    {
        using var db = OpenRead(path);
        try
        {
            db.Begin([Store, MessagesStore, BlocksStore, ContextStore, ObservationsStore], "readonly");
            var root = ReadRootAndContext(db, out _, out _, out _, out var observations, NoChats);
            db.Host(() =>
            {
                var known = new HashSet<string>(StringComparer.Ordinal);
                foreach (var collection in ChatCollections)
                    if (root.GetObject("state")[collection] is JsonArray chats)
                        foreach (var chat in chats.OfType<JsonObject>())
                            known.Add(chat.GetString("id"));
                foreach (var id in known)
                {
                    if (db.Get(MessagesStore, id) is { } messages && messages is not JsonArray)
                        throw new InvalidDataException("Invalid chat messages record.");
                    if (db.Get(BlocksStore, id) is { } blocks && blocks is not JsonArray)
                        throw new InvalidDataException("Invalid chat blocks record.");
                }
                foreach (var (id, node) in observations)
                {
                    if (node is not JsonObject row) throw new InvalidDataException("Invalid chat observation row.");
                    var scope = RoomChatScope.Read(row.GetObject("scope"));
                    if (scope.Id != id || row.GetString("digest") is not { Length: 64 } digest ||
                        !digest.All(char.IsAsciiHexDigit) || row["grants"] is not JsonArray ||
                        row["events"] is not JsonArray || !WorkspaceIds.IsValid(row.GetString("epoch")))
                        throw new InvalidDataException("Invalid chat observation row.");
                }
            });
            db.Commit();
        }
        catch (ArgumentException error)
        {
            db.Abort();
            throw new InvalidDataException("Invalid chats Library.", error);
        }
        catch (InvalidDataException) { db.Abort(); throw; }
        catch { db.Abort(); throw; }
    }

    private static JsonObject Comparable(LibraryDb db, CancellationToken ct)
    {
        db.Begin([Store, MessagesStore, BlocksStore, ContextStore], "readonly");
        try
        {
            var root = db.Host(() => db.Get(Store, RootKey)?.DeepClone()) as JsonObject
                ?? throw new InvalidDataException("Missing chats root record.");
            ValidateRoot(root);
            var result = new JsonObject
            {
                [Store] = root,
                [ContextStore] = db.Host(() => db.Get(ContextStore, ContextKey)?.DeepClone()),
                [MessagesStore] = new JsonObject(),
                [BlocksStore] = new JsonObject()
            };
            foreach (var store in new[] { MessagesStore, BlocksStore })
            {
                var options = new JsonObject { ["limit"] = 64 };
                var target = result.GetObject(store);
                while (true)
                {
                    ct.ThrowIfCancellationRequested();
                    var rows = db.Host(() => db.Scan(store, options, ct: ct));
                    foreach (var row in rows)
                    {
                        ct.ThrowIfCancellationRequested();
                        target[JsonValues.GetText(row!["primaryKey"])] = row["value"]?.DeepClone();
                        options["afterKey"] = row["key"]?.DeepClone();
                        options["afterPrimaryKey"] = row["primaryKey"]?.DeepClone();
                    }
                    if (rows.Count < 64) break;
                }
            }
            db.Commit();
            return result;
        }
        catch { db.Abort(); throw; }
    }

    internal static bool Matches(string first, string second, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (!File.Exists(first) || !File.Exists(second)) return false;
        using var leftDb = OpenRead(first);
        using var rightDb = OpenRead(second);
        return JsonNode.DeepEquals(Comparable(leftDb, ct), Comparable(rightDb, ct));
    }

    internal bool Matches(string other, CancellationToken ct) => Matches(FilePath, other, ct);
}
