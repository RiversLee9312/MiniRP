using System.Text.Json;
using System.Text.Json.Nodes;

namespace MiniRP.Core;

/// <summary>Execution-scoped host search context. All durable cache writes use SearchCache transactions.</summary>
internal sealed partial class SearchTurn
{
    private readonly Workspace workspace;
    private readonly AgentSession session;
    private readonly PresetResearch? shared;
    private readonly SearchCache cache;
    private JsonObject initial;
    private readonly bool persist;
    private static readonly string[] CacheSections = [ResearchAssets.Index, "pages", "search_cache"];
    private static readonly string[] DocumentFields =
        ["url", "resolved_url", "resolvedUrl", "title", "snippet", "date", "source", "credibility",
            "completeness", "content", "total_chars", "totalChars"];
    private bool changed;

    public SearchTurn(string mode, string target, Workspace workspace, AgentSession session, JsonObject? initialState = null,
        PresetResearch? shared = null, bool persist = true)
    {
        this.persist = persist;
        this.workspace = workspace;
        this.session = session;
        this.shared = shared;
        if (shared is not null)
        {
            cache = shared.EnsureSearchCache();
        }
        else
        {
            cache = SearchCache.ForRoom(workspace);
            if (initialState is null) cache.EnsureMigrated();
        }
        initial = (JsonObject)(initialState ?? workspace.State).DeepClone();
        State = (JsonObject)initial.DeepClone();
        foreach (var key in new[] { "pages", "search_cache" })
        {
            if (State[key] is not JsonObject)
            {
                State[key] = new JsonObject();
            }
        }
        Assets = new(workspace, State, shared);
    }

    internal static async Task<JsonObject> InContext(AgentSession agent, SearchTurn turn, PageSource web, Func<Task<JsonObject>> run)
    {
        if (!turn.Enabled || agent.Assets is not { } assets) return await run();
        var previous = assets.Research;
        assets.Research = new(turn, web);
        try { return await run(); }
        finally { assets.Research = previous; }
    }

    internal bool Enabled => workspace.SearchEnabled;
    internal string LibraryContext => shared is null ? "room" : "preset";
    internal JsonObject State
    {
        get;
    }
    internal ResearchAssets Assets { get; }
    internal SearchCache SearchCache => cache;
    public bool Changed => Assets.Changed || changed;

    internal void Commit(Workspace workspace)
    {
        lock (workspace.RoomGate)
        {
            var current = (JsonObject)workspace.State.DeepClone();
            MergeInto(current);
            workspace.Commit(current);
        }
    }

    internal void MergeInto(JsonObject current, PresetResearch? destination = null)
    {
        foreach (var section in CacheSections)
        {
            var before = initial.GetObject(section);
            foreach (var (key, value) in State.GetObject(section))
            {
                if (value is null || JsonNode.DeepEquals(before[key], value)) continue;
                if (current[section] is not JsonObject) current[section] = new JsonObject();
                current[section]![key] = value.DeepClone();
                destination?.Set(section, key, value);
            }
        }
    }

    private static string UrlText(JsonObject document, params string[] fields)
    {
        foreach (var field in fields)
        {
            if (document[field] is not { } value) continue;
            if (WebUrl.Read(value) is { } typed) return typed.Href;
            if (value is JsonValue text && text.TryGetValue<string>(out var raw) &&
                WebUrl.Parse(raw) is { } parsed) return parsed.Href;
        }
        return "";
    }

    private static JsonObject FilterDocument(JsonObject document, bool page)
    {
        var filtered = new JsonObject();
        foreach (var field in DocumentFields)
        {
            if (document[field] is not { } value) continue;
            var output = field switch
            {
                "resolved_url" or "resolvedUrl" => "resolved_url",
                "total_chars" or "totalChars" => "totalChars",
                _ => field
            };
            if (filtered.ContainsKey(output)) continue;
            if (output is "url") { if (UrlText(document, field) is { Length: > 0 } url) filtered["url"] = url; continue; }
            if (output is "resolved_url") { if (UrlText(document, field) is { Length: > 0 } url) filtered["resolved_url"] = url; continue; }
            if (output is "totalChars")
            {
                if (value is JsonValue number && number.TryGetValue<int>(out var count) && count >= 0)
                    filtered[output] = count;
                continue;
            }
            if (value is JsonValue text && text.TryGetValue<string>(out var content)) filtered[output] = content;
        }
        _ = page;
        return filtered;
    }

    private void Grant(JsonObject record)
    {
        if (record["assetUrl"] is not JsonObject reference) return;
        if (reference["href"] is not JsonValue hrefValue || !hrefValue.TryGetValue<string>(out var href)) return;
        if (ResearchAssets.IsUrl(href)) session.Assets?.GrantResearch(href);
    }

    private JsonObject DeliverRecord(JsonObject record)
    {
        var copy = (JsonObject)record.DeepClone();
        if (!copy.ContainsKey("assetUrl") || copy.ContainsKey("asset_url")) copy = PluginRuntime.PublicResult(copy);
        Grant(copy);
        return copy;
    }

    private JsonObject Record(SearchCache.CacheAsset asset)
    {
        var record = SearchCache.PublicRecord(asset);
        return record;
    }

    private static bool ExplicitlyTruncated(JsonObject document)
    {
        foreach (var field in new[] { "truncated", "is_truncated", "content_truncated", "truncated_by_provider" })
            if (document[field] is JsonValue flag && flag.TryGetValue<bool>(out var marked) && marked) return true;
        foreach (var field in new[] { "completeness", "status", "finish_reason" })
            if (document.GetString(field).ToLowerInvariant() is "truncated" or "incomplete") return true;
        var total = document["total_chars"] is JsonValue snake && snake.TryGetValue<int>(out var snakeTotal) ? snakeTotal :
            document["totalChars"] is JsonValue camel && camel.TryGetValue<int>(out var camelTotal) ? camelTotal : -1;
        return total >= 0 && total > document.GetString("content").Length;
    }

    internal async Task<JsonObject> SearchAsync(PageSource source, string query, int limit, CancellationToken ct)
    {
        if (!Enabled) throw new UnauthorizedAccessException("Search is disabled for this preset.");
        var trimmed = query.Trim();
        if (trimmed.Length == 0) throw new ArgumentException("Provide a search query.");
        limit = Math.Clamp(limit, 1, 50);
        ct.ThrowIfCancellationRequested();
        if (cache.GetQuery(trimmed) is JsonArray cached && cached.Count > 0)
        {
            return new JsonObject
            {
                ["results"] = new JsonArray(cached.OfType<JsonObject>().Take(limit)
                    .Select(record => (JsonNode?)DeliverRecord(record)).ToArray())
            };
        }
        var results = await source.Search(trimmed, limit, ct);
        var assets = new List<SearchCache.CacheAsset>();
        var records = new JsonArray();
        foreach (var item in results.OfType<JsonObject>())
        {
            var document = FilterDocument(item, page: false);
            if (WebUrl.Parse(document.GetString("url")) is not { } address) continue;
            document["url"] = address.ToJson();
            if (document["resolved_url"] is { } resolved)
            {
                if (WebUrl.Parse(document.GetString("resolved_url")) is { } target) document["resolved_url"] = target.ToJson();
                else document.Remove("resolved_url");
                _ = resolved;
            }
            var asset = SearchCache.Encode(document, SearchCache.NewAssetUrl(), page: false);
            assets.Add(asset);
            records.AddNode(Record(asset));
        }
        if (assets.Count > 0)
        {
            cache.WriteRetained(assets, new Dictionary<string, JsonObject>(StringComparer.Ordinal),
                new Dictionary<string, JsonArray>(StringComparer.Ordinal) { [trimmed] = (JsonArray)records.DeepClone() });
            foreach (var record in records.OfType<JsonObject>()) Grant(record);
            changed = true;
        }
        return new JsonObject { ["results"] = records };
    }

    internal async Task<JsonObject> FetchAsync(PageSource source, string url, string? backend, CancellationToken ct)
    {
        if (!Enabled) throw new UnauthorizedAccessException("Search is disabled for this preset.");
        var requestedUrl = PageSource.ValidateUrl(url);
        var requested = string.IsNullOrWhiteSpace(backend) ? "auto" : backend.Trim().ToLowerInvariant();
        if (requested is not ("auto" or "api" or "local" or "api_then_local"))
            throw new ArgumentException("Unknown page fetch backend.");
        ct.ThrowIfCancellationRequested();
        if (requested == "auto" && cache.GetPage(requestedUrl) is JsonObject cachedPage)
            return DeliverRecord(cachedPage);

        var effective = requested == "auto" ? source.Backend : requested;
        if (effective == "local" && !source.HasLocalBrowser)
        {
            if (requested == "auto") effective = "api";
            else throw new InvalidOperationException("Local page fetching requires an isolated browser profile. Use the fetch API.");
        }
        JsonObject? apiDocument = null;
        Exception? apiFailure = null;
        if (effective is "api" or "api_then_local")
        {
            try
            {
                var fetched = await source.Fetch(requestedUrl, ct);
                if (string.IsNullOrWhiteSpace(fetched.GetString("content")))
                    throw new IOException("The page fetch API returned no readable content.");
                apiDocument = fetched;
            }
            catch (Exception failure) when (!ct.IsCancellationRequested &&
                failure is IOException or InvalidOperationException or OperationCanceledException or JsonException)
            {
                apiFailure = failure;
            }
        }
        JsonObject? page = null;
        if (effective == "local")
        {
            page = await source.FetchLocal(requestedUrl, ct);
        }
        else if (apiDocument is not null && !ExplicitlyTruncated(apiDocument))
        {
            if (apiDocument.GetString("completeness").Length == 0) apiDocument["completeness"] = "unknown";
            page = apiDocument;
        }
        else
        {
            var truncated = apiDocument is not null;
            if (effective == "api_then_local" && source.HasLocalBrowser)
            {
                try { page = await source.FetchLocal(requestedUrl, ct); }
                catch (Exception localFailure) when (!ct.IsCancellationRequested)
                {
                    if (apiDocument is null)
                        throw new IOException(apiFailure?.Message ?? "The page fetch API and local browser were unavailable.",
                            apiFailure ?? localFailure);
                    apiDocument["completeness"] = "truncated";
                    page = apiDocument;
                }
            }
            else if (truncated)
            {
                apiDocument!["completeness"] = "truncated";
                page = apiDocument;
            }
            else if (apiFailure is not null) throw apiFailure;
            else throw new IOException("The page fetch API returned no readable content.");
        }
        if (page is null) throw new IOException("The fetched page contains no readable content.");

        var captured = WebUrl.Parse(UrlText(page, "url")) ?? WebUrl.Parse(requestedUrl)!;
        var resolved = WebUrl.Parse(UrlText(page, "resolved_url")) ?? captured;
        var document = FilterDocument(page, page: true);
        document["url"] = requestedUrl;
        document["resolved_url"] = resolved.Href;
        if (document.GetString("title").Length == 0) document["title"] = "";
        WebPageMarkdown.Normalize(document, requestedUrl);
        document["url"] = WebUrl.Parse(requestedUrl)!.ToJson();
        document["resolved_url"] = resolved.ToJson();
        var content = document.GetString("content");
        if (string.IsNullOrWhiteSpace(content)) throw new IOException("The fetched page contains no readable content.");
        if (document.GetString("completeness").Length == 0) document["completeness"] = "unknown";
        document["content"] = content;

        var asset = SearchCache.Encode(document, SearchCache.NewAssetUrl(), page: true);
        var record = Record(asset);
        cache.WriteRetained([asset],
            new Dictionary<string, JsonObject>(StringComparer.Ordinal) { [requestedUrl] = (JsonObject)record.DeepClone() },
            new Dictionary<string, JsonArray>(StringComparer.Ordinal));
        Grant(record);
        changed = true;
        return record;
    }

    internal JsonNode? Cached(JsonObject arguments)
    {
        if (arguments.GetString("url") is { Length: > 0 } url)
        {
            if (WebUrl.Parse(url) is not { } address) return null;
            var page = cache.GetPage(address.Href);
            return page is null ? null : DeliverRecord(page);
        }
        var matches = cache.GetQuery(arguments.GetString("query"));
        if (matches is null) return null;
        return new JsonObject
        {
            ["results"] = new JsonArray(matches.OfType<JsonObject>()
                .Select(record => (JsonNode?)DeliverRecord(record)).ToArray())
        };
    }

    internal JsonObject RetainCache(JsonObject args)
    {
        var key = args.GetString("key");
        var urls = args.GetArray("urls");
        if (string.IsNullOrWhiteSpace(key)) throw new ArgumentException("A cache key is required.");
        if (args.GetBoolean("page"))
        {
            PageSource.ValidateUrl(key);
            var address = AssetUrlValue.Read(urls.Single());
            var document = Assets.DocumentAt(address);
            if (document.GetString("content").Length == 0) throw new ArgumentException("A cached page needs content.");
            var prepared = Assets.PrepareCacheRetention(document, page: true);
            var canonical = WebUrl.Parse(key)?.Href ?? throw new ArgumentException("A cached page needs a web URL.");
            cache.WriteRetained(prepared.Asset is null ? [] : [prepared.Asset],
                new Dictionary<string, JsonObject>(StringComparer.Ordinal) { [canonical] = prepared.Record },
                new Dictionary<string, JsonArray>(StringComparer.Ordinal));
            Assets.CompleteCacheRetention(prepared.Url);
        }
        else
        {
            var stored = new JsonArray();
            var added = new List<SearchCache.CacheAsset>();
            var seenAssets = new HashSet<string>(StringComparer.Ordinal);
            var retained = new List<string>();
            foreach (var address in urls.Select(AssetUrlValue.Read))
            {
                var document = Assets.DocumentAt(address);
                var prepared = Assets.PrepareCacheRetention(document, page: false);
                if (prepared.Asset is not null && seenAssets.Add(prepared.Asset.Url)) added.Add(prepared.Asset);
                retained.Add(prepared.Url);
                stored.AddNode(prepared.Record);
            }
            cache.WriteRetained(added, new Dictionary<string, JsonObject>(StringComparer.Ordinal),
                new Dictionary<string, JsonArray>(StringComparer.Ordinal) { [key] = stored });
            foreach (var url in retained.Distinct(StringComparer.Ordinal)) Assets.CompleteCacheRetention(url);
        }
        changed = true;
        return new() { ["cached"] = true };
    }

}
