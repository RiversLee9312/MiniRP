using System.Text;
using System.Text.Json.Nodes;
using MiniRP.Protocol;
using Org.BouncyCastle.Crypto.Digests;

namespace MiniRP.Core;

/// <summary>Branch state names immutable payloads. Drafts stay in memory until a cache operation retains them.</summary>
internal sealed class ResearchAssets(Workspace workspace, JsonObject state, PresetResearch? shared = null)
{
    internal const string Area = "research-assets";
    internal const string Index = "research_assets";
    internal const string Library = PresetKnowledge.Prefix + "research";
    internal static readonly string Prefix = "minirp://assets/minirp.base/research-";
    private static readonly UTF8Encoding Utf8 = ResearchLibrary.Utf8;
    internal sealed record Document(bool Page, JsonObject Metadata, byte[] Bytes);
    private readonly Dictionary<string, Document> drafts = new(StringComparer.Ordinal);
    private readonly ResearchLibrary content = new(workspace.Root, WorkspaceIds.Require(workspace.PresetId));
    private SearchCache? cache;
    internal SearchCache Cache => cache ??= shared?.SearchCache ?? SearchCache.ForRoom(workspace);
    internal bool CacheReady => Cache.Exists;
    public bool Changed { get; private set; }
    internal static bool NeedsMigration(JsonObject state) => HasLegacyReferences(state) ||
        state.GetObject("pages").Any(item => item.Value is JsonObject page && page.ContainsKey("content")) ||
        state.GetObject("search_cache").Any(item => item.Value is JsonArray results &&
            results.Any(result => result is JsonObject entry && entry.ContainsKey("url")));

    internal static bool HasLegacyReferences(JsonObject state) => state.GetObject("pages").Any(item => LegacyReference(item.Value).Length > 0) ||
        state.GetObject("search_cache").Any(item => item.Value is JsonArray results && results.Any(result => LegacyReference(result).Length > 0));

    private static string LegacyReference(JsonNode? value) =>
        value is JsonValue text && text.TryGetValue<string>(out var href) && IsUrl(href) ? href : "";

    internal static string CachedReference(JsonNode? value) =>
        value is JsonObject { Count: 2 } address && address.GetString("type") == "asset"
            ? AssetUrlValue.Read(address) : LegacyReference(value);

    // Legacy indices may use noncanonical spellings. The typed view has one key per
    // canonical address; prefer an exact canonical entry without mutating old data.
    internal static JsonObject PageIndex(JsonObject state)
    {
        var entries = state.GetObject("pages");
        var result = new JsonObject();
        foreach (var (key, value) in entries)
        {
            if (WebUrl.Parse(key) is not { } address) continue;
            if (key == address.Href || !result.ContainsKey(address.Href))
                result[address.Href] = value?.DeepClone();
        }
        return result;
    }

    internal static bool CacheChanged(JsonObject before, JsonObject after)
    {
        var oldPages = PageIndex(before);
        var newPages = PageIndex(after);
        var oldQueries = before.GetObject("search_cache");
        var newQueries = after.GetObject("search_cache");
        if (!JsonNode.DeepEquals(oldPages, newPages) || !JsonNode.DeepEquals(oldQueries, newQueries)) return true;
        var references = newPages.Select(item => CachedReference(item.Value)).Concat(newQueries
            .Select(item => item.Value).OfType<JsonArray>().SelectMany(items => items.Select(CachedReference)));
        return references.Where(href => href.Length != 0).Distinct(StringComparer.Ordinal)
            .Any(href => !JsonNode.DeepEquals(before[Index]?[href], after[Index]?[href]));
    }

    internal static void MigrateReferences(JsonObject state)
    {
        var pages = state.GetObject("pages");
        foreach (var (key, value) in pages.ToArray())
            if (LegacyReference(value) is { Length: > 0 } page) pages[key] = AssetUrlValue.Write(page);
        foreach (var results in state.GetObject("search_cache").Select(item => item.Value).OfType<JsonArray>())
            for (var index = 0; index < results.Count; index++)
                if (LegacyReference(results[index]) is { Length: > 0 } hit) results[index] = AssetUrlValue.Write(hit);
    }

    internal IEnumerable<(string Url, string Title, string Category, string Description)> Entries(CancellationToken ct)
    {
        if (CacheReady)
        {
            var entries = new Dictionary<string, (string Url, string Title, string Category, string Description)>(StringComparer.Ordinal);
            void Add(JsonObject record, bool page)
            {
                if (record["assetUrl"] is not JsonObject address) return;
                var assetUrl = address.GetString("href");
                if (!IsUrl(assetUrl) || entries.ContainsKey(assetUrl)) return;
                var title = record.GetString("title").Trim();
                var web = record["url"] is JsonObject url ? url.GetString("href") : "";
                if (title.Length == 0) title = web.Length > 0 ? web : assetUrl;
                var description = page ? assetUrl : web + "\n" + record.GetString("snippet");
                entries[assetUrl] = (assetUrl, title, page ? "Web pages" : "Search results", description);
            }
            foreach (var record in Cache.PageRecords().Values) Add(record, true);
            foreach (var records in Cache.QueryRecords().Values)
                foreach (var record in records.OfType<JsonObject>()) Add(record, false);
            foreach (var entry in entries.Values)
            {
                ct.ThrowIfCancellationRequested();
                yield return entry;
            }
            yield break;
        }
        var available = shared?.Read() ?? state;
        var pages = available.GetObject("pages").Select(item => (Address: item.Key, Url: CachedReference(item.Value), Page: true));
        var results = available.GetObject("search_cache").Where(item => item.Value is JsonArray)
            .SelectMany(item => ((JsonArray)item.Value!).Select(value => (Address: item.Key, Url: CachedReference(value), Page: false)));
        foreach (var entry in pages.Concat(results).GroupBy(item => item.Url, StringComparer.Ordinal))
        {
            ct.ThrowIfCancellationRequested();
            if (!IsUrl(entry.Key) || available[Index]?[entry.Key] is not JsonObject record) continue;
            var first = entry.First();
            var page = first.Page;
            JsonObject metadata;
            try
            {
                metadata = ReadStoredUrlsStored(content.Metadata(record, ct));
                if (!page && !metadata.ContainsKey("title")) metadata = DocumentAt(entry.Key);
            }
            catch (IOException) { continue; }
            var title = metadata.GetString("title").Trim();
            if (title.Length == 0) title = metadata.GetString("url", first.Address);
            var description = page ? first.Address : metadata.GetString("url") + "\n" + metadata.GetString("snippet") +
                "\n" + string.Join(", ", entry.Select(item => item.Address));
            yield return (entry.Key, title, page ? "Web pages" : "Search results", description);
        }
    }

    internal JsonObject WriteEntry(string url, JsonObject args, CancellationToken ct)
    {
        var item = Read(url);
        var text = args.GetString("body");
        if (!item.Page && WebUrl.Parse(ResultDocument(text).GetString("url")) !=
            WebUrl.Parse(ResultDocument(Utf8.GetString(item.Bytes)).GetString("url")))
            throw new ArgumentException("Keep the source URL of the cached search result.");
        if (item.Page && args.GetString("title").Trim() is { Length: > 0 } title)
        {
            var metadata = (JsonObject)item.Metadata.DeepClone();
            metadata["title"] = title;
            item = item with { Metadata = metadata };
        }
        var result = ReplaceBytes(url, item, Utf8.GetBytes(text), 1, ct);
        result["asset_url"] = url;
        result["library"] = Library;
        return result;
    }

    public static bool IsUrl(string url) => url.StartsWith(Prefix, StringComparison.Ordinal) &&
        url.Length == Prefix.Length + 32 && url.AsSpan(Prefix.Length).IndexOfAnyExcept("0123456789abcdef") < 0;
    internal static bool IsLibraryUrl(string url) => SearchCache.IsLibraryUrl(url);

    public string Draft(JsonObject document, bool page)
    {
        var url = Prefix + Guid.NewGuid().ToString("N");
        var encoded = Encode(document, page);
        drafts.Add(url, encoded);
        return url;
    }

    public bool Contains(string url) => IsUrl(url) && (drafts.ContainsKey(url) || Record(url) is not null);
    internal bool IsDraft(string url) => IsUrl(url) && drafts.ContainsKey(url);

    private JsonObject? Record(string url)
    {
        if (!IsUrl(url)) return null;
        if (CacheReady && Cache.TryGetAsset(url) is { } asset) return asset.LegacyRecord();
        return (shared?.Read()[Index]?[url] ?? state[Index]?[url]) as JsonObject;
    }

    public static IEnumerable<string> Hashes(JsonNode? world)
    {
        foreach (var entry in world.GetObject(Index))
        {
            if (!IsUrl(entry.Key) || entry.Value is not JsonObject)
                throw new InvalidDataException("Invalid research Asset index.");
            yield return ValidHash(entry.Value.GetString("hash"));
        }
    }

    public static string PathFor(string root, string preset, string hash) =>
        Path.Combine(root, Area, WorkspaceIds.Require(preset), ValidHash(hash));

    internal static string ValidHash(string hash) =>
        hash.Length == 64 && hash.AsSpan().IndexOfAnyExcept("0123456789abcdef") < 0
            ? hash : throw new InvalidDataException("Invalid research Asset hash.");

    public static async Task Verify(string path, string expected, CancellationToken ct)
    {
        await using var stream = File.OpenRead(path);
        if (stream.Length > MessageAttachments.MaxAssetBytes) throw new InvalidDataException("Research Asset is too large.");
        var digest = new Sha256Digest();
        var buffer = new byte[65536];
        for (int count; (count = await stream.ReadAsync(buffer, ct)) != 0;)
            digest.BlockUpdate(buffer, 0, count);
        if (Convert.ToHexStringLower(ContentHash.Finish(digest)) != expected) throw new InvalidDataException("Research Asset checksum mismatch.");
    }

    public void Migrate()
    {
        if (HasLegacyReferences(state))
        {
            MigrateReferences(state);
            Changed = true;
        }
        var pages = state.GetObject("pages");
        foreach (var (url, node) in pages.ToArray())
            if (node is JsonObject page && page.GetString("content").Length > 0)
            {
                var copy = (JsonObject)page.DeepClone();
                WebPageMarkdown.Normalize(copy, url);
                pages[url] = AssetUrlValue.Write(Retain(copy, page: true));
            }

        foreach (var (query, node) in state.GetObject("search_cache"))
            if (node is JsonArray results)
                for (var i = 0; i < results.Count; i++)
                    if (results[i] is JsonObject item && item.ContainsKey("url") && ReadStoredUrlsStored(item).GetString("url").Length > 0)
                        results[i] = AssetUrlValue.Write(Retain(item, page: false));
    }

    public JsonObject DocumentAt(string url)
    {
        if (GetDraft(url) is { } draft)
        {
            var document = draft.Page ? ReadStoredUrlsStored(draft.Metadata) : ResultDocument(Utf8.GetString(draft.Bytes));
            if (draft.Page) document["content"] = Utf8.GetString(draft.Bytes);
            document["asset_url"] = url;
            return document;
        }
        if (CacheReady && Cache.TryGetAsset(url) is { } asset)
        {
            var document = SearchCache.DocumentObject(asset);
            document["asset_url"] = url;
            return document;
        }
        var item = Read(url);
        var legacyDocument = item.Page ? ReadStoredUrlsStored(item.Metadata) : ResultDocument(Utf8.GetString(item.Bytes));
        if (item.Page) legacyDocument["content"] = Utf8.GetString(item.Bytes);
        legacyDocument["asset_url"] = url;
        return legacyDocument;
    }

    public PluginRuntime.AssetContent Open(string url)
    {
        var item = GetDraft(url);
        if (item is not null)
            return new(Mime(item.Page), item.Bytes.Length, ct => PluginRuntime.ReadBytes(item.Bytes, ct),
                Name: Name(item.Page, item.Metadata), Writable: true);
        if (CacheReady && Cache.TryGetAsset(url) is { } asset)
        {
            var bytes = Utf8.GetBytes(asset.Content);
            var metadata = ReadStoredUrlsStored(asset.Metadata);
            return new(Mime(asset.Page), bytes.Length, ct => PluginRuntime.ReadBytes(bytes, ct),
                Name: Name(asset.Page, metadata), Writable: false);
        }
        var record = Stored(url);
        var page = record.GetBoolean("page");
        return content.Asset(record.GetString("hash"), Mime(page), Name(page, record.GetObject("metadata")), writable: false);
    }

    internal JsonObject? Published(string url) => IsUrl(url) ? Record(url)?.DeepClone().AsObject() : null;

    internal static PluginRuntime.AssetContent OpenPublished(string root, string preset, JsonObject record)
    {
        var page = record.GetBoolean("page");
        var name = Name(page, record.GetObject("metadata"));
        return new ResearchLibrary(root, preset).Asset(record.GetString("hash"), Mime(page), page ? name + ".md" : name, writable: false);
    }

    private static string Mime(bool page) => page ? "text/markdown" : "application/json";
    private static string Name(bool page, JsonObject metadata) => page ? metadata.GetString("title") : "search-result.json";

    public string Retain(JsonObject document, bool page)
    {
        var url = document.GetString("asset_url");
        if (!Contains(url)) url = Draft(document, page);
        var draft = GetDraft(url);
        if ((draft?.Page ?? Stored(url).GetBoolean("page")) != page)
            throw new ArgumentException("The research Asset has a different document type.");
        if (draft is not null) Store(url, draft);
        return url;
    }

    internal sealed record PreparedCacheRetention(string Url, SearchCache.CacheAsset? Asset, JsonObject Record);

    internal PreparedCacheRetention PrepareCacheRetention(JsonObject document, bool page)
    {
        var url = document.GetString("asset_url");
        if (!IsUrl(url)) throw new ArgumentException("A cache document needs an authorized Asset URL.");
        var draft = GetDraft(url);
        if (draft is not null)
        {
            if (draft.Page != page) throw new ArgumentException("The research Asset has a different document type.");
            var added = SearchCache.FromDocument(url, draft);
            return new(url, added, SearchCache.PublicRecord(added));
        }
        if (CacheReady && Cache.TryGetAsset(url) is { } existing)
        {
            if (existing.Page != page) throw new ArgumentException("The research Asset has a different document type.");
            return new(url, null, SearchCache.PublicRecord(existing));
        }
        throw new FileNotFoundException("This research Asset is unavailable.");
    }

    internal void CompleteCacheRetention(string url)
    {
        drafts.Remove(url);
        Changed = true;
    }

    public async Task<JsonObject> Edit(string method, string url, JsonObject args, CancellationToken ct)
    {
        if (!IsDraft(url)) throw new UnauthorizedAccessException("Only the current uncommitted research draft can be edited.");
        var item = Read(url);
        using var source = new MemoryStream(item.Bytes, writable: false);
        using var target = new MemoryStream();
        var changes = await PluginRuntime.ApplyAssetEdit(method, source, target, args, ct);
        return ReplaceBytes(url, item, target.ToArray(), changes, ct);
    }

    public async Task<JsonObject> Import(string url, Stream input, CancellationToken ct)
    {
        if (!IsDraft(url)) throw new UnauthorizedAccessException("Only the current uncommitted research draft can be edited.");
        var item = Read(url);
        using var target = new MemoryStream();
        await input.CopyToAsync(target, ct);
        return ReplaceBytes(url, item, target.ToArray(), 1, ct);
    }

    private JsonObject ReplaceBytes(string url, Document item, byte[] bytes, int changes, CancellationToken ct)
    {
        if (!IsDraft(url)) throw new UnauthorizedAccessException("Only the current uncommitted research draft can be edited.");
        if (bytes.Length > MessageAttachments.MaxAssetBytes) throw new IOException("Research Asset is too large.");
        var text = Utf8.GetString(bytes);
        if (item.Page && string.IsNullOrWhiteSpace(text)) throw new ArgumentException("A cached page needs Markdown.");
        if (!item.Page)
        {
            var record = ResultDocument(text);
            PageSource.ValidateUrl(record.GetString("url"));
            if (record.GetString("title").Length == 0) throw new ArgumentException("A search result needs a title.");
            item = item with { Metadata = SearchMetadataStored(record) };
            bytes = Utf8.GetBytes(JsonValues.Serialize(WriteStoredUrlsStored(record)));
            if (bytes.Length > MessageAttachments.MaxAssetBytes) throw new IOException("Research Asset is too large.");
        }
        ct.ThrowIfCancellationRequested();
        Write(url, item with { Bytes = bytes }, ct);
        return new() { ["url"] = url, ["changes"] = changes, ["size"] = bytes.Length };
    }

    internal static Document Encode(JsonObject document, bool page)
    {
        var metadata = ReadStoredUrlsStored(document);
        metadata.Remove("ref");
        metadata.Remove("asset_url");
        metadata.Remove("assetUrl");
        var text = page ? metadata.GetString("content") : JsonValues.Serialize(WriteStoredUrlsStored(metadata));
        metadata.Remove("content");
        var bytes = Utf8.GetBytes(text);
        if (bytes.Length > MessageAttachments.MaxAssetBytes) throw new IOException("Research Asset is too large.");
        return new(page, page ? metadata : SearchMetadataStored(metadata), bytes);
    }

    private Document Read(string url)
    {
        if (GetDraft(url) is { } draft) return draft;
        if (CacheReady && Cache.TryGetAsset(url) is { } asset) return SearchCache.Document(asset);
        var item = Stored(url);
        return new(item.GetBoolean("page"), content.Metadata(item, default), content.Read(item.GetString("hash")));
    }

    private Document? GetDraft(string url)
    {
        if (!IsUrl(url)) throw new ArgumentException("Invalid research Asset URL.");
        return drafts.GetValueOrDefault(url);
    }

    private JsonObject Stored(string url) => Record(url) ?? throw new FileNotFoundException("This research Asset is unavailable.");

    private void Write(string url, Document document, CancellationToken ct)
    {
        if (!drafts.ContainsKey(url))
            throw new UnauthorizedAccessException("Only the current uncommitted research draft can be edited.");
        drafts[url] = document;
    }

    private void Store(string url, Document document, CancellationToken ct = default)
    {
        if (CacheReady)
        {
            if (Cache.TryGetAsset(url) is not null && !drafts.ContainsKey(url))
                throw new UnauthorizedAccessException("Retained research Assets are immutable.");
            var asset = SearchCache.FromDocument(url, document);
            Cache.WriteAsset(asset, publish: false);
            drafts.Remove(url);
            Changed = true;
            return;
        }
        var hash = Hash(document.Bytes);
        var record = new JsonObject
        {
            ["hash"] = hash, ["page"] = document.Page, ["metadata"] = WriteStoredUrlsStored(document.Metadata)
        };
        content.Store(hash, document.Bytes, record, ct);
        shared?.Set(Index, url, record);
        state[Index] ??= new JsonObject();
        state[Index]![url] = record;
        drafts.Remove(url);
        Changed = true;
    }

    internal static JsonObject SearchMetadataStored(JsonObject document) => new()
    {
        ["title"] = document.GetString("title"),
        ["url"] = document.GetString("url"),
        ["snippet"] = document.GetString("snippet")
    };

    internal static string Hash(byte[] bytes) => ContentHash.Hex(bytes);

    internal static JsonObject ResultDocument(string content) => ReadStoredUrlsStored(JsonValues.ParseObject(content));

    internal static JsonObject ReadStoredUrlsStored(JsonObject document)
    {
        var result = (JsonObject)document.DeepClone();
        foreach (var field in new[] { "url", "resolved_url" })
            if (result[field] is JsonObject) GuestResourceUrls.ReadField(result, field, "web");
        return result;
    }

    internal static JsonObject WriteStoredUrlsStored(JsonObject document)
    {
        var result = (JsonObject)document.DeepClone();
        foreach (var field in new[] { "url", "resolved_url" })
            if (result[field] is JsonValue value && value.TryGetValue<string>(out var href) && href.Length != 0)
                result[field] = WebUrl.Parse(href)?.ToJson() ?? throw new InvalidDataException("Invalid research address.");
        return result;
    }
}
