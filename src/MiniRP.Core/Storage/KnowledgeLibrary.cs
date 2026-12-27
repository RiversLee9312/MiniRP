using System.Text;
using System.Text.Json.Nodes;

namespace MiniRP.Core;

// One managed knowledge Library is scoped to a room. A new room starts from
// the current preset seed and keeps an independent snapshot; legacy rooms
// freeze their readable preset seed together with their old facts. All reads,
// edits, observation revisions and branch snapshots use real LibraryDb
// transactions under the declarative policy below.
internal sealed class KnowledgeLibrary
{
    internal const string Prefix = PresetKnowledge.Prefix;
    internal const string FileName = "knowledge.library";
    internal const string LegacyFactsFileName = "facts.library";
    internal const string LegacyFileName = "facts-canon.json";
    internal const string Store = "entries";
    internal const string HostRole = "host";
    internal const string EnvRole = "env";
    internal const string PresetRole = "preset";
    internal const string DefaultCategory = "World facts";
    internal const string GeneralCategory = "General";
    internal const int MaxText = 65536;
    internal const int MaxTitle = 160;
    internal const int MaxCategory = 80;
    private static readonly Lock[] Creation = Enumerable.Range(0, 64).Select(_ => new Lock()).ToArray();
    private static readonly JsonObject RecordSchema = CreateSchema();
    private static readonly LibraryPolicy RoomPolicyValue = CreatePolicy(room: true);
    private static readonly LibraryPolicy PresetPolicyValue = CreatePolicy(room: false);

    private readonly Workspace world;

    internal KnowledgeLibrary(Workspace world)
    {
        this.world = world;
    }

    internal static LibraryPolicy Policy => RoomPolicyValue;
    internal static LibraryPolicy RoomPolicy => RoomPolicyValue;
    internal static LibraryPolicy PresetPolicy => PresetPolicyValue;
    internal static string LibraryUrl(string preset) => Prefix + WorkspaceIds.Require(preset);
    internal static string EntryUrl(string preset, string id) => LibraryUrl(preset) + "." + WorkspaceIds.Require(id);
    internal const string LegacyFactsUrl = Prefix + "world-facts";
    internal static string LegacyFactsLocation(string roomRoot) => Path.Combine(roomRoot, LegacyFactsFileName);
    internal static string LegacyBackupLocation(string roomRoot) => Path.Combine(roomRoot, "migration", LegacyFileName);
    internal static string Location(string roomRoot) => Path.Combine(roomRoot, FileName);
    internal static bool Exists(string roomRoot) => File.Exists(Location(roomRoot));
    internal static string ObservationPath(string roomRoot) => RoomLibrary.Observation(roomRoot, RoomLibraryView.Knowledge);
    internal string FilePath => Location(world.ChatRoot);
    internal string LibraryPath => FilePath;

    private static JsonObject CreateSchema()
    {
        static JsonObject Text() => new() { ["type"] = "string" };
        return new()
        {
            ["type"] = "object",
            ["additionalProperties"] = false,
            ["required"] = new JsonArray("title", "body"),
            ["properties"] = new JsonObject
            {
                ["title"] = Text(),
                ["category"] = Text(),
                ["body"] = Text()
            }
        };
    }

    private static LibraryPolicy CreatePolicy(bool room)
    {
        var roles = AgentRoles.All.Concat(AgentRoles.Retired).Append("title").Append(HostRole)
            .Distinct(StringComparer.Ordinal).ToArray();
        var access = room
            ? new LibraryAccessRule(roles, [EnvRole, HostRole])
            : new LibraryAccessRule(roles, [PresetRole, HostRole]);
        var writer = room ? EnvRole : PresetRole;
        var writeRoles = room ? new[] { EnvRole, HostRole } : new[] { PresetRole, HostRole };
        var fields = new Dictionary<string, LibraryFieldPolicy>(StringComparer.Ordinal)
        {
            ["title"] = new(roles, writeRoles, new LibraryStringNormalization(
                roles: [writer], trim: true, minLength: 1, maxLength: MaxTitle,
                errorMessage: $"Use a title of up to {MaxTitle} characters.")),
            ["body"] = new(roles, writeRoles, new LibraryStringNormalization(
                roles: [writer], trim: true, minLength: 1, maxLength: MaxText,
                errorMessage: $"Use an entry body of up to {MaxText} characters.")),
            ["category"] = new(roles, writeRoles, room
                ? new LibraryStringNormalization(
                    roles: [writer], trim: true, minLength: 1, maxLength: MaxCategory, oneLine: true,
                    defaultValue: JsonValue.Create(DefaultCategory),
                    errorMessage: $"Use a one-line category of up to {MaxCategory} characters.")
                : new LibraryStringNormalization(
                    roles: [writer], trim: true, minLength: 1, maxLength: MaxCategory, oneLine: true,
                    required: true,
                    errorMessage: $"Use a one-line category of up to {MaxCategory} characters."))
        };
        var store = new LibraryStorePolicy(RecordSchema, access, fields, uuidKeys: true, allowClear: false);
        return new LibraryPolicy(new Dictionary<string, LibraryStorePolicy> { [Store] = store });
    }

    internal static bool CanAccess(string role, bool write, bool preset = false) =>
        !string.IsNullOrEmpty(role) && (preset ? PresetPolicyValue : RoomPolicyValue).Stores[Store] switch
        {
            var store => write ? store.AllowsWrite(role) : store.AllowsRead(role)
        };

    internal static bool CanAccess(Workspace room, string role, bool write = false) =>
        room.ChatId.Length > 0 && CanAccess(role, write, preset: false);

    internal static bool CanWrite(string role, bool preset = false) => CanAccess(role, write: true, preset);

    internal static bool IsLegacyFactsUrl(string url) =>
        url == LegacyFactsUrl || url.StartsWith(LegacyFactsUrl + ".", StringComparison.Ordinal);

    private static bool SameRecords(List<(string Id, JsonObject Record)> first, List<(string Id, JsonObject Record)> second)
    {
        if (first.Count != second.Count) return false;
        var left = first.OrderBy(item => item.Id, StringComparer.Ordinal).ToArray();
        var right = second.OrderBy(item => item.Id, StringComparer.Ordinal).ToArray();
        for (var index = 0; index < left.Length; index++)
        {
            if (left[index].Id != right[index].Id ||
                !JsonNode.DeepEquals(left[index].Record, right[index].Record)) return false;
        }
        return true;
    }

    internal static List<(string Id, JsonObject Record)> ReadRecordsFile(string path, CancellationToken ct,
        bool requireObservation = true)
    {
        LibraryDb db;
        try { db = new LibraryDb(path, false); }
        catch (InvalidOperationException error) { throw new InvalidDataException("Invalid knowledge Library.", error); }
        catch (InvalidDataException error) { throw new InvalidDataException("Invalid knowledge Library.", error); }
        using (db)
        {
            try
            {
                if (db.Version != 1) throw new InvalidDataException("Unsupported knowledge Library version.");
                var schema = db.Schema().GetObject("stores");
                if (!schema.ContainsKey(Store) || schema.Count != 1)
                    throw new InvalidDataException("Invalid knowledge Library schema.");
                if (requireObservation && db.ReadObservation() is null)
                    throw new InvalidDataException("Missing knowledge Library observation journal.");
                db.ConfigurePolicy(RoomPolicyValue, HostRole);
                db.Begin([Store], "readonly");
                var result = new List<(string Id, JsonObject Record)>();
                var options = new JsonObject { ["limit"] = 256, ["lowerOpen"] = true };
                while (true)
                {
                    ct.ThrowIfCancellationRequested();
                    var rows = db.Scan(Store, options, ct: ct);
                    foreach (var row in rows)
                    {
                        ct.ThrowIfCancellationRequested();
                        string id;
                        try { id = WorkspaceIds.Require(row.GetString("primaryKey")); }
                        catch (ArgumentException error) { throw new InvalidDataException("Invalid knowledge Library key.", error); }
                        var record = row["value"] as JsonObject ??
                            throw new InvalidDataException("Invalid knowledge Library record.");
                        try { LibraryRecordSchema.Validate(record, RecordSchema, Store); }
                        catch (ArgumentException error)
                        { throw new InvalidDataException("Invalid knowledge Library record.", error); }
                        result.Add((id, record));
                        options["lower"] = row["primaryKey"]?.DeepClone();
                    }
                    if (rows.Count < 256) break;
                }
                db.Commit();
                return result;
            }
            catch (ArgumentException error)
            {
                db.Abort();
                throw new InvalidDataException("Invalid knowledge Library.", error);
            }
            catch
            {
                db.Abort();
                throw;
            }
        }
    }

    internal static void ValidateFile(string path) => _ = ReadRecordsFile(path, default);

    internal static void ValidatePresetFile(string path) => _ = ReadRecordsFile(path, default, requireObservation: false);

    internal static bool Matches(string first, string second, CancellationToken ct)
    {
        if (!File.Exists(first) || !File.Exists(second)) return false;
        return SameRecords(ReadRecordsFile(first, ct), ReadRecordsFile(second, ct));
    }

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
    }

    internal static string? ReadCanonicalBackupSource(Workspace workspace)
    {
        if (workspace.State.TryGetPropertyValue("canon", out var stateCanon) && stateCanon is not null)
        {
            if (stateCanon is not JsonArray array) throw new InvalidDataException("Invalid legacy world facts.");
            if (array.Count > 0) return JsonValues.Serialize(array);
        }
        if (worldExists(workspace))
        {
            var record = new WorldLibrary(workspace).ReadRecordForWorkspace();
            if (record["legacy"] is JsonObject legacy && legacy.TryGetPropertyValue("canon", out var legacyCanon) &&
                legacyCanon is not null)
            {
                if (legacyCanon is not JsonArray array) throw new InvalidDataException("Invalid legacy world facts.");
                if (array.Count > 0) return JsonValues.Serialize(array);
            }
        }
        var roomFile = workspace.ChatRoot + ".json";
        if (workspace.ChatId.Length > 0 && RoomLibrary.Exists(roomFile))
        {
            var room = RoomLibrary.Read(roomFile, headerOnly: true);
            if (room["world"] is JsonObject roomWorld && roomWorld.TryGetPropertyValue("canon", out var roomCanon) &&
                roomCanon is not null)
            {
                if (roomCanon is not JsonArray array) throw new InvalidDataException("Invalid legacy world facts.");
                if (array.Count > 0) return JsonValues.Serialize(array);
            }
        }
        return null;
    }

    private static bool worldExists(Workspace workspace) => WorldLibrary.Exists(workspace.ChatRoot);

    internal static void WriteCanonicalBackup(string roomRoot, string serialized)
    {
        var backup = LegacyBackupLocation(roomRoot);
        if (File.Exists(backup)) return;
        Directory.CreateDirectory(Path.GetDirectoryName(backup)!);
        AtomicFile.Write(backup, serialized);
    }

    private static JsonArray? ReadLegacyCanon(Workspace workspace)
    {
        if (workspace.State.TryGetPropertyValue("canon", out var stateCanon) && stateCanon is not null)
        {
            if (stateCanon is not JsonArray array) throw new InvalidDataException("Invalid legacy world facts.");
            if (array.Count > 0) return (JsonArray)array.DeepClone();
        }
        if (WorldLibrary.Exists(workspace.ChatRoot))
        {
            var record = new WorldLibrary(workspace).ReadRecordForWorkspace();
            if (record["legacy"] is JsonObject legacy && legacy.TryGetPropertyValue("canon", out var legacyCanon) &&
                legacyCanon is not null)
            {
                if (legacyCanon is not JsonArray array) throw new InvalidDataException("Invalid legacy world facts.");
                if (array.Count > 0) return (JsonArray)array.DeepClone();
            }
        }
        if (workspace.ChatId.Length > 0 && RoomLibrary.Exists(workspace.ChatRoot + ".json"))
        {
            var room = RoomLibrary.Read(workspace.ChatRoot + ".json", headerOnly: true);
            if (room["world"] is JsonObject roomWorld && roomWorld.TryGetPropertyValue("canon", out var roomCanon) &&
                roomCanon is not null)
            {
                if (roomCanon is not JsonArray array) throw new InvalidDataException("Invalid legacy world facts.");
                if (array.Count > 0) return (JsonArray)array.DeepClone();
            }
        }
        return null;
    }

    internal void EnsureMigrated(CancellationToken ct = default, bool preserveCanon = false)
    {
        if (world.ChatId.Length == 0) return;
        var path = FilePath;
        WorkspaceTransfer.EnsureUnlinked(path, world.Root);
        if (File.Exists(path))
        {
            CompleteCleanup(path, ct, preserveCanon);
            return;
        }
        lock (Creation[(uint)StringComparer.OrdinalIgnoreCase.GetHashCode(path) % Creation.Length])
        lock (world.RoomGate)
        {
            if (File.Exists(path))
            {
                CompleteCleanup(path, ct, preserveCanon);
                return;
            }
            ct.ThrowIfCancellationRequested();
            Migrate(path, ct, preserveCanon);
        }
    }

    private void Migrate(string path, CancellationToken ct, bool preserveCanon = false)
    {
        Directory.CreateDirectory(world.ChatRoot);
        var canon = ReadLegacyCanon(world);
        var legacySerialized = canon is null ? null : JsonValues.Serialize(canon);
        var legacyPath = LegacyFactsLocation(world.ChatRoot);
        List<(string Id, JsonObject Record)> facts;
        LibraryChangeFeed? legacyFeed = null;
        if (File.Exists(legacyPath))
        {
            WorkspaceTransfer.EnsureUnlinked(legacyPath, world.Root);
            facts = RoomFacts.ReadLegacyFactsRecords(legacyPath, ct);
            legacyFeed = ReadObservation(legacyPath)
                ?? throw new InvalidDataException("Missing facts Library observation journal.");
        }
        else if (canon is not null)
        {
            facts = RoomFacts.LegacyCanonRecords(canon, new HashSet<string>(StringComparer.Ordinal), ct);
            legacyFeed = File.Exists(world.ChatRoot + ".library")
                ? RoomLibrary.ReadChanges(world.ChatRoot, RoomLibraryView.Facts) : null;
        }
        else
        {
            facts = [];
        }
        var seed = PresetKnowledge.SnapshotEntries(world.Root, world.PresetId, ct,
            () => world.UpgradePlugins?.WakeLocalFlows(world.PresetId));
        var records = MergeRecords(seed, facts);
        var feed = legacyFeed is { Epoch.Length: > 0 } ? legacyFeed : null;
        var staging = path + "." + WorkspaceIds.New() + ".tmp";
        try
        {
            using (var created = new LibraryDb(staging, true))
            {
                created.Begin([], "versionchange", 1);
                created.CreateStore(Store, new());
                created.Commit();
            }
            using (var writer = new LibraryDb(staging, true))
            {
                writer.ConfigurePolicy(RoomPolicyValue, HostRole);
                writer.Begin([Store], "readwrite");
                foreach (var (id, record) in records)
                {
                    ct.ThrowIfCancellationRequested();
                    writer.Put(Store, id, record, add: true);
                }
                writer.Commit();
                writer.ObserveCommits(_ => { }, feed);
            }
            ValidateFile(staging);
            var stored = ReadRecordsFile(staging, ct);
            if (!SameRecords(records, stored))
                throw new InvalidDataException("Knowledge migration verification failed.");
            ct.ThrowIfCancellationRequested();
            if (legacySerialized is not null) WriteCanonicalBackup(world.ChatRoot, legacySerialized);
            File.Move(staging, path);
        }
        finally { File.Delete(staging); }
        CompleteCleanup(path, ct, preserveCanon);
    }

    private static List<(string Id, JsonObject Record)> MergeRecords(
        List<(string Id, JsonObject Record)> seed, List<(string Id, JsonObject Record)> facts)
    {
        var result = new List<(string Id, JsonObject Record)>(seed.Count + facts.Count);
        var reserved = new HashSet<string>(seed.Select(item => item.Id), StringComparer.Ordinal);
        result.AddRange(seed);
        foreach (var (id, record) in facts)
        {
            var assigned = id;
            var attempt = 0;
            while (!reserved.Add(assigned))
                assigned = DerivedId("fact-entry:" + id + ":" + attempt++ + ":" + record.GetString("body"));
            result.Add((assigned, record));
        }
        return result;
    }

    private static string DerivedId(string value)
    {
        var hash = ContentHash.Compute(Encoding.UTF8.GetBytes(value));
        return new Guid(hash.AsSpan(0, 16)).ToString("D");
    }

    private void CompleteCleanup(string path, CancellationToken ct, bool preserveCanon = false)
    {
        ValidateFile(path);
        var canonical = ReadCanonicalBackupSource(world);
        if (canonical is not null)
        {
            ct.ThrowIfCancellationRequested();
            WriteCanonicalBackup(world.ChatRoot, canonical);
        }
        // Legacy rooms without a world Library own their state in the room
        // document, so removing the consumed canon there is safe. New-room
        // creation keeps canon for World's own legacy migration; when a world
        // Library owns state, leave its baseline untouched so migration never
        // creates a hidden world revision.
        if (!preserveCanon && !WorldLibrary.Exists(world.ChatRoot) && world.State.ContainsKey("canon"))
            world.State.Remove("canon");
    }

    internal void Capture(string versionPath)
    {
        if (world.ChatId.Length == 0 || !File.Exists(FilePath)) return;
        var snapshot = versionPath + ".tmp";
        try
        {
            using (var database = MemoryDb.ReadOnly(FilePath)) database.Snapshot(snapshot);
            using var input = File.OpenRead(snapshot);
            VersionBlocks.Save(versionPath, input);
        }
        finally { File.Delete(snapshot); }
    }

    internal void ObserveLibrary(LibraryDb db)
    {
        var preset = world.PresetId;
        var roomRoot = world.ChatRoot;
        var knowledgePath = ObservationPath(roomRoot);
        var factsPath = RoomLibrary.Observation(roomRoot, RoomLibraryView.Facts);
        db.ObserveCommits(revision =>
        {
            LibraryChanges.Publish(knowledgePath, revision);
            if (factsPath != knowledgePath) LibraryChanges.Publish(factsPath, revision);
            world.UpgradePlugins?.WakeLocalFlows(preset);
        });
    }

    private static PresetKnowledge.Entry ToEntry(string preset, string id, JsonObject record) =>
        new(EntryUrl(preset, id), record.GetString("title"),
            record.GetString("category", DefaultCategory), record.GetString("body"));

    internal IEnumerable<PresetKnowledge.Entry> Entries(CancellationToken ct = default)
    {
        if (world.ChatId.Length == 0) yield break;
        EnsureMigrated(ct);
        foreach (var (id, record) in ReadRecordsFile(FilePath, ct))
            yield return ToEntry(world.PresetId, id, record);
    }

    internal string? ReadRecord(string id, CancellationToken ct = default)
    {
        EnsureMigrated(ct);
        foreach (var (key, record) in ReadRecordsFile(FilePath, ct))
            if (key == id) return record.GetString("body");
        return null;
    }

    internal bool ContainsReference(string url)
    {
        if (world.ChatId.Length == 0) return false;
        if (url == LibraryUrl(world.PresetId) || url == LegacyFactsUrl) return true;
        var entry = EntryId(url, world.PresetId);
        if (entry is null) return false;
        return ReadRecord(entry) is not null;
    }

    internal bool Contains(string url) => ContainsReference(url);

    internal PresetKnowledge.Entry Entry(string url)
    {
        if (world.ChatId.Length == 0) throw new FileNotFoundException("This knowledge entry is unavailable.");
        var id = EntryId(url, world.PresetId) ?? throw new FileNotFoundException("This knowledge entry is unavailable.");
        EnsureMigrated();
        foreach (var (key, record) in ReadRecordsFile(FilePath, default))
            if (key == id) return ToEntry(world.PresetId, id, record);
        throw new FileNotFoundException("This knowledge entry is unavailable.");
    }

    private static string? EntryId(string url, string preset)
    {
        string? id = null;
        if (url.StartsWith(LegacyFactsUrl + ".", StringComparison.Ordinal))
            id = url[(LegacyFactsUrl.Length + 1)..];
        else if (url.StartsWith(LibraryUrl(preset) + ".", StringComparison.Ordinal))
            id = url[(LibraryUrl(preset).Length + 1)..];
        return id is not null && WorkspaceIds.IsValid(id) ? id : null;
    }

    internal PluginRuntime.AssetContent Open(string url, PresetKnowledge.Entry? entry = null)
    {
        if (url == LibraryUrl(world.PresetId) || url == LegacyFactsUrl)
        {
            var entries = Entries().ToArray();
            var groups = entries.GroupBy(item => item.Category, StringComparer.OrdinalIgnoreCase)
                .OrderBy(group => group.Key, StringComparer.OrdinalIgnoreCase);
            var heading = url == LegacyFactsUrl ? "# World facts" : "# Knowledge";
            var index = heading + "\n\n" + string.Join("\n\n", groups.Select(group => $"## {group.Key}\n\n" +
                string.Join('\n', group.OrderBy(item => item.Title, StringComparer.OrdinalIgnoreCase)
                    .Select(item => $"- {item.Title}: {item.Url}"))));
            return PresetKnowledge.TextAsset(index, url == LegacyFactsUrl ? "world-facts.md" : "knowledge.md");
        }
        var item = entry ?? Entry(url);
        return PresetKnowledge.TextAsset(item.Body, item.Title + ".md");
    }

}
