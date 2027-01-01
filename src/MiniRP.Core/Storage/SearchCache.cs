using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using MiniRP.Protocol;

namespace MiniRP.Core;

// One managed SQLite Library holds the public search cache for one Room or for
// the preset-wide cache. The host writes cache records in normal LibraryDb
// transactions; Agents and plugins only receive a read-only policy role.
internal sealed partial class SearchCache
{
    internal const string Library = PresetKnowledge.Prefix + "searchCache";
    internal const string LegacyLibrary = PresetKnowledge.Prefix + "research";
    internal const string FileName = "searchCache.library";
    internal const string HostRole = "host";
    internal const string QueriesStore = "queries";
    internal const string PagesStore = "pages";
    internal const string AssetsStore = "assets";
    private const string AssetPrefix = "minirp://assets/minirp.base/research-";
    private static readonly UTF8Encoding Utf8 = ResearchLibrary.Utf8;
    private static readonly Lock[] Creation = Enumerable.Range(0, 64).Select(_ => new Lock()).ToArray();
    private static readonly LibraryPolicy CachePolicy = CreatePolicy();

    private readonly Workspace workspace;
    private readonly bool preset;
    private readonly Func<JsonObject>? legacyState;
    private readonly Action<JsonObject>? persistLegacy;
    private readonly Func<LibraryChangeFeed?>? legacyFeed;
    private readonly string observationPath;
    private readonly Action? wake;

    private SearchCache(Workspace workspace, bool preset, Func<JsonObject>? legacyState,
        Action<JsonObject>? persistLegacy, Func<LibraryChangeFeed?>? legacyFeed, string observationPath, Action? wake)
    {
        this.workspace = workspace;
        this.preset = preset;
        this.legacyState = legacyState;
        this.persistLegacy = persistLegacy;
        this.legacyFeed = legacyFeed;
        this.observationPath = observationPath;
        this.wake = wake;
    }

    internal static SearchCache ForRoom(Workspace workspace, Action? wake = null) => new(workspace, false,
        () => workspace.State,
        _ =>
        {
            if (workspace.ChatId.Length > 0 && File.Exists(workspace.ChatRoot + ".library"))
                workspace.Save(touch: false);
        },
        () => workspace.ChatId.Length == 0 || !File.Exists(workspace.ChatRoot + ".library") ? null
            : RoomLibrary.ReadChanges(workspace.ChatRoot, RoomLibraryView.Research),
        workspace.ChatId.Length == 0 ? "" : RoomLibrary.Observation(workspace.ChatRoot, RoomLibraryView.Research),
        wake ?? (() => workspace.UpgradePlugins?.WakeLocalFlows(workspace.PresetId)));

    internal static SearchCache ForPreset(Workspace workspace, Func<JsonObject> state, Action<JsonObject> persist,
        Func<LibraryChangeFeed?>? feed, string observationPath, Action? wake = null) =>
        new(workspace, true, state, persist, feed, observationPath, wake);

    internal static bool IsLibraryUrl(string url) => url is Library or LegacyLibrary;
    internal static bool IsManagedLibraryUrl(string url) => IsLibraryUrl(url);

    internal static string RoomLocation(string root, string preset, string room) =>
        System.IO.Path.Combine(root, "conversations", WorkspaceIds.Require(preset), WorkspaceIds.Require(room), FileName);

    internal static string PresetLocation(string root, string preset) =>
        System.IO.Path.Combine(SessionFiles.PresetDirectory(root, WorkspaceIds.Require(preset)), FileName);

    internal string FilePath => preset ? PresetLocation(workspace.Root, workspace.PresetId)
        : RoomLocation(workspace.Root, workspace.PresetId, workspace.ChatId);

    internal bool Exists => (preset || workspace.ChatId.Length > 0) && File.Exists(FilePath);

    internal static LibraryPolicy Policy => CachePolicy;

    private static LibraryPolicy CreatePolicy()
    {
        static JsonObject String() => new() { ["type"] = "string" };
        var record = new JsonObject
        {
            ["type"] = "object",
            ["required"] = new JsonArray("assetUrl", "url"),
            ["properties"] = new JsonObject
            {
                ["assetUrl"] = new JsonObject { ["type"] = "object", ["format"] = "typed-url", ["kind"] = "asset" },
                ["url"] = new JsonObject { ["type"] = "object", ["format"] = "typed-url", ["kind"] = "web" },
                ["resolvedUrl"] = new JsonObject { ["type"] = "object", ["format"] = "typed-url", ["kind"] = "web" },
                ["title"] = String(), ["snippet"] = String(), ["date"] = String(), ["source"] = String(),
                ["credibility"] = String(), ["completeness"] = String(), ["content"] = String(),
                ["totalChars"] = new JsonObject { ["type"] = "integer", ["minimum"] = 0 }
            }
        };
        var query = new JsonObject { ["type"] = "array", ["items"] = record.DeepClone() };
        var asset = new JsonObject
        {
            ["type"] = "object",
            ["required"] = new JsonArray("hash", "page", "metadata", "content"),
            ["properties"] = new JsonObject
            {
                ["hash"] = new JsonObject { ["type"] = "string", ["minLength"] = 64, ["maxLength"] = 64, ["pattern"] = "^[0-9a-f]{64}$" },
                ["page"] = new JsonObject { ["type"] = "boolean" },
                ["metadata"] = new JsonObject { ["type"] = "object" },
                ["content"] = String()
            }
        };
        var access = new LibraryAccessRule(["*", HostRole], [HostRole]);
        var host = new LibraryAccessRule([HostRole], [HostRole]);
        return new LibraryPolicy(new Dictionary<string, LibraryStorePolicy>
        {
            [QueriesStore] = new(query, access),
            [PagesStore] = new(record, access),
            [AssetsStore] = new(asset, host)
        });
    }

    // ---- host reads ----

    private T Read<T>(Func<LibraryDb, T> read)
    {
        using var db = new LibraryDb(FilePath, false);
        db.ConfigurePolicy(CachePolicy, HostRole);
        db.Begin([QueriesStore, PagesStore, AssetsStore], "readonly");
        try
        {
            var result = read(db);
            db.Commit();
            return result;
        }
        catch { db.Abort(); throw; }
    }

    internal CacheAsset? TryGetAsset(string url)
    {
        if (!Exists || !ResearchAssets.IsUrl(url)) return null;
        return Read(db => db.Get(AssetsStore, url) is { } value ? ReadAssetRecord(url, value) : null);
    }

    internal IReadOnlyDictionary<string, CacheAsset> Assets()
    {
        if (!Exists) return new Dictionary<string, CacheAsset>();
        return Read(db =>
        {
            var result = new Dictionary<string, CacheAsset>(StringComparer.Ordinal);
            var options = new JsonObject { ["limit"] = 256 };
            while (true)
            {
                var rows = db.Scan(AssetsStore, options);
                foreach (var row in rows)
                {
                    var url = row.GetString("primaryKey");
                    result[url] = ReadAssetRecord(url, row!["value"]);
                }
                if (rows.Count < 256) break;
                options["afterKey"] = rows[^1]!["primaryKey"]!.DeepClone();
                options["afterPrimaryKey"] = rows[^1]!["primaryKey"]!.DeepClone();
            }
            return result;
        });
    }

    internal JsonObject? GetPage(string url)
    {
        if (!Exists || WebUrl.Parse(url) is not { } address) return null;
        return Read(db => db.Get(PagesStore, address.ToJson()) as JsonObject);
    }

    internal JsonObject? GetPageByKey(string canonicalHref)
    {
        if (!Exists || WebUrl.Parse(canonicalHref) is not { } address) return null;
        return Read(db => db.Get(PagesStore, address.ToJson()) as JsonObject);
    }

    internal Dictionary<string, JsonObject> PageRecords()
    {
        if (!Exists) return new(StringComparer.Ordinal);
        return Read(db =>
        {
            var result = new Dictionary<string, JsonObject>(StringComparer.Ordinal);
            var options = new JsonObject { ["limit"] = 256 };
            while (true)
            {
                var rows = db.Scan(PagesStore, options);
                foreach (var row in rows)
                {
                    var key = SkillUrlValue.Read(row!["primaryKey"], "web");
                    if (row!["value"] is JsonObject record) result[key] = record;

                }
                if (rows.Count < 256) break;
                options["afterKey"] = rows[^1]!["primaryKey"]!.DeepClone();
                options["afterPrimaryKey"] = rows[^1]!["primaryKey"]!.DeepClone();
            }
            return result;
        });
    }

    internal JsonArray? GetQuery(string query)
    {
        if (!Exists) return null;
        return Read(db => db.Get(QueriesStore, query) as JsonArray);
    }

    internal Dictionary<string, JsonArray> QueryRecords()
    {
        if (!Exists) return new(StringComparer.Ordinal);
        return Read(db =>
        {
            var result = new Dictionary<string, JsonArray>(StringComparer.Ordinal);
            var options = new JsonObject { ["limit"] = 256 };
            while (true)
            {
                var rows = db.Scan(QueriesStore, options);
                foreach (var row in rows)
                    if (row!["value"] is JsonArray records) result[row!.GetString("primaryKey")] = records;
                if (rows.Count < 256) break;
                options["afterKey"] = rows[^1]!["primaryKey"]!.DeepClone();
                options["afterPrimaryKey"] = rows[^1]!["primaryKey"]!.DeepClone();
            }
            return result;
        });
    }

    // ---- host writes ----

    private void Write(Action<LibraryDb> write, bool publish = true)
    {
        if (!Exists) EnsureMigrated();
        using var db = new LibraryDb(FilePath, true);
        db.ConfigurePolicy(CachePolicy, HostRole);
        if (publish)
            db.ObserveCommits(revision =>
            {
                if (observationPath.Length > 0) LibraryChanges.Publish(observationPath, revision);
                wake?.Invoke();
            });
        db.Begin([QueriesStore, PagesStore, AssetsStore], "readwrite");
        try
        {
            write(db);
            db.Commit();
        }
        catch
        {
            db.Abort();
            throw;
        }
    }

    internal void WriteAsset(CacheAsset asset, bool publish = false)
    {
        EnsureMigrated();
        Write(db => AddAsset(db, asset), publish);
    }

    private static void AddAsset(LibraryDb db, CacheAsset asset)
    {
        var record = asset.ToRecord();
        if (db.Get(AssetsStore, asset.Url) is { } existing)
        {
            if (JsonNode.DeepEquals(existing, record)) return;
            throw new UnauthorizedAccessException("Retained research Assets are immutable.");
        }
        db.Put(AssetsStore, asset.Url, record, add: true);
    }

    internal void WriteRetained(IEnumerable<CacheAsset> assets, Dictionary<string, JsonObject> pages,
        Dictionary<string, JsonArray> queries, bool publish = true)
    {
        EnsureMigrated();
        var assetList = assets.ToArray();
        if (assetList.Length == 0 && pages.Count == 0 && queries.Count == 0) return;
        Write(db =>
        {
            foreach (var asset in assetList)
                AddAsset(db, asset);
            foreach (var (url, record) in pages)
            {
                var address = WebUrl.Parse(url) ?? throw new ArgumentException("Invalid cached page URL.");
                var key = address.ToJson();
                if (JsonNode.DeepEquals(db.Get(PagesStore, key), record)) continue;
                db.Put(PagesStore, key, record);
            }
            foreach (var (query, records) in queries)
            {
                if (string.IsNullOrWhiteSpace(query)) throw new ArgumentException("A cache key is required.");
                if (JsonNode.DeepEquals(db.Get(QueriesStore, query), records)) continue;
                db.Put(QueriesStore, query, records);
            }
        }, publish);
    }

    internal void Capture(string versionPath)
    {
        if (!Exists) return;
        var snapshot = versionPath + ".tmp";
        try
        {
            using (var database = MemoryDb.ReadOnly(FilePath)) database.Snapshot(snapshot);
            using var input = File.OpenRead(snapshot);
            VersionBlocks.Save(versionPath, input);
        }
        finally { File.Delete(snapshot); }
    }

    internal static void ResetObservation(string path)
    {
        using var database = new LibraryDb(path, true);
        database.ResetObservation();
    }

    // ---- observations ----

    internal static LibraryChangeFeed? ReadObservation(string path)
    {
        if (!File.Exists(path)) return null;
        using var db = new LibraryDb(path, false);
        return db.ReadObservation();
    }
}
