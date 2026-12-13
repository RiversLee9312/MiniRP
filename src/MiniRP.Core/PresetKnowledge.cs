using System.Text;
using System.Text.Json.Nodes;

namespace MiniRP.Core;

internal sealed class PresetKnowledge(string root, string preset)
{
    internal const string Prefix = "minirp://assets/minirp.knowledge/";
    internal const string Folder = "library";
    private const int MaxText = 65536;
    private const int MaxTitle = 160;
    private const int MaxCategory = 80;
    private const int InlineLimit = 4000;
    internal const int MaxFileBytes = 6 * (MaxText + MaxTitle + MaxCategory) + 1024;
    private static readonly object Writes = new();

    internal string Library => Prefix + WorkspaceIds.Require(preset);
    private string DirectoryPath => Path.Combine(SessionFiles.PresetDirectory(root, WorkspaceIds.Require(preset)), Folder);

    internal sealed record Entry(string Url, string Title, string Category, string Body);

    internal static bool IsEntryFile(string file) => file.EndsWith(".json", StringComparison.Ordinal) && WorkspaceIds.IsValid(file[..^5]);

    private const string Store = "entries";
    internal string LibraryPath => Path.Combine(DirectoryPath, "knowledge.library");

    // Only the completed, verified image marks the switch. Retained JSON is never
    // read again, even if the last entry in the new library has been deleted.
    private void EnsureMigrated(CancellationToken token)
    {
        WorkspaceTransfer.EnsureUnlinked(LibraryPath, root);
        if (File.Exists(LibraryPath)) return;
        lock (Writes)
        {
            if (File.Exists(LibraryPath)) return;
            Directory.CreateDirectory(DirectoryPath);
            var staging = LibraryPath + "." + JsonValues.NewId();
            try
            {
                var legacy = Directory.EnumerateFiles(DirectoryPath, "*.json")
                    .Where(path => IsEntryFile(Path.GetFileName(path))).ToArray();
                using (var db = new LibraryDb(staging, true))
                {
                    db.Begin([], "versionchange", 1);
                    db.CreateStore(Store, new());
                    foreach (var path in legacy)
                    {
                        token.ThrowIfCancellationRequested();
                        WorkspaceTransfer.EnsureUnlinked(path, root);
                        db.Put(Store, Path.GetFileNameWithoutExtension(path), LegacyRecord(path), add: true);
                    }
                    db.Commit();
                }
                using (var check = new LibraryDb(staging, false))
                {
                    check.Begin([Store], "readonly");
                    foreach (var path in legacy)
                    {
                        token.ThrowIfCancellationRequested();
                        if (!JsonNode.DeepEquals(check.Get(Store, Path.GetFileNameWithoutExtension(path)), LegacyRecord(path)))
                            throw new InvalidDataException("Knowledge migration verification failed.");
                    }
                    check.Commit();
                }
                token.ThrowIfCancellationRequested();
                File.Move(staging, LibraryPath);
            }
            finally { File.Delete(staging); }
        }
    }

    private LibraryDb Begin(bool write, CancellationToken token = default)
    {
        EnsureMigrated(token);
        var db = new LibraryDb(LibraryPath, write);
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
            var page = db.Scan(Store, options);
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
        lock (Writes)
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

    internal JsonObject Write(JsonObject args)
    {
        var target = args.GetString("asset_url");
        var id = target.Length == 0 ? WorkspaceIds.New() : Id(target);
        lock (Writes)
        {
            using var db = Begin(true);
            var existing = target.Length == 0 ? null : ToEntry(id, db.Get(Store, id));
            var title = args.GetString("title", existing?.Title ?? "").Trim();
            var category = args.GetString("category", existing?.Category ?? "").Trim();
            if (category.Length == 0) throw new ArgumentException("Choose a category for this knowledge entry.");
            var record = new JsonObject { ["title"] = title, ["category"] = category, ["body"] = args.GetString("body").Trim() };
            Validate(record);
            db.Put(Store, id, record, add: target.Length == 0);
            db.Commit();
            return new() { ["title"] = title, ["category"] = category, ["asset_url"] = Url(id), ["library"] = Library };
        }
    }

    internal JsonObject Read(JsonObject args)
    {
        var url = args.GetString("asset_url");
        var id = Id(url);
        using var db = Begin(false);
        var entry = ToEntry(id, db.Get(Store, id));
        return ReadResult(entry, Library);
    }

    internal static JsonObject ReadResult(Entry entry, string library)
    {
        var result = new JsonObject { ["title"] = entry.Title, ["category"] = entry.Category, ["asset_url"] = entry.Url, ["library"] = library };
        if (entry.Body.Length <= InlineLimit) result["text"] = entry.Body;
        else
        {
            result["text_in_asset"] = true;
            result["characters"] = entry.Body.Length;
            result["instructions"] = "Activate the assets skill and use grep with this Asset URL. Search for the section you need, or use pattern ^ and next_line to read consecutive lines.";
        }
        return result;
    }

    internal JsonObject Delete(string url)
    {
        var id = Id(url);
        lock (Writes)
        {
            using var db = Begin(true);
            if (db.Get(Store, id) is null) throw new FileNotFoundException("The knowledge entry is unavailable.");
            db.Delete(Store, id);
            db.Commit();
        }
        return new() { ["deleted"] = true };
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
        return new(Url(id), record.GetString("title"), record.GetString("category", "General"), record.GetString("body"));
    }

    internal static PluginRuntime.AssetContent TextAsset(string text, string name)
    {
        var bytes = Encoding.UTF8.GetBytes(text);
        return new("text/markdown", bytes.Length, token => PluginRuntime.ReadBytes(bytes, token), Name: name);
    }
}
