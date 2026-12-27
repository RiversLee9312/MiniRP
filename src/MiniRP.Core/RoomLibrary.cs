using MiniRP.Protocol;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace MiniRP.Core;

// The active document and its seekable transcript share one SQLite transaction.
// Archives continue to expose portable documents, never executable database files.
internal static partial class RoomLibrary
{
    internal const int PageSize = 80;
    private static readonly string[] Stores = ["head", "blocks", "messages", "ruler"];
    private static string Location(string path) => Path.ChangeExtension(path, ".library");

    internal static bool Exists(string jsonPath) => RoomFiles.Exists(jsonPath);

    internal static IEnumerable<string> Files(string directory)
    {
        if (!Directory.Exists(directory)) yield break;
        var options = new EnumerationOptions { AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = false };
        foreach (var path in Directory.EnumerateFiles(directory, "*", options))
            if (path.EndsWith(".library", StringComparison.Ordinal) ||
                path.EndsWith(".json", StringComparison.Ordinal) && !File.Exists(Location(path))) yield return path;
    }

    private static void Begin(LibraryDb db, bool write = false)
    {
        if (db.Version != 1) throw new InvalidDataException("Unsupported room library version.");
        db.Begin(Stores, write ? "readwrite" : "readonly");
    }

    private static JsonObject Head(LibraryDb db)
    {
        var head = db.Get("head", "current") as JsonObject ?? throw new InvalidDataException("Missing room library head.");
        if (head.GetInt32("assetUrlFormat") is not (0 or 1)) throw new InvalidDataException("Unsupported room Asset URL format.");
        return head;
    }

    private static JsonArray Page(LibraryDb db, string store, int index)
    {
        var page = db.Get(store, index) as JsonArray ?? throw new InvalidDataException("Missing room history page.");
        if (store is "blocks" or "messages") AgentMessageAttachments.MigrateStoredMessages(page);
        return page;
    }

    private static void BeginRevision(LibraryDb db, string revision)
    {
        Begin(db);
        if (db.Get("head", "revision")?.GetValue<string>() != revision)
            throw new InvalidOperationException("The room has changed.");
    }

    internal static JsonArray ReadPage(string path, string revision, string store, int index)
    {
        using var db = new LibraryDb(path, false);
        BeginRevision(db, revision);
        return Page(db, store, index);
    }

    internal static JsonArray[] ReadRuler(string path, string revision, int pages)
    {
        using var db = new LibraryDb(path, false);
        BeginRevision(db, revision);
        var result = new JsonArray[pages];
        for (var i = 0; i < pages; i++) result[i] = Page(db, "ruler", i);
        return result;
    }

    internal static void ReadMissingBlocks(string path, string revision, JsonArray?[] pages)
    {
        using var db = new LibraryDb(path, false);
        BeginRevision(db, revision);
        for (var i = 0; i < pages.Length; i++) pages[i] ??= Page(db, "blocks", i);
    }

    private static JsonArray Join(LibraryDb db, string store, int count)
    {
        var result = new JsonArray();
        for (var start = 0; start < count; start += PageSize)
        {
            var page = Page(db, store, start / PageSize);
            if (page.Count != Math.Min(PageSize, count - start)) throw new InvalidDataException("Invalid room history length.");
            var nodes = page.ToArray();
            page.Clear();
            foreach (var node in nodes) result.Add(node);
        }
        return result;
    }

    internal static JsonArray Messages(string path, string revision, int count)
    {
        using var db = new LibraryDb(path, false);
        BeginRevision(db, revision);
        return Join(db, "messages", count);
    }

    private static void ApplyWorldTitle(string jsonPath, JsonObject room)
    {
        var roomRoot = Path.ChangeExtension(jsonPath, null);
        var world = WorldLibrary.Location(roomRoot);
        if (!File.Exists(world)) return;
        var title = WorldLibrary.ReadTitleFile(world);
        room["name"] = title.Title;
        room["title_source"] = title.Source;
    }

    internal static JsonObject Read(string path, bool headerOnly = false)
    {
        var location = Location(path);
        if (!File.Exists(location) && path != location)
        {
            var legacy = JsonValues.ParseObject(AtomicFile.Read(path));
            AgentMessageAttachments.MigrateStoredRoom(legacy);
            ApplyWorldTitle(path, legacy);
            return legacy;
        }
        using var db = new LibraryDb(location, false);
        var room = Read(db, headerOnly);
        ApplyWorldTitle(path, room);
        return room;
    }

    private static JsonObject Read(LibraryDb db, bool headerOnly)
    {
        Begin(db);
        var head = Head(db);
        var room = head.GetObject("room");
        head.Remove("room");
        if (!headerOnly)
            foreach (var store in Stores.AsSpan(1, 2))
            {
                if (head.GetBoolean(store + "Missing")) room.Remove(store);
                else room[store] = Join(db, store, Count(head, store));
            }
        AgentMessageAttachments.MigrateStoredRoom(room);
        return room;
    }

    private static int Count(JsonObject head, string store) =>
        head[store] is JsonValue n && n.TryGetValue<int>(out var count) && count is >= 0 and <= int.MaxValue - PageSize
            ? count : throw new InvalidDataException("Invalid room history count.");

    internal static (JsonObject Room, RoomBlockList Blocks, Func<JsonArray> Messages) Open(string path)
    {
        var location = Location(path);
        using var db = new LibraryDb(location, false);
        Begin(db);
        var head = Head(db);
        var revision = db.Get("head", "revision")?.GetValue<string>() ?? throw new InvalidDataException("Missing room revision.");
        var blocks = new RoomBlockList(location, revision, Count(head, "blocks"), head.GetArray("summaries"));
        var count = Count(head, "messages");
        var info = head.GetObject("room");
        head.Remove("room");
        AgentMessageAttachments.MigrateStoredRoom(info);
        ApplyWorldTitle(path, info);
        return (info, blocks, () => Messages(location, revision, count));
    }

    internal static void ValidateHistory(JsonObject room)
    {
        foreach (var name in Stores.AsSpan(1, 2))
            if (room[name] is not (null or JsonArray))
                throw new InvalidDataException("Invalid room history.");
    }

    // Validate the room metadata target before a host world transaction can
    // publish a change that has no matching room save.
    internal static void CheckWritable(string jsonPath)
    {
        var path = Location(jsonPath);
        if (!File.Exists(path))
        {
            if (File.Exists(jsonPath)) _ = JsonValues.ParseObject(AtomicFile.Read(jsonPath));
            return;
        }
        LibraryDb db;
        try { db = new LibraryDb(path, true); }
        catch (InvalidOperationException error) { throw new InvalidDataException("Invalid room Library.", error); }
        using (db)
        {
            Begin(db, true);
            _ = Head(db);
            db.Abort();
        }
    }

    // The world Library owns the room state after migration. Drop the legacy
    // embedded projection from the room head without changing history pages.
    internal static bool RemoveLegacyWorld(string jsonPath)
    {
        var path = Location(jsonPath);
        if (!File.Exists(path)) return false;
        using var db = new LibraryDb(path, true);
        Begin(db, true);
        var head = Head(db);
        var room = head.GetObject("room");
        if (!room.Remove("world"))
        {
            db.Abort();
            return false;
        }
        db.Put("head", "current", head);
        db.Commit();
        return true;
    }

    // The chats Library owns ensemble state after migration. Drop the legacy
    // embedded projection and runtime observation registry from the room head
    // without changing history pages.
    internal static bool RemoveLegacyChats(string jsonPath)
    {
        var path = Location(jsonPath);
        if (!File.Exists(path)) return false;
        using var db = new LibraryDb(path, true);
        Begin(db, true);
        var head = Head(db);
        var room = head.GetObject("room");
        var changed = room.Remove("ensemble");
        if (db.Get("head", "chatObservations") is not null)
        {
            db.Delete("head", "chatObservations");
            changed = true;
        }
        if (!changed)
        {
            db.Abort();
            return false;
        }
        db.Put("head", "current", head);
        db.Commit();
        return true;
    }

    internal static (string Revision, RoomLibraryView[] Changes, string[] ChatChanges) Write(string jsonPath, JsonObject room,
        string[]? omit = null)
    {
        ValidateHistory(room);
        AgentMessageAttachments.MigrateStoredRoom(room);
        var path = Location(jsonPath);
        var roomRoot = Path.ChangeExtension(jsonPath, null);
        var persistentFacts = KnowledgeLibrary.Exists(roomRoot) || File.Exists(RoomFacts.LegacyLocation(roomRoot));
        var persistentWorld = File.Exists(WorldLibrary.Location(roomRoot));
        if (File.Exists(path))
        {
            using var db = new LibraryDb(path, true);
            Begin(db, true);
            var old = Head(db);
            if (old.GetInt32("assetUrlFormat") == 0 && HasLegacyAttachmentUrls(db, old))
                PreserveAssetUrlMigration(path, db);
            return Save(db, room, old, persistentFacts, persistentWorld, omit);
        }
        var temporary = path + "." + JsonValues.NewId() + ".tmp";
        try
        {
            (string Revision, RoomLibraryView[] Changes, string[] ChatChanges) written;
            if (!OperatingSystem.IsWindows())
            {
                Directory.CreateDirectory(Path.GetDirectoryName(temporary)!);
                using var created = new FileStream(temporary, new FileStreamOptions
                {
                    Mode = FileMode.CreateNew, Access = FileAccess.Write,
                    UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite
                });
            }
            using (var db = new LibraryDb(temporary, true))
            {
                db.Begin([], "versionchange", 1);
                // Stored pages are internal records. The searchable agent history is
                // indexed already, and transcript retrieval only uses ordinal keys.
                foreach (var store in Stores) db.CreateStore(store, new() { ["skipFullText"] = true });
                written = Save(db, room, new(), persistentFacts, persistentWorld, omit);
            }
            if (File.Exists(jsonPath))
            {
                using var check = new LibraryDb(temporary, false);
                var stored = Read(check, false);
                JsonObject expected = room;
                if (omit is not null)
                {
                    foreach (var key in omit) stored.Remove(key);
                    expected = (JsonObject)room.DeepClone();
                    foreach (var key in omit) expected.Remove(key);
                }
                if (!JsonNode.DeepEquals(stored, expected))
                    throw new InvalidDataException("Room migration did not round trip.");
            }
            File.Move(temporary, path);
            return written;
        }
        finally { File.Delete(temporary); }
    }

    private static (string Revision, RoomLibraryView[] Changes, string[] ChatChanges) Save(LibraryDb db, JsonObject room, JsonObject old, bool persistentFacts, bool persistentWorld, string[]? omit = null)
    {
        var info = new JsonObject();
        foreach (var pair in room)
            if (pair.Key is not ("blocks" or "messages") && omit?.Contains(pair.Key, StringComparer.Ordinal) != true)
                info[pair.Key] = pair.Value?.DeepClone();
        var preview = new JsonArray();
        var messages = room.GetArray("messages");
        if (messages.Count > 0)
        {
            preview.Add(messages[0]?.DeepClone());
            if (messages[0].GetString("role") != "user" && messages.FirstOrDefault(m => m.GetString("role") == "user") is { } user)
                preview.Add(user.DeepClone());
        }
        info["messages"] = preview;
        var summaries = new JsonArray();
        var head = new JsonObject { ["room"] = info, ["summaries"] = summaries, ["assetUrlFormat"] = 1 };
        foreach (var store in Stores.AsSpan(1, 2))
        {
            if (!room.ContainsKey(store)) head[store + "Missing"] = true;
            var rows = room.GetArray(store);
            var hashes = new JsonArray();
            var previous = old.GetArray(store + "Hashes");
            head[store] = rows.Count;
            head[store + "Hashes"] = hashes;
            for (var start = 0; start < rows.Count; start += PageSize)
            {
                var index = start / PageSize;
                using var bytes = new MemoryStream();
                using (var writer = new Utf8JsonWriter(bytes))
                {
                    writer.WriteStartArray();
                    for (var n = start; n < Math.Min(start + PageSize, rows.Count); n++)
                        if (rows[n] is { } row) row.WriteTo(writer);
                        else writer.WriteNullValue();
                    writer.WriteEndArray();
                }
                var data = bytes.GetBuffer().AsSpan(0, (int)bytes.Length);
                var hash = ContentHash.Hex(data);
                hashes.AddNode(hash);
                if (index < previous.Count && JsonValues.GetText(previous[index]) == hash)
                {
                    if (store == "blocks") summaries.Add(old.GetArray("summaries")[index]?.DeepClone());
                    continue;
                }
                var page = JsonNode.Parse(data)!.AsArray();
                db.Put(store, index, page);
                if (store == "blocks")
                {
                    var summary = RoomBlockList.Summarize(page);
                    db.Put("ruler", index, summary.GetArray("ruler"));
                    summary.Remove("ruler");
                    summaries.AddNode(summary);
                }
            }
            for (var index = hashes.Count; index < previous.Count; index++)
            {
                db.Delete(store, index);
                if (store == "blocks") db.Delete("ruler", index);
            }
        }
        var revision = WorkspaceIds.New();
        var changes = CommitChanges(db, old.GetObject("room"), info, revision, persistentFacts, persistentWorld);
        var chatChanges = CommitChatChanges(db, room, revision);
        db.Put("head", "current", head);
        db.Put("head", "revision", revision);
        db.Commit();
        return (revision, changes, chatChanges);
    }

    private static bool HasLegacyAttachmentUrls(LibraryDb db, JsonObject old)
    {
        var changed = AgentMessageAttachments.MigrateStoredRoom((JsonObject)old.GetObject("room").DeepClone());
        foreach (var store in Stores.AsSpan(1, 2))
        {
            var count = Count(old, store);
            for (var start = 0; start < count; start += PageSize)
            {
                var page = db.Get(store, start / PageSize) as JsonArray ?? throw new InvalidDataException("Missing room history page.");
                changed |= AgentMessageAttachments.MigrateStoredMessages(page);
            }
        }
        return changed;
    }

    private static void PreserveAssetUrlMigration(string path, LibraryDb db)
    {
        var directory = Path.Combine(Path.ChangeExtension(path, null), "migration");
        var revision = db.Get("head", "revision") ?? throw new InvalidDataException("Missing room revision.");
        var revisionHash = ContentHash.Hex(System.Text.Encoding.UTF8.GetBytes(JsonValues.GetText(revision)));
        var backup = Path.Combine(directory, "room-asset-urls-v1-" + revisionHash + ".library");
        void Verify(string file)
        {
            using var copy = new LibraryDb(file, false);
            Begin(copy);
            if (!JsonNode.DeepEquals(revision, copy.Get("head", "revision")))
                throw new InvalidDataException("The room migration backup changed revision.");
        }
        if (File.Exists(backup)) { Verify(backup); return; }
        Directory.CreateDirectory(directory);
        var temporary = backup + "." + JsonValues.NewId() + ".tmp";
        try
        {
            // The writer has not changed any pages. Snapshot committed SQLite data,
            // including any journal, without loading the room into a byte array.
            using (var original = MemoryDb.ReadOnly(path)) original.Snapshot(temporary);
            Verify(temporary);
            File.Move(temporary, backup);
        }
        finally { File.Delete(temporary); }
    }
}
