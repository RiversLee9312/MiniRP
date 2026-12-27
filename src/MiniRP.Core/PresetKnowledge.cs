using System.Text;
using System.Text.Json.Nodes;

namespace MiniRP.Core;

// The preset seed is a managed knowledge Library. New rooms copy a frozen
// snapshot of its readable entries; legacy JSON entry files remain in place
// and are only read before the verified Library image is published.
internal sealed class PresetKnowledge(string root, string preset, Action? wakeFlows = null)
{
    internal const string Prefix = "minirp://assets/minirp.knowledge/";
    internal const string Folder = "library";
    private const int MaxText = KnowledgeLibrary.MaxText;
    private const int MaxTitle = KnowledgeLibrary.MaxTitle;
    private const int MaxCategory = KnowledgeLibrary.MaxCategory;
    internal const int MaxFileBytes = 6 * (MaxText + MaxTitle + MaxCategory) + 1024;
    private static readonly Lock[] Writes = Enumerable.Range(0, 64).Select(_ => new Lock()).ToArray();

    internal const string FileName = KnowledgeLibrary.FileName;
    internal static LibraryPolicy Policy => KnowledgeLibrary.PresetPolicy;
    internal string Library => KnowledgeLibrary.LibraryUrl(preset);
    private string DirectoryPath => Path.Combine(SessionFiles.PresetDirectory(root, WorkspaceIds.Require(preset)), Folder);

    internal sealed record Entry(string Url, string Title, string Category, string Body);

    internal static bool IsEntryFile(string file) => file.EndsWith(".json", StringComparison.Ordinal) && WorkspaceIds.IsValid(file[..^5]);

    private const string Store = KnowledgeLibrary.Store;
    internal string LibraryPath => Path.Combine(DirectoryPath, KnowledgeLibrary.FileName);

    // Only the completed, verified image marks the switch. Retained JSON is never
    // read again, even if the last entry in the new library has been deleted.
    internal void EnsureMigrated(CancellationToken token)
    {
        WorkspaceTransfer.EnsureUnlinked(LibraryPath, root);
        if (File.Exists(LibraryPath))
        {
            KnowledgeLibrary.ValidatePresetFile(LibraryPath);
            return;
        }
        var gate = Writes[(uint)StringComparer.OrdinalIgnoreCase.GetHashCode(Path.GetFullPath(LibraryPath)) % Writes.Length];
        lock (gate)
        {
            if (File.Exists(LibraryPath))
            {
                KnowledgeLibrary.ValidatePresetFile(LibraryPath);
                return;
            }
            Directory.CreateDirectory(DirectoryPath);
            var staging = LibraryPath + "." + JsonValues.NewId();
            try
            {
                var legacy = Directory.EnumerateFiles(DirectoryPath, "*.json")
                    .Where(path => IsEntryFile(Path.GetFileName(path)))
                    .OrderBy(path => path, StringComparer.Ordinal)
                    .ToArray();
                var entries = new List<(string Id, JsonObject Record)>(legacy.Length);
                foreach (var path in legacy)
                {
                    token.ThrowIfCancellationRequested();
                    WorkspaceTransfer.EnsureUnlinked(path, root);
                    entries.Add((Path.GetFileNameWithoutExtension(path), LegacyRecord(path)));
                }
                using (var created = new LibraryDb(staging, true))
                {
                    created.Begin([], "versionchange", 1);
                    created.CreateStore(Store, new());
                    created.Commit();
                }
                using (var db = new LibraryDb(staging, true))
                {
                    db.ConfigurePolicy(KnowledgeLibrary.PresetPolicy, KnowledgeLibrary.HostRole);
                    db.Begin([Store], "readwrite");
                    foreach (var (id, record) in entries)
                    {
                        token.ThrowIfCancellationRequested();
                        db.Put(Store, id, record, add: true);
                    }
                    db.Commit();
                    db.ObserveCommits(_ => { });
                }
                var stored = KnowledgeLibrary.ReadRecordsFile(staging, token);
                if (stored.Count != entries.Count ||
                    entries.Any(entry => !stored.Any(pair => pair.Id == entry.Id &&
                        JsonNode.DeepEquals(pair.Record, entry.Record))))
                    throw new InvalidDataException("Knowledge migration verification failed.");
                token.ThrowIfCancellationRequested();
                File.Move(staging, LibraryPath);
            }
            finally { File.Delete(staging); }
        }
    }

    internal void Capture(string versionPath)
    {
        EnsureMigrated(default);
        if (!File.Exists(LibraryPath)) return;
        var snapshot = versionPath + ".tmp";
        try
        {
            using (var database = MemoryDb.ReadOnly(LibraryPath)) database.Snapshot(snapshot);
            using var input = File.OpenRead(snapshot);
            VersionBlocks.Save(versionPath, input);
        }
        finally { File.Delete(snapshot); }
    }

    internal LibraryDb OpenLibrary(bool write, CancellationToken token = default)
    {
        EnsureMigrated(token);
        var db = new LibraryDb(LibraryPath, write);
        try
        {
            db.ConfigurePolicy(KnowledgeLibrary.PresetPolicy, KnowledgeLibrary.HostRole);
            if (write) ObserveLibrary(db);
            return db;
        }
        catch { db.Dispose(); throw; }
    }

    internal void ObserveLibrary(LibraryDb db) => db.ObserveCommits(revision =>
    {
        LibraryChanges.Publish(LibraryPath, revision);
        wakeFlows?.Invoke();
    });

    internal LibraryChangeFeed ReadObservation()
    {
        EnsureMigrated(default);
        using (var reader = new LibraryDb(LibraryPath, false))
            if (reader.ReadObservation() is { } saved) return saved;
        using var writer = OpenLibrary(true);
        return writer.ReadObservation() ?? throw new InvalidDataException("Missing knowledge observation journal.");
    }

    private LibraryDb Begin(bool write, CancellationToken token = default)
    {
        var db = OpenLibrary(write, token);
        try
        {
            db.Begin([Store], write ? "readwrite" : "readonly");
            return db;
        }
        catch { db.Dispose(); throw; }
    }

    internal IEnumerable<(string Id, JsonObject Record)> Records(CancellationToken token, string query = "")
    {
        if (!Directory.Exists(DirectoryPath)) yield break;
        using var db = Begin(false, token);
        var options = new JsonObject { ["limit"] = 64, ["lowerOpen"] = true, ["query"] = query };
        while (true)
        {
            token.ThrowIfCancellationRequested();
            var page = db.Scan(Store, options, ct: token);
            foreach (var row in page)
            {
                token.ThrowIfCancellationRequested();
                var id = WorkspaceIds.Require(row.GetString("primaryKey"));
                var record = row.GetObject("value");
                Validate(record);
                yield return (id, record);
                options["lower"] = id;
            }
            if (page.Count < 64) break;
        }
        db.Commit();
    }

    internal static List<(string Id, JsonObject Record)> SnapshotEntries(string root, string preset,
        CancellationToken token, Action? wakeFlows = null)
    {
        var knowledge = new PresetKnowledge(root, preset, wakeFlows);
        if (!Directory.Exists(knowledge.DirectoryPath)) return [];
        knowledge.EnsureMigrated(token);
        var result = new List<(string Id, JsonObject Record)>();
        foreach (var (id, record) in KnowledgeLibrary.ReadRecordsFile(knowledge.LibraryPath, token, requireObservation: false))
        {
            token.ThrowIfCancellationRequested();
            result.Add((id, new JsonObject
            {
                ["title"] = record.GetString("title"),
                ["category"] = record.GetString("category", KnowledgeLibrary.GeneralCategory),
                ["body"] = record.GetString("body")
            }));
        }
        return result;
    }

    internal IEnumerable<Entry> Entries(CancellationToken token, string query = "") =>
        Records(token, query).Select(pair => ToEntry(pair.Id, pair.Record));

    internal static void Validate(JsonObject record)
    {
        var title = record.GetString("title").Trim();
        var body = record.GetString("body").Trim();
        if (title.Length is 0 or > MaxTitle || body.Length is 0 or > MaxText)
            throw new ArgumentException($"Use a title of up to {MaxTitle} characters and an entry body of up to {MaxText} characters.");
        if (record.GetString("category").Trim() is { } category && (category.Length > MaxCategory || category.Any(char.IsControl)))
            throw new ArgumentException($"Use a one-line category of up to {MaxCategory} characters.");
    }

    // Archive JSON is a transport format. A retained migration file may be
    // stale or deleted in the live Library and must never decide a conflict.
    internal bool Import(IReadOnlyDictionary<string, string> entries, CancellationToken ct)
    {
        if (entries.Count == 0) return false;
        lock (Writes[(uint)StringComparer.OrdinalIgnoreCase.GetHashCode(Path.GetFullPath(LibraryPath)) % Writes.Length])
        {
            using var db = Begin(true, ct);
            var changed = false;
            foreach (var (id, path) in entries)
            {
                ct.ThrowIfCancellationRequested();
                WorkspaceIds.Require(id);
                var record = LegacyRecord(path);
                if (db.Get(Store, id) is { } existing)
                {
                    if (!JsonNode.DeepEquals(existing, record))
                        throw new InvalidOperationException("The archive conflicts with existing saved data.");
                    continue;
                }
                db.Put(Store, id, record, add: true);
                changed = true;
            }
            ct.ThrowIfCancellationRequested();
            db.Commit();
            return changed;
        }
    }

    internal PluginRuntime.AssetContent Open(string url, CancellationToken token = default)
    {
        if (url == Library)
        {
            var groups = Entries(token).GroupBy(entry => entry.Category, StringComparer.OrdinalIgnoreCase)
                .OrderBy(group => group.Key, StringComparer.OrdinalIgnoreCase);
            var index = "# Preset knowledge\n\n" + string.Join("\n\n", groups.Select(group => $"## {group.Key}\n\n" +
                string.Join('\n', group.OrderBy(entry => entry.Title, StringComparer.OrdinalIgnoreCase).Select(entry => $"- {entry.Title}: {entry.Url}"))));
            return TextAsset(index, "preset-knowledge.md");
        }
        var id = Id(url);
        using var db = Begin(false);
        var entry = ToEntry(id, db.Get(Store, id));
        return TextAsset($"# {entry.Title}\n\n{entry.Body}", id + ".md");
    }

    internal bool CanReference(string url) => WorkspaceIds.IsValid(preset) && (url == Library ||
        url.StartsWith(Library + ".", StringComparison.Ordinal) && WorkspaceIds.IsValid(url[(Library.Length + 1)..]) &&
        Contains(Id(url)));

    private bool Contains(string id)
    {
        if (!Directory.Exists(DirectoryPath)) return false;
        using var db = Begin(false);
        return db.Get(Store, id) is not null;
    }

    private string Url(string id) => Library + "." + id;

    private string Id(string url)
    {
        if (!url.StartsWith(Library + ".", StringComparison.Ordinal) || !WorkspaceIds.IsValid(url[(Library.Length + 1)..]))
            throw new UnauthorizedAccessException("Choose a knowledge entry in the current preset.");
        return url[(Library.Length + 1)..];
    }

    private static JsonObject LegacyRecord(string path)
    {
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        if (file.Length > MaxFileBytes) throw new InvalidDataException("The knowledge entry exceeds its size limit.");
        using var reader = new StreamReader(file);
        var record = JsonValues.ParseObject(reader.ReadToEnd());
        Validate(record);
        return record;
    }

    private Entry ToEntry(string id, JsonNode? value)
    {
        if (value is not JsonObject record) throw new FileNotFoundException("The knowledge entry is unavailable.");
        Validate(record);
        return new(Url(id), record.GetString("title"), record.GetString("category", KnowledgeLibrary.GeneralCategory), record.GetString("body"));
    }

    internal static PluginRuntime.AssetContent TextAsset(string text, string name)
    {
        var bytes = Encoding.UTF8.GetBytes(text);
        return new("text/markdown", bytes.Length, token => PluginRuntime.ReadBytes(bytes, token), Name: name);
    }
}
