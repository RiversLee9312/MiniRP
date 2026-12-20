using System.Text;
using System.Text.Json.Nodes;

namespace MiniRP.Core;

internal sealed class RoomFacts(Workspace world)
{
    internal const string Key = "world-facts";
    internal const string Library = PresetKnowledge.Prefix + Key;
    internal const string FileName = "facts.library";
    internal const string LegacyFileName = "facts-canon.json";
    internal const string Store = "facts";
    private const string EntryPrefix = Library + ".";
    private const string DefaultCategory = "World facts";
    private static readonly Lock Migration = new();
    internal static string Location(string roomRoot) => Path.Combine(roomRoot, FileName);
    internal string LibraryPath => Location(world.ChatRoot);

    internal static bool CanAccess(Workspace room, string role, bool write = false) =>
        PluginRuntime.CanUseCoreLibrary(Key, role, write) && (write ? role == "env" :
            role is "env" or "search" || !room.AgenticSearch && role is ("chat" or "copilot"));

    internal static bool IsUrl(string url) => url == Library || url.StartsWith(EntryPrefix, StringComparison.Ordinal);

    internal void EnsureMigrated(CancellationToken ct = default)
    {
        WorkspaceTransfer.EnsureUnlinked(LibraryPath, world.Root);
        if (File.Exists(LibraryPath)) return;
        lock (world.RoomGate)
        lock (Migration)
        {
            if (File.Exists(LibraryPath)) return;
            ct.ThrowIfCancellationRequested();
            Directory.CreateDirectory(world.ChatRoot);
            var staging = LibraryPath + "." + WorkspaceIds.New();
            try
            {
                var legacy = LegacyEntries(world.State.GetArray("canon")).ToArray();
                var feed = File.Exists(world.ChatRoot + ".library")
                    ? RoomLibrary.ReadChanges(world.ChatRoot, RoomLibraryView.Facts) : null;
                using (var writer = new LibraryDb(staging, true))
                {
                    writer.Begin([], "versionchange", 1);
                    writer.CreateStore(Store, new());
                    foreach (var (id, record) in legacy)
                    {
                        ct.ThrowIfCancellationRequested();
                        writer.Put(Store, id, record, add: true);
                    }
                    writer.Commit();
                    writer.ObserveCommits(_ => { }, feed is { Epoch.Length: > 0 } ? feed : null);
                }
                using (var verify = new LibraryDb(staging, false))
                {
                    verify.Begin([Store], "readonly");
                    foreach (var (id, record) in legacy)
                    {
                        ct.ThrowIfCancellationRequested();
                        if (!JsonNode.DeepEquals(record, verify.Get(Store, id)))
                            throw new InvalidDataException("Facts migration verification failed.");
                    }
                    verify.Commit();
                }
                ct.ThrowIfCancellationRequested();
                if (world.State["canon"] is JsonArray original)
                {
                    var backup = Path.Combine(world.ChatRoot, "migration", LegacyFileName);
                    if (!File.Exists(backup)) AtomicFile.Write(backup, JsonValues.Serialize(original));
                }
                File.Move(staging, LibraryPath);
                world.State.Remove("canon");
            }
            finally { File.Delete(staging); }
        }
    }

    internal void Capture(string versionPath)
    {
        EnsureMigrated();
        var snapshot = versionPath + ".tmp";
        try
        {
            using (var database = MemoryDb.ReadOnly(LibraryPath)) database.Snapshot(snapshot);
            using var input = File.OpenRead(snapshot);
            VersionBlocks.Save(versionPath, input);
        }
        finally { File.Delete(snapshot); }
    }

    internal void ObserveLibrary(LibraryDb db)
    {
        var preset = world.PresetId;
        var observation = RoomLibrary.Observation(world.ChatRoot, RoomLibraryView.Facts);
        db.ObserveCommits(revision =>
        {
            LibraryChanges.Publish(observation, revision);
            world.UpgradePlugins?.WakeLocalFlows(preset);
        });
    }

    internal IEnumerable<PresetKnowledge.Entry> Entries(CancellationToken ct = default)
    {
        EnsureMigrated(ct);
        return Records(LibraryPath, ct).Select(pair => ToEntry(pair.Id, pair.Record));
    }

    internal static IEnumerable<(string Id, JsonObject Record)> Records(string path, CancellationToken ct)
    {
        using var db = new LibraryDb(path, false);
        var stores = db.Schema().GetObject("stores");
        if (stores.Count != 1 || !stores.ContainsKey(Store))
            throw new InvalidDataException("Invalid facts Library schema.");
        if (db.ReadObservation() is null)
            throw new InvalidDataException("Missing facts Library observation journal.");
        db.Begin([Store], "readonly");
        var options = new JsonObject { ["limit"] = 128, ["lowerOpen"] = true };
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            var rows = db.Scan(Store, options, ct: ct);
            foreach (var row in rows)
            {
                var id = WorkspaceIds.Require(row.GetString("primaryKey"));
                var record = row.GetObject("value");
                if (record["title"] is not JsonValue title || !title.TryGetValue<string>(out _) ||
                    record["category"] is not JsonValue category || !category.TryGetValue<string>(out _) ||
                    record["body"] is not JsonValue body || !body.TryGetValue<string>(out _))
                    throw new InvalidDataException("Invalid facts Library record.");
                yield return (id, record);
                options["lower"] = id;
            }
            if (rows.Count < 128) break;
        }
        db.Commit();
    }

    internal static bool Matches(string first, string second, CancellationToken ct) =>
        Records(first, ct).SequenceEqual(Records(second, ct), new RecordComparer());

    private sealed class RecordComparer : IEqualityComparer<(string Id, JsonObject Record)>
    {
        public bool Equals((string Id, JsonObject Record) x, (string Id, JsonObject Record) y) =>
            x.Id == y.Id && JsonNode.DeepEquals(x.Record, y.Record);
        public int GetHashCode((string Id, JsonObject Record) value) => StringComparer.Ordinal.GetHashCode(value.Id);
    }

    private static PresetKnowledge.Entry ToEntry(string id, JsonObject record) => new(EntryPrefix + id,
        record.GetString("title"), record.GetString("category", DefaultCategory), record.GetString("body"));

    internal static JsonObject Normalize(JsonObject record)
    {
        PresetKnowledge.Validate(record);
        return new() { ["title"] = record.GetString("title").Trim(),
            ["category"] = record.GetString("category", DefaultCategory).Trim(), ["body"] = record.GetString("body").Trim() };
    }

    private static IEnumerable<(string Id, JsonObject Record)> LegacyEntries(JsonArray facts)
    {
        var occurrences = new Dictionary<string, int>(StringComparer.Ordinal);
        var existing = facts.Select(node => node.GetString("id")).Where(WorkspaceIds.IsValid).ToHashSet(StringComparer.Ordinal);
        var assigned = new HashSet<string>(StringComparer.Ordinal);
        foreach (var node in facts)
        {
            var body = Body(node);
            var occurrence = occurrences.GetValueOrDefault(body);
            occurrences[body] = occurrence + 1;
            var id = node.GetString("id");
            if (!WorkspaceIds.IsValid(id) || !assigned.Add(id))
            {
                id = LegacyId(body, occurrence);
                while (existing.Contains(id) || !assigned.Add(id)) id = LegacyId(body, ++occurrence);
            }
            var title = node.GetString("title");
            if (title.Length == 0)
            {
                title = body.Split('\n', 2)[0].Trim();
                if (title.Length > 120) title = title[..(char.IsHighSurrogate(title[119]) ? 119 : 120)] + "…";
                if (title.Length == 0) title = DefaultCategory;
            }
            var record = new JsonObject { ["title"] = title, ["category"] = node.GetString("category", DefaultCategory), ["body"] = body };
            // Older canon records were not subject to the limits for new writes.
            // Preserve their contents and allow the environment agent to edit them.
            yield return (id, record);
        }
    }

    internal bool Contains(string url) => url == Library || ReadEntry(url) is not null;

    internal PluginRuntime.AssetContent Open(string url)
    {
        if (url == Library)
        {
            var contents = string.Join('\n', Entries().Select(entry => $"- {entry.Title}: {entry.Url}"));
            return PresetKnowledge.TextAsset("# World facts\n\n" + contents, "world-facts.md");
        }
        var fact = Entry(url);
        return PresetKnowledge.TextAsset(fact.Body, fact.Title + ".md");
    }

    private PresetKnowledge.Entry Entry(string url) => ReadEntry(url)
        ?? throw new FileNotFoundException("This world fact is unavailable in the current room.");

    private PresetKnowledge.Entry? ReadEntry(string url)
    {
        if (!url.StartsWith(EntryPrefix, StringComparison.Ordinal) || !WorkspaceIds.IsValid(url[EntryPrefix.Length..])) return null;
        EnsureMigrated();
        var id = url[EntryPrefix.Length..];
        using var db = new LibraryDb(LibraryPath, false);
        db.Begin([Store], "readonly");
        var record = db.Get(Store, id) as JsonObject;
        db.Commit();
        return record is null ? null : ToEntry(id, record);
    }

    private static string Body(JsonNode? fact) => fact is JsonObject ? fact.GetString("body") : JsonValues.GetText(fact);

    private static string LegacyId(string fact, int occurrence)
    {
        var bytes = Encoding.UTF8.GetBytes(fact + "\0" + occurrence.ToString(System.Globalization.CultureInfo.InvariantCulture));
        var hash = ContentHash.Compute(bytes);
        return new Guid(hash.AsSpan(0, 16)).ToString("D");
    }
}
