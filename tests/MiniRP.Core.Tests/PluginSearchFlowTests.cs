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
        ReplyTool(engine, result, "exec", new() { ["code"] = "const u=await api.Storage.getLibrary('facts'); await using d=await api.Library.transform(u); await d.put('facts',{title:'Harbor signals',category:'World facts',body:'Blue lanterns mark safe passage.'},'7d63ff44-cd10-466e-903b-4f6ac6e58b44'); await d.finish(); return 'saved';" });
        var staged = await NextModel(engine, scripts);
        StringAssert.Contains(staged.GetString("body"), "saved");
        Assert.AreEqual("Blue lanterns mark safe passage.", new RoomFacts(engine.Workspace.State).Entries().Single().Body);
        Reply(engine, staged, "Recorded the harbor signal.");
        await Until(engine, "completed", scripts);
        var state = engine.Workspace.State;
        Assert.AreEqual("Blue lanterns mark safe passage.", new RoomFacts(state).Entries().Single().Body);
        var asset = AssetUrlValue.Read(state.GetObject("search_cache").GetArray("harbor signals").Single());
        Assert.IsTrue(ResearchAssets.IsUrl(asset));
        Assert.IsTrue(state.GetObject(ResearchAssets.Index).ContainsKey(asset));
    }

    [TestMethod]
    public async Task ChatCanSearchAndFetchTheReturnedUrlInOneReply()
    {
        const string url = "https://fixture.invalid/source";
        const string query = "fixture chronology";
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
        ReplyTool(engine, chat, "search", new() { ["query"] = query });
        var research = await NextModel(engine, scripts);
        Assert.IsTrue(Offers(research, "realSearch"));
        ReplyTool(engine, research, "realSearch", new() { ["query"] = query });
        var search = await NextModel(engine, scripts);
        Assert.AreEqual("http://research.fixture.invalid/v1/tools/search", SkillUrlValue.Read(search["url"], "web"));
        Respond(search, new() { ["results"] = new JsonArray(new JsonObject
            { ["url"] = url, ["title"] = "Fixture", ["snippet"] = "An excerpt." }) });
        research = await NextModel(engine, scripts);
        var candidate = Result(research).GetArray("results").Single();
        ReplyTool(engine, research, "submitSearchResults", new() { ["refs"] = new JsonArray(candidate.GetString("ref")) });
        chat = await NextModel(engine, scripts);
        var result = Result(chat).GetArray("results").Single();
        Assert.AreEqual(url, WebUrl.Read(result?["url"])?.Href);
        ReplyTool(engine, chat, "openUrl", new() { ["url"] = WebUrl.Parse(url)!.ToJson() });
        research = await NextModel(engine, scripts);
        Assert.IsTrue(Offers(research, "realFetch"));
        ReplyTool(engine, research, "realFetch", new() { ["url"] = WebUrl.Parse(url)!.ToJson() });
        var fetch = await NextModel(engine, scripts);
        Assert.AreEqual("http://research.fixture.invalid/v1/tools/fetch", SkillUrlValue.Read(fetch["url"], "web"));
        Assert.AreEqual(url, JsonValues.ParseObject(fetch.GetString("body")).GetString("url"));
        Respond(fetch, new() { ["title"] = "Fixture", ["content"] = "# Verified conclusion" });
        research = await NextModel(engine, scripts);
        ReplyTool(engine, research, "submitPage", new() { ["ref"] = Result(research).GetString("ref") });
        chat = await NextModel(engine, scripts);
        StringAssert.Contains(Result(chat).GetString("content"), "Verified conclusion");
        Reply(engine, chat, "The source was retrieved.");
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task ChatOpenUrlReturnsMarkdownAfterFetchAndAfterSearchAgentEdits(bool longPage)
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
        Assert.IsFalse(Offers(first, "realFetch"));
        ReplyTool(engine, first, "openUrl", new() { ["url"] = WebUrl.Parse(url)!.ToJson() });
        ReplyTool(engine, await NextModel(engine, scripts), "realFetch", new() { ["url"] = WebUrl.Parse(url)!.ToJson() });
        var fetch = await NextModel(engine, scripts);
        StringAssert.EndsWith(SkillUrlValue.Read(fetch["url"], "web"), "/v1/tools/fetch");
        engine.Dispatch(new() { ["op"] = "io_reply", ["id"] = fetch.GetString("id"), ["done"] = true,
            ["data"] = JsonValues.Serialize(new JsonObject { ["content"] = raw }) });

        static JsonObject ToolResult(JsonObject request) => JsonValues.ParseObject(JsonValues.ParseObject(request.GetString("body"))
            .GetArray("messages").Last(message => message.GetString("role") == "tool").GetString("content"));
        var search = await NextModel(engine, scripts);
        var preview = ToolResult(search);
        Assert.IsFalse(preview.ContainsKey("error"), JsonValues.Serialize(preview));
        var content = preview.GetString("content");
        var reference = preview.GetString("ref");
        Assert.IsFalse(preview.AsObject().ContainsKey("asset_url"));
        var asset = preview.GetObject("assetUrl").GetString("href");
        Assert.IsTrue(ResearchAssets.IsUrl(asset));
        StringAssert.Contains(content, "# Article");
        StringAssert.Contains(content, "[Next](https://fixture.invalid/docs/next)");
        ReplyTool(engine, search, "activateSkill", new() { ["name"] = "Assets" });
        var updated = longPage ? raw.Replace("</main>", string.Concat(Enumerable.Repeat("<p>" + new string('A', 90) + "</p>", 95)) +
            "<p>Final paragraph marker</p></main>", StringComparison.Ordinal) : raw;
        ReplyRipgrep(engine, await NextModel(engine, scripts), "replace", new() { ["asset"] = AssetUrlValue.Write(asset),
            ["edits"] = new JsonArray(new JsonObject { ["find"] = content, ["replace"] = updated }) });
        var submit = await NextModel(engine, scripts);
        Assert.AreEqual(1, ToolResult(submit).GetInt32("changes"), JsonValues.Serialize(ToolResult(submit)));
        ReplyTool(engine, submit, "submitPage", new() { ["ref"] = reference });
        var chat = await NextModel(engine, scripts);
        var result = ToolResult(chat);
        Assert.AreEqual("Page title", result.GetString("title"));
        Assert.AreEqual(url, WebUrl.Read(result["url"])?.Href);
        Assert.IsFalse(content.Contains("junk", StringComparison.Ordinal));
        Assert.IsFalse(content.Contains("<html>", StringComparison.Ordinal));
        Assert.AreEqual(asset, result.GetObject("assetUrl").GetString("href"));
        if (longPage) StringAssert.Contains(result.GetString("content"), "Final paragraph marker");
        else Assert.AreEqual(content, result.GetString("content"));
        ReplyTool(engine, chat, "activateSkill", new() { ["name"] = "Assets" });
        ReplyRipgrep(engine, await NextModel(engine, scripts), "search", new()
        {
            ["asset"] = result["assetUrl"]!.DeepClone(), ["pattern"] = longPage ? "Final paragraph marker" : "Important"
        });
        var read = await NextModel(engine, scripts);
        Assert.AreNotEqual(0, ToolResult(read).GetArray("matches").Count);
        Reply(engine, read, "Article read.");
        await Until(engine, "completed", scripts);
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
        var env = new AgentSkill.Turn([new WorldStateSkill(world, null).Create()]);
        using var facts = new AgentLibraryBridge(async (_, ct) => await env.TryGetDataLibrary("facts", new(), ct) ?? throw new UnauthorizedAccessException());
        var edit = new LibraryProjectionFixture.Invocation(facts, "fixture-facts");
        await edit.Start("readwrite", "facts");
        var rows = (await edit.Call("scan", new() { ["store"] = "facts", ["options"] = new JsonObject() }))!.AsArray();
        Assert.HasCount(2, rows);
        var first = rows[0]!.GetString("primaryKey");
        var second = rows[1]!.GetString("primaryKey");
        Assert.AreNotEqual(first, second);
        var revised = rows[0]!.GetObject("value").DeepClone().AsObject();
        revised["body"] = "The eastern bridge reopened.";
        await edit.Call("put", new() { ["store"] = "facts", ["key"] = first, ["value"] = revised });
        await edit.Finish();
        Assert.AreEqual("The eastern bridge reopened.", new RoomFacts(world.State).Entries().First(e => e.Url.EndsWith(first)).Body);
        Assert.AreEqual("The eastern bridge is closed.", new RoomFacts(world.State).Entries().First(e => e.Url.EndsWith(second)).Body);

        var resource = await searchAssets.LibraryResource(searchAssets.ResearchLibrary(), default);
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
