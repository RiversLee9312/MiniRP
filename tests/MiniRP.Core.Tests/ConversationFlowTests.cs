using System.Text.Json.Nodes;
using MiniRP.Core;

namespace MiniRP.Core.Tests;

[TestClass]
public sealed partial class ConversationFlowTests
{
    [TestMethod]
    public async Task OpeningANewChatFirstImportsPriorPresetMemory()
    {
        var workspace = new Workspace(NewRoot());
        workspace.Select(workspace.InitialPreset().Id, null);
        var legacyPath = Path.Combine(workspace.ChatRoot, "agents", "preset.sqlite");
        using (var legacy = new MemoryDb(legacyPath))
        {
            legacy.Write("preset/preferences", "Use the shorter version.");
        }
        workspace.Save();

        await using var engine = new Engine(workspace.Root);
        await Run(engine, new() { ["op"] = "select_chat", ["preset"] = engine.Workspace.PresetId });
        Assert.AreNotEqual(workspace.ChatId, engine.Workspace.ChatId);
        Assert.AreEqual("Use the shorter version.", await Read(engine, "preset", "preset/preferences"));
        Assert.IsTrue(File.Exists(legacyPath));
    }

    [TestMethod]
    public async Task PresetReplyCanBeResumedAfterStoppingAndReopeningTheEditor()
    {
        const string input = "Develop the next scene.";
        const string firstReply = "I am preparing the setting.";
        const string partial = "The scene starts from an empty station.";
        await using var engine = new Engine(NewRoot());
        Configure(engine);
        using var scripts = new MiniRP.Desktop.PluginScripts();
        engine.Dispatch(new() { ["op"] = "message", ["agent"] = "preset", ["text"] = input, ["editor_turn"] = true });
        void Reply(JsonObject request, JsonObject delta, bool done)
        {
            delta = ExtensionTestFixtures.CodeCalls(delta, JsonValues.ParseObject(request.GetString("body")));
            var frame = new JsonObject { ["choices"] = new JsonArray(new JsonObject { ["delta"] = delta }) };
            engine.Dispatch(new() { ["op"] = "io_reply", ["id"] = request.GetString("id"),
                ["data"] = "data: " + JsonValues.Serialize(frame) + "\n\n", ["done"] = done });
        }
        Reply(await ExtensionTestFixtures.NextModel(engine, scripts), new()
        {
            ["content"] = firstReply,
            ["tool_calls"] = new JsonArray(new JsonObject
            {
                ["id"] = "draft-change", ["index"] = 0, ["type"] = "function",
                ["function"] = new JsonObject { ["name"] = "exec",
                    ["arguments"] = PresetScript.Edit("doc.subtitle = 'A committed subtitle';").ToJsonString() }
            })
        }, done: true);
        Reply(await Wait(engine, "http_request", scripts), new() { ["content"] = partial }, done: false);
        Assert.AreEqual(partial, (await Wait(engine, "delta")).GetString("text"));
        engine.Dispatch(new() { ["op"] = "cancel", ["agent"] = "preset" });
        await Wait(engine, "cancelled");
        engine.Dispatch(new() { ["op"] = "open_preset" });
        var reopened = await Wait(engine, "preset_opened");
        Assert.AreEqual("A committed subtitle", reopened.GetObject("config").GetString("subtitle"));
        CollectionAssert.AreEqual(new[] { input, firstReply, partial }, reopened.GetArray("blocks")
            .Select(item => item.GetString("content")).Where(text => text.Length > 0).ToArray());

        var events = await Run(engine, new()
        {
            ["op"] = "message", ["agent"] = "preset", ["text"] = "Continue the scene.", ["editor_turn"] = true
        }, "The station light came on.");
        var prompt = JsonValues.ParseObject(events.Single(item => item.GetString("kind") == "http_request")
            .GetString("body")).GetArray("messages");
        Assert.HasCount(1, prompt.Where(item => item.GetString("tool_call_id") == "draft-change").ToArray());
        Assert.AreEqual("A committed subtitle", engine.Workspace.Config.GetString("subtitle"));
        CollectionAssert.AreEqual(new[] { input, firstReply, partial, "Continue the scene." }, prompt
            .Where(item => item.GetString("role") is "user" or "assistant")
            .Select(item => item.GetString("content")).Where(text => text.Length > 0).ToArray());
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task SearchSwitchControlsTheSearchSkillWhileCacheStaysReadable(bool enabled)
    {
        await using var engine = new Engine(NewRoot());
        Configure(engine);
        var config = (JsonObject)engine.Workspace.Config.DeepClone();
        config["search_enabled"] = enabled;
        engine.Workspace.CommitConfig(config);
        await Run(engine, new() { ["op"] = "select_chat", ["preset"] = engine.Workspace.PresetId });
        var events = await Run(engine, new() { ["op"] = "message", ["text"] = "Find it" }, "read_cache", "I checked the cache.");
        var requests = events.Where(item => item.GetString("kind") == "http_request").Select(item => JsonValues.ParseObject(item.GetString("body"))).ToArray();
        Assert.IsTrue(requests.Length >= 2);
        Assert.IsTrue(requests.All(request => request.GetString("model") != "search-fixture"));
        if (enabled)
        {
            Assert.IsTrue(ExtensionTestFixtures.OffersInBody(requests[0], "search"));
            Assert.IsTrue(ExtensionTestFixtures.OffersInBody(requests[0], "openUrl"));
            StringAssert.Contains(requests[0].GetArray("messages")[0].GetString("content"), "Search Skill");
        }
        else
        {
            Assert.IsFalse(ExtensionTestFixtures.OffersInBody(requests[0], "search"));
            Assert.IsFalse(ExtensionTestFixtures.OffersInBody(requests[0], "openUrl"));
            Assert.IsFalse(requests[0].GetArray("messages")[0].GetString("content").Contains("Search Skill", StringComparison.Ordinal));
        }
        foreach (var tool in new[] { "realSearch", "realFetch", "virtual_search", "cache_search_results", "cache_page",
            "submitSearchResults", "submitPage", "failRequest", "finishSearch", "finishFetch" })
            Assert.IsFalse(ExtensionTestFixtures.OffersInBody(requests[0], tool), tool);
        Assert.IsFalse(requests[0].GetString("body").Contains("SearchFull", StringComparison.Ordinal));
        var cacheRead = requests[1].GetArray("messages").Last(item => item.GetString("role") == "tool");
        Assert.AreEqual("0", cacheRead.GetString("content"));
    }

    [TestMethod]
    public async Task LibraryReturnsBoundedDisjointPagesAndNewestFirst()
    {
        var workspace = new Workspace(NewRoot());
        for (var index = 0; index < 71; index++)
        {
            workspace.Select(workspace.InitialPreset().Id, null);
            workspace.Chat["name"] = $"Conversation {index}";
            workspace.Save();
        }
        await using var engine = new Engine(workspace.Root);
        var first = await Page(engine, 0);
        var middle = await Page(engine, 30);
        var last = await Page(engine, 60);
        Assert.AreEqual(30, first.Count);
        Assert.AreEqual(30, middle.Count);
        Assert.AreEqual(11, last.Count);
        Assert.AreEqual("Conversation 70", first[0].GetString("name"));
        Assert.AreEqual(71, first.Concat(middle).Concat(last).Select(row => row.GetString("id")).Distinct().Count());
    }

    private static string NewRoot() => Path.Combine(Path.GetTempPath(), "minirp-flow-" + Guid.NewGuid().ToString("N"));
    private static bool IsLoaded(JsonNode? item) => item.GetString("kind") == "loaded";
    private static void Configure(Engine engine, string protocol = "openai", bool environment = true)
    {
        static JsonObject Model(string name, string protocol) => new() { ["model"] = name, ["protocol"] = protocol, ["url"] = WebUrl.Parse("http://fixture.invalid/v1")!.ToJson() };
        engine.Dispatch(new() { ["op"] = "configure", ["provider"] = Model("chat-fixture", protocol), ["agents"] = new JsonObject
        {
            ["env"] = environment ? Model("env-fixture", "openai") : new JsonObject(), ["search"] = Model("search-fixture", "openai")
        } });
    }

    // Verify the exact branch image without exposing internal records via the host inspector.
    private static string ReadHistory(Engine engine, string role)
    {
        using var snapshot = MemoryDb.ReadOnly(SessionFiles.Conversation(engine.Workspace.ChatRoot, role));
        return snapshot.Get("_context/history") ?? throw new AssertFailedException("Missing conversation history.");
    }

    private static async Task Write(Engine engine, string role, string key, string body, int revision = 0) =>
        await Memory(engine, role, "db_write", new() { ["key"] = key, ["content"] = body, ["expected_revision"] = revision });

    private static Task WriteSearchCache(Engine engine, string query)
    {
        var cache = SearchCache.ForRoom(engine.Workspace);
        cache.EnsureMigrated();
        var text = "# " + query + "\n\nCached body " + query;
        var asset = new SearchCache.CacheAsset(SearchCache.NewAssetUrl(),
            ResearchAssets.Hash(ResearchLibrary.Utf8.GetBytes(text)), true,
            new JsonObject { ["title"] = query, ["url"] = WebUrl.Parse("https://fixture.invalid/" + query)!.ToJson() }, text);
        var record = SearchCache.PublicRecord(asset);
        cache.WriteRetained([asset], new Dictionary<string, JsonObject>(StringComparer.Ordinal) { ["https://fixture.invalid/" + query] = record },
            new Dictionary<string, JsonArray>(StringComparer.Ordinal));
        engine.Workspace.Save();
        return Task.CompletedTask;
    }

    private static async Task<string> Read(Engine engine, string role, string key) =>
        (await Memory(engine, role, "db_read", new() { ["key"] = key })).GetString("content");

    private static async Task<JsonObject> Memory(Engine engine, string role, string tool, JsonObject arguments)
    {
        engine.Dispatch(new() { ["op"] = "memory", ["agent"] = role, ["tool"] = tool, ["arguments"] = arguments });
        return (await Wait(engine, "memory")).GetObject("result");
    }

    private static async Task<JsonArray> Page(Engine engine, int offset)
    {
        engine.Dispatch(new() { ["op"] = "library_page", ["preset"] = engine.Workspace.PresetId, ["offset"] = offset, ["limit"] = 30 });
        return (await Wait(engine, "library_page")).GetArray("items");
    }

    private static async Task<JsonObject> Wait(Engine engine, string kind, MiniRP.Desktop.PluginScripts? scripts = null)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (true)
        {
            foreach (var item in engine.Poll().OfType<JsonObject>())
            {
                if (scripts is not null && ExtensionTestFixtures.Script(engine.Port, scripts, item, timeout.Token)) continue;
                if (kind != "http_request" && item.GetString("kind") == "http_request" && ExtensionTestFixtures.IsFirstConversationUpdate(item))
                {
                    ExtensionTestFixtures.Reply(engine, item, "");
                    continue;
                }
                Assert.AreNotEqual("error", item.GetString("kind"), item.GetString("message"));
                if (item.GetString("kind") == kind)
                {
                    return item;
                }
            }
            await Task.Delay(10, timeout.Token);
        }
    }

    private static async Task<List<JsonObject>> Run(Engine engine, JsonObject command, params string[] responses)
    {
        using var scripts = new MiniRP.Desktop.PluginScripts();
        return await Run(engine, scripts, command, responses);
    }

    private static async Task<List<JsonObject>> Run(Engine engine, MiniRP.Desktop.PluginScripts scripts, JsonObject command, params string[] responses)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var events = new List<JsonObject>();
        var busyFinished = false;
        var expectsEnvironment = command.GetString("op") == "message" && command.GetString("agent", "chat") == "chat" &&
            responses.Any(text => text is "env_title" or "quiet_env");
        var environmentFinished = false;
        var observedIncidentalEnvironment = false;
        var hadPendingEnvironment = PendingConversationStart(engine);
        var response = 0;
        engine.Dispatch(command);
        do
        {
            foreach (var item in engine.Poll().OfType<JsonObject>())
            {
                if (!expectsEnvironment && item.GetString("kind") == "http_request" && ExtensionTestFixtures.IsFirstConversationUpdate(item))
                {
                    observedIncidentalEnvironment = true;
                    ExtensionTestFixtures.Reply(engine, item, "");
                    continue;
                }
                events.Add(item);
                var kind = item.GetString("kind");
                Assert.AreNotEqual("error", kind, item.GetString("message"));
                if (kind == "plugin_script")
                    engine.Dispatch(new() { ["op"] = "io_reply", ["id"] = item.GetString("id"),
                        ["result"] = scripts.Step(item, timeout.Token, engine.Port.TakeBinary, engine.Port.WriteBinary) });
                if (kind == "plugin_isolate_close") scripts.Close(item.GetString("isolate"));
                if (kind == "http_request")
                {
                    var body = JsonValues.ParseObject(item.GetString("body"));
                    Assert.IsLessThan(responses.Length, response, "Unexpected model call.");
                    var text = responses[response];
                    var tool = text switch
                    {
                        "activate_search" => ("activateSkill", """{"name":"Search"}"""),
                        "activate_assets" => ("activateSkill", """{"name":"Assets"}"""),
                        "fixture_asset" => ("create_asset", """{"name":"fixture.txt","text":"Synthetic trace"}"""),
                        "search_before" => ("search", """{"query":"before checkpoint"}"""),
                        "search_after" => ("search", """{"query":"after checkpoint"}"""),
                        "submitSearchResults" => ("submitSearchResults", """{"refs":[]}"""),
                        "checkpoint_note" => ("exec", new JsonObject { ["code"] = "const u=await api.Storage.getLibraryAssetURL('memory', {}); await using d=await api.Library.modify(u); await Transform.insert({content:'first'}, 'result').apply(d.tables['notes']); await d.finish();" }.ToJsonString()),
                        "add_fact" => ("exec", new JsonObject { ["code"] = "await using d=await api.Library.modify(await api.Storage.getLibraryAssetURL('knowledge', {context:'room'})); await Transform.insert({title:'Fact',category:'World facts',body:'new fact'}, '7d63ff44-cd10-466e-903b-4f6ac6e58b44').apply(d.tables['entries']); await d.finish();" }.ToJsonString()),
                        "preset_subtitle" => ("exec", PresetScript.Edit("doc.subtitle = 'A branched subtitle';").ToJsonString()),
                        "preset_default_room_name" => ("exec", PresetScript.Edit("doc.default_room_name = 'The orchard';").ToJsonString()),
                        "read_cache" => ("exec", new JsonObject { ["code"] = "await using d=await api.Library.read(await api.Storage.getLibraryAssetURL('searchCache', {context:'room'})); return (await Selector.all().select(d.tables.queries).result()).length;" }.ToJsonString()),
                        "env_title" => ("set_room_title", """{"title":"A good title"}"""),
                        "requested_title" => ("set_room_title", """{"title":"New requested title","replace_manual":true}"""),
                        _ => ("", "")
                    };
                    response++;
                    var delta = tool.Item1.Length > 0
                        ? new JsonObject { ["tool_calls"] = new JsonArray(ExtensionTestFixtures.CodeCall(tool.Item1,
                            JsonValues.ParseObject(tool.Item2), body, $"tool-{response}")) }
                        : new JsonObject { ["content"] = text == "quiet_env" ? "" : text };
                    if (text == "checkpoint_note") delta["content"] = "Checking the result.";
                    var responseText = text == "quiet_env" ? "" : text;
                    var stream = body switch
                    {
                        _ when body.ContainsKey("input") => new JsonObject { ["type"] = "response.completed", ["response"] = new JsonObject
                        { ["status"] = "completed", ["output"] = new JsonArray(new JsonObject { ["type"] = "message", ["role"] = "assistant",
                            ["content"] = new JsonArray(new JsonObject { ["type"] = "output_text", ["text"] = responseText }) }) } },
                        _ when body.ContainsKey("contents") => new JsonObject { ["candidates"] = new JsonArray(new JsonObject { ["content"] = new JsonObject { ["parts"] = new JsonArray(new JsonObject { ["text"] = responseText }) } }) },
                        _ => new JsonObject { ["choices"] = new JsonArray(new JsonObject { ["delta"] = delta }) }
                    };
                    engine.Dispatch(new() { ["op"] = "io_reply", ["id"] = item.GetString("id"), ["done"] = true, ["data"] = "data: " + JsonValues.Serialize(stream) + "\n\n" });
                }
                busyFinished |= kind == "busy" && !item.GetBoolean("value");
                environmentFinished |= kind == "completed" && item.GetString("agent") == "env";
            }
            if (response == responses.Length && busyFinished && (!(expectsEnvironment || observedIncidentalEnvironment) || environmentFinished) &&
                (hadPendingEnvironment || !PendingConversationStart(engine)))
            {
                return events;
            }
            await Task.Delay(10, timeout.Token);
        } while (true);
    }

    private static bool PendingConversationStart(Engine engine)
    {
        if (engine.Workspace.ChatId.Length == 0) return false;
        var path = SessionFiles.Conversation(engine.Workspace.ChatRoot, "env");
        if (!File.Exists(path)) return false;
        using var db = MemoryDb.ReadOnly(path);
        return db.Get(SessionNotifications.NotificationPrefix + SessionNotifications.ConversationStartedId(engine.Workspace.ChatId)) is not null;
    }
}
