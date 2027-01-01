using System.Text.Json;
using System.Text.Json.Nodes;
using MiniRP.Protocol;

namespace MiniRP.Core;

// An ensemble Room's directory, membership and chat transcripts live in one
// managed SQLite Library. Directory edits commit through the ordinary Library
// transaction; histories and context remain immutable unless that chat changes.
internal sealed partial class ChatsLibrary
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
}
