using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace MiniRP.Core;

// Session notes live in the standard managed LibraryDb store embedded in the
// session's runtime SQLite file. Runtime entries, transcript history and legacy
// jobs remain runtime records; notes/jobs are exposed through the same real
// Library connection so snapshots, branches and workspace transfer carry them
// together with their owner session.
internal static class SessionMemoryLibrary
{
    internal const string NotesStore = "notes";
    internal const string JobsStore = "jobs";
    internal const string AgentRole = "agent";
    internal const string ReaderRole = "reader";
    internal const string HostRole = "host";
    internal const string BackupSuffix = ".before-notes";
    private static readonly object MigrationGate = new();
    private static readonly LibraryPolicy ManagedPolicy = CreatePolicy();

    internal static LibraryPolicy Policy => ManagedPolicy;

    private static JsonObject CreateNotesSchema() => new()
    {
        ["type"] = "object",
        ["additionalProperties"] = false,
        ["required"] = new JsonArray("content"),
        ["properties"] = new JsonObject
        {
            ["content"] = new JsonObject { ["type"] = "string" },
            ["revision"] = new JsonObject { ["type"] = "integer" }
        }
    };

    private static JsonObject CreateJobsSchema() => new()
    {
        ["type"] = "object"
    };

    private static LibraryPolicy CreatePolicy()
    {
        var notesKey = new JsonObject
        {
            ["type"] = "string",
            ["minLength"] = 1,
            ["maxLength"] = 500,
            ["pattern"] = "^(?!_)(?!\\s*\\z)[^\\u0000]{1,500}\\z"
        };
        var jobKey = new JsonObject
        {
            ["type"] = "string",
            ["minLength"] = AgentContainer.JobPrefix.Length + 1,
            ["pattern"] = "^" + System.Text.RegularExpressions.Regex.Escape(AgentContainer.JobPrefix) + "[^\\u0000]+\\z"
        };
        var read = new[] { AgentRole, ReaderRole, HostRole };
        var notesAccess = new LibraryAccessRule(read, [AgentRole, HostRole]);
        var jobsAccess = new LibraryAccessRule(read, [HostRole]);
        var fields = new Dictionary<string, LibraryFieldPolicy>(StringComparer.Ordinal)
        {
            ["content"] = new([AgentRole, ReaderRole, HostRole], [AgentRole, HostRole]),
            ["revision"] = new([AgentRole, ReaderRole, HostRole], [HostRole], hidden: true, ignoreForDelete: true)
        };
        var generations = new[]
        {
            new LibraryFieldGeneration("revision", onChangeOf: "content", increment: 1, onAdd: true,
                roles: [AgentRole, HostRole])
        };
        var notes = new LibraryStorePolicy(CreateNotesSchema(), notesAccess, fields, generations,
            allowClear: false, keySchema: notesKey, forbiddenKeyPrefixes: ["_"]);
        var jobs = new LibraryStorePolicy(CreateJobsSchema(), jobsAccess, allowClear: false, keySchema: jobKey);
        return new LibraryPolicy(new Dictionary<string, LibraryStorePolicy>(StringComparer.Ordinal)
        {
            [NotesStore] = notes,
            [JobsStore] = jobs
        });
    }

    internal static bool IsPublicNoteKey(string key) =>
        key.Length > 0 && key[0] != '_' && key.IndexOf('\0') < 0;

    internal static bool IsActive(MemoryDb owner) =>
        owner.Path == ":memory:"
            ? owner.NotesLibraryPath is not null
            : LibraryDb.HasEmbeddedLibrary(owner);

    private static void ValidateActive(MemoryDb owner)
    {
        if (owner.Path == ":memory:")
        {
            if (owner.NotesLibraryPath is not { } path || !File.Exists(path))
                throw new InvalidDataException("The session notes Library is unavailable.");
            using var check = new LibraryDb(path, false);
            if (!check.Schema().GetObject("stores").ContainsKey(NotesStore) ||
                !check.Schema().GetObject("stores").ContainsKey(JobsStore) || check.ReadObservation() is null)
                throw new InvalidDataException("The session notes Library is damaged.");
            return;
        }
        if (!LibraryDb.HasEmbeddedStore(owner, NotesStore))
            throw new InvalidDataException("The session notes Library is damaged: missing notes store.");
        if (!LibraryDb.HasEmbeddedStore(owner, JobsStore))
            throw new InvalidDataException("The session notes Library is damaged: missing jobs store.");
        if (owner.Query("SELECT name FROM sqlite_schema WHERE name IN ('records','indexes','terms','fulltext','library_observation')").Count != 5)
            throw new InvalidDataException("The session notes Library is damaged: missing Library tables.");
        using var library = new LibraryDb(owner.Path, false);
        var stores = library.Schema().GetObject("stores");
        if (!stores.ContainsKey(NotesStore)) throw new InvalidDataException("The session notes Library is damaged: schema notes missing.");
        if (!stores.ContainsKey(JobsStore)) throw new InvalidDataException("The session notes Library is damaged: schema jobs missing.");
    }

    private static (List<(string Key, JsonObject Value)> Notes, List<(string Key, JsonObject Value)> Jobs,
        JsonArray RawNotes, JsonArray RawJobs) ReadLegacy(MemoryDb owner)
    {
        var notes = new List<(string, JsonObject)>();
        var jobs = new List<(string, JsonObject)>();
        var rawNotes = new JsonArray();
        var rawJobs = new JsonArray();
        foreach (var row in owner.Query("""
            SELECT key,content,revision,updated_at FROM entries WHERE substr(key,1,1)<>'_'
            ORDER BY updated_at ASC, key ASC
            """))
        {
            var key = row["key"];
            var content = row["content"];
            var revisionText = row["revision"];
            if (key.Length == 0 || key[0] == '_' || key.Contains('\0')) continue;
            var revision = int.TryParse(revisionText, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed)
                ? parsed : 1;
            notes.Add((key, new JsonObject { ["content"] = content, ["revision"] = revision }));
            rawNotes.AddNode(new JsonObject
            {
                ["key"] = key, ["content"] = content, ["revision"] = revisionText, ["updated_at"] = row["updated_at"]
            });
        }
        foreach (var row in owner.Query("SELECT key,content,revision,updated_at FROM entries WHERE key GLOB ? ORDER BY key",
            AgentContainer.JobPrefix + "*"))
        {
            var key = row["key"];
            var content = row["content"];
            rawJobs.AddNode(new JsonObject
            {
                ["key"] = key, ["content"] = content, ["revision"] = row["revision"], ["updated_at"] = row["updated_at"]
            });
            if (AgentContainer.ReadShellRecord(content) is { } value)
                jobs.Add((key, value));
        }
        return (notes, jobs, rawNotes, rawJobs);
    }

    private static List<(string Key, JsonObject Value)> ReadLegacyJobs(MemoryDb owner)
    {
        var jobs = new List<(string, JsonObject)>();
        foreach (var row in owner.Query("SELECT key,content FROM entries WHERE key GLOB ? ORDER BY key", AgentContainer.JobPrefix + "*"))
            if (AgentContainer.ReadShellRecord(row["content"]) is { } value)
                jobs.Add((row["key"], value));
        return jobs;
    }

    // Legacy shell jobs are a read-only compatibility view. Refresh the small
    // jobs store from runtime entries when opening the session notes Library,
    // without emitting notes observations or notifications.
    private static void SyncLegacyJobs(MemoryDb owner, string path)
    {
        var desired = ReadLegacyJobs(owner).ToDictionary(item => item.Key, item => item.Value, StringComparer.Ordinal);
        var existing = new Dictionary<string, JsonObject>(StringComparer.Ordinal);
        using (var raw = MemoryDb.ReadOnly(path))
        foreach (var row in raw.Query("SELECT original,value FROM records WHERE store=?", JobsStore))
            if (JsonNode.Parse(row["original"]) is JsonValue keyValue && keyValue.TryGetValue<string>(out var key) &&
                JsonNode.Parse(row["value"]) is JsonObject record)
                existing.Add(key, record);
        if (existing.Count == desired.Count && desired.All(pair =>
                existing.TryGetValue(pair.Key, out var current) && JsonNode.DeepEquals(current, pair.Value))) return;
        using var db = new LibraryDb(path, true);
        db.ConfigurePolicy(Policy, HostRole);
        db.Begin([JobsStore], "readwrite");
        try
        {
            foreach (var (key, value) in desired)
            {
                if (existing.TryGetValue(key, out var current) && JsonNode.DeepEquals(current, value)) continue;
                db.Host(() => db.Put(JobsStore, JsonValue.Create(key), value, current is null));
            }
            foreach (var key in existing.Keys.Where(key => !desired.ContainsKey(key)))
                db.Host(() => db.Delete(JobsStore, key));
            db.Commit();
        }
        catch
        {
            db.Abort();
            throw;
        }
    }

    internal static void Ensure(MemoryDb owner)
    {
        if (!owner.Writable) throw new InvalidOperationException("The session database is read-only.");
        if (owner.Path == ":memory:")
        {
            if (owner.NotesLibraryPath is { } existing)
            {
                if (!File.Exists(existing)) throw new InvalidDataException("The session notes Library is unavailable.");
                ValidateActive(owner);
                SyncLegacyJobs(owner, existing);
                return;
            }
            lock (MigrationGate)
            {
                if (owner.NotesLibraryPath is not null) return;
                var (notes, jobs, _, _) = ReadLegacy(owner);
                var path = Path.Combine(Path.GetTempPath(), "minirp-session-notes-" + WorkspaceIds.New() + ".sqlite");
                CreateStandalone(path, notes, jobs);
                owner.NotesLibraryPath = path;
            }
            return;
        }
        if (LibraryDb.HasEmbeddedLibrary(owner))
        {
            ValidateActive(owner);
            SyncLegacyJobs(owner, owner.Path);
            return;
        }
        lock (MigrationGate)
        {
            if (LibraryDb.HasEmbeddedLibrary(owner))
            {
                ValidateActive(owner);
                return;
            }
            var (notes, jobs, rawNotes, rawJobs) = ReadLegacy(owner);
            if (rawNotes.Count > 0 || rawJobs.Count > 0)
            {
                var backup = owner.Path + BackupSuffix;
                if (!File.Exists(backup))
                {
                    AtomicFile.Write(backup, JsonValues.Serialize(new JsonObject
                    {
                        ["version"] = 1,
                        ["notes"] = rawNotes.DeepClone(),
                        ["jobs"] = rawJobs.DeepClone()
                    }));
                }
            }
            using var connection = new MemoryDb(owner.Path);
            LibraryDb.InitializeEmbedded(connection, NotesStore, notes, JobsStore, jobs);
        }
    }

    private static void CreateStandalone(string path,
        IEnumerable<(string Key, JsonObject Value)> notes, IEnumerable<(string Key, JsonObject Value)> jobs)
    {
        var staging = path + ".tmp";
        try
        {
            using (var created = new LibraryDb(staging, true))
            {
                created.Begin([], "versionchange", 1);
                created.CreateStore(NotesStore, new());
                created.CreateStore(JobsStore, new());
                created.Commit();
            }
            using (var writer = new LibraryDb(staging, true))
            {
                writer.Begin([NotesStore, JobsStore], "readwrite");
                writer.Host(() =>
                {
                    foreach (var (key, value) in notes)
                        writer.Put(NotesStore, JsonValue.Create(key), value, add: true);
                    foreach (var (key, value) in jobs)
                        writer.Put(JobsStore, JsonValue.Create(key), value, add: true);
                });
                writer.Commit();
            }
            using (var observed = new LibraryDb(staging, true)) observed.ObserveCommits(_ => { });
            File.Move(staging, path);
        }
        finally
        {
            File.Delete(staging);
            File.Delete(staging + "-wal");
            File.Delete(staging + "-shm");
        }
    }

    private static string LibraryPath(MemoryDb owner) =>
        owner.Path == ":memory:" ? owner.NotesLibraryPath ?? throw new InvalidDataException("The session notes Library is unavailable.") : owner.Path;

    private static List<Dictionary<string, string>> QueryLibrary(MemoryDb owner, string sql, params object?[] values)
    {
        if (owner.Path != ":memory:") return owner.Query(sql, values);
        using var raw = MemoryDb.ReadOnly(LibraryPath(owner));
        return raw.Query(sql, values);
    }

    internal static (string Key, JsonObject Record, long Id)? ReadHostRecord(MemoryDb owner, string key)
    {
        var row = QueryLibrary(owner, "SELECT id,original,value FROM records WHERE store=? AND original=?",
            NotesStore, JsonValues.Serialize(JsonValue.Create(key))).SingleOrDefault();
        if (row is null) return null;
        var storedKey = JsonNode.Parse(row["original"])!.GetValue<string>();
        if (JsonNode.Parse(row["value"]) is not JsonObject record) return null;
        return (storedKey, record, long.Parse(row["id"], CultureInfo.InvariantCulture));
    }

    internal static List<(string Key, JsonObject Record, long Id)> ReadAllRecords(MemoryDb owner)
    {
        var result = new List<(string, JsonObject, long)>();
        foreach (var row in QueryLibrary(owner, "SELECT id,original,value FROM records WHERE store=? ORDER BY id", NotesStore))
        {
            var key = JsonNode.Parse(row["original"]) is JsonValue value && value.TryGetValue<string>(out var text)
                ? text : throw new InvalidDataException("The session notes Library contains an invalid key.");
            var record = JsonNode.Parse(row["value"]) as JsonObject
                ?? throw new InvalidDataException("The session notes Library contains an invalid record.");
            result.Add((key, record, long.Parse(row["id"], CultureInfo.InvariantCulture)));
        }
        return result;
    }

    internal static string? ReadNoteContent(MemoryDb owner, string key)
    {
        if (!IsActive(owner)) return null;
        ValidateActive(owner);
        return ReadHostRecord(owner, key) is { } row && row.Record["content"] is JsonValue value &&
            value.TryGetValue<string>(out var content) ? content : null;
    }

    internal static JsonObject WriteNote(MemoryDb owner, string key, string content, int? expectedRevision)
    {
        Ensure(owner);
        var path = LibraryPath(owner);
        var companion = owner.Path == ":memory:";
        using var db = new LibraryDb(path, true);
        AttachHooks(db, owner, companion);
        db.ConfigurePolicy(Policy, AgentRole);
        db.Begin([NotesStore], "readwrite");
        try
        {
            var old = db.Host(() => db.Get(NotesStore, key)) as JsonObject;
            var current = old?.GetInt32("revision", 0) ?? 0;
            if ((current > 0 && expectedRevision != current) || (expectedRevision.HasValue && expectedRevision != current))
                throw new InvalidOperationException($"revision conflict: {key}, current={current}");
            if (old is not null && old.GetString("content") == content)
            {
                db.Host(() => db.Put(NotesStore, key, new JsonObject
                {
                    ["content"] = content,
                    ["revision"] = unchecked(current + 1)
                }));
            }
            else
            {
                db.Put(NotesStore, key, new JsonObject { ["content"] = content });
            }
            var saved = db.Host(() => db.Get(NotesStore, key)) as JsonObject
                ?? throw new InvalidDataException("The memory record was not saved.");
            var revision = saved.GetInt32("revision", current + 1);
            db.Commit();
            return new() { ["key"] = key, ["revision"] = revision, ["total_chars"] = content.Length };
        }
        catch
        {
            db.Abort();
            throw;
        }
    }

    internal static JsonObject DeleteNote(MemoryDb owner, string key, int? expectedRevision)
    {
        Ensure(owner);
        var path = LibraryPath(owner);
        var companion = owner.Path == ":memory:";
        using var db = new LibraryDb(path, true);
        AttachHooks(db, owner, companion);
        db.ConfigurePolicy(Policy, AgentRole);
        db.Begin([NotesStore], "readwrite");
        try
        {
            var old = db.Host(() => db.Get(NotesStore, key)) as JsonObject;
            if (old is null || expectedRevision is null || old.GetInt32("revision", 0) != expectedRevision)
                throw new InvalidOperationException("revision conflict");
            db.Delete(NotesStore, key);
            db.Commit();
            return new() { ["deleted"] = true, ["key"] = key };
        }
        catch
        {
            db.Abort();
            throw;
        }
    }

    private static void AttachHooks(LibraryDb db, MemoryDb owner, bool companion)
    {
        var observation = owner.Path == ":memory:" ? null : AgentSessionLibrary.Observation(owner.Path, false);
        if (companion)
        {
            db.ObserveCommits(revision =>
            {
                owner.Atomic(() => AgentHookJournal.QueueSessionLibraryChanges(owner, SessionLibraryView.Memory, revision));
            });
            return;
        }
        db.ObserveCommits(revision =>
        {
            if (observation is not null) LibraryChanges.Publish(observation, revision);
        });
        db.OnCommitting((library, revision) =>
            AgentHookJournal.QueueSessionLibraryChanges(library.Connection, SessionLibraryView.Memory, revision));
    }

    internal static LibraryDb OpenConfigured(MemoryDb owner, bool readOnly)
    {
        if (!readOnly)
        {
            Ensure(owner);
            var path = LibraryPath(owner);
            var db = new LibraryDb(path, true);
            AttachHooks(db, owner, owner.Path == ":memory:");
            db.ConfigurePolicy(Policy, AgentRole);
            return db;
        }
        if (!IsActive(owner)) return LegacyProjection(owner);
        ValidateActive(owner);
        var existing = new LibraryDb(LibraryPath(owner), false);
        existing.ConfigurePolicy(Policy, ReaderRole);
        return existing;
    }

    internal static LibraryDb LegacyProjection(MemoryDb owner)
    {
        var (notes, jobs, _, _) = ReadLegacy(owner);
        var library = new LibraryDb(":memory:", true);
        try
        {
            library.Begin([], "versionchange", 1);
            library.CreateStore(NotesStore, new());
            library.CreateStore(JobsStore, new());
            library.Commit();
            library.Begin([NotesStore, JobsStore], "readwrite");
            library.Host(() =>
            {
                foreach (var (key, value) in notes)
                    library.Put(NotesStore, JsonValue.Create(key), value, add: true);
                foreach (var (key, value) in jobs)
                    library.Put(JobsStore, JsonValue.Create(key), value, add: true);
            });
            library.Commit();
            library.SealReadOnly();
            library.ConfigurePolicy(Policy, ReaderRole);
            return library;
        }
        catch
        {
            library.Dispose();
            throw;
        }
    }

    internal static string[] CheckpointNoteKeys(MemoryDb owner, int limit)
    {
        ValidateActive(owner);
        return ReadAllRecords(owner)
            .Where(row => row.Record["content"] is JsonValue value && value.TryGetValue<string>(out var content) &&
                content.Trim().Length > 0)
            .OrderByDescending(row => row.Id)
            .Select(row => row.Key)
            .Take(limit)
            .ToArray();
    }

    internal static bool HasCheckpointNote(MemoryDb owner, string key)
    {
        ValidateActive(owner);
        return ReadHostRecord(owner, key) is { } row && row.Record["content"] is JsonValue value &&
            value.TryGetValue<string>(out var content) && content.Trim().Length > 0;
    }

    private static string SliceRunes(string text, int start, int count)
    {
        var info = new System.Globalization.StringInfo(text);
        if (start >= info.LengthInTextElements) return "";
        return info.SubstringByTextElements(start, Math.Min(count, info.LengthInTextElements - start));
    }

    internal static JsonObject ListNotes(MemoryDb owner, JsonObject args)
    {
        ValidateActive(owner);
        var limit = Math.Clamp(args.GetInt32("limit", 30), 1, 200);
        var prefix = args.GetString("prefix");
        var after = args.GetString("after");
        var rows = ReadAllRecords(owner)
            .Select(row => (row.Key, row.Record, Content: row.Record.GetString("content", ""),
                Revision: row.Record.GetInt32("revision", 0)))
            .Where(row => row.Key.StartsWith(prefix, StringComparison.Ordinal) &&
                (after.Length == 0 || string.CompareOrdinal(row.Key, after) > 0))
            .OrderBy(row => row.Key, StringComparer.Ordinal)
            .Take(limit + 1)
            .ToArray();
        var entries = new JsonArray();
        foreach (var row in rows.Take(limit))
        {
            entries.AddNode(new JsonObject
            {
                ["key"] = row.Key,
                ["revision"] = row.Revision,
                ["chars"] = new System.Globalization.StringInfo(row.Content).LengthInTextElements,
                ["snippet"] = SliceRunes(row.Content, 0, 220)
            });
        }
        return new() { ["entries"] = entries, ["next_after"] = rows.Length > limit ? rows[limit - 1].Key : null };
    }

    internal static JsonObject ReadNote(MemoryDb owner, string key, JsonObject args)
    {
        ValidateActive(owner);
        var row = ReadHostRecord(owner, key) ?? throw new InvalidOperationException("entry not found");
        var body = row.Record.GetString("content", "");
        var start = Math.Clamp(args.GetInt32("start"), 0, body.Length);
        if (start > 0 && start < body.Length && char.IsLowSurrogate(body[start]) && char.IsHighSurrogate(body[start - 1]))
            start--;
        var end = Math.Min(body.Length, start + Math.Clamp(args.GetInt32("length", 12000), 1, 64000));
        if (end > 0 && end < body.Length && char.IsHighSurrogate(body[end - 1]) && char.IsLowSurrogate(body[end]))
            end++;
        return new()
        {
            ["key"] = key,
            ["revision"] = row.Record.GetInt32("revision", 0),
            ["content"] = body[start..end],
            ["total_chars"] = body.Length,
            ["start"] = start,
            ["next_offset"] = end < body.Length ? end : null
        };
    }

    internal static JsonObject SearchNotes(MemoryDb owner, JsonObject args)
    {
        ValidateActive(owner);
        var limit = Math.Clamp(args.GetInt32("limit", 30), 1, 200);
        var query = args.GetString("query");
        if (query.Length == 0) throw new InvalidOperationException("query required");
        var scope = args.GetString("scope", "all");
        if (scope is not ("all" or "keys" or "content")) throw new InvalidOperationException("invalid scope");
        var prefix = args.GetString("prefix");
        var notesOnly = args.GetBoolean("notes_only");
        var useFts = owner.CanSearchIndex(prefix, notesOnly) && query.EnumerateRunes().Count() >= 3;
        var offset = Math.Max(0, args.GetInt32("offset"));
        var newest = args.GetBoolean("newest_first");
        var filtered = ReadAllRecords(owner)
            .Select(row => (row.Key, row.Record, row.Id, Content: row.Record.GetString("content", ""),
                Revision: row.Record.GetInt32("revision", 0)))
            .Where(row => row.Key.StartsWith(prefix, StringComparison.Ordinal) &&
                (!notesOnly || !row.Key.StartsWith('_')) &&
                scope switch
                {
                    "keys" => row.Key.Contains(query, StringComparison.OrdinalIgnoreCase),
                    "content" => row.Content.Contains(query, StringComparison.OrdinalIgnoreCase),
                    _ => (row.Key + "\n" + row.Content).Contains(query, StringComparison.OrdinalIgnoreCase)
                });
        var matches = (newest
                ? filtered.OrderByDescending(row => row.Id).ThenByDescending(row => row.Key, StringComparer.Ordinal)
                : filtered.OrderBy(row => row.Key, StringComparer.Ordinal))
            .Skip(offset)
            .Take(limit + 1)
            .ToArray();
        var rows = new JsonArray();
        foreach (var row in matches.Take(limit))
        {
            var index = row.Content.IndexOf(query, StringComparison.OrdinalIgnoreCase);
            var snippet = index < 0
                ? SliceRunes(row.Content, 0, 220)
                : SliceRunes(row.Content, Math.Max(0, new System.Globalization.StringInfo(row.Content[..index]).LengthInTextElements - 60), 220);
            rows.AddNode(new JsonObject { ["key"] = row.Key, ["revision"] = row.Revision, ["snippet"] = snippet });
        }
        return new()
        {
            ["matches"] = rows,
            ["next_offset"] = matches.Length > limit ? offset + limit : null,
            ["algorithm"] = useFts ? "fts5_trigram" : "literal_scan"
        };
    }

    internal static void CopySnapshot(MemoryDb owner, string branchPath)
    {
        // The embedded Library tables are copied by SnapshotSession itself.
        // Companion note databases for ephemeral :memory: owners are materialized
        // into the branch so branch views keep the same notes snapshot.
        if (owner.Path != ":memory:" || owner.NotesLibraryPath is not { } source) return;
        var notes = new List<(string, JsonObject)>();
        var jobs = new List<(string, JsonObject)>();
        using (var raw = MemoryDb.ReadOnly(source))
        {
            foreach (var row in raw.Query("SELECT original,value FROM records WHERE store=?", NotesStore))
                if (JsonNode.Parse(row["original"]) is JsonValue key && key.TryGetValue<string>(out var text) &&
                    JsonNode.Parse(row["value"]) is JsonObject record)
                    notes.Add((text, record));
            foreach (var row in raw.Query("SELECT original,value FROM records WHERE store=?", JobsStore))
                if (JsonNode.Parse(row["original"]) is JsonValue key && key.TryGetValue<string>(out var text) &&
                    JsonNode.Parse(row["value"]) is JsonObject record)
                    jobs.Add((text, record));
        }
        using var connection = new MemoryDb(branchPath);
        LibraryDb.InitializeEmbedded(connection, NotesStore, notes, JobsStore, jobs);
    }
}
