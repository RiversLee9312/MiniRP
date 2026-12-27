using System.Text.Json;
using System.Text.Json.Nodes;
using MiniRP.Protocol;

namespace MiniRP.Core;

// An ensemble Room's directory, membership and chat transcripts live in one
// managed SQLite Library. Directory edits commit through the ordinary Library
// transaction; histories and context remain immutable unless that chat changes.
internal sealed class ChatsLibrary
{
    internal const string FileName = "chats.library";
    internal const string LegacyFileName = "ensemble-v1.json";
    internal const string Store = "chats";
    internal const string RootKey = "root";
    internal const string MessagesStore = "messages";
    internal const string BlocksStore = "blocks";
    internal const string ContextStore = "context";
    internal const string ContextKey = "root";
    internal const string ObservationsStore = "observations";
    internal const string ObservationsKey = "registry";
    internal const string HostRole = "host";
    internal const string EnvRole = "env";
    internal const string ViewRole = "view";
    internal const int FormatVersion = 1;
    private static readonly Lock[] Creation = Enumerable.Range(0, 64).Select(_ => new Lock()).ToArray();
    private static readonly JsonObject RecordSchema = CreateSchema(null);
    private static readonly LibraryPolicy ManagementPolicyValue = CreateManagementPolicy(null);
    private static readonly LibraryPolicy ReadViewPolicyValue = CreateReadViewPolicy();
    private static readonly string[] ChatCollections = ["chats", "archived_chats", "rooms", "private_chats"];
    private static readonly string[] ContextFields = ["opening_traces", "room_traces", "agent_mail"];

    private readonly string roomRoot;
    private readonly string roomId;
    private readonly Workspace? world;

    internal ChatsLibrary(Workspace world)
    {
        this.world = world;
        roomRoot = world.ChatRoot;
        roomId = world.ChatId;
    }

    internal ChatsLibrary(string roomRoot, string? roomId = null)
    {
        this.roomRoot = roomRoot;
        this.roomId = roomId ?? Path.GetFileName(roomRoot);
    }

    internal static string Location(string roomRoot) => Path.Combine(roomRoot, FileName);
    internal static bool Exists(string roomRoot) => File.Exists(Location(roomRoot));
    internal static string LegacyBackupLocation(string roomRoot) => Path.Combine(roomRoot, "migration", LegacyFileName);
    internal static LibraryPolicy Policy => ManagementPolicyValue;
    internal static LibraryPolicy ReadViewPolicy => ReadViewPolicyValue;
    internal string FilePath => Location(roomRoot);
    internal string Root => roomRoot;
    internal string RoomId => roomId;

    private static JsonObject CreateSchema(JsonObject? state)
    {
        static JsonObject Object() => new() { ["type"] = "object" };
        static JsonObject ArrayOf(JsonObject item) => new() { ["type"] = "array", ["items"] = item };
        var groups = state?.GetArray("groups").OfType<JsonObject>()
            .Select(group => group.GetString("id")).Where(WorkspaceIdsFree).Distinct(StringComparer.Ordinal).ToArray();
        var playerId = state?.GetObject("player").GetString("id", "player") ?? "";
        var agents = state is null ? [] : state.GetArray("agents").OfType<JsonObject>()
            .Select(agent => agent.GetString("id")).Concat(playerId.Length > 0 ? [playerId] : [])
            .Where(WorkspaceIdsFree).Distinct(StringComparer.Ordinal).ToArray();
        var groupSchema = new JsonObject { ["type"] = "string" };
        if (groups is { Length: > 0 }) groupSchema["enum"] = new JsonArray(groups.Select(id => (JsonNode?)JsonValue.Create(id)).ToArray());
        var memberSchema = new JsonObject { ["type"] = "string" };
        if (agents is { Length: > 0 }) memberSchema["enum"] = new JsonArray(agents.Select(id => (JsonNode?)JsonValue.Create(id)).ToArray());
        var chatRow = state is null ? Object() : new JsonObject
        {
            ["type"] = "object",
            ["required"] = new JsonArray("name", "members"),
            ["properties"] = new JsonObject
            {
                ["id"] = new JsonObject { ["type"] = "string" },
                ["name"] = new JsonObject { ["type"] = "string", ["minLength"] = 1, ["maxLength"] = 120 },
                ["group"] = groupSchema,
                ["members"] = new JsonObject
                {
                    ["type"] = "array", ["minItems"] = 1, ["uniqueItems"] = true, ["items"] = memberSchema
                }
            }
        };
        var chatsSchema = ArrayOf(chatRow);
        if (state is not null) chatsSchema["uniqueItems"] = true;
        return new()
        {
            ["type"] = "object",
            ["additionalProperties"] = false,
            ["required"] = new JsonArray("formatVersion", "directory", "state"),
            ["properties"] = new JsonObject
            {
                ["formatVersion"] = new JsonObject { ["type"] = "integer", ["const"] = FormatVersion },
                ["directory"] = new JsonObject
                {
                    ["type"] = "object",
                    ["required"] = new JsonArray("agents", "groups", "chats"),
                    ["properties"] = new JsonObject
                    {
                        ["agents"] = ArrayOf(Object()),
                        ["groups"] = ArrayOf(Object()),
                        ["chats"] = chatsSchema
                    }
                },
                ["state"] = Object()
            }
        };

        static bool WorkspaceIdsFree(string value) => value.Length is > 0 and <= 200 && !value.Any(char.IsControl);
    }

    internal static LibraryPolicy PolicyFor(JsonObject state) => CreateManagementPolicy(state);

    private static LibraryPolicy CreateManagementPolicy(JsonObject? state)
    {
        var access = new LibraryAccessRule([EnvRole, HostRole], [EnvRole, HostRole]);
        var fields = new Dictionary<string, LibraryFieldPolicy>(StringComparer.Ordinal)
        {
            ["formatVersion"] = new([HostRole], [HostRole]),
            ["state"] = new([HostRole], [HostRole]),
            ["directory"] = new([EnvRole, HostRole], [EnvRole, HostRole])
        };
        var store = new LibraryStorePolicy(CreateSchema(state), access, fields);
        return new LibraryPolicy(new Dictionary<string, LibraryStorePolicy> { [Store] = store });
    }

    private static LibraryPolicy CreateReadViewPolicy()
    {
        var schema = new JsonObject { ["type"] = "object" };
        var store = new LibraryStorePolicy(schema, new LibraryAccessRule([ViewRole], []));
        return new LibraryPolicy(new Dictionary<string, LibraryStorePolicy> { [Store] = store });
    }

    internal static bool ValidateLegacyEnsemble(JsonNode? value)
    {
        if (value is not JsonObject ensemble) throw new InvalidDataException("Invalid legacy ensemble state.");
        foreach (var collection in ChatCollections)
        {
            if (!ensemble.TryGetPropertyValue(collection, out var node) || node is null) continue;
            if (node is not JsonArray chats) throw new InvalidDataException("Invalid legacy ensemble chats.");
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var item in chats)
            {
                if (item is not JsonObject chat) throw new InvalidDataException("Invalid legacy ensemble chat.");
                if (!chat.TryGetPropertyValue("id", out var idNode) || idNode is not JsonValue idValue ||
                    !idValue.TryGetValue<string>(out var id) || !WorkspaceIds.IsValid(id) || !seen.Add(id))
                    throw new InvalidDataException("Invalid legacy ensemble chat identifier.");
                if (chat.TryGetPropertyValue("messages", out var messages) && messages is not null &&
                    (messages is not JsonArray messageRows || messageRows.Any(row => row is not null && row is not JsonObject)))
                    throw new InvalidDataException("Invalid legacy ensemble history.");
                if (chat.TryGetPropertyValue("blocks", out var blocks) && blocks is not null &&
                    (blocks is not JsonArray blockRows || blockRows.Any(row => row is not null && row is not JsonObject)))
                    throw new InvalidDataException("Invalid legacy ensemble history.");
                if (chat.TryGetPropertyValue("members", out var members) && members is not null &&
                    members is not (JsonObject or JsonArray))
                    throw new InvalidDataException("Invalid legacy ensemble members.");
            }
        }
        foreach (var field in new[] { "agents", "groups" })
            if (ensemble.TryGetPropertyValue(field, out var rows) && rows is not null &&
                (rows is not JsonArray array || array.Any(row => row is not null && row is not JsonObject)))
                throw new InvalidDataException("Invalid legacy ensemble state.");
        if (ensemble.TryGetPropertyValue("player", out var player) && player is not null && player is not JsonObject)
            throw new InvalidDataException("Invalid legacy ensemble player.");
        foreach (var field in new[] { "presence", "character_lifecycle", "character_lifecycle_receipts",
            "disabled_characters", "opening_traces", "room_traces" })
            if (ensemble.TryGetPropertyValue(field, out var map) && map is not null && map is not JsonObject)
                throw new InvalidDataException("Invalid legacy ensemble state.");
        foreach (var field in new[] { "opened_characters", "agent_mail" })
            if (ensemble.TryGetPropertyValue(field, out var array) && array is not null && array is not JsonArray)
                throw new InvalidDataException("Invalid legacy ensemble state.");
        return true;
    }

    private static void ValidateRoot(JsonObject root)
    {
        LibraryRecordSchema.Validate(root, RecordSchema, Store);
        if (root.GetInt32("formatVersion") != FormatVersion)
            throw new InvalidDataException("Unsupported chats Library format.");
        if (root["state"] is not JsonObject state)
            throw new InvalidDataException("Invalid chats Library state.");
        foreach (var collection in ChatCollections)
            if (state.TryGetPropertyValue(collection, out var node) && node is not null &&
                (node is not JsonArray array || array.Any(row => row is not null && row is not JsonObject)))
                throw new InvalidDataException("Invalid chats Library chats.");
    }

    private JsonObject DeriveDirectory(JsonObject state)
    {
        var temp = new JsonObject
        {
            ["id"] = roomId,
            ["mode"] = "ensemble",
            ["ensemble"] = state.DeepClone()
        };
        return new RoomChatProjection(temp, roomId, ChatAudience.Management)
            .Read(ChatProjection.Directory, new(), default)!.AsObject();
    }

    private JsonObject SplitSingle(JsonObject ensemble, out JsonObject state, out JsonObject context,
        out Dictionary<string, JsonArray?> messages, out Dictionary<string, JsonArray?> blocks)
    {
        state = new JsonObject();
        context = new JsonObject();
        messages = new Dictionary<string, JsonArray?>(StringComparer.Ordinal);
        blocks = new Dictionary<string, JsonArray?>(StringComparer.Ordinal);
        foreach (var (key, value) in ensemble)
        {
            if (ChatCollections.Contains(key, StringComparer.Ordinal)) continue;
            if (ContextFields.Contains(key, StringComparer.Ordinal)) context[key] = value?.DeepClone();
            else state[key] = value?.DeepClone();
        }
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var collection in ChatCollections)
        {
            if (!ensemble.TryGetPropertyValue(collection, out var node) || node is null) continue;
            if (node is not JsonArray chats) throw new InvalidDataException("Invalid ensemble chats.");
            var metadata = new JsonArray();
            foreach (var item in chats)
            {
                if (item is not JsonObject chat) throw new InvalidDataException("Invalid ensemble chat.");
                var id = chat.GetString("id");
                if (!WorkspaceIds.IsValid(id) || !seen.Add(id))
                    throw new InvalidDataException("Invalid ensemble chat identifier.");
                var copy = (JsonObject)chat.DeepClone();
                if (copy.Remove("messages", out var messageNode))
                {
                    if (messageNode is not null &&
                        (messageNode is not JsonArray messageRows || messageRows.Any(row => row is not null && row is not JsonObject)))
                        throw new InvalidDataException("Invalid ensemble chat messages.");
                    if (messageNode is JsonArray rows) messages[id] = (JsonArray)rows.DeepClone();
                }
                if (copy.Remove("blocks", out var blockNode))
                {
                    if (blockNode is not null &&
                        (blockNode is not JsonArray blockRows || blockRows.Any(row => row is not null && row is not JsonObject)))
                        throw new InvalidDataException("Invalid ensemble chat blocks.");
                    if (blockNode is JsonArray rows) blocks[id] = (JsonArray)rows.DeepClone();
                }
                metadata.AddNode(copy);
            }
            state[collection] = metadata;
        }
        return new JsonObject
        {
            ["formatVersion"] = FormatVersion,
            ["state"] = state,
            ["directory"] = DeriveDirectory(state)
        };
    }

    private static JsonObject RoomFromState(JsonObject state, JsonObject? context = null,
        Dictionary<string, JsonArray?>? messages = null, Dictionary<string, JsonArray?>? blocks = null,
        IReadOnlySet<string>? loadedChats = null)
    {
        var ensemble = (JsonObject)state.DeepClone();
        if (context is not null)
            foreach (var (key, value) in context)
                if (value is not null) ensemble[key] = value.DeepClone();
        foreach (var collection in ChatCollections)
        {
            if (ensemble[collection] is not JsonArray chats) continue;
            foreach (var chat in chats.OfType<JsonObject>())
            {
                var id = chat.GetString("id");
                if (loadedChats is not null && !loadedChats.Contains(id)) continue;
                if (messages is not null && messages.TryGetValue(id, out var messageRows) && messageRows is not null)
                    chat["messages"] = messageRows.DeepClone();
                if (blocks is not null && blocks.TryGetValue(id, out var blockRows) && blockRows is not null)
                    chat["blocks"] = blockRows.DeepClone();
            }
        }
        return ensemble;
    }

    private static (Dictionary<string, JsonArray?> Messages, Dictionary<string, JsonArray?> Blocks) HistoriesFromText(JsonObject ensemble)
    {
        var messages = new Dictionary<string, JsonArray?>(StringComparer.Ordinal);
        var blocks = new Dictionary<string, JsonArray?>(StringComparer.Ordinal);
        foreach (var collection in ChatCollections)
            if (ensemble[collection] is JsonArray chats)
                foreach (var chat in chats.OfType<JsonObject>())
                {
                    var id = chat.GetString("id");
                    if (id.Length == 0) continue;
                    if (chat["messages"] is JsonArray m) messages[id] = m;
                    if (chat["blocks"] is JsonArray b) blocks[id] = b;
                }
        return (messages, blocks);
    }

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

    internal static JsonObject LoadEnsembleFile(string path)
    {
        using var db = OpenRead(path);
        db.Begin([Store, MessagesStore, BlocksStore, ContextStore, ObservationsStore], "readonly");
        try
        {
            var root = ReadRootAndContext(db, out var context, out var messages, out var blocks, out _);
            db.Commit();
            return RoomFromState(root.GetObject("state"), context, messages, blocks);
        }
        catch (ArgumentException error)
        {
            db.Abort();
            throw new InvalidDataException("Invalid chats Library.", error);
        }
        catch { db.Abort(); throw; }
    }

    internal static void CaptureEnsemble(JsonObject ensemble, string versionPath, CancellationToken ct)
    {
        var temp = versionPath + "." + WorkspaceIds.New() + ".tmp";
        try
        {
            CreateFromEnsemble(temp, ensemble, ct);
            using var input = File.OpenRead(temp);
            VersionBlocks.Save(versionPath, input);
        }
        finally { File.Delete(temp); }
    }

    internal static JsonObject LoadEnsembleChecked(string path)
    {
        ValidateFile(path);
        return LoadEnsembleFile(path);
    }

    internal static void CreateFromEnsemble(string path, JsonObject ensemble, CancellationToken ct)
    {
        ValidateLegacyEnsemble(ensemble);
        var roomRoot = Path.GetDirectoryName(path)!;
        var roomId = Path.GetFileName(roomRoot);
        var library = new ChatsLibrary(roomRoot, roomId);
        var root = library.SplitSingle(ensemble, out var state, out var context, out var messages, out var blocks);
        ValidateRoot(root);
        ValidateHistories(messages, blocks, state);
        var staging = path + "." + WorkspaceIds.New() + ".tmp";
        try
        {
            using (var created = new LibraryDb(staging, true))
            {
                created.Begin([], "versionchange", 1);
                created.CreateStore(Store, new());
                created.CreateStore(MessagesStore, new() { ["skipFullText"] = true });
                created.CreateStore(BlocksStore, new() { ["skipFullText"] = true });
                created.CreateStore(ContextStore, new() { ["skipFullText"] = true });
                created.CreateStore(ObservationsStore, new() { ["skipFullText"] = true });
                created.Commit();
            }
            using (var writer = new LibraryDb(staging, true))
            {
                writer.ObserveCommits(_ => { });
                writer.Begin([Store, MessagesStore, BlocksStore, ContextStore, ObservationsStore], "readwrite");
                writer.Host(() =>
                {
                    writer.Put(Store, RootKey, root, add: true);
                    writer.Put(ContextStore, ContextKey, context, add: true);
                    foreach (var (id, rows) in messages)
                        if (rows is not null) writer.Put(MessagesStore, id, rows, add: true);
                    foreach (var (id, rows) in blocks)
                        if (rows is not null) writer.Put(BlocksStore, id, rows, add: true);
                    writer.Commit();
                });
            }
            ValidateFile(staging);
            if (!JsonNode.DeepEquals(LoadEnsembleFile(staging), ensemble))
                throw new InvalidDataException("Chats library migration verification failed.");
            ct.ThrowIfCancellationRequested();
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.Move(staging, path);
        }
        finally { File.Delete(staging); }
    }

    internal JsonObject LoadEnsemble() => LoadEnsembleFile(FilePath);

    internal static void Scan(string path, Action<JsonNode?> visit, CancellationToken ct)
    {
        using var db = OpenRead(path);
        db.Begin([Store, MessagesStore, BlocksStore, ContextStore], "readonly");
        try
        {
            foreach (var store in new[] { Store, MessagesStore, BlocksStore, ContextStore })
            {
                var options = new JsonObject { ["limit"] = 64 };
                while (true)
                {
                    ct.ThrowIfCancellationRequested();
                    var rows = db.Host(() => db.Scan(store, options, ct: ct));
                    foreach (var row in rows)
                    {
                        ct.ThrowIfCancellationRequested();
                        visit(row!["value"]);
                        options["afterKey"] = row["key"]?.DeepClone();
                        options["afterPrimaryKey"] = row["primaryKey"]?.DeepClone();
                    }
                    if (rows.Count < 64) break;
                }
            }
            db.Commit();
        }
        catch { db.Abort(); throw; }
    }

    internal static void ValidateHistoryArrays(JsonObject ensemble) => ValidateLegacyEnsemble(ensemble);

    private static void ValidateHistories(Dictionary<string, JsonArray?> messages,
        Dictionary<string, JsonArray?> blocks, JsonObject state)
    {
        foreach (var id in messages.Keys.Concat(blocks.Keys))
            if (!WorkspaceIds.IsValid(id)) throw new InvalidDataException("Invalid chat history key.");
        var known = new HashSet<string>(StringComparer.Ordinal);
        foreach (var collection in ChatCollections)
            if (state[collection] is JsonArray chats)
                foreach (var chat in chats.OfType<JsonObject>())
                    if (WorkspaceIds.IsValid(chat.GetString("id"))) known.Add(chat.GetString("id"));
        foreach (var id in messages.Keys.Concat(blocks.Keys))
            if (!known.Contains(id)) throw new InvalidDataException("Chat history has no directory record.");
    }

    private static void ReplaceInPlace(JsonObject target, JsonObject source)
    {
        if (ReferenceEquals(target, source)) return;
        target.Clear();
        foreach (var (key, value) in source) target[key] = value?.DeepClone();
    }

    // Migration from the legacy room document's ensemble field. The legacy
    // document and its histories stay byte-for-byte in the backup and room pages.
    internal void EnsureMigrated(CancellationToken ct = default)
    {
        if (roomId.Length == 0 || !WorkspaceIds.IsValid(roomId)) return;
        var path = FilePath;
        WorkspaceTransfer.EnsureUnlinked(path, world?.Root ?? Path.GetDirectoryName(roomRoot)!);
        var gate = world?.RoomGate ?? new object();
        if (File.Exists(path))
        {
            CompleteCleanup(path, gate, ct);
            return;
        }
        lock (Creation[(uint)StringComparer.OrdinalIgnoreCase.GetHashCode(path) % Creation.Length])
        lock (gate)
        {
            if (File.Exists(path))
            {
                CompleteCleanup(path, gate, ct);
                return;
            }
            ct.ThrowIfCancellationRequested();
            Migrate(path, gate, ct);
        }
    }

    private (JsonObject? Ensemble, bool FromWorkspace) ReadLegacyEnsemble()
    {
        if (world is not null && world.Chat.TryGetPropertyValue("ensemble", out var current) && current is not null)
        {
            if (current is not JsonObject legacy) throw new InvalidDataException("Invalid legacy ensemble state.");
            return (legacy, true);
        }
        var roomJson = roomRoot + ".json";
        if (!RoomLibrary.Exists(roomJson)) return (null, false);
        var room = RoomLibrary.Read(roomJson, headerOnly: true);
        if (!room.TryGetPropertyValue("ensemble", out var node) || node is null) return (null, false);
        if (node is not JsonObject legacyDoc) throw new InvalidDataException("Invalid legacy ensemble state.");
        return (legacyDoc, false);
    }

    private JsonObject? ReadLegacyObservations()
    {
        var roomJson = roomRoot + ".json";
        if (!RoomLibrary.Exists(roomJson)) return null;
        try
        {
            var library = Path.ChangeExtension(roomJson, ".library");
            if (!File.Exists(library)) return null;
            using var db = new LibraryDb(library, false);
            db.Begin(["head"], "readonly");
            var rows = db.Get("head", "chatObservations") as JsonObject;
            db.Commit();
            return rows is null ? null : (JsonObject)rows.DeepClone();
        }
        catch (Exception error) when (error is IOException or InvalidDataException or JsonException or InvalidOperationException) { return null; }
    }

    private void Migrate(string path, object gate, CancellationToken ct)
    {
        Directory.CreateDirectory(world?.ChatRoot ?? roomRoot);
        var (legacy, fromWorkspace) = ReadLegacyEnsemble();
        JsonObject? ensemble = legacy is null ? null : (JsonObject)legacy.DeepClone();
        if (ensemble is not null) ValidateLegacyEnsemble(ensemble);
        // A new Room has no persisted legacy field yet; the first save creates
        // a complete empty Library before storing its ensemble.
        if (ensemble is null) return;
        var root = SplitSingle(ensemble, out var state, out var context, out var messages, out var blocks);
        ValidateRoot(root);
        ValidateHistories(messages, blocks, state);
        var legacyObservations = ReadLegacyObservations();
        var staging = path + "." + WorkspaceIds.New() + ".tmp";
        try
        {
            using (var created = new LibraryDb(staging, true))
            {
                created.Begin([], "versionchange", 1);
                created.CreateStore(Store, new());
                created.CreateStore(MessagesStore, new() { ["skipFullText"] = true });
                created.CreateStore(BlocksStore, new() { ["skipFullText"] = true });
                created.CreateStore(ContextStore, new() { ["skipFullText"] = true });
                created.CreateStore(ObservationsStore, new() { ["skipFullText"] = true });
                created.Commit();
            }
            using (var writer = new LibraryDb(staging, true))
            {
                writer.ObserveCommits(_ => { });
                writer.Begin([Store, MessagesStore, BlocksStore, ContextStore, ObservationsStore], "readwrite");
                writer.Host(() =>
                {
                    writer.Put(Store, RootKey, root, add: true);
                    writer.Put(ContextStore, ContextKey, context, add: true);
                    foreach (var (id, rows) in messages)
                        if (rows is not null) writer.Put(MessagesStore, id, rows, add: true);
                    foreach (var (id, rows) in blocks)
                        if (rows is not null) writer.Put(BlocksStore, id, rows, add: true);
                    if (legacyObservations is not null)
                        writer.Put(ObservationsStore, ObservationsKey, legacyObservations, add: true);
                    writer.Commit();
                });
            }
            ValidateFile(staging);
            var stored = LoadEnsembleFile(staging);
            if (!JsonNode.DeepEquals(stored, ensemble))
                throw new InvalidDataException("Chats migration verification failed.");
            ct.ThrowIfCancellationRequested();
            var backup = LegacyBackupLocation(roomRoot);
            Directory.CreateDirectory(Path.GetDirectoryName(backup)!);
            if (!File.Exists(backup)) AtomicFile.Write(backup, JsonValues.Serialize(legacy));
            File.Move(staging, path);
        }
        finally { File.Delete(staging); }
        RemoveLegacyRoomData();
        if (world is not null && world.Chat.TryGetPropertyValue("ensemble", out var current) && current is JsonObject loaded)
        {
            // The verified current workspace document is already the migrated
            // state. Keep its nested references intact for in-flight turns.
            var latest = LoadEnsembleFile(path);
            if (!fromWorkspace) ReplaceInPlace(loaded, latest);
            world.SetChatsBaseline(latest);
        }
    }

    private void RemoveLegacyRoomData()
    {
        var roomJson = roomRoot + ".json";
        if (File.Exists(Path.ChangeExtension(roomJson, ".library")))
            RoomLibrary.RemoveLegacyChats(roomJson);
    }

    private void CompleteCleanup(string path, object gate, CancellationToken ct)
    {
        ValidateFile(path);
        var hasRoomLegacy = false;
        var roomJson = roomRoot + ".json";
        if (RoomLibrary.Exists(roomJson))
        {
            try
            {
                var room = RoomLibrary.Read(roomJson, headerOnly: true);
                hasRoomLegacy = room.TryGetPropertyValue("ensemble", out var value) && value is not null;
            }
            catch (Exception error) when (error is IOException or InvalidDataException or JsonException) { }
        }
        var (legacy, fromWorkspace) = ReadLegacyEnsemble();
        if (legacy is null && !hasRoomLegacy) return;
        ct.ThrowIfCancellationRequested();
        lock (gate)
        {
            if (legacy is not null)
            {
                var backup = LegacyBackupLocation(roomRoot);
                Directory.CreateDirectory(Path.GetDirectoryName(backup)!);
                if (!File.Exists(backup)) AtomicFile.Write(backup, JsonValues.Serialize(legacy));
            }
            if (fromWorkspace && legacy is not null)
            {
                var latest = LoadEnsembleFile(path);
                ReplaceInPlace(legacy, latest);
            }
            if (hasRoomLegacy) RemoveLegacyRoomData();
        }
    }

    // Save an in-memory ensemble into the authoritative managed Library.
    internal void SaveEnsemble(JsonObject ensemble, CancellationToken ct = default)
    {
        Directory.CreateDirectory(world?.ChatRoot ?? roomRoot);
        ValidateLegacyEnsemble(ensemble);
        var path = FilePath;
        if (!File.Exists(path))
        {
            EnsureMigrated(ct);
            if (!File.Exists(path))
            {
                // First persistence of a newly created ensemble Room.
                var legacy = (JsonObject)ensemble.DeepClone();
                MigrateFromCurrent(path, legacy, ct);
            }
        }
        var root = SplitSingle(ensemble, out var state, out var context, out var messages, out var blocks);
        ValidateRoot(root);
        ValidateHistories(messages, blocks, state);
        var (baseMessages, baseBlocks) = world?.ChatsBaseline is JsonObject baseline
            ? HistoriesFromText(baseline) : (new Dictionary<string, JsonArray?>(StringComparer.Ordinal), new Dictionary<string, JsonArray?>(StringComparer.Ordinal));
        var changed = new List<string>();
        using (var db = new LibraryDb(path, true))
        {
            db.ObserveCommits(revision =>
            {
                foreach (var id in changed)
                    LibraryChanges.Publish(RoomLibrary.ChatObservationPath(roomRoot, id), revision);
                if (changed.Count > 0)
                {
                    if (world is not null) world.UpgradePlugins?.WakeLocalFlows(world.PresetId);
                }
            });
            db.OnCommitting((db, revision) =>
            {
                changed.Clear();
                changed.AddRange(CaptureAndUpdateObservations(db, revision));
            });
            db.Begin([Store, MessagesStore, BlocksStore, ContextStore, ObservationsStore], "readwrite");
            try
            {
                var currentRoot = db.Host(() => db.Get(Store, RootKey)?.DeepClone()) as JsonObject;
                var currentContext = db.Host(() => db.Get(ContextStore, ContextKey)?.DeepClone()) as JsonObject;
                if (currentRoot is null || !JsonNode.DeepEquals(currentRoot, root))
                {
                    if (currentRoot is not null && world?.ChatsBaseline is JsonObject baseEnsemble &&
                        currentRoot.GetObject("state") is JsonObject diskState &&
                        baseEnsemble["chats"] is not null)
                    {
                        var baseState = SplitSingle(baseEnsemble, out var oldState, out _, out _, out _).GetObject("state");
                        if (!JsonNode.DeepEquals(oldState, state) && JsonNode.DeepEquals(oldState, diskState))
                        {
                            // Another writer changed only metadata that this host
                            // did not touch. Keep its directory while applying ours.
                            var merged = MergeUntouchedMetadata(oldState, state, diskState);
                            state = (JsonObject)merged.DeepClone();
                            root = new JsonObject
                            {
                                ["formatVersion"] = FormatVersion,
                                ["state"] = state,
                                ["directory"] = DeriveDirectory(state)
                            };
                            (messages, blocks) = HistoriesFromText((JsonObject)ensemble.DeepClone());
                        }
                        else if (!JsonNode.DeepEquals(oldState, state) && !JsonNode.DeepEquals(oldState, diskState))
                        {
                            var merged = MergeUntouchedMetadata(oldState, state, diskState);
                            state = (JsonObject)merged.DeepClone();
                            root = new JsonObject
                            {
                                ["formatVersion"] = FormatVersion,
                                ["state"] = state,
                                ["directory"] = DeriveDirectory(state)
                            };
                        }
                    }
                    db.Host(() => db.Put(Store, RootKey, root));
                }
                if (currentContext is null || !JsonNode.DeepEquals(currentContext, context))
                    db.Host(() => db.Put(ContextStore, ContextKey, context));
                ApplyHistories(db, MessagesStore, messages, baseMessages);
                ApplyHistories(db, BlocksStore, blocks, baseBlocks);
                db.Commit();
            }
            catch { db.Abort(); throw; }
        }
        if (world is not null) world.SetChatsBaseline((JsonObject)ensemble.DeepClone());
    }

    private void MigrateFromCurrent(string path, JsonObject ensemble, CancellationToken ct)
    {
        // A brand-new Room has no legacy on-disk record; still write the same
        // migration backup before publishing its first Library.
        ValidateLegacyEnsemble(ensemble);
        var root = SplitSingle(ensemble, out var state, out var context, out var messages, out var blocks);
        ValidateRoot(root);
        ValidateHistories(messages, blocks, state);
        var staging = path + "." + WorkspaceIds.New() + ".tmp";
        try
        {
            using (var created = new LibraryDb(staging, true))
            {
                created.Begin([], "versionchange", 1);
                created.CreateStore(Store, new());
                created.CreateStore(MessagesStore, new() { ["skipFullText"] = true });
                created.CreateStore(BlocksStore, new() { ["skipFullText"] = true });
                created.CreateStore(ContextStore, new() { ["skipFullText"] = true });
                created.CreateStore(ObservationsStore, new() { ["skipFullText"] = true });
                created.Commit();
            }
            using (var writer = new LibraryDb(staging, true))
            {
                writer.ObserveCommits(_ => { });
                writer.Begin([Store, MessagesStore, BlocksStore, ContextStore, ObservationsStore], "readwrite");
                writer.Host(() =>
                {
                    writer.Put(Store, RootKey, root, add: true);
                    writer.Put(ContextStore, ContextKey, context, add: true);
                    foreach (var (id, rows) in messages)
                        if (rows is not null) writer.Put(MessagesStore, id, rows, add: true);
                    foreach (var (id, rows) in blocks)
                        if (rows is not null) writer.Put(BlocksStore, id, rows, add: true);
                    writer.Commit();
                });
            }
            ValidateFile(staging);
            if (!JsonNode.DeepEquals(LoadEnsembleFile(staging), ensemble))
                throw new InvalidDataException("Chats migration verification failed.");
            ct.ThrowIfCancellationRequested();
            var backup = LegacyBackupLocation(roomRoot);
            Directory.CreateDirectory(Path.GetDirectoryName(backup)!);
            if (!File.Exists(backup)) AtomicFile.Write(backup, JsonValues.Serialize(ensemble));
            File.Move(staging, path);
        }
        finally { File.Delete(staging); }
    }

    private static JsonObject MergeUntouchedMetadata(JsonObject baseline, JsonObject requested, JsonObject current)
    {
        foreach (var field in new[] { "chats", "archived_chats", "rooms", "private_chats", "agents", "player", "groups",
            "presence", "character_lifecycle", "character_lifecycle_receipts", "disabled_characters", "opened_characters",
            "opening_traces", "room_traces", "agent_mail" })
        {
            var inBaseline = baseline.TryGetPropertyValue(field, out var baselineField);
            var inRequested = requested.TryGetPropertyValue(field, out var requestedField);
            var inCurrent = current.TryGetPropertyValue(field, out var currentField);
            if (inBaseline == inRequested && JsonNode.DeepEquals(baselineField, requestedField))
            {
                if (inCurrent) requested[field] = currentField?.DeepClone();
                else requested.Remove(field);
            }
            else if (inBaseline != inCurrent || (!inBaseline && inRequested) ||
                     (inBaseline && inCurrent && !JsonNode.DeepEquals(baselineField, currentField)))
            {
                // Both sides changed a metadata field; keep the requested value.
            }
        }
        if (baseline.ContainsKey("sequence") || requested.ContainsKey("sequence") || current.ContainsKey("sequence"))
            requested["sequence"] = Math.Max(baseline.GetInt32("sequence"), Math.Max(requested.GetInt32("sequence"), current.GetInt32("sequence")));
        if (baseline.ContainsKey("trace_order") || requested.ContainsKey("trace_order") || current.ContainsKey("trace_order"))
            requested["trace_order"] = Math.Max(baseline.GetInt32("trace_order"), Math.Max(requested.GetInt32("trace_order"), current.GetInt32("trace_order")));
        return requested;
    }

    private static void ApplyHistories(LibraryDb db, string store, Dictionary<string, JsonArray?> values,
        Dictionary<string, JsonArray?> baseline)
    {
        foreach (var (id, rows) in values)
        {
            if (rows is null) continue;
            var current = db.Host(() => db.Get(store, id)?.DeepClone());
            if (baseline.TryGetValue(id, out var old) && old is not null && JsonNode.DeepEquals(old, rows))
            {
                if (current is not null && !JsonNode.DeepEquals(current, rows)) continue;
                if (current is not null) continue;
            }
            if (current is not null && JsonNode.DeepEquals(current, rows)) continue;
            db.Host(() => db.Put(store, id, rows));
        }
    }

    private static JsonObject[] StateAgents(JsonObject state) =>
        state.GetArray("agents").OfType<JsonObject>().ToArray();

    private static bool HasAgent(JsonObject[] agents, string id, string playerId) =>
        id == playerId || agents.Any(agent => agent.GetString("id") == id);

    private static void ValidateMembers(JsonArray members, JsonObject[] agents, string playerId)
    {
        if (members.Count == 0) throw new ArgumentException("A chat needs at least one character.");
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in members)
        {
            if (item is not JsonValue value || !value.TryGetValue<string>(out var id) || !seen.Add(id))
                throw new ArgumentException("Chat membership must be unique.");
            if (!HasAgent(agents, id, playerId)) throw new ArgumentException("Unknown character.");
        }
    }

    private static JsonObject CreateChatMetadata(JsonObject row, JsonObject state, JsonObject[] agents,
        string playerId, int sequence)
    {
        var groups = state.GetArray("groups").OfType<JsonObject>().ToArray();
        var publicGroups = groups.Where(group => group.GetString("id") != EnsembleConversation.PrivateGroup).ToArray();
        var group = row.GetString("group", publicGroups.Length == 1 ? publicGroups[0].GetString("id") : "");
        if (group == EnsembleConversation.PrivateGroup)
            throw new ArgumentException("Private chats are assigned to their members by the preset.");
        if (groups.Length > 0 && groups.All(item => item.GetString("id") != group))
            throw new ArgumentException("Unknown chat group.");
        var members = row.GetArray("members");
        ValidateMembers(members, agents, playerId);
        var meta = new JsonObject
        {
            ["id"] = WorkspaceIds.New(),
            ["name"] = PresetDesign.Name(row.GetString("name")),
            ["group"] = group
        };
        var map = new JsonObject();
        foreach (var item in members)
        {
            var id = JsonValues.GetText(item);
            map[id] = 0;
        }
        if (!map.ContainsKey(playerId)) map[playerId] = sequence;
        meta["members"] = map;
        return meta;
    }

    private static void SetMembers(JsonObject meta, JsonArray members, JsonObject state, int sequence)
    {
        var prior = meta.GetObject("members");
        var next = new JsonObject();
        foreach (var item in members)
        {
            var id = JsonValues.GetText(item);
            next[id] = prior.GetInt32(id, sequence);
        }
        var playerId = state.GetObject("player").GetString("id", "player");
        if (!next.ContainsKey(playerId)) next[playerId] = prior.GetInt32(playerId, sequence);
        foreach (var removed in prior.Select(pair => pair.Key).Except(next.Select(pair => pair.Key), StringComparer.Ordinal))
            RemovePresenceMember(meta.GetString("group"), removed, state);
        meta["members"] = next;
    }

    private static void RemovePresence(JsonObject chat, JsonObject state)
    {
        foreach (var participant in chat.GetObject("members").Select(pair => pair.Key))
            RemovePresenceMember(chat.GetString("group"), participant, state);
    }

    private static void RemovePresenceMember(string group, string participant, JsonObject state)
    {
        var locations = state.GetObject("presence").GetObject(group);
        if (locations.GetString(participant) == "") return;
        locations.Remove(participant);
    }

    private (List<string> Removed, bool Changed) NormalizeManagementCommit(LibraryDb db)
    {
        var root = db.Host(() => db.Get(Store, RootKey)?.DeepClone()) as JsonObject
            ?? throw new InvalidDataException("Missing chats root record.");
        ValidateRoot(root);
        var oldState = root.GetObject("state");
        var incoming = root.GetObject("directory");
        var expectedOld = DeriveDirectory(oldState);
        if (!JsonNode.DeepEquals(incoming.GetArray("agents"), expectedOld.GetArray("agents")) ||
            !JsonNode.DeepEquals(incoming.GetArray("groups"), expectedOld.GetArray("groups")))
            throw new UnauthorizedAccessException("Only chat membership may be edited.");
        var state = (JsonObject)oldState.DeepClone();
        var active = state.GetArray("chats");
        var archived = state["archived_chats"] as JsonArray ?? new JsonArray();
        if (archived.Parent is null) state["archived_chats"] = archived;
        var oldRowsById = new Dictionary<string, JsonObject>(StringComparer.Ordinal);
        foreach (var row in expectedOld.GetArray("chats").OfType<JsonObject>())
            oldRowsById[row.GetString("id")] = row;
        var oldMetaById = new Dictionary<string, JsonObject>(StringComparer.Ordinal);
        foreach (var row in active.OfType<JsonObject>())
            oldMetaById[row.GetString("id")] = row;
        if (incoming["chats"] is not JsonArray incomingRows)
            throw new ArgumentException("Expected a list of chats.");
        var agents = StateAgents(state);
        var playerId = state.GetObject("player").GetString("id", "player");
        var sequence = state.GetInt32("sequence");
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var ordered = new List<JsonObject>();
        var additions = new Queue<JsonObject>();
        var removed = new List<JsonObject>();
        foreach (var node in incomingRows)
        {
            if (node is not JsonObject row) throw new ArgumentException("Expected a list of chats.");
            var id = row.GetString("id");
            if (id.Length == 0)
            {
                if (row.Any(pair => pair.Key is not ("id" or "name" or "group" or "members")))
                    throw new ArgumentException("Invalid new chat fields.");
                var created = CreateChatMetadata(row, state, agents, playerId, sequence);
                additions.Enqueue(created);
                ordered.Add(created);
                continue;
            }
            if (!oldRowsById.TryGetValue(id, out var oldRow))
                throw new ArgumentException("Do not assign a new chat ID.");
            if (!seen.Add(id)) throw new ArgumentException("Chat IDs must be unique.");
            var check = (JsonObject)row.DeepClone();
            check["members"] = oldRow.GetArray("members").DeepClone();
            if (!JsonNode.DeepEquals(check, oldRow))
                throw new UnauthorizedAccessException("Only members may change on an existing chat.");
            var oldMeta = (JsonObject)oldMetaById[id].DeepClone();
            var oldMembers = oldRow.GetArray("members").Select(item => JsonValues.GetText(item)).ToArray();
            var nextMembers = row.GetArray("members").Select(item => JsonValues.GetText(item)).ToArray();
            if (!oldMembers.SequenceEqual(nextMembers, StringComparer.Ordinal))
            {
                if (oldMeta.GetString("group") == EnsembleConversation.PrivateGroup)
                    throw new ArgumentException("The preset manages its private chat group.");
                var members = row.GetArray("members");
                ValidateMembers(members, agents, playerId);
                SetMembers(oldMeta, members, state, sequence);
            }
            ordered.Add(oldMeta);
        }
        foreach (var (id, oldMeta) in oldMetaById)
        {
            if (seen.Contains(id)) continue;
            if (oldMeta.GetString("group") == EnsembleConversation.PrivateGroup)
                throw new ArgumentException("The preset manages its private chat group.");
            RemovePresence(oldMeta, state);
            removed.Add((JsonObject)oldMeta.DeepClone());
        }
        var newActive = new JsonArray(ordered.Select(chat => (JsonNode?)chat).ToArray());
        state["chats"] = newActive;
        foreach (var item in removed) archived.AddNode(item);
        var normalized = new JsonObject
        {
            ["formatVersion"] = FormatVersion,
            ["state"] = state,
            ["directory"] = DeriveDirectory(state)
        };
        ValidateRoot(normalized);
        db.Host(() => db.Put(Store, RootKey, normalized));
        var removedIds = oldMetaById.Keys.Where(id => !seen.Contains(id)).ToList();
        return (removedIds, !JsonNode.DeepEquals(oldState, state));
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

    internal static void ConfigureManagementCommit(LibraryDb db, Workspace world, Action<string?>? chatsChanged = null)
    {
        var changed = new List<string>();
        var removed = new List<string>();
        var directoryChanged = false;
        db.ObserveCommits(revision =>
        {
            foreach (var id in changed)
                LibraryChanges.Publish(RoomLibrary.ChatObservationPath(world.ChatRoot, id), revision);
            lock (world.RoomGate)
            {
                var latest = LoadEnsembleFile(Location(world.ChatRoot));
                if (world.Chat.TryGetPropertyValue("ensemble", out var node) && node is JsonObject ensemble)
                    ReplaceInPlace(ensemble, latest);
                world.SetChatsBaseline(latest);
            }
            if (!File.Exists(Path.ChangeExtension(world.ChatRoot + ".json", ".library"))) world.Save(touch: false);
            if (chatsChanged is not null && (removed.Count > 0 || directoryChanged))
            {
                if (removed.Count > 0)
                    foreach (var id in removed) chatsChanged(id);
                else chatsChanged(null);
            }
            world.UpgradePlugins?.WakeLocalFlows(world.PresetId);
        });
        db.OnCommitting((db, revision) =>
        {
            var library = new ChatsLibrary(world);
            var outcome = library.NormalizeManagementCommit(db);
            removed.Clear();
            removed.AddRange(outcome.Removed);
            directoryChanged = outcome.Changed;
            changed.Clear();
            changed.AddRange(library.CaptureAndUpdateObservations(db, revision));
        });
    }

    internal static void ConfigureManagementCommit(LibraryDb db, string roomRoot, string roomId, Action<string?>? chatsChanged = null)
    {
        var changed = new List<string>();
        var removed = new List<string>();
        var directoryChanged = false;
        db.ObserveCommits(revision =>
        {
            foreach (var id in changed)
                LibraryChanges.Publish(RoomLibrary.ChatObservationPath(roomRoot, id), revision);
            if (chatsChanged is not null && (removed.Count > 0 || directoryChanged))
            {
                if (removed.Count > 0)
                    foreach (var id in removed) chatsChanged(id);
                else chatsChanged(null);
            }
        });
        db.OnCommitting((db, revision) =>
        {
            var library = new ChatsLibrary(roomRoot, roomId);
            var outcome = library.NormalizeManagementCommit(db);
            removed.Clear();
            removed.AddRange(outcome.Removed);
            directoryChanged = outcome.Changed;
            changed.Clear();
            changed.AddRange(library.CaptureAndUpdateObservations(db, revision));
        });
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

    internal (string Digest, string[] Grants, Dictionary<string, JsonObject>? Matched) OpenScopedSnapshot(
        JsonObject scopeArgs, string audience, string member, string current, string roomIdValue, out JsonObject document)
    {
        // This helper is used by ChatDataLibrary for the authorized read views.
        using var db = OpenRead(FilePath);
        db.Begin([Store, MessagesStore, BlocksStore, ContextStore], "readonly");
        try
        {
            var root = ReadRootAndContext(db, out var context, out var messages, out var blocks, out _);
            db.Commit();
            var room = new JsonObject
            {
                ["id"] = roomIdValue,
                ["mode"] = "ensemble",
                ["ensemble"] = RoomFromState(root.GetObject("state"), context, messages, blocks)
            };
            document = room;
            return ("", [], null);
        }
        catch { db.Abort(); throw; }
    }

    internal JsonObject ReadRoomForView(string roomIdValue, out JsonObject state, out JsonObject context, string? chat = null)
    {
        using var db = OpenRead(FilePath);
        db.Begin([Store, MessagesStore, BlocksStore, ContextStore, ObservationsStore], "readonly");
        try
        {
            var load = chat is { Length: > 0 } ? new HashSet<string>(StringComparer.Ordinal) { chat } : NoChats;
            var root = ReadRootAndContext(db, out context, out var messages, out var blocks, out _, load);
            state = (JsonObject)root.GetObject("state").DeepClone();
            db.Commit();
            var room = new JsonObject
            {
                ["id"] = roomIdValue,
                ["mode"] = "ensemble",
                ["ensemble"] = RoomFromState(state, context, messages, blocks)
            };
            AgentMessageAttachments.MigrateStoredRoom(room);
            return room;
        }
        catch { db.Abort(); throw; }
    }
}
