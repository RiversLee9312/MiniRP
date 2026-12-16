using System.Text;
using System.Text.Json.Nodes;
using Org.BouncyCastle.Crypto.Digests;

namespace MiniRP.Core;

/// <summary>Branch state names immutable payloads. Drafts stay in memory until a cache operation retains them.</summary>
internal sealed class ResearchAssets(Workspace workspace, JsonObject state, PresetResearch? shared = null)
{
    internal const string Area = "research-assets";
    internal const string Index = "research_assets";
    internal const string Library = PresetKnowledge.Prefix + "research";
    private const string Prefix = "minirp://assets/minirp.base/research-";
    private static readonly UTF8Encoding Utf8 = ResearchLibrary.Utf8;
    private sealed record Document(bool Page, JsonObject Metadata, byte[] Bytes);
    private readonly Dictionary<string, Document> drafts = new(StringComparer.Ordinal);
    private readonly ResearchLibrary content = new(workspace.Root, WorkspaceIds.Require(workspace.PresetId));
    public bool Changed { get; private set; }
    internal static bool NeedsMigration(JsonObject state) => state.GetObject("pages").Any(item => item.Value is JsonObject) ||
        state.GetObject("search_cache").Any(item => item.Value is JsonArray results && results.Any(result => result is JsonObject));

    internal IEnumerable<(string Url, string Title, string Category, string Description)> Entries(CancellationToken ct)
    {
        var available = shared?.Read() ?? state;
        var pages = available.GetObject("pages").Select(item => (Address: item.Key, Url: JsonValues.GetText(item.Value), Page: true));
        var results = available.GetObject("search_cache").Where(item => item.Value is JsonArray)
            .SelectMany(item => ((JsonArray)item.Value!).Select(value => (Address: item.Key, Url: JsonValues.GetText(value), Page: false)));
        foreach (var entry in pages.Concat(results).GroupBy(item => item.Url, StringComparer.Ordinal))
        {
            ct.ThrowIfCancellationRequested();
            if (!IsUrl(entry.Key) || available[Index]?[entry.Key] is not JsonObject record) continue;
            var first = entry.First();
            var page = first.Page;
            JsonObject metadata;
            try
            {
                metadata = content.Metadata(record, ct);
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
        if (!item.Page && JsonValues.ParseObject(text).GetString("url") != JsonValues.ParseObject(Utf8.GetString(item.Bytes)).GetString("url"))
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

    public string Draft(JsonObject document, bool page)
    {
        var url = Prefix + Guid.NewGuid().ToString("N");
        var encoded = Encode(document, page);
        if (shared is null) drafts.Add(url, encoded);
        else Store(url, encoded);
        return url;
    }

    public bool Contains(string url) => IsUrl(url) && (drafts.ContainsKey(url) || Record(url) is not null);

    private JsonObject? Record(string url) => (shared?.Read()[Index]?[url] ?? state[Index]?[url]) as JsonObject;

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
        var pages = state.GetObject("pages");
        foreach (var (url, node) in pages.ToArray())
            if (node is JsonObject page && page.GetString("content").Length > 0)
            {
                var copy = (JsonObject)page.DeepClone();
                WebPageMarkdown.Normalize(copy, url);
                pages[url] = Retain(copy, page: true);
            }

        foreach (var (query, node) in state.GetObject("search_cache"))
            if (node is JsonArray results)
                for (var i = 0; i < results.Count; i++)
                    if (results[i] is JsonObject item && item.GetString("url").Length > 0)
                        results[i] = Retain(item, page: false);
    }

    internal LibraryDb ReadOnlyLibrary(Action<string> grant, CancellationToken ct)
    {
        var snapshot = shared?.Read() ?? state;
        var source = new ResearchAssets(workspace, snapshot);
        var projection = SearchTurn.ResearchProjection(snapshot, url =>
        {
            ct.ThrowIfCancellationRequested();
            var result = SearchTurn.PreviewDocument(source.DocumentAt(url), 512);
            grant(url);
            return result;
        }, ct);
        try { projection.SealReadOnly(); return projection; }
        catch { projection.Dispose(); throw; }
    }

    public JsonObject DocumentAt(string url)
    {
        var item = Read(url);
        var document = item.Page ? (JsonObject)item.Metadata.DeepClone()
            : JsonValues.ParseObject(Utf8.GetString(item.Bytes));
        if (item.Page) document["content"] = Utf8.GetString(item.Bytes);
        document["asset_url"] = url;
        return document;
    }

    public PluginRuntime.AssetContent Open(string url)
    {
        var item = GetDraft(url);
        if (item is not null)
            return new(Mime(item.Page), item.Bytes.Length, ct => PluginRuntime.ReadBytes(item.Bytes, ct),
                Name: Name(item.Page, item.Metadata), Writable: true);
        var record = Stored(url);
        var page = record.GetBoolean("page");
        return content.Asset(record.GetString("hash"), Mime(page), Name(page, record.GetObject("metadata")), writable: true);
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

    internal string CopyFrom(ResearchAssets source, string url, bool page, CancellationToken ct, bool dryRun)
    {
        var document = source.Read(url);
        if (document.Page != page) throw new ArgumentException("The research Asset has a different document type.");
        if (!dryRun) Store(url, document, ct);
        return url;
    }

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

    public async Task<JsonObject> Edit(string method, string url, JsonObject args, CancellationToken ct)
    {
        var item = Read(url);
        using var source = new MemoryStream(item.Bytes, writable: false);
        using var target = new MemoryStream();
        var changes = await PluginRuntime.ApplyAssetEdit(method, source, target, args, ct);
        return ReplaceBytes(url, item, target.ToArray(), changes, ct);
    }

    public async Task<JsonObject> Import(string url, Stream input, CancellationToken ct)
    {
        var item = Read(url);
        using var target = new MemoryStream();
        await input.CopyToAsync(target, ct);
        return ReplaceBytes(url, item, target.ToArray(), 1, ct);
    }

    private JsonObject ReplaceBytes(string url, Document item, byte[] bytes, int changes, CancellationToken ct)
    {
        if (bytes.Length > MessageAttachments.MaxAssetBytes) throw new IOException("Research Asset is too large.");
        var text = Utf8.GetString(bytes);
        if (item.Page && string.IsNullOrWhiteSpace(text)) throw new ArgumentException("A cached page needs Markdown.");
        if (!item.Page)
        {
            var record = JsonValues.ParseObject(text);
            SearchAgent.ValidateUrl(record.GetString("url"));
            if (record.GetString("title").Length == 0) throw new ArgumentException("A search result needs a title.");
            item = item with { Metadata = SearchMetadata(record) };
        }
        ct.ThrowIfCancellationRequested();
        Write(url, item with { Bytes = bytes }, ct);
        return new() { ["url"] = url, ["changes"] = changes, ["size"] = bytes.Length };
    }

    private static Document Encode(JsonObject document, bool page)
    {
        var metadata = (JsonObject)document.DeepClone();
        metadata.Remove("ref");
        metadata.Remove("asset_url");
        var text = page ? metadata.GetString("content") : JsonValues.Serialize(metadata);
        metadata.Remove("content");
        var bytes = Utf8.GetBytes(text);
        if (bytes.Length > MessageAttachments.MaxAssetBytes) throw new IOException("Research Asset is too large.");
        return new(page, page ? metadata : SearchMetadata(metadata), bytes);
    }

    private Document Read(string url)
    {
        if (GetDraft(url) is { } draft) return draft;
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
        if (Record(url) is not null)
            Store(url, document, ct);
        else
            drafts[url] = document;
    }

    private void Store(string url, Document document, CancellationToken ct = default)
    {
        var hash = Hash(document.Bytes);
        var record = new JsonObject
        {
            ["hash"] = hash, ["page"] = document.Page, ["metadata"] = document.Metadata.DeepClone()
        };
        content.Store(hash, document.Bytes, record, ct);
        shared?.Set(Index, url, record);
        state[Index] ??= new JsonObject();
        state[Index]![url] = record;
        drafts.Remove(url);
        Changed = true;
    }

    private static JsonObject SearchMetadata(JsonObject document) => new()
    {
        ["title"] = document.GetString("title"),
        ["url"] = document.GetString("url"),
        ["snippet"] = document.GetString("snippet")
    };

    internal static string Hash(byte[] bytes) => ContentHash.Hex(bytes);
}
