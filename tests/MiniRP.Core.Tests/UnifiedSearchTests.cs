using System.Text.Json.Nodes;
using MiniRP.Core;
using MiniRP.Desktop;

namespace MiniRP.Core.Tests;

[TestClass]
public sealed class UnifiedSearchTests
{
    private static readonly JsonObject ApiSettings = new()
    {
        ["search_key"] = "fixture",
        ["search_url"] = WebUrl.Parse("http://research.fixture.invalid")!.ToJson(),
        ["fetch_backend"] = "api_then_local",
        ["browser_isolated_profile"] = true
    };

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void LegacySearchSwitchAndRetiredTemplatesMigrateWithBackup(bool legacySearch)
    {
        var directory = Directory.CreateTempSubdirectory("minirp-search-switch-");
        try
        {
            var root = directory.FullName;
            var workspace = new Workspace(root, seedDefaultPreset: false);
            var id = WorkspaceIds.New();
            Func<string, string, string, KeyValuePair<string, JsonNode?>> local = (role, name, instructions) => new(
                $"minirp://assets/minirp.preset/agent-{id.Replace("-", "")}-{role}",
                new JsonObject { ["url"] = AssetUrlValue.Write($"minirp://assets/minirp.preset/agent-{id.Replace("-", "")}-{role}"),
                    ["role"] = role, ["name"] = name, ["instructions"] = instructions });
            var assets = new JsonObject { };
            foreach (var pair in new[]
                     {
                         local("chat", "ChatAgent", "Keep the voice."),
                         local("search", "SearchAgent", "Old search persona."),
                         local("fetch", "BrowserAgent", "Old browser persona.")
                     }) assets[pair.Key] = pair.Value!.DeepClone();
            var legacy = new JsonObject
            {
                ["id"] = id, ["name"] = "Legacy preset", ["agentic_search"] = legacySearch,
                ["agentTemplates"] = new JsonObject
                {
                    ["chat"] = AssetUrlValue.Write($"minirp://assets/minirp.preset/agent-{id.Replace("-", "")}-chat"),
                    ["search"] = AssetUrlValue.Write("minirp://assets/minirp.base/agent-search"),
                    ["fetch"] = AssetUrlValue.Write("minirp://assets/minirp.base/agent-browser")
                },
                ["agentTemplateAssets"] = assets
            };
            var path = PresetLibrary.Location(root, id);
            var original = LibraryDb.Document("preset", legacy);
            File.WriteAllBytes(path, original);

            var config = PresetLibrary.Read(root, id);
            Assert.IsTrue(config.GetBoolean("search_enabled"));
            Assert.IsFalse(config.ContainsKey("agentic_search"));
            Assert.IsFalse(config.GetObject("agentTemplates").ContainsKey("search"));
            Assert.IsFalse(config.GetObject("agentTemplates").ContainsKey("fetch"));
            Assert.IsTrue(config.GetObject("agentTemplates").ContainsKey("chat"));
            Assert.IsFalse(config.GetObject("agentTemplateAssets").Any(pair => pair.Value.GetString("role") is "search" or "fetch"));
            CollectionAssert.AreEqual(original, File.ReadAllBytes(path + ".before-search-migration"));
            workspace.UsePreset(id);
            Assert.IsTrue(workspace.SearchEnabled);
            CollectionAssert.DoesNotContain(AgentTemplate.Roles, "search");
            CollectionAssert.DoesNotContain(AgentTemplate.Roles, "fetch");
            Assert.AreEqual($"minirp://assets/minirp.preset/agent-{id.Replace("-", "")}-chat",
                AssetUrlValue.Read(workspace.Config.GetObject("agentTemplates")["chat"]));
        }
        finally { directory.Delete(true); }
    }

    [TestMethod]
    public void ExplicitSearchSwitchWinsWhenLegacyFieldIsRemoved()
    {
        var directory = Directory.CreateTempSubdirectory("minirp-search-explicit-");
        try
        {
            var root = directory.FullName;
            var workspace = new Workspace(root, seedDefaultPreset: false);
            var id = WorkspaceIds.New();
            var config = Workspace.Default();
            config["id"] = id;
            config["agentic_search"] = true;
            config["search_enabled"] = false;
            PresetLibrary.Write(root, id, config);
            var saved = PresetLibrary.Read(root, id);
            Assert.IsFalse(saved.GetBoolean("search_enabled"));
            Assert.IsFalse(saved.ContainsKey("agentic_search"));
            workspace.UsePreset(id);
            Assert.IsFalse(workspace.SearchEnabled);
        }
        finally { directory.Delete(true); }
    }

    [TestMethod]
    public void NewPresetsDefaultToSearchEnabled()
    {
        var directory = Directory.CreateTempSubdirectory("minirp-search-default-");
        try
        {
            var workspace = new Workspace(directory.FullName);
            Assert.IsTrue(workspace.SearchEnabled);
            workspace.UsePreset(workspace.InitialPreset().Id);
            Assert.IsTrue(workspace.Config.GetBoolean("search_enabled"));
            Assert.IsFalse(workspace.Config.ContainsKey("agentic_search"));
        }
        finally { directory.Delete(true); }
    }

    [TestMethod]
    public async Task SearchSwitchOffHidesSearchSkillWhileExistingCacheRemainsReadable()
    {
        await using var engine = new Engine(ExtensionTestFixtures.NewRoot());
        using var scripts = new PluginScripts();
        ExtensionTestFixtures.Configure(engine);
        var config = (JsonObject)engine.Workspace.Config.DeepClone();
        config["search_enabled"] = false;
        engine.Workspace.CommitConfig(config);
        engine.Dispatch(new() { ["op"] = "select_chat", ["preset"] = engine.Workspace.PresetId });
        await ExtensionTestFixtures.Until(engine, "loaded", scripts);
        var cache = SearchCache.ForRoom(engine.Workspace);
        cache.EnsureMigrated();
        var text = "# Existing page\n\nCached body stays readable.";
        var asset = new SearchCache.CacheAsset(SearchCache.NewAssetUrl(),
            ResearchAssets.Hash(ResearchLibrary.Utf8.GetBytes(text)), true,
            new JsonObject { ["title"] = "Existing page", ["url"] = WebUrl.Parse("https://fixture.invalid/cached")!.ToJson() }, text);
        var record = SearchCache.PublicRecord(asset);
        cache.WriteRetained([asset], new Dictionary<string, JsonObject>(StringComparer.Ordinal)
            { ["https://fixture.invalid/cached"] = record },
            new Dictionary<string, JsonArray>(StringComparer.Ordinal)
            {
                ["cached query"] = new JsonArray(record.DeepClone())
            });
        var before = File.ReadAllBytes(cache.FilePath);

        engine.Dispatch(new() { ["op"] = "message", ["text"] = "Read the old cache." });
        var request = await ExtensionTestFixtures.NextModel(engine, scripts);
        Assert.IsFalse(ExtensionTestFixtures.HasSkill(request, "Search"));
        Assert.IsFalse(ExtensionTestFixtures.Offers(request, "search"));
        Assert.IsFalse(ExtensionTestFixtures.Offers(request, "openUrl"));
        Assert.IsFalse(ExtensionTestFixtures.Offers(request, "realSearch"));
        Assert.IsFalse(ExtensionTestFixtures.Offers(request, "realFetch"));
        Assert.IsFalse(request.GetString("body").Contains("SearchFull", StringComparison.Ordinal));
        ExtensionTestFixtures.ReplyTool(engine, request, CodeMode.Name, new()
        {
            ["code"] = $$"""
                let searchDenied = false;
                try { await api.Skills.open("Search"); } catch { searchDenied = true; }
                const oldUrl = parseURL({{JsonValues.Serialize(SearchCache.LegacyLibrary)}}, "asset");
                const newUrl = await api.Storage.getLibraryAssetURL("searchCache", {context:"room"});
                let writeDenied = false;
                try {
                    await using edit = await api.Library.modify(newUrl);
                    await Transform.insert([], "cached query").apply(edit.tables["queries"]);
                    await edit.finish();
                } catch { writeDenied = true; }
                await using oldRead = await api.Library.read(oldUrl);
                await using newRead = await api.Library.read(newUrl);
                const [oldResults] = await Selector.where(Selector.key().eq("cached query")).select(oldRead.tables.queries).result();
                const [newResults] = await Selector.where(Selector.key().eq("cached query")).select(newRead.tables.queries).result();
                const address = parseURL("https://fixture.invalid/cached", "web");
                const [oldPage] = await Selector.where(Selector.key().eq(address)).select(oldRead.tables.pages).result();
                return { searchDenied, writeDenied, old: oldResults.length, fresh: newResults.length,
                    page: oldPage.content, assetUrl: newResults[0].assetUrl.href };
                """
        });
        var read = await ExtensionTestFixtures.NextModel(engine, scripts);
        var result = JsonValues.ParseObject(JsonValues.ParseObject(read.GetString("body"))
            .GetArray("messages").Last(message => message.GetString("role") == "tool").GetString("content"));
        Assert.IsTrue(result.GetBoolean("searchDenied"), result.ToJsonString());
        Assert.IsTrue(result.GetBoolean("writeDenied"), result.ToJsonString());
        Assert.AreEqual(1, result.GetInt32("old"));
        Assert.AreEqual(1, result.GetInt32("fresh"));
        Assert.AreEqual(text, result.GetString("page"));
        Assert.AreEqual(asset.Url, result.GetString("assetUrl"));
        CollectionAssert.AreEqual(before, File.ReadAllBytes(cache.FilePath));
        ExtensionTestFixtures.Reply(engine, read, "The cache is readable.");
        await ExtensionTestFixtures.Until(engine, "completed", scripts);
    }

    [TestMethod]
    public async Task SearchSwitchOnExposesOnlyTheUnifiedSearchSkillAndHostWritesCache()
    {
        await using var engine = new Engine(ExtensionTestFixtures.NewRoot());
        using var scripts = new PluginScripts();
        engine.Dispatch(new() { ["op"] = "configure",
            ["provider"] = new JsonObject { ["url"] = WebUrl.Parse("http://fixture.invalid/v1")!.ToJson(), ["model"] = "fixture" },
            ["settings"] = ApiSettings.DeepClone() });
        engine.Dispatch(new() { ["op"] = "message", ["text"] = "Check the search tools." });
        var request = await ExtensionTestFixtures.NextModel(engine, scripts);
        Assert.IsTrue(ExtensionTestFixtures.HasSkill(request, "Search"));
        foreach (var removed in new[] { "SearchFull", "SearchWorkflow", "BrowserFetchWorkflow", "BrowserSearchWorkflow", "Browser" })
            Assert.IsFalse(ExtensionTestFixtures.HasSkill(request, removed), removed);
        Assert.IsTrue(ExtensionTestFixtures.Offers(request, "search"));
        Assert.IsTrue(ExtensionTestFixtures.Offers(request, "openUrl"));
        foreach (var removed in new[] { "realSearch", "realFetch", "submitSearchResults", "submitPage", "failRequest",
                     "finishSearch", "finishFetch", "browserNavigate", "capturePage" })
            Assert.IsFalse(ExtensionTestFixtures.Offers(request, removed), removed);
        var body = request.GetString("body");
        Assert.IsFalse(body.Contains("SearchFull", StringComparison.Ordinal));
        StringAssert.Contains(body, "Search Skill");

        // The public Search Skill calls the host cache writer through standard transactions.
        ExtensionTestFixtures.ReplyTool(engine, request, CodeMode.Name, new()
        {
            ["code"] = """
                const web = await api.Skills.open("Search");
                return await web.search({query:"  host transaction  ", limit:2});
                """
        });
        var api = await ExtensionTestFixtures.NextModel(engine, scripts);
        StringAssert.EndsWith(SkillUrlValue.Read(api["url"], "web"), "/v1/tools/search");
        var sent = JsonValues.ParseObject(api.GetString("body"));
        Assert.AreEqual("host transaction", sent.GetString("query"));
        Assert.AreEqual(2, sent.GetInt32("count"));
        var longSnippet = new string('s', 14000) + "-end";
        engine.Dispatch(new() { ["op"] = "io_reply", ["id"] = api.GetString("id"), ["done"] = true,
            ["data"] = JsonValues.Serialize(new JsonObject { ["results"] = new JsonArray(
                new JsonObject { ["url"] = "https://fixture.invalid/hit", ["title"] = "Hit", ["snippet"] = longSnippet }) }) });
        var done = await ExtensionTestFixtures.NextModel(engine, scripts);
        ExtensionTestFixtures.Reply(engine, done, "Cache checked.");
        await ExtensionTestFixtures.Until(engine, "completed", scripts);
        var cache = SearchCache.ForRoom(engine.Workspace);
        var stored = cache.GetQuery("host transaction")!;
        Assert.HasCount(1, stored);
        Assert.AreEqual("Hit", stored[0]!.GetString("title"));
        Assert.AreEqual(longSnippet, stored[0]!.GetString("snippet"));
        Assert.IsTrue(ResearchAssets.IsUrl(AssetUrlValue.Read(stored[0]!["assetUrl"])));
        Assert.IsFalse(engine.Workspace.State.ContainsKey("search_cache"));
    }

    [TestMethod]
    public async Task FetchUsesApiWhenSuccessfulAndDoesNotTouchTheBrowser()
    {
        var full = "# API page\n\n" + new string('A', 26000) + "\nEND";
        using var fixture = WebFixture("chat", (url, body) => url.EndsWith("/v1/tools/fetch")
            ? (200, JsonValues.Serialize(new JsonObject { ["url"] = urlFromRequest(body), ["title"] = "API page", ["content"] = full }))
            : (500, "{}"));
        var page = await fixture.Turn.FetchAsync(fixture.Source, "https://fixture.invalid/api", "auto", default);
        Assert.AreEqual("API page", page.GetString("title"));
        Assert.AreEqual(full, page.GetString("content"));
        Assert.AreEqual("unknown", page.GetString("completeness"));
        Assert.IsEmpty(fixture.BrowserRequests);
        Assert.HasCount(1, fixture.HttpRequests);
        var cache = SearchCache.ForRoom(fixture.World);
        Assert.AreEqual(full, cache.GetPage("https://fixture.invalid/api")!.GetString("content"));
    }

    [TestMethod]
    [DataRow("truncated")]
    [DataRow("total_chars")]
    [DataRow("empty")]
    [DataRow("failure")]
    public async Task FetchFallsBackToModelFreeLocalBrowserOnlyForFailureEmptyOrExplicitTruncation(string kind)
    {
        const string url = "https://fixture.invalid/fallback";
        const string local = "# Local full body\n\nComplete local text";
        var apiBody = kind switch
        {
            "truncated" => new JsonObject { ["url"] = url, ["content"] = "API leading text", ["truncated"] = true },
            "total_chars" => new JsonObject { ["url"] = url, ["content"] = "API short", ["total_chars"] = 500 },
            "empty" => new JsonObject { ["url"] = url, ["content"] = "" },
            _ => new JsonObject()
        };
        using var fixture = WebFixture("chat", (requestUrl, _) => requestUrl.EndsWith("/v1/tools/fetch")
            ? (kind == "failure" ? 500 : 200, kind == "failure" ? "{}" : JsonValues.Serialize(apiBody))
            : (500, "{}"), capture: local);
        var page = await fixture.Turn.FetchAsync(fixture.Source, url, "auto", default);
        Assert.AreEqual(local, page.GetString("content"));
        Assert.AreEqual("complete", page.GetString("completeness"));
        CollectionAssert.AreEqual(new[] { "browser_navigate", "capture_page", "browser_close" },
            fixture.BrowserRequests.Select(request => request.GetString("tool")).ToArray());
        Assert.HasCount(1, fixture.HttpRequests);
        Assert.AreEqual(local, SearchCache.ForRoom(fixture.World).GetPage(url)!.GetString("content"));
    }

    [TestMethod]
    public async Task ExplicitBackendsAndUnavailableLocalProfileFollowTheDegradeRules()
    {
        const string url = "https://fixture.invalid/backends";
        const string local = "# Local explicit page\n\nLocal text";
        using (var fixture = WebFixture("chat", (requestUrl, _) => requestUrl.EndsWith("/v1/tools/fetch")
                   ? (200, JsonValues.Serialize(new JsonObject { ["url"] = url, ["content"] = "API truncated", ["truncated"] = true }))
                   : (500, "{}"), capture: local))
        {
            var api = await fixture.Turn.FetchAsync(fixture.Source, url, "api", default);
            Assert.AreEqual("API truncated", api.GetString("content"));
            Assert.AreEqual("truncated", api.GetString("completeness"));
            Assert.IsEmpty(fixture.BrowserRequests);
            Assert.HasCount(1, fixture.HttpRequests);
        }
        using (var fixture = WebFixture("chat", (_, _) => (500, "{}"), capture: local))
        {
            var page = await fixture.Turn.FetchAsync(fixture.Source, url, "local", default);
            Assert.AreEqual(local, page.GetString("content"));
            Assert.IsEmpty(fixture.HttpRequests);
            Assert.HasCount(3, fixture.BrowserRequests);
        }
        foreach (var isolated in new bool?[] { false, null })
        {
            var limited = new JsonObject { ["search_key"] = "fixture",
                ["search_url"] = WebUrl.Parse("http://research.fixture.invalid")!.ToJson(),
                ["fetch_backend"] = "api_then_local" };
            if (isolated is { } flag) limited["browser_isolated_profile"] = flag;
            using var fixture = WebFixture("chat", (_, _) => (500, "{}"), capture: local, settings: limited);
            await Assert.ThrowsAsync<IOException>(() => fixture.Turn.FetchAsync(fixture.Source, url, "auto", default));
            Assert.IsEmpty(fixture.BrowserRequests);
            await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => fixture.Turn.FetchAsync(fixture.Source, url, "local", default));
            Assert.IsEmpty(fixture.BrowserRequests);
        }
        using (var fixture = WebFixture("chat", (_, _) => (200, JsonValues.Serialize(new JsonObject { ["url"] = url, ["content"] = "API only" })),
                   capture: local, settings: new JsonObject { ["search_key"] = "fixture",
                       ["search_url"] = WebUrl.Parse("http://research.fixture.invalid")!.ToJson(),
                       ["fetch_backend"] = "api_then_local", ["browser_isolated_profile"] = false }))
        {
            var page = await fixture.Turn.FetchAsync(fixture.Source, url, "auto", default);
            Assert.AreEqual("API only", page.GetString("content"));
            Assert.IsEmpty(fixture.BrowserRequests);
        }
    }

    [TestMethod]
    public async Task SearchReturnsFullRecordsAndNeverFallsBackToBrowserSearchEngines()
    {
        const string query = "  SQLite WAL checkpoint 潮汐  ";
        var snippet = new string('s', 13000) + "-END";
        var sent = new List<JsonObject>();
        using (var fixture = WebFixture("chat", (url, body) =>
               {
                   if (url.EndsWith("/v1/tools/search"))
                   {
                       var payload = JsonValues.ParseObject(body);
                       sent.Add(payload);
                       return (200, JsonValues.Serialize(new JsonObject { ["results"] = new JsonArray(
                           new JsonObject { ["url"] = "https://fixture.invalid/a", ["title"] = "A", ["snippet"] = snippet },
                           new JsonObject { ["url"] = "https://fixture.invalid/b", ["title"] = "B", ["snippet"] = "B" },
                           new JsonObject { ["url"] = "https://fixture.invalid/c", ["title"] = "C", ["snippet"] = "C" }) }));
                   }
                   return (500, "{}");
               }))
        {
            var result = await fixture.Turn.SearchAsync(fixture.Source, query, 3, default);
            var results = result.GetArray("results");
            Assert.HasCount(3, results);
            Assert.AreEqual("SQLite WAL checkpoint 潮汐", sent.Single().GetString("query"));
            Assert.AreEqual(3, sent.Single().GetInt32("count"));
            Assert.AreEqual(snippet, results[0]!.GetString("snippet"));
            Assert.IsTrue(ResearchAssets.IsUrl(AssetUrlValue.Read(results[0]!["assetUrl"])));
            Assert.IsEmpty(fixture.BrowserRequests);
            var cached = await fixture.Turn.SearchAsync(fixture.Source, query, 1, default);
            Assert.HasCount(1, cached.GetArray("results"));
            Assert.HasCount(1, fixture.HttpRequests);
            Assert.IsNotNull(SearchCache.ForRoom(fixture.World).GetQuery("SQLite WAL checkpoint 潮汐"));
        }
        using (var fixture = WebFixture("chat", (url, _) => (429, "{}")))
        {
            await Assert.ThrowsExactlyAsync<IOException>(() => fixture.Turn.SearchAsync(fixture.Source, "unavailable", 8, default));
            Assert.IsTrue(fixture.HttpRequests.All(request => request.GetObject("url") is not null));
            Assert.IsFalse(fixture.HttpRequests.Any(request => SkillUrlValue.Read(request["url"], "web").Contains("google.com") ||
                SkillUrlValue.Read(request["url"], "web").Contains("bing.com") || SkillUrlValue.Read(request["url"], "web").Contains("duckduckgo.com")));
            Assert.IsEmpty(fixture.BrowserRequests);
        }
        using (var fixture = WebFixture("chat", (_, _) => (200, """{"results":[]}""")))
        {
            var empty = await fixture.Turn.SearchAsync(fixture.Source, "empty query", 8, default);
            Assert.IsEmpty(empty.GetArray("results"));
            Assert.IsNull(SearchCache.ForRoom(fixture.World).GetQuery("empty query"));
            Assert.IsEmpty(fixture.BrowserRequests);
        }
    }

    [TestMethod]
    public async Task LocalFetchUsesCurrentExtractorForHtmlAndReturnsFullContent()
    {
        const string url = "https://fixture.invalid/docs/local";
        const string html = """
            <!doctype html><html><head><title>Local article</title></head><body>
            <nav>Navigation junk</nav><main><h1>Article</h1><p><strong>Important</strong> <a href="next">Next</a>.</p>
            <script>script junk</script></main><footer>Footer junk</footer></body></html>
            """;
        using var fixture = WebFixture("chat", (_, _) => (500, "{}"), capture: html);
        var page = await fixture.Turn.FetchAsync(fixture.Source, url, "local", default);
        var content = page.GetString("content");
        Assert.AreEqual("Local article", page.GetString("title"));
        StringAssert.Contains(content, "# Article");
        StringAssert.Contains(content, "[Next](https://fixture.invalid/docs/next)");
        Assert.IsFalse(content.Contains("junk", StringComparison.Ordinal));
        Assert.IsFalse(content.Contains("<html>", StringComparison.Ordinal));
        Assert.IsEmpty(fixture.HttpRequests);
    }

    [TestMethod]
    public void LegacySearchAndBrowserTraceLabelsRemainAvailable()
    {
        Assert.AreEqual("Search", BuiltInSkillIds.Current("SearchFull"));
        Assert.AreEqual("Search", BuiltInSkillIds.Current("search-full"));
        Assert.AreEqual("search", BuiltInSkillIds.Tool("realSearch"));
        Assert.AreEqual("openUrl", BuiltInSkillIds.Tool("realFetch"));
        Assert.AreEqual(AgentLanguage.SkillName("Search", "en"), AgentLanguage.SkillName("SearchFull", "en"));
        foreach (var tool in new[] { "finishFetch", "finishSearch", "submitSearchResults", "submitPage", "failRequest",
                     "browserNavigate", "capturePage" })
        {
            Assert.IsFalse(string.IsNullOrWhiteSpace(BuiltInToolCards.Title(tool, "en")), tool);
            Assert.IsFalse(string.IsNullOrWhiteSpace(BuiltInToolCards.Title(tool, "zh-CN")), tool);
        }
    }

    private static string urlFromRequest(string body)
    {
        _ = body;
        return "https://fixture.invalid/api";
    }

    private sealed class SyntheticWeb : IDisposable
    {
        public Workspace World { get; }
        public AgentSession Session { get; }
        public HostPort Port { get; }
        public PageSource Source { get; }
        public SearchTurn Turn { get; }
        public List<JsonObject> HttpRequests { get; } = [];
        public List<JsonObject> BrowserRequests { get; } = [];
        private string? navigatedUrl;

        public SyntheticWeb(string role, Func<string, string, (int Status, string Data)> http,
            string? capture = null, JsonObject? settings = null)
        {
            var root = Path.Combine(Path.GetTempPath(), "minirp-search-web-" + Guid.NewGuid().ToString("N"));
            World = new Workspace(root);
            World.Select(World.InitialPreset().Id, null);
            HostPort? port = null;
            port = new HostPort(request =>
            {
                var kind = request.GetString("kind");
                if (kind == "http_request")
                {
                    HttpRequests.Add(request);
                    var (status, data) = http(SkillUrlValue.Read(request["url"], "web"), request.GetString("body"));
                    port!.Reply(new() { ["id"] = request.GetString("id"), ["done"] = true, ["status"] = status, ["data"] = data });
                }
                else if (kind == "browser_request")
                {
                    BrowserRequests.Add(request);
                    var tool = request.GetString("tool");
                    if (tool == "browser_navigate")
                        navigatedUrl = SkillUrlValue.Read(request.GetObject("arguments")["url"], "web");
                    var result = tool switch
                    {
                        "browser_navigate" => new JsonObject { ["snapshot"] = "Fixture page" },
                        "capture_page" => new JsonObject
                        {
                            ["title"] = "",
                            ["url"] = WebUrl.Parse(navigatedUrl ?? "https://fixture.invalid/local")!.ToJson(),
                            ["content"] = capture ?? throw new AssertFailedException("Unexpected local capture."),
                            ["frame_errors"] = new JsonArray(), ["completeness"] = "complete",
                            ["readiness"] = new JsonObject { ["stable"] = true, ["timed_out"] = false }
                        },
                        "browser_close" => new JsonObject { ["closed"] = true },
                        _ => throw new AssertFailedException("Unexpected browser tool " + tool)
                    };
                    port!.Reply(new() { ["id"] = request.GetString("id"), ["result"] = result });
                }
            });
            Port = port;
            var model = new ModelClient(port, () => new("fixture", "Fixture", "openai", ProviderEndpoint.Parse("http://fixture.invalid")!, "", "fixture"));
            Session = TestAgentSession.Open(role, Path.Combine(root, "session.sqlite"), model, _ => { });
            Source = new PageSource(port, new LocalPageFetcher(port), () => settings ?? ApiSettings.DeepClone().AsObject());
            Turn = new SearchTurn("page", "", World, Session);
        }

        public void Dispose() => Session.Dispose();
    }

    private static SyntheticWeb WebFixture(string role, Func<string, string, (int Status, string Data)> http,
        string? capture = null, JsonObject? settings = null) => new(role, http, capture, settings);
}
