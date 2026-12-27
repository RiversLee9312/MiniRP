using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using MiniRP.Protocol;

namespace MiniRP.Core;

// One managed SQLite Library holds the public search cache for one Room or for
// the preset-wide cache. The host writes cache records in normal LibraryDb
// transactions; Agents and plugins only receive a read-only policy role.
internal sealed class SearchCache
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

    internal sealed record CacheAsset(string Url, string Hash, bool Page, JsonObject Metadata, string Content)
    {
        internal JsonObject ToRecord() => new()
        {
            ["hash"] = Hash, ["page"] = Page, ["metadata"] = Metadata.DeepClone(), ["content"] = Content
        };

        internal JsonObject LegacyRecord() => new()
        {
            ["hash"] = Hash, ["page"] = Page, ["metadata"] = Metadata.DeepClone()
        };
    }

    // ---- record encoding and public projection ----

    internal static string NewAssetUrl() => AssetPrefix + Guid.NewGuid().ToString("N");

    private static JsonObject NormalizeSource(JsonObject document) => ResearchAssets.ReadStoredUrlsStored(document);

    internal static CacheAsset Encode(JsonObject document, string url, bool page)
    {
        if (!ResearchAssets.IsUrl(url)) throw new ArgumentException("Invalid research Asset URL.");
        var metadata = NormalizeSource(document);
        metadata.Remove("ref");
        metadata.Remove("asset_url");
        metadata.Remove("assetUrl");
        var text = page ? metadata.GetString("content") : JsonValues.Serialize(ResearchAssets.WriteStoredUrlsStored(metadata));
        metadata.Remove("content");
        var bytes = Utf8.GetBytes(text);
        if (bytes.Length > MessageAttachments.MaxAssetBytes) throw new IOException("Research Asset is too large.");
        var stored = ResearchAssets.WriteStoredUrlsStored(page ? metadata : ResearchAssets.SearchMetadataStored(metadata));
        return new(url, ResearchAssets.Hash(bytes), page, stored, text);
    }

    internal static CacheAsset FromDocument(string url, ResearchAssets.Document document)
    {
        var metadata = ResearchAssets.WriteStoredUrlsStored(document.Metadata);
        var text = Utf8.GetString(document.Bytes);
        return new(url, ResearchAssets.Hash(document.Bytes), document.Page, metadata, text);
    }

    internal static ResearchAssets.Document Document(CacheAsset asset) =>
        new(asset.Page, (JsonObject)asset.Metadata.DeepClone(), Utf8.GetBytes(asset.Content));

    internal static JsonObject DocumentObject(CacheAsset asset)
    {
        JsonObject document;
        if (asset.Page)
        {
            document = ResearchAssets.ReadStoredUrlsStored(asset.Metadata);
            document["content"] = asset.Content;
        }
        else
        {
            try { document = ResearchAssets.ReadStoredUrlsStored(JsonValues.ParseObject(asset.Content)); }
            catch (JsonException error) { throw new InvalidDataException("Invalid cached search result.", error); }
        }
        document.Remove("asset_url");
        document.Remove("assetUrl");
        document.Remove("ref");
        document["asset_url"] = asset.Url;
        return document;
    }

    internal static JsonObject PublicRecord(CacheAsset asset, JsonObject document)
    {
        var result = (JsonObject)document.DeepClone();
        result.Remove("asset_url");
        result.Remove("assetUrl");
        result.Remove("ref");
        result["asset_url"] = asset.Url;
        result = PluginRuntime.PublicResult(result);
        if (!result.ContainsKey("assetUrl") || !result.ContainsKey("url"))
            throw new ArgumentException("A cached document needs a valid Asset URL and web URL.");
        return result;
    }

    internal static JsonObject PublicRecord(CacheAsset asset) => PublicRecord(asset, DocumentObject(asset));

    internal static JsonObject AssetReference(CacheAsset asset) => asset.LegacyRecord();

    private static CacheAsset ReadAssetRecord(string url, JsonNode? node)
    {
        if (node is not JsonObject record || record["hash"] is not JsonValue hashNode || !hashNode.TryGetValue<string>(out var hash) ||
            record["page"] is not JsonValue pageNode || !pageNode.TryGetValue<bool>(out var page) ||
            record["metadata"] is not JsonObject metadata || record["content"] is not JsonValue contentNode ||
            !contentNode.TryGetValue<string>(out var content))
            throw new InvalidDataException("Invalid search cache Asset record.");
        ResearchAssets.ValidHash(hash);
        var bytes = Utf8.GetBytes(content);
        if (ResearchAssets.Hash(bytes) != hash) throw new InvalidDataException("Search cache Asset checksum mismatch.");
        return new(url, hash, page, (JsonObject)metadata.DeepClone(), content);
    }

    // ---- migration ----

    internal void EnsureMigrated(CancellationToken ct = default)
    {
        if (!preset && workspace.ChatId.Length == 0) return;
        var path = FilePath;
        WorkspaceTransfer.EnsureUnlinked(path, workspace.Root);
        if (File.Exists(path))
        {
            CompleteCleanup(path, ct);
            return;
        }
        lock (Creation[(uint)StringComparer.OrdinalIgnoreCase.GetHashCode(path) % Creation.Length])
        {
            if (!preset) Monitor.Enter(workspace.RoomGate);
            try
            {
                if (File.Exists(path))
                {
                    CompleteCleanup(path, ct);
                    return;
                }
                ct.ThrowIfCancellationRequested();
                var state = legacyState?.Invoke();
                if (state is null) return;
                var legacy = new JsonObject();
                foreach (var key in new[] { "pages", "search_cache", ResearchAssets.Index })
                    if (state[key] is { } node) legacy[key] = node.DeepClone();
                var built = BuildMigration(legacy, ct);
                var feed = legacyFeed?.Invoke();
                WriteMigratedFile(path, built.Assets, built.Pages, built.Queries, feed, ct);
                var hasData = legacy["pages"] is JsonObject p && p.Count > 0 ||
                    legacy["search_cache"] is JsonObject q && q.Count > 0 ||
                    legacy[ResearchAssets.Index] is JsonObject a && a.Count > 0;
                if (hasData) WriteBackup(legacy);
                state.Remove("pages");
                state.Remove("search_cache");
                state.Remove(ResearchAssets.Index);
                persistLegacy?.Invoke(state);
            }
            finally
            {
                if (!preset) Monitor.Exit(workspace.RoomGate);
            }
        }
    }

    // A crash after the atomic rename but before the state cleanup leaves the
    // old keys. Verify the new Library first and only then finish cleanup; a
    // damaged Library never causes the old state or backup to be discarded.
    private void CompleteCleanup(string path, CancellationToken ct)
    {
        var state = legacyState?.Invoke();
        if (state is null) return;
        var legacy = new JsonObject();
        foreach (var key in new[] { "pages", "search_cache", ResearchAssets.Index })
            if (state[key] is { } node) legacy[key] = node.DeepClone();
        if (legacy.Count == 0) return;
        ct.ThrowIfCancellationRequested();
        ValidateFile(path);
        WriteBackup(legacy);
        state.Remove("pages");
        state.Remove("search_cache");
        state.Remove(ResearchAssets.Index);
        persistLegacy?.Invoke(state);
    }

    private sealed record MigrationData(
        Dictionary<string, CacheAsset> Assets,
        Dictionary<string, JsonObject> Pages,
        Dictionary<string, JsonArray> Queries);

    private MigrationData BuildMigration(JsonObject legacy, CancellationToken ct)
    {
        var working = new JsonObject();
        if (legacy["pages"] is { } pagesNode)
        {
            if (pagesNode is not JsonObject pageObject) throw new InvalidDataException("Invalid legacy research pages.");
            working["pages"] = pageObject.DeepClone();
        }
        if (legacy["search_cache"] is { } queriesNode)
        {
            if (queriesNode is not JsonObject queryObject) throw new InvalidDataException("Invalid legacy research search cache.");
            working["search_cache"] = queryObject.DeepClone();
        }
        if (legacy[ResearchAssets.Index] is { } indexNode)
        {
            if (indexNode is not JsonObject index) throw new InvalidDataException("Invalid legacy research Asset index.");
            working[ResearchAssets.Index] = index.DeepClone();
        }
        ResearchAssets.MigrateReferences(working);
        var library = new ResearchLibrary(workspace.Root, WorkspaceIds.Require(workspace.PresetId));
        var assets = new Dictionary<string, CacheAsset>(StringComparer.Ordinal);
        var oldIndex = working.GetObject(ResearchAssets.Index);
        foreach (var (url, node) in oldIndex.ToArray())
        {
            ct.ThrowIfCancellationRequested();
            if (!ResearchAssets.IsUrl(url) || node is not JsonObject record)
                throw new InvalidDataException("Invalid legacy research Asset index.");
            var hash = ResearchAssets.ValidHash(record.GetString("hash"));
            if (!record.ContainsKey("page") || record["page"] is not JsonValue pageNode || !pageNode.TryGetValue<bool>(out var page) ||
                record["metadata"] is not JsonObject metadata)
                throw new InvalidDataException("Invalid legacy research Asset metadata.");
            var bytes = library.ReadExisting(hash, ct);
            if (ResearchAssets.Hash(bytes) != hash) throw new InvalidDataException("Research Asset checksum mismatch.");
            string text;
            try { text = Utf8.GetString(bytes); }
            catch (DecoderFallbackException error) { throw new InvalidDataException("Invalid research text.", error); }
            assets[url] = new(url, hash, page, (JsonObject)metadata.DeepClone(), text);
        }

        CacheAsset Inline(JsonObject document, bool page, string? url = null)
        {
            var assetUrl = url ?? NewAssetUrl();
            var asset = Encode(document, assetUrl, page);
            assets[assetUrl] = asset;
            return asset;
        }

        CacheAsset Resolve(JsonNode? value, string context)
        {
            var url = ResearchAssets.CachedReference(value);
            if (!ResearchAssets.IsUrl(url)) throw new InvalidDataException("Invalid legacy research reference in " + context + ".");
            if (!assets.TryGetValue(url, out var existing))
            {
                var record = oldIndex[url];
                if (record is not JsonObject stored) throw new InvalidDataException("Missing legacy research Asset in " + context + ".");
                var hash = ResearchAssets.ValidHash(stored.GetString("hash"));
                if (!stored.ContainsKey("page") || stored["page"] is not JsonValue pageNode || !pageNode.TryGetValue<bool>(out var page) ||
                    stored["metadata"] is not JsonObject metadata)
                    throw new InvalidDataException("Invalid legacy research Asset in " + context + ".");
                var bytes = library.ReadExisting(hash, ct);
                if (ResearchAssets.Hash(bytes) != hash) throw new InvalidDataException("Research Asset checksum mismatch.");
                string text;
                try { text = Utf8.GetString(bytes); }
                catch (DecoderFallbackException error) { throw new InvalidDataException("Invalid research text.", error); }
                existing = assets[url] = new(url, hash, page, (JsonObject)metadata.DeepClone(), text);
            }
            return existing;
        }

        var pages = new Dictionary<string, JsonObject>(StringComparer.Ordinal);
        foreach (var (key, value) in working.GetObject("pages").ToArray())
        {
            ct.ThrowIfCancellationRequested();
            if (WebUrl.Parse(key) is not { } address) throw new InvalidDataException("Invalid legacy research page address.");
            CacheAsset asset;
            if (value is JsonObject page && page.ContainsKey("content"))
            {
                var copy = (JsonObject)page.DeepClone();
                if (LegacyWebUrl(copy["url"]) is null) copy["url"] = address.ToJson();
                WebPageMarkdown.Normalize(copy, key);
                asset = Inline(copy, true);
            }
            else
            {
                asset = Resolve(value, "pages");
                if (!asset.Page) throw new InvalidDataException("Invalid legacy research page Asset.");
                // Earlier versions could retain a page with its address only in the index.
                if (LegacyWebUrl(asset.Metadata["url"]) is null)
                {
                    var metadata = (JsonObject)asset.Metadata.DeepClone();
                    metadata["url"] = address.ToJson();
                    assets[asset.Url] = asset = asset with { Metadata = metadata };
                }
            }
            if (key == address.Href || !pages.ContainsKey(address.Href))
                pages[address.Href] = PublicRecord(asset);
        }
        var queries = new Dictionary<string, JsonArray>(StringComparer.Ordinal);
        foreach (var (query, node) in working.GetObject("search_cache").ToArray())
        {
            ct.ThrowIfCancellationRequested();
            if (string.IsNullOrWhiteSpace(query) || node is not JsonArray results)
                throw new InvalidDataException("Invalid legacy search cache record.");
            var records = new JsonArray();
            foreach (var item in results)
            {
                CacheAsset asset;
                if (item is JsonObject inline && ResearchAssets.CachedReference(inline).Length == 0)
                {
                    if (LegacyWebUrl(inline["url"]) is null) continue;
                    asset = Inline(inline, false);
                }
                else
                    asset = Resolve(item, "search_cache");
                var document = DocumentObject(asset);
                // The original result stays in the migration backup and, for references, in the Asset store.
                // A query string cannot supply a missing source URL.
                if (LegacyWebUrl(document["url"]) is not null) records.AddNode(PublicRecord(asset, document));
            }
            queries[query] = records;
        }
        return new(assets, pages, queries);
    }

    private static WebUrl? LegacyWebUrl(JsonNode? value) => value is JsonValue text && text.TryGetValue<string>(out var href)
        ? WebUrl.Parse(href) : WebUrl.Read(value);

    private void WriteBackup(JsonObject legacy)
    {
        var directory = System.IO.Path.Combine(preset ? SessionFiles.PresetDirectory(workspace.Root, workspace.PresetId) : workspace.ChatRoot, "migration");
        var backup = System.IO.Path.Combine(directory, "searchCache-v1.json");
        if (File.Exists(backup)) return;
        Directory.CreateDirectory(directory);
        AtomicFile.Write(backup, JsonValues.Serialize(legacy));
    }

    private static void WriteMigratedFile(string path, Dictionary<string, CacheAsset> assets,
        Dictionary<string, JsonObject> pages, Dictionary<string, JsonArray> queries, LibraryChangeFeed? feed, CancellationToken ct)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var staging = path + "." + WorkspaceIds.New() + ".tmp";
        try
        {
            using (var created = new LibraryDb(staging, true))
            {
                created.Begin([], "versionchange", 1);
                created.CreateStore(QueriesStore, new());
                created.CreateStore(PagesStore, new());
                created.CreateStore(AssetsStore, new() { ["skipFullText"] = true });
                created.Commit();
            }
            using (var writer = new LibraryDb(staging, true))
            {
                writer.ConfigurePolicy(CachePolicy, HostRole);
                writer.ObserveCommits(_ => { }, feed is { Epoch.Length: > 0 } ? feed : null);
                writer.Begin([QueriesStore, PagesStore, AssetsStore], "readwrite");
                foreach (var (url, asset) in assets)
                {
                    ct.ThrowIfCancellationRequested();
                    writer.Put(AssetsStore, url, asset.ToRecord(), add: true);
                }
                foreach (var (url, record) in pages)
                {
                    ct.ThrowIfCancellationRequested();
                    writer.Put(PagesStore, WebUrl.Parse(url)!.ToJson(), record, add: true);
                }
                foreach (var (query, records) in queries)
                {
                    ct.ThrowIfCancellationRequested();
                    writer.Put(QueriesStore, query, records, add: true);
                }
                writer.Commit();
            }
            using (var check = new LibraryDb(staging, false))
            {
                check.ConfigurePolicy(CachePolicy, HostRole);
                check.Begin([QueriesStore, PagesStore, AssetsStore], "readonly");
                if (check.Scan(AssetsStore, new() { ["limit"] = 1000 }).Count != Math.Min(assets.Count, 1000) ||
                    check.Get(AssetsStore, assets.Keys.FirstOrDefault() ?? "") is not null &&
                    !JsonNode.DeepEquals(check.Get(AssetsStore, assets.Keys.First())!, assets[assets.Keys.First()].ToRecord()))
                    throw new InvalidDataException("Search cache migration verification failed.");
                foreach (var (url, record) in pages)
                    if (!JsonNode.DeepEquals(check.Get(PagesStore, WebUrl.Parse(url)!.ToJson()), record))
                        throw new InvalidDataException("Search cache migration verification failed.");
                foreach (var (query, records) in queries)
                    if (!JsonNode.DeepEquals(check.Get(QueriesStore, query), records))
                        throw new InvalidDataException("Search cache migration verification failed.");
                check.Commit();
            }
            ct.ThrowIfCancellationRequested();
            File.Move(staging, path);
        }
        finally { File.Delete(staging); }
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

    // ---- archive support ----

    internal static void ValidateFile(string path)
    {
        LibraryDb db;
        try { db = new LibraryDb(path, false); }
        catch (InvalidOperationException error) { throw new InvalidDataException("Invalid search cache Library.", error); }
        using (db)
        {
        var schema = db.Schema().GetObject("stores");
        if (!schema.ContainsKey(QueriesStore) || !schema.ContainsKey(PagesStore) || !schema.ContainsKey(AssetsStore) ||
            schema.Count != 3)
            throw new InvalidDataException("Invalid search cache Library schema.");
        if (db.ReadObservation() is null) throw new InvalidDataException("Missing search cache observation journal.");
        db.Begin([QueriesStore, PagesStore, AssetsStore], "readonly");
        try
        {
            foreach (var store in new[] { QueriesStore, PagesStore, AssetsStore })
            {
                var policy = CachePolicy.Stores[store];
                var options = new JsonObject { ["limit"] = 256 };
                while (true)
                {
                    var rows = db.Scan(store, options);
                    foreach (var row in rows.OfType<JsonObject>())
                    {
                        if (store == AssetsStore && row["value"] is JsonObject asset)
                            _ = ReadAssetRecord(row.GetString("primaryKey"), asset);
                        LibraryRecordSchema.Validate(row["value"], policy.Schema, store);
                    }
                    if (rows.Count < 256) break;
                    options["afterKey"] = rows[^1]!["primaryKey"]!.DeepClone();
                    options["afterPrimaryKey"] = rows[^1]!["primaryKey"]!.DeepClone();
                }
            }
            db.Commit();
        }
        catch { db.Abort(); throw; }
        }
    }

    internal static IEnumerable<string> Hashes(string path)
    {
        if (!File.Exists(path)) yield break;
        using var db = new LibraryDb(path, false);
        var schema = db.Schema().GetObject("stores");
        if (!schema.ContainsKey(AssetsStore)) yield break;
        db.Begin([AssetsStore], "readonly");
        try
        {
            var options = new JsonObject { ["limit"] = 256 };
            while (true)
            {
                var rows = db.Scan(AssetsStore, options);
                foreach (var row in rows.OfType<JsonObject>())
                {
                    if (row["value"] is not JsonObject record || record["hash"] is not JsonValue hash ||
                        !hash.TryGetValue<string>(out var value)) throw new InvalidDataException("Invalid search cache Asset record.");
                    ResearchAssets.ValidHash(value);
                    yield return value;
                }
                if (rows.Count < 256) break;
                options["afterKey"] = rows[^1]!["primaryKey"]!.DeepClone();
                options["afterPrimaryKey"] = rows[^1]!["primaryKey"]!.DeepClone();
            }
            db.Commit();
        }
        finally { db.Dispose(); }
    }

    internal static bool TryCopyHash(string root, string preset, string hash, string destination, CancellationToken ct)
    {
        var candidates = new List<string>();
        var presetPath = PresetLocation(root, preset);
        if (File.Exists(presetPath)) candidates.Add(presetPath);
        var directory = System.IO.Path.Combine(root, "conversations", WorkspaceIds.Require(preset));
        if (Directory.Exists(directory))
            foreach (var room in Directory.EnumerateDirectories(directory, "*", new EnumerationOptions { AttributesToSkip = FileAttributes.ReparsePoint }))
            {
                var path = System.IO.Path.Combine(room, FileName);
                if (File.Exists(path)) candidates.Add(path);
            }
        foreach (var path in candidates)
        {
            ct.ThrowIfCancellationRequested();
            using var db = new LibraryDb(path, false);
            if (!db.Schema().GetObject("stores").ContainsKey(AssetsStore)) continue;
            db.Begin([AssetsStore], "readonly");
            try
            {
                var options = new JsonObject { ["limit"] = 256 };
                while (true)
                {
                    var rows = db.Scan(AssetsStore, options);
                    foreach (var row in rows.OfType<JsonObject>())
                    {
                        if (row["value"] is JsonObject record && record["hash"] is JsonValue h && h.TryGetValue<string>(out var value) && value == hash &&
                            record["content"] is JsonValue content && content.TryGetValue<string>(out var text))
                        {
                            var bytes = Utf8.GetBytes(text);
                            if (ResearchAssets.Hash(bytes) != hash) throw new InvalidDataException("Search cache Asset checksum mismatch.");
                            using (var output = File.Create(destination)) output.Write(bytes);
                            db.Commit();
                            return true;
                        }
                    }
                    if (rows.Count < 256) break;
                    options["afterKey"] = rows[^1]!["primaryKey"]!.DeepClone();
                    options["afterPrimaryKey"] = rows[^1]!["primaryKey"]!.DeepClone();
                }
                db.Commit();
            }
            finally { db.Dispose(); }
        }
        return false;
    }

    internal static PluginRuntime.AssetContent? OpenPublished(string root, string preset, string room, string url, JsonObject record)
    {
        var path = room.Length > 0 ? RoomLocation(root, preset, room) : PresetLocation(root, preset);
        if (!File.Exists(path)) return null;
        try
        {
            using var db = new LibraryDb(path, false);
            if (!db.Schema().GetObject("stores").ContainsKey(AssetsStore)) return null;
            db.ConfigurePolicy(CachePolicy, HostRole);
            db.Begin([AssetsStore], "readonly");
            var value = db.Get(AssetsStore, url);
            db.Commit();
            if (value is null) return null;
            var asset = ReadAssetRecord(url, value);
            if (record.GetString("hash") is { Length: > 0 } hash && hash != asset.Hash) return null;
            var bytes = Utf8.GetBytes(asset.Content);
            var page = asset.Page;
            var metadata = ResearchAssets.ReadStoredUrlsStored(asset.Metadata);
            var name = page ? metadata.GetString("title") : "search-result.json";
            return new(page ? "text/markdown" : "application/json", bytes.Length,
                _ => OneChunk(bytes), Name: page ? name + ".md" : name, Writable: false);
        }
        catch (Exception error) when (error is InvalidDataException or ArgumentException or IOException)
        {
            return null;
        }
    }

    private static async IAsyncEnumerable<byte[]> OneChunk(byte[] bytes)
    {
        await Task.Yield();
        yield return bytes;
    }
}
