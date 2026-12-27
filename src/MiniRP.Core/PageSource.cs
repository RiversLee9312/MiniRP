using System.Text.Json;
using System.Text.Json.Nodes;
using MiniRP.Protocol;

namespace MiniRP.Core;

/// <summary>Platform I/O for the public Search Skill. Provider credentials stay in the host.</summary>
public sealed class PageSource(HostPort port, LocalPageFetcher? browser, Func<JsonObject> settings)
{
    // Local page reading is available only when the host explicitly attests an
    // isolated browser profile. Hosts that do not report it use API mode only.
    internal bool HasLocalBrowser => browser is not null &&
        settings().GetBoolean("browser_isolated_profile", false);
    // Without an isolated local browser profile the switch degrades to API mode.
    internal string Backend => HasLocalBrowser ? settings().GetString("fetch_backend", "api_then_local") : "api";

    internal static string ValidateUrl(string value)
    {
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https") ||
            WebUrl.Parse(value) is null)
            throw new ArgumentException("An HTTP(S) URL is required.");
        return WebUrl.Parse(value)!.Href;
    }

    internal async Task<JsonObject> FetchLocal(string url, CancellationToken ct)
    {
        var canonical = ValidateUrl(url);
        ct.ThrowIfCancellationRequested();
        if (!HasLocalBrowser)
            throw new InvalidOperationException("Local page fetching requires an isolated browser profile. Use the fetch API.");
        return await browser!.Fetch(canonical, ct);
    }

    private async Task<string> ProviderKey(JsonObject config, string service, CancellationToken ct)
    {
        if (service is not ("deepseek" or "tavily" or "exa" or "brave")) return "";
        if (config.GetBoolean("_research_secret_storage") &&
            (await PluginSecrets.ReadResearchKey(port, service, ct))["value"] is JsonValue value)
            return JsonValues.GetText(value).Trim();
        var key = config.GetObject("research_keys").GetString(service).Trim();
        return key.Length == 0 && service == "deepseek" ? config.GetString("search_key").Trim() : key;
    }

    private Task<JsonObject> Post(string url, string header, string key, JsonObject body, CancellationToken ct) =>
        port.Request(new()
        {
            ["url"] = SkillUrlValue.Write(url, "web"),
            ["method"] = "POST",
            ["headers"] = new JsonObject { [header] = key, ["Content-Type"] = "application/json" },
            ["body"] = JsonValues.Serialize(body),
            ["stream"] = false,
            ["timeout_ms"] = 30000
        }, ct);

    private Task<JsonObject> DeepSeek(string method, JsonObject body, JsonObject config, string key, CancellationToken ct) =>
        Post((config["search_url"] is { } address ? SkillUrlValue.Read(address, "web") : "https://api.deepseek.com").TrimEnd('/') + "/v1/tools/" + method,
            "Authorization", "Bearer " + key, body, ct);

    private async Task<JsonObject> SearchApi(string service, string query, int count, JsonObject config, string key, CancellationToken ct)
    {
        if (service == "deepseek")
            return await DeepSeek("search", new() { ["query"] = query, ["count"] = count }, config, key, ct);
        var response = service switch
        {
            "tavily" => await Post("https://api.tavily.com/search", "Authorization", "Bearer " + key,
                new() { ["query"] = query, ["max_results"] = Math.Min(count, 20), ["search_depth"] = "basic" }, ct),
            "exa" => await Post("https://api.exa.ai/search", "x-api-key", key,
                new() { ["query"] = query, ["numResults"] = count, ["type"] = "auto",
                    ["contents"] = new JsonObject { ["highlights"] = new JsonObject { ["maxCharacters"] = 1000 } } }, ct),
            "brave" => await port.Request(new()
            {
                ["url"] = SkillUrlValue.Write("https://api.search.brave.com/res/v1/web/search?q=" + Uri.EscapeDataString(query) +
                    "&count=" + Math.Min(count, 20) + "&text_decorations=false", "web"),
                ["method"] = "GET",
                ["headers"] = new JsonObject { ["X-Subscription-Token"] = key, ["Accept"] = "application/json" },
                ["stream"] = false, ["timeout_ms"] = 30000
            }, ct),
            _ => throw new InvalidOperationException("Unknown web search provider.")
        };
        var envelope = service == "brave" ? response.GetObject("web") : response;
        if (envelope["results"] is not JsonArray documents)
            throw new IOException("The search API did not return search results.");
        return new() { ["results"] = new JsonArray(documents.OfType<JsonObject>().Select(item => new JsonObject
        {
            ["url"] = item.GetString("url"),
            ["title"] = item.GetString("title"),
            ["snippet"] = service switch
            {
                "tavily" => item.GetString("content"),
                "exa" => string.Join("\n", item.GetArray("highlights").Select(value => JsonValues.GetText(value))),
                _ => item.GetString("description")
            }
        }).ToArray()) };
    }

    private async Task<JsonObject> FetchApi(string service, string url, JsonObject config, string key, CancellationToken ct)
    {
        if (service == "deepseek")
        {
            var result = await DeepSeek("fetch", new() { ["url"] = url }, config, key, ct);
            result["url"] = (WebUrl.Parse(result.GetString("url", url)) ?? WebUrl.Parse(url)!).ToJson();
            if (result.Remove("resolved_url", out var resolved) && WebUrl.Parse(JsonValues.GetText(resolved)) is { } address)
                result["resolved_url"] = address.ToJson();
            return result;
        }
        var response = service switch
        {
            "tavily" => await Post("https://api.tavily.com/extract", "Authorization", "Bearer " + key,
                new() { ["urls"] = new JsonArray(url), ["format"] = "markdown" }, ct),
            "exa" => await Post("https://api.exa.ai/contents", "x-api-key", key,
                new() { ["urls"] = new JsonArray(url), ["text"] = true }, ct),
            _ => throw new InvalidOperationException("Unknown page fetch provider.")
        };
        var document = response.GetArray("results").FirstOrDefault();
        var content = document.GetString(service == "tavily" ? "raw_content" : "text");
        if (string.IsNullOrWhiteSpace(content)) throw new IOException("The page fetch API returned no readable content.");
        return new() { ["url"] = (WebUrl.Parse(document.GetString("url", url)) ?? WebUrl.Parse(url)!).ToJson(), ["title"] = document.GetString("title"), ["content"] = content };
    }

    internal async Task<JsonObject> Fetch(string url, CancellationToken ct)
    {
        var canonical = ValidateUrl(url);
        var config = settings();
        var service = config.GetString("fetch_provider", "deepseek");
        var key = await ProviderKey(config, service, ct);
        if (string.IsNullOrWhiteSpace(key))
            throw new InvalidOperationException("Configure a page fetch API key or use the local browser.");
        if (service is not ("deepseek" or "tavily" or "exa"))
            throw new InvalidOperationException("Unknown page fetch provider.");
        return await FetchApi(service, canonical, config, key, ct);
    }

    internal async Task<JsonArray> Search(string query, int count, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(query)) throw new ArgumentException("Provide a search query.");
        var trimmed = query.Trim();
        count = Math.Clamp(count, 1, 50);
        var config = settings();
        var escaped = Uri.EscapeDataString(trimmed);
        var service = config.GetString("search_provider", "deepseek");
        var key = await ProviderKey(config, service, ct);
        var received = false;
        Exception? lastFailure = null;
        async Task<JsonObject?> TrySearch(Func<Task<JsonObject>> request, string snippetField = "snippet")
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                var response = await request();
                if (response["results"] is not JsonArray documents)
                    throw new IOException("The search service did not return search results.");
                var seen = new HashSet<string>(StringComparer.Ordinal);
                var results = new JsonArray();
                foreach (var item in documents.OfType<JsonObject>())
                {
                    // Provider wire data has textual URL fields; local fixtures may use typed URLs.
                    var url = WebUrl.Read(item["url"]) ??
                        (item["url"] is JsonValue value && value.TryGetValue<string>(out var href) ? WebUrl.Parse(href) : null);
                    if (url is null || !seen.Add(url.Href)) continue;
                    var result = (JsonObject)item.DeepClone();
                    result["url"] = url.ToJson();
                    if (result.Remove("resolved_url", out var resolved) &&
                        (WebUrl.Read(resolved) ?? WebUrl.Parse(JsonValues.GetText(resolved))) is { } address)
                        result["resolved_url"] = address.ToJson();
                    if (snippetField != "snippet") result.Remove(snippetField);
                    result["snippet"] = item.GetString(snippetField);
                    results.AddNode(result);
                    if (results.Count == count) break;
                }
                received |= documents.Count == 0 || results.Count > 0;
                return results.Count > 0 ? new JsonObject { ["results"] = results } : null;
            }
            catch (Exception failure) when (!ct.IsCancellationRequested &&
                failure is IOException or JsonException or InvalidOperationException or OperationCanceledException)
            {
                lastFailure = failure;
                return null;
            }
        }

        if (!string.IsNullOrWhiteSpace(key) &&
            await TrySearch(() => SearchApi(service, trimmed, count, config, key, ct)) is { } paid)
            return paid.GetArray("results");
        if (await TrySearch(() => port.Request(new()
        {
            ["url"] = SkillUrlValue.Write("https://api.mwmbl.org/api/v2/search/?q=" + escaped, "web"),
            ["method"] = "GET",
            ["headers"] = new JsonObject { ["Accept"] = "application/json" },
            ["stream"] = false,
            ["timeout_ms"] = 30000
        }, ct), "content") is { } free)
            return free.GetArray("results");
        // Search engines are never driven through the local browser and no model
        // rewrites queries. An explicit empty provider outcome stays empty.
        if (received) return new JsonArray();
        throw new IOException("Search APIs were unavailable.", lastFailure);
    }
}
