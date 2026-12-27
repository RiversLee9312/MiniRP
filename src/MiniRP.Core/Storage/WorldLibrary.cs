using System.Text.Json.Nodes;
using MiniRP.Protocol;

namespace MiniRP.Core;

internal sealed record WorldTitleRules(
    Func<string, bool, CancellationToken, Task<JsonNode?>> Update,
    Func<bool>? AllowManualReplacement = null)
{
    internal string Role => AllowManualReplacement?.Invoke() == false ? WorldLibrary.BackgroundRole : WorldLibrary.AgentRole;
}

// The room world and its title extension are one managed Library record. All
// reads, edits, observation revisions and branch snapshots use real LibraryDb
// transactions; no per-execution projection is created.
internal sealed class WorldLibrary
{
    internal const string FileName = "world.library";
    internal const string LegacyFileName = "world-v1.json";
    internal const string Store = "world";
    internal const string Key = "root";
    internal const string HostRole = "host";
    internal const string AgentRole = "env";
    internal const string BackgroundRole = "env-background";
    internal const string LockedRole = "env-locked";
    internal const int FormatVersion = 1;
    private static readonly Lock[] Creation = Enumerable.Range(0, 64).Select(_ => new Lock()).ToArray();
    private static readonly JsonObject RecordSchema = CreateSchema();
    private static readonly LibraryPolicy WorldPolicy = CreatePolicy();

    private readonly Workspace world;

    internal WorldLibrary(Workspace world)
    {
        this.world = world;
    }

    internal static string Location(string roomRoot) => Path.Combine(roomRoot, FileName);
    internal static bool Exists(string roomRoot) => File.Exists(Location(roomRoot));
    internal static string ObservationPath(string roomRoot) => RoomLibrary.Observation(roomRoot, RoomLibraryView.World);
    internal string FilePath => Location(world.ChatRoot);

    private static JsonObject CreateSchema()
    {
        static JsonObject Text() => new() { ["type"] = "string" };
        return new()
        {
            ["type"] = "object",
            ["additionalProperties"] = false,
            ["required"] = new JsonArray("formatVersion", "phase", "sim_date", "date_mode", "title",
                "title_source", "replace_manual", "chat_search_guidance", "legacy"),
            ["properties"] = new JsonObject
            {
                ["formatVersion"] = new JsonObject { ["type"] = "integer", ["const"] = FormatVersion },
                ["phase"] = Text(),
                ["sim_date"] = new JsonObject { ["type"] = "string", ["format"] = "date" },
                ["date_mode"] = new JsonObject { ["type"] = "string", ["enum"] = new JsonArray(WorldCalendar.Real, WorldCalendar.Plugin) },
                ["title"] = Text(),
                ["title_source"] = Text(),
                ["replace_manual"] = new JsonObject { ["type"] = "boolean" },
                ["chat_search_guidance"] = Text(),
                ["manual_day"] = new JsonObject { ["type"] = "string", ["format"] = "date" },
                ["legacy"] = new JsonObject { ["type"] = "object" }
            }
        };
    }

    internal static LibraryPolicy Policy => WorldPolicy;

    private static LibraryPolicy CreatePolicy()
    {
        var access = new LibraryAccessRule(
            [AgentRole, BackgroundRole, LockedRole, HostRole],
            [AgentRole, BackgroundRole, LockedRole, HostRole]);
        var titleRules = new LibraryFieldPolicy(
            [AgentRole, BackgroundRole, LockedRole, HostRole],
            [AgentRole, BackgroundRole, HostRole],
            new LibraryStringNormalization(
                roles: [AgentRole, BackgroundRole],
                firstNonEmptyLine: true,
                trimCharacters: "\"“”*#` ",
                maxTextElements: 64),
            new LibraryFieldChangePolicy(
                roles: [AgentRole, BackgroundRole],
                allowIfExistingEmpty: true,
                stateField: "title_source",
                editableStates: ["generated", "default", "branch"],
                confirmField: "replace_manual",
                confirmRoles: [AgentRole],
                preserveExisting: true,
                requireNonEmptyWhenChanged: true,
                companionField: "title_source",
                companionValue: JsonValue.Create("generated")));
        var fields = new Dictionary<string, LibraryFieldPolicy>(StringComparer.Ordinal)
        {
            ["formatVersion"] = new([HostRole], [HostRole]),
            ["title_source"] = new([HostRole], [HostRole]),
            ["manual_day"] = new([HostRole], [HostRole]),
            ["legacy"] = new([HostRole], [HostRole]),
            ["date_mode"] = new([AgentRole, BackgroundRole, LockedRole, HostRole], [HostRole]),
            ["title"] = titleRules
        };
        var generations = new[]
        {
            new LibraryFieldGeneration("manual_day", onChangeOf: "sim_date", hostLocalDate: true,
                roles: [AgentRole, BackgroundRole, LockedRole],
                onlyWhenField: "date_mode", onlyWhenValues: [WorldCalendar.Real]),
            new LibraryFieldGeneration("replace_manual", constant: JsonValue.Create(false))
        };
        var store = new LibraryStorePolicy(RecordSchema, access, fields, generations);
        return new LibraryPolicy(new Dictionary<string, LibraryStorePolicy> { [Store] = store });
    }

    private static void ValidateLegacyState(JsonObject state)
    {
        static bool IsString(JsonNode? node) => node is JsonValue value && value.TryGetValue<string>(out _);
        static bool IsDate(JsonNode? node) => node is JsonValue value && value.TryGetValue<string>(out var text) &&
            DateOnly.TryParseExact(text, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.None, out _);
        foreach (var (key, value) in state)
        {
            switch (key)
            {
                case "phase" or "chat_search_guidance":
                    if (!IsString(value)) throw new InvalidDataException("Invalid legacy world state.");
                    break;
                case "sim_date":
                    if (value is not null && !IsString(value)) throw new InvalidDataException("Invalid legacy world date.");
                    break;
                case "manual_date":
                    if (value is null) break;
                    if (value is not JsonObject manual || manual.Count != 2 ||
                        !IsDate(manual["date"]) || !IsDate(manual["local_day"]))
                        throw new InvalidDataException("Invalid legacy world date.");
                    break;
                case "canon":
                    if (value is not JsonArray) throw new InvalidDataException("Invalid legacy world state.");
                    break;
                case "pages" or "search_cache" or "research_assets":
                    if (value is not JsonObject) throw new InvalidDataException("Invalid legacy world state.");
                    break;
            }
        }
    }

    internal static JsonObject BuildRecord(Workspace world, JsonObject state, string title, string titleSource)
    {
        ValidateLegacyState(state);
        var consumed = new HashSet<string>(StringComparer.Ordinal)
        {
            "phase", "sim_date", "manual_date", "chat_search_guidance", "title", "title_source",
            "date_mode", "replace_manual", "formatVersion", "legacy", "manual_day"
        };
        var legacy = new JsonObject();
        foreach (var (key, value) in state)
            if (!consumed.Contains(key)) legacy[key] = value?.DeepClone();
        var mode = WorldCalendar.Mode(world.Config);
        string simDate;
        string? manualDay = null;
        if (mode == WorldCalendar.Real && state["manual_date"] is JsonObject manual)
        {
            simDate = manual.GetString("date");
            manualDay = manual.GetString("local_day");
        }
        else
        {
            var forDate = new JsonObject();
            if (state.TryGetPropertyValue("sim_date", out var source) && source is not null)
                forDate["sim_date"] = source.DeepClone();
            if (mode == WorldCalendar.Real && state["manual_date"] is JsonObject existing)
                forDate["manual_date"] = existing.DeepClone();
            simDate = WorldCalendar.Render(WorldCalendar.Date(world.Config, forDate, WorldCalendar.Today));
        }
        var record = new JsonObject
        {
            ["formatVersion"] = FormatVersion,
            ["phase"] = state.GetString("phase"),
            ["sim_date"] = simDate,
            ["date_mode"] = mode,
            ["title"] = title,
            ["title_source"] = titleSource,
            ["replace_manual"] = false,
            ["chat_search_guidance"] = state.GetString("chat_search_guidance"),
            ["legacy"] = legacy
        };
        if (manualDay is not null) record["manual_day"] = manualDay;
        return record;
    }

    internal static JsonObject ToState(JsonObject record)
    {
        var state = new JsonObject
        {
            ["phase"] = record.GetString("phase"),
            ["sim_date"] = record.GetString("sim_date"),
            ["chat_search_guidance"] = record.GetString("chat_search_guidance")
        };
        if (record.GetString("date_mode") == WorldCalendar.Real && record.GetString("manual_day") is { Length: > 0 } day)
            state["manual_date"] = new JsonObject
            {
                ["date"] = record.GetString("sim_date"),
                ["local_day"] = day
            };
        if (record["legacy"] is JsonObject legacy)
            foreach (var (key, value) in legacy)
            {
                if (state.ContainsKey(key)) continue;
                state[key] = value?.DeepClone();
            }
        return state;
    }

    internal static void ValidateRecord(JsonObject record)
    {
        try { LibraryRecordSchema.Validate(record, RecordSchema, Store); }
        catch (ArgumentException error) { throw new InvalidDataException("Invalid world Library record.", error); }
    }

    private JsonObject ReadRecord()
    {
        var record = ReadRecordFile(FilePath);
        ValidateRecord(record);
        return record;
    }

    internal static JsonObject ReadRecordFile(string path)
    {
        LibraryDb db;
        try { db = new LibraryDb(path, false); }
        catch (InvalidOperationException error) { throw new InvalidDataException("Invalid world Library.", error); }
        using (db)
        {
            if (db.Version != 1) throw new InvalidDataException("Unsupported world Library version.");
            var schema = db.Schema().GetObject("stores");
            if (!schema.ContainsKey(Store) || schema.Count != 1)
                throw new InvalidDataException("Invalid world Library schema.");
            if (db.ReadObservation() is null)
                throw new InvalidDataException("Missing world Library observation journal.");
            db.ConfigurePolicy(WorldPolicy, HostRole);
            db.Begin([Store], "readonly");
            try
            {
                var record = db.Get(Store, Key) as JsonObject ?? throw new InvalidDataException("Missing world root record.");
                ValidateRecord(record);
                db.Commit();
                return record;
            }
            catch
            {
                db.Abort();
                throw;
            }
        }
    }

    internal static JsonObject ReadStateFile(string path)
    {
        var record = ReadRecordFile(path);
        ValidateRecord(record);
        return ToState(record);
    }

    internal static (string Title, string Source) ReadTitleFile(string path)
    {
        var record = ReadRecordFile(path);
        ValidateRecord(record);
        return (record.GetString("title"), record.GetString("title_source"));
    }

    internal static bool Matches(string first, string second, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (!File.Exists(first)) return false;
        var left = ReadRecordFile(first);
        var right = ReadRecordFile(second);
        ValidateRecord(left);
        ValidateRecord(right);
        return JsonNode.DeepEquals(StripVerified(left), StripVerified(right));
    }

    private static JsonObject StripVerified(JsonObject record)
    {
        // Hidden legacy fields are immutable data; metadata normally matches.
        return (JsonObject)record.DeepClone();
    }

    internal JsonObject ReadRecordForWorkspace()
    {
        var record = ReadRecord();
        return record;
    }

    internal static void ValidateFile(string path)
    {
        LibraryDb db;
        try { db = new LibraryDb(path, false); }
        catch (InvalidOperationException error) { throw new InvalidDataException("Invalid world Library.", error); }
        using (db)
        {
            if (db.Version != 1) throw new InvalidDataException("Unsupported world Library version.");
            var schema = db.Schema().GetObject("stores");
            if (!schema.ContainsKey(Store) || schema.Count != 1)
                throw new InvalidDataException("Invalid world Library schema.");
            if (db.ReadObservation() is null)
                throw new InvalidDataException("Missing world Library observation journal.");
            db.ConfigurePolicy(WorldPolicy, HostRole);
            db.Begin([Store], "readonly");
            try
            {
                var options = new JsonObject { ["limit"] = 16 };
                var rows = db.Scan(Store, options);
                if (rows.Count != 1 || rows[0]!.GetString("primaryKey") != Key ||
                    rows[0]!["value"] is not JsonObject record)
                    throw new InvalidDataException("Invalid world Library records.");
                ValidateRecord(record);
                db.Commit();
            }
            catch (ArgumentException error)
            {
                db.Abort();
                throw new InvalidDataException("Invalid world Library record.", error);
            }
            catch
            {
                db.Abort();
                throw;
            }
        }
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

    internal void Capture(string versionPath)
    {
        var path = FilePath;
        if (!File.Exists(path)) return;
        var snapshot = versionPath + ".tmp";
        try
        {
            using (var database = MemoryDb.ReadOnly(path)) database.Snapshot(snapshot);
            using var input = File.OpenRead(snapshot);
            VersionBlocks.Save(versionPath, input);
        }
        finally { File.Delete(snapshot); }
    }

    internal static void SetTitleInFile(string path, string title, string source)
    {
        using var db = new LibraryDb(path, true);
        db.ConfigurePolicy(WorldPolicy, HostRole);
        db.Begin([Store], "readwrite");
        try
        {
            var existing = db.Get(Store, Key) as JsonObject ?? throw new InvalidDataException("Missing world root record.");
            var next = (JsonObject)existing.DeepClone();
            next["title"] = title;
            next["title_source"] = source;
            next["replace_manual"] = false;
            if (!JsonNode.DeepEquals(existing, next)) db.Put(Store, Key, next);
            db.Commit();
        }
        catch { db.Abort(); throw; }
    }

    internal void EnsureMigrated(CancellationToken ct = default)
    {
        if (world.ChatId.Length == 0) return;
        var path = FilePath;
        WorkspaceTransfer.EnsureUnlinked(path, world.Root);
        if (File.Exists(path))
        {
            CompleteCleanup(path, ct);
            return;
        }
        lock (Creation[(uint)StringComparer.OrdinalIgnoreCase.GetHashCode(path) % Creation.Length])
        lock (world.RoomGate)
        {
            if (File.Exists(path))
            {
                CompleteCleanup(path, ct);
                return;
            }
            ct.ThrowIfCancellationRequested();
            Migrate(path, ct);
        }
    }

    private (JsonObject? Room, JsonObject? World) ReadLegacyRoom()
    {
        var roomFile = world.ChatRoot + ".json";
        if (!RoomLibrary.Exists(roomFile)) return (null, null);
        var room = RoomLibrary.Read(roomFile, headerOnly: true);
        return (room, room["world"] as JsonObject);
    }

    private void Migrate(string path, CancellationToken ct)
    {
        Directory.CreateDirectory(world.ChatRoot);
        var legacy = (JsonObject)world.State.DeepClone();
        ValidateLegacyState(legacy);
        var room = ReadLegacyRoom();
        var title = ConversationTitle.Name(world.RoomInfo);
        var source = world.RoomInfo.GetString("title_source");
        var record = BuildRecord(world, legacy, title, source);
        ValidateRecord(record);
        var feed = File.Exists(world.ChatRoot + ".library")
            ? RoomLibrary.ReadChanges(world.ChatRoot, RoomLibraryView.World) : null;
        var staging = path + "." + WorkspaceIds.New() + ".tmp";
        try
        {
            using (var created = new LibraryDb(staging, true))
            {
                created.Begin([], "versionchange", 1);
                created.CreateStore(Store, new() { ["skipFullText"] = true });
                created.Commit();
            }
            using (var writer = new LibraryDb(staging, true))
            {
                writer.ConfigurePolicy(WorldPolicy, HostRole);
                writer.Begin([Store], "readwrite");
                writer.Put(Store, Key, record, add: true);
                writer.Commit();
                writer.ObserveCommits(_ => { }, feed is { Epoch.Length: > 0 } ? feed : null);
            }
            ValidateFile(staging);
            var stored = ReadRecordFile(staging);
            if (!JsonNode.DeepEquals(stored, record))
                throw new InvalidDataException("World migration verification failed.");
            ct.ThrowIfCancellationRequested();
            var backup = Path.Combine(world.ChatRoot, "migration", LegacyFileName);
            if (!File.Exists(backup)) AtomicFile.Write(backup, JsonValues.Serialize(legacy));
            File.Move(staging, path);
        }
        finally { File.Delete(staging); }
        if (room.World is not null)
        {
            RoomLibrary.RemoveLegacyWorld(world.ChatRoot + ".json");
            world.RoomInfo.Remove("world");
        }
        ApplyRecord(record, syncTitle: false);
    }

    private void CompleteCleanup(string path, CancellationToken ct)
    {
        ValidateFile(path);
        var (_, legacyWorld) = ReadLegacyRoom();
        if (legacyWorld is null)
        {
            if (world.RoomInfo.ContainsKey("world")) world.RoomInfo.Remove("world");
            return;
        }
        ct.ThrowIfCancellationRequested();
        var record = ReadRecord();
        lock (world.RoomGate) ApplyRecord(record, syncTitle: false);
        var backup = Path.Combine(world.ChatRoot, "migration", LegacyFileName);
        if (!File.Exists(backup)) AtomicFile.Write(backup, JsonValues.Serialize(legacyWorld));
        RoomLibrary.RemoveLegacyWorld(world.ChatRoot + ".json");
        world.RoomInfo.Remove("world");
    }

    private void ApplyRecord(JsonObject record, bool syncTitle)
    {
        world.SetWorldState(ToState(record));
        world.SetWorldBaseline(record);
        if (!syncTitle) return;
        world.RoomInfo["name"] = record.GetString("title");
        world.RoomInfo["title_source"] = record.GetString("title_source");
    }

    private static bool SameField(JsonObject first, JsonObject second, string key)
    {
        var hasFirst = first.TryGetPropertyValue(key, out var firstValue);
        var hasSecond = second.TryGetPropertyValue(key, out var secondValue);
        return hasFirst == hasSecond && JsonNode.DeepEquals(firstValue, secondValue);
    }

    private static bool SameState(JsonObject first, JsonObject second)
    {
        foreach (var key in first.Select(pair => pair.Key).Concat(second.Select(pair => pair.Key)).Distinct(StringComparer.Ordinal))
            if (!SameField(first, second, key)) return false;
        return true;
    }

    private static JsonObject MergeState(JsonObject baseline, JsonObject requested, JsonObject current, string conflict)
    {
        var merged = (JsonObject)current.DeepClone();
        foreach (var key in baseline.Select(pair => pair.Key).Concat(requested.Select(pair => pair.Key)).Distinct(StringComparer.Ordinal))
        {
            if (SameField(baseline, requested, key)) continue;
            if (!SameField(baseline, current, key) && !SameField(current, requested, key))
                throw new InvalidOperationException(conflict);
            if (requested.TryGetPropertyValue(key, out var value)) merged[key] = value?.DeepClone();
            else merged.Remove(key);
        }
        return merged;
    }

    private static (string Title, string Source) MergeTitle(string baselineTitle, string baselineSource,
        JsonObject current, string requestedTitle, string requestedSource, string conflict)
    {
        var currentTitle = current.GetString("title");
        var currentSource = current.GetString("title_source");
        var local = requestedTitle != baselineTitle || requestedSource != baselineSource;
        if (!local) return (currentTitle, currentSource);
        if ((currentTitle != baselineTitle || currentSource != baselineSource) &&
            (currentTitle != requestedTitle || currentSource != requestedSource))
            throw new InvalidOperationException(conflict);
        return (requestedTitle, requestedSource);
    }

    private (bool Changed, JsonObject Record) WriteHost(Func<JsonObject, JsonObject?> desired, bool publish)
    {
        using var db = new LibraryDb(FilePath, true);
        db.ConfigurePolicy(WorldPolicy, HostRole);
        if (publish)
            db.ObserveCommits(revision =>
            {
                LibraryChanges.Publish(ObservationPath(world.ChatRoot), revision);
                world.UpgradePlugins?.WakeLocalFlows(world.PresetId);
            });
        db.Begin([Store], "readwrite");
        try
        {
            var current = db.Get(Store, Key) as JsonObject ?? throw new InvalidDataException("Missing world root record.");
            ValidateRecord(current);
            var next = desired(current);
            if (next is null || JsonNode.DeepEquals(current, next))
            {
                db.Abort();
                return (false, current);
            }
            ValidateRecord(next);
            db.Put(Store, Key, next);
            db.Commit();
            return (true, next);
        }
        catch
        {
            db.Abort();
            throw;
        }
    }

    internal void CommitState(JsonObject requestedState, bool publish = true)
    {
        var existingBaseline = world.WorldBaseline;
        var legacy = existingBaseline is null ? world.LegacyWorldBaseline : null;
        EnsureMigrated();
        lock (world.RoomGate)
        {
            var title = ConversationTitle.Name(world.RoomInfo);
            var source = world.RoomInfo.GetString("title_source");
            var baseline = existingBaseline ?? (legacy is null ? world.WorldBaseline : null);
            var requested = (JsonObject)requestedState.DeepClone();
            if (File.Exists(RoomFacts.Location(world.ChatRoot))) requested.Remove("canon");
            var (_, record) = WriteHost(current =>
            {
                if (baseline is null && legacy is not null)
                {
                    var legacyMerged = MergeState(legacy, requested, ToState(current),
                        "The world changed. Refresh and try again.");
                    var legacyTitle = MergeTitle(world.LegacyWorldTitle, world.LegacyWorldSource,
                        current, title, source, "The room title changed. Refresh and try again.");
                    return BuildRecord(world, legacyMerged, legacyTitle.Title, legacyTitle.Source);
                }
                var baseRecord = baseline ?? current;
                var merged = MergeState(ToState(baseRecord), requested, ToState(current),
                    "The world changed. Refresh and try again.");
                var mergedTitle = MergeTitle(baseRecord.GetString("title"), baseRecord.GetString("title_source"),
                    current, title, source, "The room title changed. Refresh and try again.");
                return BuildRecord(world, merged, mergedTitle.Title, mergedTitle.Source);
            }, publish);
            ApplyRecord(record, syncTitle: true);
        }
    }

    internal JsonObject WriteState(JsonObject state, bool publish = true)
    {
        CommitState(state, publish);
        return (JsonObject)world.State.DeepClone();
    }

    internal bool SyncFromWorkspace(bool publish = true)
    {
        if (!File.Exists(FilePath)) return false;
        lock (world.RoomGate)
        {
            var baseline = world.WorldBaseline;
            var title = ConversationTitle.Name(world.RoomInfo);
            var source = world.RoomInfo.GetString("title_source");
            if (baseline is not null)
            {
                var baselineState = ToState(baseline);
                var stateChanged = !SameState(baselineState, world.State);
                var titleChanged = title != baseline.GetString("title") || source != baseline.GetString("title_source");
                if (!stateChanged && !titleChanged)
                {
                    if (WorldCalendar.Mode(world.Config) == baseline.GetString("date_mode"))
                    {
                        var current = ReadRecord();
                        if (!JsonNode.DeepEquals(current, baseline)) ApplyRecord(current, syncTitle: true);
                        return false;
                    }
                    var (configChanged, configRecord) = WriteHost(current =>
                    {
                        var visible = ToState(current);
                        return BuildRecord(world, visible, current.GetString("title"), current.GetString("title_source"));
                    }, publish);
                    ApplyRecord(configRecord, syncTitle: true);
                    return configChanged;
                }
            }
            else if (world.LegacyWorldBaseline is { } legacy)
            {
                // Another Workspace migrated the room after this legacy snapshot
                // was opened. Merge against the last persisted legacy state rather
                // than treating the current record as this caller's baseline.
                var stateChanged = !SameState(legacy, world.State);
                var titleChanged = title != world.LegacyWorldTitle || source != world.LegacyWorldSource;
                if (!stateChanged && !titleChanged)
                {
                    var current = ReadRecord();
                    if (WorldCalendar.Mode(world.Config) == current.GetString("date_mode"))
                    {
                        ApplyRecord(current, syncTitle: true);
                        return false;
                    }
                    var (configChanged, configRecord) = WriteHost(current =>
                        BuildRecord(world, ToState(current), current.GetString("title"), current.GetString("title_source")), publish);
                    ApplyRecord(configRecord, syncTitle: true);
                    return configChanged;
                }
                var (mergedChanged, mergedRecord) = WriteHost(current =>
                {
                    var merged = MergeState(legacy, world.State, ToState(current),
                        "The world changed. Refresh and try again.");
                    var mergedTitle = MergeTitle(world.LegacyWorldTitle, world.LegacyWorldSource,
                        current, title, source, "The room title changed. Refresh and try again.");
                    return BuildRecord(world, merged, mergedTitle.Title, mergedTitle.Source);
                }, publish);
                ApplyRecord(mergedRecord, syncTitle: true);
                return mergedChanged;
            }
            var (changed, record) = WriteHost(current =>
            {
                var baseRecord = baseline ?? current;
                var requested = world.State;
                var merged = MergeState(ToState(baseRecord), requested, ToState(current),
                    "The world changed. Refresh and try again.");
                var mergedTitle = MergeTitle(baseRecord.GetString("title"), baseRecord.GetString("title_source"),
                    current, title, source, "The room title changed. Refresh and try again.");
                return BuildRecord(world, merged, mergedTitle.Title, mergedTitle.Source);
            }, publish);
            ApplyRecord(record, syncTitle: true);
            return changed;
        }
    }

    internal bool WriteTitle(string title, string source, bool publish = true)
    {
        EnsureMigrated();
        lock (world.RoomGate)
        {
            var (changed, record) = WriteHost(current =>
            {
                var next = (JsonObject)current.DeepClone();
                next["title"] = title;
                next["title_source"] = source;
                next["replace_manual"] = false;
                return next;
            }, publish);
            ApplyRecord(record, syncTitle: true);
            return changed;
        }
    }

    internal static void ObserveAgentCommits(LibraryDb db, Workspace world, WorldTitleRules? title)
    {
        db.ObserveCommits(revision =>
        {
            var path = Location(world.ChatRoot);
            LibraryChanges.Publish(ObservationPath(world.ChatRoot), revision);
            world.UpgradePlugins?.WakeLocalFlows(world.PresetId);
            string committedTitle;
            string committedSource;
            var titleChanged = false;
            lock (world.RoomGate)
            {
                var record = ReadRecordFile(path);
                ValidateRecord(record);
                var previousTitle = ConversationTitle.Name(world.RoomInfo);
                var previousSource = world.RoomInfo.GetString("title_source");
                committedTitle = record.GetString("title");
                committedSource = record.GetString("title_source");
                titleChanged = committedTitle != previousTitle || committedSource != previousSource;
                world.SetWorldState(ToState(record));
                world.SetWorldBaseline(record);
            }
            if (title is not null && titleChanged)
                _ = title.Update(committedTitle, true, CancellationToken.None).GetAwaiter().GetResult();
        });
    }
}
