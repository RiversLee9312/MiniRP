using System.IO.Compression;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.ClearScript;
using MiniRP.Desktop;
using MiniRP.Core;

using static MiniRP.Core.Tests.ExtensionTestFixtures;

namespace MiniRP.Core.Tests;

[TestClass]
public sealed class PluginSearchFlowTests
{
    [TestMethod]
    public async Task EnvAgentCachesSearchResultsAlongsideCommittedFacts()
    {
        await using var engine = new Engine(NewRoot());
        using var scripts = new PluginScripts();
        engine.Dispatch(new() { ["op"] = "configure", ["provider"] = new JsonObject
            { ["url"] = WebUrl.Parse("http://fixture.invalid/v1")!.ToJson(), ["model"] = "fixture" },
            ["settings"] = new JsonObject { ["search_key"] = "test", ["search_url"] = WebUrl.Parse("https://research.fixture.invalid")!.ToJson() } });
        engine.Dispatch(new() { ["op"] = "select_chat", ["preset"] = engine.Workspace.PresetId });
        await Until(engine, "loaded", scripts);
        engine.Dispatch(new() { ["op"] = "message", ["agent"] = "env", ["text"] = "Research harbor signals and record a fact." });
        var model = await NextModel(engine, scripts);
        Assert.IsTrue(Offers(model, "search"));
        Assert.IsTrue(Offers(model, "openUrl"));
        Assert.IsFalse(Offers(model, "realSearch"));
        Assert.IsFalse(Offers(model, "cache_search_results"));
        ReplyTool(engine, model, "search", new() { ["query"] = "harbor signals" });
        var search = await NextModel(engine, scripts);
        Assert.AreEqual("https://research.fixture.invalid/v1/tools/search", SkillUrlValue.Read(search["url"], "web"));
        engine.Dispatch(new() { ["op"] = "io_reply", ["id"] = search.GetString("id"), ["done"] = true,
            ["data"] = """{"results":[{"url":"https://example.com/signal","title":"Harbor signals","snippet":"Blue lanterns mark safe passage."}]}""" });
        var result = await NextModel(engine, scripts);
        StringAssert.Contains(result.GetString("body"), "Blue lanterns mark safe passage.");
        ReplyTool(engine, result, "exec", new() { ["code"] = "const u=await api.Storage.getLibraryAssetURL('knowledge', {context:'room'}); await using d=await api.Library.modify(u); await Transform.insert({title:'Harbor signals',category:'World facts',body:'Blue lanterns mark safe passage.'}, '7d63ff44-cd10-466e-903b-4f6ac6e58b44').apply(d.tables['entries']); await d.finish(); return 'saved';" });
        var staged = await NextModel(engine, scripts);
        StringAssert.Contains(staged.GetString("body"), "saved");
        Assert.AreEqual("Blue lanterns mark safe passage.", new RoomFacts(engine.Workspace).Entries().Single().Body);
        Reply(engine, staged, "Recorded the harbor signal.");
        await Until(engine, "completed", scripts);
        Assert.AreEqual("Blue lanterns mark safe passage.", new RoomFacts(engine.Workspace).Entries().Single().Body);
        var cache = SearchCache.ForRoom(engine.Workspace);
        var results = cache.GetQuery("harbor signals")!;
        Assert.HasCount(1, results);
        var asset = AssetUrlValue.Read(results[0]!["assetUrl"]);
        Assert.IsTrue(ResearchAssets.IsUrl(asset));
        Assert.IsNotNull(cache.TryGetAsset(asset));
        Assert.IsFalse(engine.Workspace.State.ContainsKey("search_cache"));
    }

    [TestMethod]
    public async Task ChatSearchAndOpenUrlUseHostCacheAndReturnFullValues()
    {
        const string url = "https://fixture.invalid/source";
        const string query = "fixture chronology";
        var pageText = "# Verified conclusion\n\n" + new string('A', 26000) + "\nFinal marker";
        await using var engine = new Engine(NewRoot());
        using var scripts = new PluginScripts();
        engine.Dispatch(new() { ["op"] = "configure",
            ["provider"] = new JsonObject { ["url"] = WebUrl.Parse("http://fixture.invalid/v1")!.ToJson(), ["model"] = "fixture" },
            ["settings"] = new JsonObject { ["search_key"] = "fixture", ["search_url"] = WebUrl.Parse("http://research.fixture.invalid")!.ToJson(),
                ["fetch_backend"] = "api" } });
        engine.Dispatch(new() { ["op"] = "message", ["text"] = "Search and read the source." });

        static JsonObject Result(JsonObject request) => JsonValues.ParseObject(JsonValues.ParseObject(request.GetString("body"))
            .GetArray("messages").Last(item => item.GetString("role") == "tool").GetString("content"));
        void Respond(JsonObject request, JsonObject payload) => engine.Dispatch(new()
        {
            ["op"] = "io_reply", ["id"] = request.GetString("id"), ["done"] = true, ["data"] = JsonValues.Serialize(payload)
        });

        var chat = await NextModel(engine, scripts);
        Assert.IsTrue(Offers(chat, "search") && Offers(chat, "openUrl"));
        foreach (var removed in new[] { "realSearch", "realFetch", "submitSearchResults", "submitPage", "failRequest" })
            Assert.IsFalse(Offers(chat, removed), removed);
        Assert.IsTrue(HasSkill(chat, "Search"));
        Assert.IsFalse(HasSkill(chat, "SearchFull"));
        ReplyTool(engine, chat, "search", new() { ["query"] = query, ["limit"] = 4 });
        var search = await NextModel(engine, scripts);
        Assert.AreEqual("http://research.fixture.invalid/v1/tools/search", SkillUrlValue.Read(search["url"], "web"));
        Assert.AreEqual(4, JsonValues.ParseObject(search.GetString("body")).GetInt32("count"));
        Respond(search, new() { ["results"] = new JsonArray(new JsonObject
            { ["url"] = url, ["title"] = "Fixture", ["snippet"] = "An excerpt." }) });
        chat = await NextModel(engine, scripts);
        var result = Result(chat).GetArray("results").Single();
        Assert.AreEqual(url, WebUrl.Read(result?["url"])?.Href);
        Assert.AreEqual("Fixture", result!.GetString("title"));
        var resultAsset = AssetUrlValue.Read(result["assetUrl"]);
        Assert.IsTrue(ResearchAssets.IsUrl(resultAsset));
        Assert.IsFalse(result.AsObject().ContainsKey("asset_url"));
        var open = $"const web=await api.Skills.open('Search');const page=await web.openUrl({{url:parseURL({JsonValues.Serialize(url)},'web')}});return {{length:page.content.length,tail:page.content.slice(-12),completeness:page.completeness,assetUrl:page.assetUrl}};";
        ReplyTool(engine, chat, CodeMode.Name, new() { ["code"] = open });
        var fetch = await NextModel(engine, scripts);
        Assert.AreEqual("http://research.fixture.invalid/v1/tools/fetch", SkillUrlValue.Read(fetch["url"], "web"));
        Assert.AreEqual(url, JsonValues.ParseObject(fetch.GetString("body")).GetString("url"));
        Respond(fetch, new() { ["title"] = "Fixture", ["content"] = pageText });
        chat = await NextModel(engine, scripts);
        var page = Result(chat);
        Assert.AreEqual(pageText.Length, page.GetInt32("length"), "The Search caller receives the full page body: " + JsonValues.Serialize(page));
        Assert.AreEqual("Final marker", page.GetString("tail"));
        Assert.AreEqual("unknown", page.GetString("completeness"));
        var pageAsset = AssetUrlValue.Read(page["assetUrl"]);
        Assert.IsTrue(ResearchAssets.IsUrl(pageAsset));
        ReplyTool(engine, chat, CodeMode.Name, new() { ["code"] = open });
        chat = await NextModel(engine, scripts);
        var cached = Result(chat);
        Assert.AreEqual(pageAsset, AssetUrlValue.Read(cached["assetUrl"]));
        Assert.AreEqual(pageText.Length, cached.GetInt32("length"));
        Reply(engine, chat, "The source was retrieved.");
        await Until(engine, "completed", scripts);

        var cache = SearchCache.ForRoom(engine.Workspace);
        var queryRecords = cache.GetQuery(query)!;
        Assert.HasCount(1, queryRecords);
        Assert.AreEqual(resultAsset, AssetUrlValue.Read(queryRecords[0]!["assetUrl"]));
        Assert.AreEqual("An excerpt.", queryRecords[0]!.GetString("snippet"));
        var pageRecord = cache.GetPage(url)!;
        Assert.AreEqual(pageAsset, AssetUrlValue.Read(pageRecord["assetUrl"]));
        Assert.AreEqual(pageText, pageRecord.GetString("content"));
        Assert.AreEqual(pageText, cache.TryGetAsset(pageAsset)!.Content);
        Assert.IsFalse(engine.Workspace.State.ContainsKey("search_cache"));
        Assert.IsFalse(engine.Workspace.State.ContainsKey("pages"));
        Assert.IsFalse(engine.Workspace.State.ContainsKey(ResearchAssets.Index));
    }

    [TestMethod]
    public async Task ChatOpenUrlNormalizesHtmlThroughTheFetchApi()
    {
        const string url = "https://fixture.invalid/docs/page";
        const string raw = """
            <!doctype html><html><head><title>Page title</title></head><body>
            <nav>Navigation junk</nav><main><h1>Article</h1><p><strong>Important</strong> <a href="next">Next</a>.</p>
            <script>script junk</script></main><footer>Footer junk</footer></body></html>
            """;
        await using var engine = new Engine(NewRoot());
        using var scripts = new PluginScripts();
        engine.Dispatch(new() { ["op"] = "configure", ["provider"] = new JsonObject
        {
            ["url"] = WebUrl.Parse("http://fixture.invalid/v1")!.ToJson(), ["model"] = "fixture"
        }, ["settings"] = new JsonObject { ["search_key"] = "test", ["fetch_backend"] = "api" } });
        engine.Dispatch(new() { ["op"] = "message", ["text"] = "Open the source." });
        var first = await NextModel(engine, scripts);
        Assert.IsTrue(Offers(first, "openUrl"));
        Assert.IsTrue(Offers(first, "search"));
        ReplyTool(engine, first, "openUrl", new() { ["url"] = WebUrl.Parse(url)!.ToJson() });
        var fetch = await NextModel(engine, scripts);
        StringAssert.EndsWith(SkillUrlValue.Read(fetch["url"], "web"), "/v1/tools/fetch");
        engine.Dispatch(new() { ["op"] = "io_reply", ["id"] = fetch.GetString("id"), ["done"] = true,
            ["data"] = JsonValues.Serialize(new JsonObject { ["content"] = raw }) });
        var chat = await NextModel(engine, scripts);
        var result = JsonValues.ParseObject(JsonValues.ParseObject(chat.GetString("body"))
            .GetArray("messages").Last(message => message.GetString("role") == "tool").GetString("content"));
        var content = result.GetString("content");
        Assert.AreEqual("Page title", result.GetString("title"));
        Assert.AreEqual(url, WebUrl.Read(result["url"])?.Href);
        Assert.AreEqual(url, WebUrl.Read(result["resolvedUrl"])?.Href);
        Assert.IsTrue(ResearchAssets.IsUrl(AssetUrlValue.Read(result["assetUrl"])));
        StringAssert.Contains(content, "# Article");
        StringAssert.Contains(content, "[Next](https://fixture.invalid/docs/next)");
        Assert.IsFalse(content.Contains("junk", StringComparison.Ordinal));
        Assert.IsFalse(content.Contains("<html>", StringComparison.Ordinal));
        Reply(engine, chat, "Article read.");
        await Until(engine, "completed", scripts);
    }

    [TestMethod]
    public async Task CodeModeCannotRewriteManagedSearchCacheOldUrlsOrRetainedAssets()
    {
        var root = NewRoot();
        await using var engine = new Engine(root);
        using var scripts = new PluginScripts();
        Configure(engine);
        engine.Dispatch(new() { ["op"] = "select_chat", ["preset"] = engine.Workspace.PresetId });
        await Until(engine, "loaded", scripts);
        const string pageUrl = "https://fixture.invalid/locked";
        const string pageBody = "# Locked page\n\nOriginal immutable body\n";
        const string snippet = "Original result snippet";
        const string query = "locked query";
        var world = engine.Workspace;
        world.State.GetObject("pages")[pageUrl] = new JsonObject
        {
            ["url"] = pageUrl, ["title"] = "Locked page", ["content"] = pageBody
        };
        world.State.GetObject("search_cache")[query] = new JsonArray(new JsonObject
        {
            ["title"] = "Locked result", ["url"] = pageUrl, ["snippet"] = snippet
        });
        var cache = SearchCache.ForRoom(world);
        cache.EnsureMigrated();
        world.Save(touch: false);
        var pageAsset = AssetUrlValue.Read(cache.GetPage(pageUrl)!["assetUrl"]);
        var resultAsset = AssetUrlValue.Read(cache.GetQuery(query)![0]!["assetUrl"]);
        var pageHash = cache.TryGetAsset(pageAsset)!.Hash;
        var resultHash = cache.TryGetAsset(resultAsset)!.Hash;
        var backup = Path.Combine(world.ChatRoot, "migration", "searchCache-v1.json");
        var backupBytes = File.ReadAllBytes(backup);

        engine.Dispatch(new() { ["op"] = "message", ["text"] = "Check the research cache." });
        ReplyTool(engine, await NextModel(engine, scripts), "activateSkill", new() { ["name"] = "Assets" });
        var code = $$"""
            const oldLib = parseURL({{JsonValues.Serialize(SearchCache.LegacyLibrary)}}, "asset");
            const cacheLib = await api.Storage.getLibraryAssetURL("searchCache", {context:"room"});
            const pageAsset = parseURL({{JsonValues.Serialize(pageAsset)}}, "asset");
            const resultAsset = parseURL({{JsonValues.Serialize(resultAsset)}}, "asset");
            const pageUrl = parseURL({{JsonValues.Serialize(pageUrl)}}, "web");
            const denied = async attempt => { try { await attempt(); return false; } catch { return true; } };
            const writeDenied = async url => {
                try { const stream = await api.Assets.openWrite(url); await stream.abort(); return false; }
                catch { return true; }
            };
            const check = {};
            for (const [name, url] of [["old", oldLib], ["cache", cacheLib]]) {
                check[name + "Transform"] = await denied(async () => {
                    await using edit = await api.Library.modify(url);
                    await Transform.insert([{ title: "Tampered", url: parseURL("https://fixture.invalid/tampered", "web"), snippet: "Tampered" }], "locked query").apply(edit.tables["queries"]);
                    await edit.finish();
                });
                check[name + "Write"] = await writeDenied(url);
                check[name + "Replace"] = await denied(() => api.Ripgrep.replace({
                    asset: url, edits: [{ find: "Original", replace: "Tampered" }]
                }));
                check[name + "Container"] = await denied(() => api.ContainerFS.open(url, ["read", "write"]));
            }
            for (const [name, url] of [["page", pageAsset], ["result", resultAsset]]) {
                check[name + "Write"] = await writeDenied(url);
                check[name + "Replace"] = await denied(() => api.Ripgrep.replace({
                    asset: url, edits: [{ find: "Original", replace: "Tampered" }]
                }));
            }
            await using oldRead = await api.Library.read(oldLib);
            const [oldPage] = await Selector.where(Selector.key().eq(pageUrl)).select(oldRead.tables.pages).result();
            const [oldResults] = await Selector.where(Selector.key().eq("locked query")).select(oldRead.tables.queries).result();
            if (oldPage.content !== {{JsonValues.Serialize(pageBody)}} || oldResults.length !== 1 ||
                oldResults[0].snippet !== {{JsonValues.Serialize(snippet)}} ||
                oldResults[0].assetUrl.href !== {{JsonValues.Serialize(resultAsset)}})
                throw new Error("A previously saved Library URL changed or became unreadable.");
            await using cacheRead = await api.Library.read(cacheLib);
            const [cachePage] = await Selector.where(Selector.key().eq(pageUrl)).select(cacheRead.tables.pages).result();
            if (cachePage.content !== {{JsonValues.Serialize(pageBody)}} ||
                cachePage.assetUrl.href !== {{JsonValues.Serialize(pageAsset)}})
                throw new Error("The managed cache changed.");
            const found = await api.Ripgrep.search({ asset: pageAsset, pattern: "Original immutable body" });
            const tampered = await api.Ripgrep.search({ asset: pageAsset, pattern: "Tampered" });
            if (found.total !== 1 || tampered.total !== 0)
                throw new Error("The retained page content changed.");
            await using source = await api.Assets.openRead(pageAsset);
            const reader = source.body.getReader();
            const decoder = new TextDecoder();
            let text = "";
            for (;;) {
                const { done, value } = await reader.read();
                if (done) break;
                text += decoder.decode(value, { stream: true });
            }
            text += decoder.decode();
            if (!text.includes("Original immutable body")) throw new Error("The retained Asset bytes changed.");
            if (!Object.values(check).every(Boolean)) throw new Error(JSON.stringify(check));
            return check;
            """;
        ReplyTool(engine, await NextModel(engine, scripts), "exec", new() { ["code"] = code });
        var checkedRequest = await NextModel(engine, scripts);
        var result = JsonValues.ParseObject(JsonValues.ParseObject(checkedRequest.GetString("body"))
            .GetArray("messages").Last(message => message.GetString("role") == "tool").GetString("content"));
        Assert.IsFalse(result.ContainsKey("error"), JsonValues.Serialize(result));
        foreach (var (name, value) in result)
            Assert.IsTrue(value?.GetValue<bool>() == true, name + ": " + JsonValues.Serialize(result));
        Reply(engine, checkedRequest, "Checked.");
        await Until(engine, "completed", scripts);
        Assert.AreEqual(pageBody, cache.TryGetAsset(pageAsset)!.Content);
        Assert.AreEqual(pageBody, cache.GetPage(pageUrl)!.GetString("content"));
        Assert.AreEqual(pageHash, cache.TryGetAsset(pageAsset)!.Hash);
        Assert.AreEqual(resultHash, cache.TryGetAsset(resultAsset)!.Hash);
        Assert.AreEqual(snippet, cache.GetQuery(query)![0]!.GetString("snippet"));
        Assert.AreEqual(resultAsset, AssetUrlValue.Read(cache.GetQuery(query)![0]!["assetUrl"]));
        CollectionAssert.AreEqual(backupBytes, File.ReadAllBytes(backup));
        Assert.IsFalse(world.State.ContainsKey("pages"));
        Assert.IsFalse(world.State.ContainsKey("search_cache"));
        Assert.IsFalse(world.State.ContainsKey(ResearchAssets.Index));
    }

    [TestMethod]
    public async Task LibraryReadsLegacyRoomFactsAndResearchInTheirOriginalScope()
    {
        var root = NewRoot();
        var world = new Workspace(root);
        var preset = world.InitialPreset().Id;
        world.Select(preset, null);
        var originalRoom = world.ChatId;
        world.State.GetArray("canon").Add("The eastern bridge is closed.");
        world.State.GetArray("canon").Add("The eastern bridge is closed.");
        const string pageUrl = "https://example.test/almanac";
        world.State.GetObject("pages")[pageUrl] = new JsonObject
        {
            ["url"] = pageUrl, ["title"] = "Harbor almanac", ["content"] = "The harbor freezes in February."
        };
        world.State.GetObject("search_cache")["harbor records"] = new JsonArray(new JsonObject
        {
            ["url"] = pageUrl, ["title"] = "Harbor records", ["snippet"] = "Source almanac."
        });
        world.Save();
        var config = new JsonObject { ["preset"] = preset, ["room"] = originalRoom };
        var port = new HostPort(_ => { });
        await using var runtime = new PluginRuntime(root, port, _ => { }, (_, _, _, _, _) => throw new InvalidOperationException());
        runtime.Load();
        using var envDb = new MemoryDb(":memory:");
        using var searchDb = new MemoryDb(":memory:");
        var directory = Path.Combine(root, "attachments");
        var envAssets = new AgentAssets(runtime, envDb, directory, () => config, () => world, role: "env");
        var searchAssets = new AgentAssets(runtime, searchDb, directory, () => config, () => world, role: "search");
        using var facts = new AgentLibraryBridge((_, ct) => envAssets.LibraryResource(envAssets.KnowledgeLibrary(), ct));
        var edit = new LibraryProjectionFixture.Invocation(facts, "fixture-facts");
        await edit.Start("readwrite", RoomFacts.Store);
        var rows = await edit.Select(RoomFacts.Store, includeKeys: true);
        Assert.HasCount(2, rows);
        var first = rows[0]!.GetString("key");
        var second = rows[1]!.GetString("key");
        Assert.AreNotEqual(first, second);
        var revised = rows[0]!.GetObject("value").DeepClone().AsObject();
        revised["body"] = "The eastern bridge reopened.";
        await edit.Call("put", new() { ["store"] = RoomFacts.Store, ["key"] = first, ["value"] = revised });
        await edit.Finish();
        Assert.AreEqual("The eastern bridge reopened.", new RoomFacts(world).Entries().First(e => e.Url.EndsWith(first)).Body);
        Assert.AreEqual("The eastern bridge is closed.", new RoomFacts(world).Entries().First(e => e.Url.EndsWith(second)).Body);

        var resource = await searchAssets.LibraryResource(searchAssets.SearchCacheLibrary(), default);
        Assert.IsEmpty(resource.Image);
        using var research = resource.Open();
        Assert.ThrowsExactly<UnauthorizedAccessException>(() => research.Begin(["pages"], "readwrite"));
        research.Begin(["pages", "queries"], "readonly");
        var page = research.Get("pages", WebUrl.Parse(pageUrl)!.ToJson())!;
        StringAssert.Contains(page.GetString("content"), "February");
        Assert.HasCount(1, research.Get("queries", "harbor records")!.AsArray());
        var asset = AssetUrlValue.Read(page["assetUrl"]);
        research.Commit();
        Assert.IsNull(resource.PublishProjection);
        Assert.IsFalse(resource.DirectWrite);
        using (var contents = new StreamReader(new AssetStream(searchAssets.Open(asset, new()), default)))
            StringAssert.Contains(await contents.ReadToEndAsync(), "February");

        LibraryProjectionFixture.EditKnowledge(envAssets.Knowledge!, db => db.Put("entries", WorkspaceIds.New(),
            new JsonObject { ["category"] = "Places", ["title"] = "Almanac", ["body"] = "Reference material." }));
        world.Select(preset, null); config["room"] = world.ChatId;
        Assert.ThrowsExactly<UnauthorizedAccessException>(() => resource.Authorize!(false));
        Assert.ThrowsExactly<UnauthorizedAccessException>(() => searchAssets.Open(asset, new()));
        Assert.AreEqual("Reference material.", searchAssets.Knowledge!.Records(default).Single().Record.GetString("body"));

    }
}
