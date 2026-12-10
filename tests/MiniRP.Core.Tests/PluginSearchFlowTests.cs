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
    public async Task EnvAgentCachesSearchResultsAlongsideStagedFacts()
    {
        await using var engine = new Engine(NewRoot());
        using var scripts = new PluginScripts();
        engine.Dispatch(new() { ["op"] = "configure", ["provider"] = new JsonObject
            { ["url"] = "http://fixture.invalid/v1", ["model"] = "fixture" },
            ["settings"] = new JsonObject { ["search_key"] = "test", ["search_url"] = "https://research.fixture.invalid" } });
        engine.Dispatch(new() { ["op"] = "select_chat", ["preset"] = engine.Workspace.PresetId });
        await Until(engine, "loaded", scripts);
        engine.Dispatch(new() { ["op"] = "message", ["agent"] = "env", ["text"] = "Research harbor signals and record a fact." });
        var model = await NextModel(engine, scripts);
        var tools = JsonValues.ParseObject(model.GetString("body")).GetArray("tools")
            .Select(tool => tool.GetObject("function").GetString("name")).ToArray();
        CollectionAssert.Contains(tools, "search");
        CollectionAssert.Contains(tools, "open_url");
        CollectionAssert.DoesNotContain(tools, "real_search");
        CollectionAssert.DoesNotContain(tools, "cache_search_results");
        ReplyTool(engine, model, "search", new() { ["query"] = "harbor signals" });
        var search = await NextModel(engine, scripts);
        Assert.AreEqual("https://research.fixture.invalid/v1/tools/search", search.GetString("url"));
        engine.Dispatch(new() { ["op"] = "io_reply", ["id"] = search.GetString("id"), ["done"] = true,
            ["data"] = """{"results":[{"url":"https://example.com/signal","title":"Harbor signals","snippet":"Blue lanterns mark safe passage."}]}""" });
        var result = await NextModel(engine, scripts);
        StringAssert.Contains(result.GetString("body"), "Blue lanterns mark safe passage.");
        ReplyTool(engine, result, "write_library_entry", new()
        {
            ["library"] = RoomFacts.Library, ["title"] = "Harbor signals",
            ["body"] = "Blue lanterns mark safe passage."
        });
        var staged = await NextModel(engine, scripts);
        StringAssert.Contains(staged.GetString("body"), RoomFacts.Library + ".");
        Assert.IsEmpty(engine.Workspace.State.GetArray("canon"));
        Reply(engine, staged, "Recorded the harbor signal.");
        await Until(engine, "completed", scripts);
        var state = engine.Workspace.State;
        Assert.AreEqual("Blue lanterns mark safe passage.", new RoomFacts(state).Entries().Single().Body);
        var asset = JsonValues.GetText(state.GetObject("search_cache").GetArray("harbor signals").Single());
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
            ["provider"] = new JsonObject { ["url"] = "http://fixture.invalid/v1", ["model"] = "fixture" },
            ["settings"] = new JsonObject { ["search_key"] = "fixture", ["search_url"] = "http://research.fixture.invalid",
                ["fetch_backend"] = "api" } });
        engine.Dispatch(new() { ["op"] = "message", ["text"] = "Search and read the source." });

        static JsonObject Result(JsonObject request) => JsonValues.ParseObject(JsonValues.ParseObject(request.GetString("body"))
            .GetArray("messages").Last(item => item.GetString("role") == "tool").GetString("content"));
        void Respond(JsonObject request, JsonObject payload) => engine.Dispatch(new()
        {
            ["op"] = "io_reply", ["id"] = request.GetString("id"), ["done"] = true, ["data"] = JsonValues.Serialize(payload)
        });

        var chat = await NextModel(engine, scripts);
        Assert.IsTrue(Offers(chat, "search") && Offers(chat, "open_url"));
        ReplyTool(engine, chat, "search", new() { ["query"] = query });
        var research = await NextModel(engine, scripts);
        Assert.IsTrue(Offers(research, "real_search"));
        ReplyTool(engine, research, "real_search", new() { ["query"] = query });
        var search = await NextModel(engine, scripts);
        Assert.AreEqual("http://research.fixture.invalid/v1/tools/search", search.GetString("url"));
        Respond(search, new() { ["results"] = new JsonArray(new JsonObject
            { ["url"] = url, ["title"] = "Fixture", ["snippet"] = "An excerpt." }) });
        research = await NextModel(engine, scripts);
        var candidate = Result(research).GetArray("results").Single();
        ReplyTool(engine, research, "submit_search_results", new() { ["refs"] = new JsonArray(candidate.GetString("ref")) });
        chat = await NextModel(engine, scripts);
        var result = Result(chat).GetArray("results").Single();
        Assert.AreEqual(url, result.GetString("url"));
        ReplyTool(engine, chat, "open_url", new() { ["url"] = result.GetString("url") });
        research = await NextModel(engine, scripts);
        Assert.IsTrue(Offers(research, "real_fetch"));
        ReplyTool(engine, research, "real_fetch", new() { ["url"] = url });
        var fetch = await NextModel(engine, scripts);
        Assert.AreEqual("http://research.fixture.invalid/v1/tools/fetch", fetch.GetString("url"));
        Assert.AreEqual(url, JsonValues.ParseObject(fetch.GetString("body")).GetString("url"));
        Respond(fetch, new() { ["title"] = "Fixture", ["content"] = "# Verified conclusion" });
        research = await NextModel(engine, scripts);
        ReplyTool(engine, research, "submit_page", new() { ["ref"] = Result(research).GetString("ref") });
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
            ["url"] = "http://fixture.invalid/v1", ["model"] = "fixture"
        }, ["settings"] = new JsonObject { ["search_key"] = "test", ["fetch_backend"] = "api" } });
        engine.Dispatch(new() { ["op"] = "message", ["text"] = "Open the source." });
        var first = await NextModel(engine, scripts);
        Assert.IsTrue(Offers(first, "open_url"));
        Assert.IsTrue(Offers(first, "search"));
        Assert.IsFalse(Offers(first, "real_fetch"));
        ReplyTool(engine, first, "open_url", new() { ["url"] = url });
        ReplyTool(engine, await NextModel(engine, scripts), "real_fetch", new() { ["url"] = url });
        var fetch = await NextModel(engine, scripts);
        StringAssert.EndsWith(fetch.GetString("url"), "/v1/tools/fetch");
        engine.Dispatch(new() { ["op"] = "io_reply", ["id"] = fetch.GetString("id"), ["done"] = true,
            ["data"] = JsonValues.Serialize(new JsonObject { ["content"] = raw }) });

        static JsonObject ToolResult(JsonObject request) => JsonValues.ParseObject(JsonValues.ParseObject(request.GetString("body"))
            .GetArray("messages").Last(message => message.GetString("role") == "tool").GetString("content"));
        var search = await NextModel(engine, scripts);
        var preview = ToolResult(search);
        Assert.IsFalse(preview.ContainsKey("error"), JsonValues.Serialize(preview));
        var content = preview.GetString("content");
        var reference = preview.GetString("ref");
        var asset = preview.GetString("asset_url");
        Assert.IsTrue(ResearchAssets.IsUrl(asset));
        StringAssert.Contains(content, "# Article");
        StringAssert.Contains(content, "[Next](https://fixture.invalid/docs/next)");
        ReplyTool(engine, search, "activate_skill", new() { ["name"] = "edit_asset" });
        var updated = longPage ? raw.Replace("</main>", string.Concat(Enumerable.Repeat("<p>" + new string('A', 90) + "</p>", 95)) +
            "<p>Final paragraph marker</p></main>", StringComparison.Ordinal) : raw;
        ReplyTool(engine, await NextModel(engine, scripts), "text_edit", new()
        {
            ["url"] = asset, ["old_string"] = content, ["new_string"] = updated
        });
        var submit = await NextModel(engine, scripts);
        Assert.AreEqual(1, ToolResult(submit).GetInt32("changes"), JsonValues.Serialize(ToolResult(submit)));
        ReplyTool(engine, submit, "submit_page", new() { ["ref"] = reference });
        var chat = await NextModel(engine, scripts);
        var result = ToolResult(chat);
        Assert.AreEqual("Page title", result.GetString("title"));
        Assert.AreEqual(url, result.GetString("url"));
        Assert.IsFalse(content.Contains("junk", StringComparison.Ordinal));
        Assert.IsFalse(content.Contains("<html>", StringComparison.Ordinal));
        if (longPage)
        {
            Assert.IsFalse(result.ContainsKey("content"));
            Assert.AreEqual(asset, result.GetString("source_asset_url"));
            Assert.IsTrue(AgentAssetStorage.IsUrl(result.GetString("asset_url")));
        }
        else
        {
            Assert.AreEqual(content, result.GetString("content"));
            Assert.AreEqual(asset, result.GetString("asset_url"));
        }
        ReplyTool(engine, chat, "activate_skill", new() { ["name"] = "view_asset" });
        ReplyTool(engine, await NextModel(engine, scripts), "grep", new()
        {
            ["url"] = result.GetString("asset_url"), ["pattern"] = longPage ? "Final paragraph marker" : "Important"
        });
        var read = await NextModel(engine, scripts);
        Assert.AreNotEqual(0, ToolResult(read).GetArray("lines").Count);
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
        var env = new AgentSkill.Turn([new AgentLibrary(runtime, envAssets, () => config, "env").Skill()]);
        var search = new AgentSkill.Turn([new AgentLibrary(runtime, searchAssets, () => config, "search").Skill()], ["library"]);

        var facts = await env.Invoke("search_library", new() { ["library"] = RoomFacts.Library }, default);
        var ids = facts.GetArray("items").Select(item => item.GetString("asset_url")).ToArray();
        Assert.HasCount(2, ids.Distinct().ToArray());
        await Apply(env, ids[0], "The eastern bridge reopened.");
        var revised = await env.Invoke("read_library_entry", new() { ["asset_url"] = ids[0] }, default);
        Assert.AreEqual("The eastern bridge reopened.", revised.GetString("text"));
        Assert.AreEqual("The eastern bridge is closed.",
            (await env.Invoke("read_library_entry", new() { ["asset_url"] = ids[1] }, default)).GetString("text"));
        await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(() => Apply(search, ids[0], "Unauthorized"));
        var knowledge = await env.Invoke("write_library_entry",
            new() { ["category"] = "Places", ["title"] = "Almanac", ["body"] = "Reference material." }, default);

        var cached = await search.Invoke("search_library", new() { ["library"] = ResearchAssets.Library, ["query"] = "February" }, default);
        var asset = cached.GetArray("items").Single().GetString("asset_url");
        Assert.IsTrue(ResearchAssets.IsUrl(asset));
        var result = await search.Invoke("search_library", new() { ["library"] = ResearchAssets.Library, ["query"] = "harbor records" }, default);
        Assert.AreEqual("Search results", result.GetArray("items").Single().GetString("category"));
        var longPage = new string('x', 4100) + "\nThe harbor freezes in March.";
        await Apply(search, asset, longPage);
        var read = await search.Invoke("read_library_entry", new() { ["asset_url"] = asset }, default);
        Assert.IsTrue(read.GetBoolean("text_in_asset"));
        using (var contents = new StreamReader(new AssetStream(searchAssets.Open(asset, new()), default)))
            Assert.AreEqual(longPage, await contents.ReadToEndAsync());

        world.Select(preset, originalRoom);
        Assert.AreEqual("The eastern bridge reopened.",
            (await env.Invoke("read_library_entry", new() { ["asset_url"] = ids[0] }, default)).GetString("text"));
        Assert.IsTrue((await search.Invoke("read_library_entry", new() { ["asset_url"] = asset }, default)).GetBoolean("text_in_asset"));
        world.Select(preset, null);
        config["room"] = world.ChatId;
        var anotherRoom = await env.Invoke("search_library", new() { ["library"] = RoomFacts.Library }, default);
        Assert.IsEmpty(anotherRoom.GetArray("items"));
        Assert.ThrowsExactly<UnauthorizedAccessException>(() => searchAssets.Open(asset, new()));
        Assert.AreEqual("Reference material.", (await search.Invoke("read_library_entry",
            new() { ["asset_url"] = knowledge.GetString("asset_url") }, default)).GetString("text"));

        static Task<JsonNode?> Apply(AgentSkill.Turn agent, string url, string body) =>
            agent.Invoke("write_library_entry", new() { ["asset_url"] = url, ["title"] = "Revised", ["body"] = body }, default);
    }
}
