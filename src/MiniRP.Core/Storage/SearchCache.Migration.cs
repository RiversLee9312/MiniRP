using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using MiniRP.Protocol;

namespace MiniRP.Core;

internal sealed partial class SearchCache
{
    // ---- migration ----

    internal void EnsureMigrated(CancellationToken ct = default)
    {
        if (!preset && workspace.ChatId.Length == 0) return;
        var path = FilePath;
        WorkspaceTransfer.EnsureUnlinked(path, workspace.Root);
        if (File.Exists(path)) { MigrateOrResume(path, ct); return; }
        lock (Creation[(uint)StringComparer.OrdinalIgnoreCase.GetHashCode(path) % Creation.Length])
        {
            if (preset) MigrateOrResume(path, ct);
            else lock (workspace.RoomGate) MigrateOrResume(path, ct);
        }
    }

    // The verified destination is the durable checkpoint. On restart resume
    // cleanup from the retained source instead of rebuilding the published file.
    private void MigrateOrResume(string path, CancellationToken ct)
    {
        var published = File.Exists(path);
        ct.ThrowIfCancellationRequested();
        var state = legacyState?.Invoke();
        if (state is null) return;
        var legacy = new JsonObject();
        foreach (var key in new[] { "pages", "search_cache", ResearchAssets.Index })
            if (state[key] is { } node) legacy[key] = node.DeepClone();

        if (published)
        {
            if (legacy.Count == 0) return;
            ValidateFile(path);
        }
        else
        {
            var built = BuildMigration(legacy, ct);
            WriteMigratedFile(path, built.Assets, built.Pages, built.Queries, legacyFeed?.Invoke(), ct);
        }

        if (published || legacy.Any(pair => pair.Value is JsonObject { Count: > 0 })) WriteBackup(legacy);
        foreach (var (key, _) in legacy) state.Remove(key);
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
}
