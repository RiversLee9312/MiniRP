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
public sealed class RoomAgentHistoryTests
{
    [TestMethod]
    [DataRow("chat")]
    [DataRow("env")]
    public async Task SingleChatHistoryToolReadsSavedChatMessagesFromBothRoomAgents(string role)
    {
        var root = NewRoot();
        var preset = WorkspaceIds.New();
        AtomicFile.Write(Path.Combine(root, "presets", preset + ".json"),
            """{"name":"History fixture","chat_mode":"single","agentic_search":false}""");
        var workspace = new Workspace(root, seedDefaultPreset: false);
        workspace.Select(preset, null);
        workspace.Chat["messages"] = JsonNode.Parse("""
            [{"role":"user","content":"Report from the pier."},
             {"role":"assistant","agent":"ChatAgent","content":"The pier is clear."},
             {"role":"user","agent":"env","content":"Private pier instruction."},
             {"role":"tool","agent":"chat","content":"Internal pier result."}]
            """);
        workspace.Save();

        await using var engine = new Engine(root, seedDefaultPreset: false);
        using var scripts = new PluginScripts();
        Configure(engine);
        var room = workspace.ChatId;
        engine.Dispatch(new() { ["op"] = "select_chat", ["preset"] = preset, ["id"] = room });
        await Until(engine, "loaded", scripts);
        engine.Dispatch(new() { ["op"] = "message", ["agent"] = role, ["chat"] = room, ["text"] = "Check the transcript." });
        var request = await NextModel(engine, scripts);
        Assert.IsTrue(HasSkill(request, "EnsembleChats"));
        ReplyTool(engine, request, "chat_history", new() { ["query"] = "PIER" });
        var followUp = await NextModel(engine, scripts);
        var messages = JsonValues.ParseObject(followUp.GetString("body")).GetArray("messages");
        var result = JsonValues.ParseObject(messages.Last().GetString("content"));
        Assert.AreEqual(room, result.GetString("chat"));
        CollectionAssert.AreEqual(new[] { "Report from the pier.", "The pier is clear." },
            result.GetArray("messages").Select(message => message.GetString("content")).ToArray());
        Assert.IsNull(result["next_before"]);
        ReplyTool(engine, followUp, "chat_history", new() { ["chat"] = WorkspaceIds.New() });
        var denied = await NextModel(engine, scripts);
        StringAssert.Contains(denied.GetString("body"), "This agent is not a member of the chat.");
        Reply(engine, denied, "Transcript checked.");
        await Until(engine, "completed", scripts);
    }

    [TestMethod]
    public async Task EnsembleChatHistoryPagesByChatAndEnforcesMembershipAndDirectMessageAccess()
    {
        var root = NewRoot();
        var preset = WriteEnsemblePreset(root);
        var workspace = new Workspace(root, seedDefaultPreset: false);
        workspace.Select(preset, null);
        var room = new EnsembleConversation(workspace);
        var bridge = room.List().Single(chat => chat.GetString("name") == "Bridge").GetString("id");
        var lab = room.List().Single(chat => chat.GetString("name") == "Lab").GetString("id");
        var direct = room.OpenDirectChat("ada");
        room.Post(lab, "", "user", "Relay before Ada joined.");
        var first = room.Post(bridge, "ada", "assistant", "First relay report.");
        room.Post(bridge, "", "user", "I heard you.");
        room.Post(bridge, "", "system", "Second relay report.");
        room.Post(direct, "", "user", "Private relay report.");

        AgentSkill.Turn ToolsFor(string member, bool environment = false) =>
            new([room.CharacterSkill(member, "", (_, _) => { }, (_, _, _) => new(), environment: environment)]);
        var ada = ToolsFor("ada");
        var bryn = ToolsFor("bryn");
        var env = ToolsFor("EnvAgent", true);
        static async Task<JsonObject> Read(AgentSkill.Turn turn, string chat, int? before = null) =>
            (await DataView(turn, "chat_history", new() { ["chat"] = chat, ["query"] = "RELAY",
                ["limit"] = 1, ["before"] = before }, default))!.AsObject();

        var latest = await Read(ada, bridge);
        Assert.AreEqual("Second relay report.", latest.GetArray("messages").Single().GetString("content"));
        var cursor = latest.GetInt32("next_before");
        Assert.IsTrue(cursor > 0);
        room.Post(bridge, "bryn", "assistant", "New relay report.");
        var older = await Read(ada, bridge, cursor);
        var original = older.GetArray("messages").Single();
        Assert.AreEqual(first.GetString("id"), original.GetString("id"));
        Assert.AreEqual("Ada", original.GetString("speaker"));
        Assert.IsNotNull(original!["sent_at_ms"]);
        Assert.IsNull(original["_deliver_to"]);
        Assert.IsNull(older["next_before"]);

        await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(() => Read(ada, lab));
        Assert.AreEqual("Relay before Ada joined.", (await Read(env, lab)).GetArray("messages").Single().GetString("content"));
        Assert.AreEqual("Private relay report.", (await Read(ada, direct)).GetArray("messages").Single().GetString("content"));
        await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(() => Read(bryn, direct));
        await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(() => Read(env, direct));

        var world = new AgentSkill.Turn([room.WorldSkill((_, _) => { }, _ => { })]);
        await DataView(world, "set_chat_members", new() { ["chat"] = lab, ["members"] = new JsonArray("bryn", "ada") }, default);
        room.Post(lab, "", "user", "Relay after Ada joined.");
        var admitted = await Read(ada, lab);
        Assert.AreEqual("Relay after Ada joined.", admitted.GetArray("messages").Single().GetString("content"));
        Assert.IsNull(admitted["next_before"]);
        await DataView(world, "set_chat_members", new() { ["chat"] = lab, ["members"] = new JsonArray("bryn") }, default);
        await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(() => Read(ada, lab));
    }

    [TestMethod]
    public async Task EnsembleLocalFetchKeepsTheActingSceneWhenTheViewerSwitches()
    {
        var root = NewRoot();
        var preset = WriteEnsemblePreset(root);
        var workspace = new Workspace(root, seedDefaultPreset: false);
        workspace.UsePreset(preset);
        var config = (JsonObject)workspace.Config.DeepClone();
        config.GetObject("ensemble").GetArray("chats").OfType<JsonObject>()
            .Single(chat => chat.GetString("name") == "Bridge")["members"] = new JsonArray("ada");
        workspace.CommitConfig(config);
        using var signer = Certificate();
        var archive = PackService(root, "fetch-scope", signer,
            "inspect(): Promise<{room:string,chat:string,participant:string,session:string,actualScene:string}>", "inspect", """
            {"id":"fetch-scope","packageName":"test.fetch.scope","name":"Fetch Scope","apiVersion":2,"entry":"index.js",
             "permissions":["harness.read"],"actions":{"handlers":{"inspect":"inspect"}},
             "skills":[{"name":"Scope","description":"Read this browser job's scope.","access":{"agents":["fetch"]}}]}
            """, PluginLibraryProbe.Source + """
            globalThis.handlers = { async inspect(_, api) {
                const scene = await sessionView(api, "chat");
                const { room, chat, participant, session } = api.environment;
                return { room, chat, participant, session, actualScene: scene.id };
            } };
            """);
        await using var engine = new Engine(root, seedDefaultPreset: false);
        using var scripts = new PluginScripts();
        engine.Dispatch(new() { ["op"] = "configure",
            ["provider"] = new JsonObject { ["url"] = WebUrl.Parse("http://fixture.invalid/v1")!.ToJson(), ["model"] = "fixture" },
            ["agents"] = new JsonObject { ["title"] = new JsonObject() } });
        engine.Dispatch(new() { ["op"] = "plugin_install", ["path"] = archive });
        await Until(engine, "plugin", scripts);
        engine.Dispatch(new() { ["op"] = "select_chat", ["preset"] = preset });
        var loaded = await Until(engine, "loaded", scripts);
        var room = loaded.GetObject("chat").GetString("id");
        string Scene(string name) => loaded.GetArray("ensemble_chats").Single(chat => chat.GetString("name") == name).GetString("id");
        var bridge = Scene("Bridge");
        var lab = Scene("Lab");
        var trace = new List<JsonObject>();
        var pending = new List<JsonObject>();

        async Task<JsonObject> NextEvent(string kind, Func<JsonObject, bool> matches)
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            while (true)
            {
                foreach (var item in engine.Poll().OfType<JsonObject>())
                {
                    if (item.GetString("kind") is "tool_start" or "tool_end") trace.Add(item);
                    if (item.GetString("kind") is "http_request" or "browser_request" or "ensemble_chat_loaded")
                        pending.Add(item);
                    else Process(engine, item, scripts, timeout.Token);
                }
                var index = pending.FindIndex(item => item.GetString("kind") == kind && matches(item));
                if (index >= 0)
                {
                    var item = pending[index];
                    pending.RemoveAt(index);
                    return item;
                }
                await Task.Delay(8, timeout.Token);
            }
        }

        Task<JsonObject> Model(string marker, string second = "") => NextEvent("http_request", request =>
            request.GetString("body").Contains(marker, StringComparison.Ordinal) &&
            request.GetString("body").Contains(second, StringComparison.Ordinal));
        async Task<JsonObject> Select(string scene)
        {
            engine.Dispatch(new() { ["op"] = "select_ensemble_chat", ["chat"] = room, ["conversation"] = scene });
            return await NextEvent("ensemble_chat_loaded", item => item.GetString("conversation") == scene);
        }
        async Task<string> Start(string scene, string name, string url)
        {
            engine.Dispatch(new() { ["op"] = "message", ["chat"] = room, ["conversation"] = scene, ["text"] = "Read " + url });
            ReplyTool(engine, await Model("Your character is " + name), "activateSkill", new() { ["name"] = "SearchFull" });
            ReplyTool(engine, await Model("Your character is " + name), "openUrl", new() { ["url"] = WebUrl.Parse(url)!.ToJson() });
            ReplyTool(engine, await Model("Research for " + name, url), "realFetch", new() { ["url"] = WebUrl.Parse(url)!.ToJson(), ["backend"] = "local" });
            ReplyTool(engine, await Model("You are BrowserAgent", url), "browserNavigate", new() { ["url"] = WebUrl.Parse(url)!.ToJson() });
            var navigate = await NextEvent("browser_request", request => request.GetString("tool") == "browser_navigate" &&
                SkillUrlValue.Read(request.GetObject("arguments")["url"], "web") == url);
            pending.Add(navigate);
            return navigate.GetString("job");
        }
        void BrowserReply(JsonObject request, JsonObject result) => engine.Dispatch(new()
            { ["op"] = "io_reply", ["id"] = request.GetString("id"), ["result"] = result });
        Task<JsonObject> Browser(string job, string tool) => NextEvent("browser_request",
            request => request.GetString("job") == job && request.GetString("tool") == tool);
        static JsonObject LastResult(JsonObject model) => JsonValues.ParseObject(JsonValues.ParseObject(model.GetString("body"))
            .GetArray("messages").Last(item => item.GetString("role") == "tool").GetString("content"));

        const string bridgeUrl = "https://fixture.invalid/bridge";
        const string labUrl = "https://fixture.invalid/lab";
        await Select(lab);
        var adaJob = await Start(bridge, "Ada", bridgeUrl);
        await Select("");
        var brynJob = await Start(lab, "Bryn", labUrl);
        Assert.AreNotEqual(adaJob, brynJob);
        var checks = new[] { (adaJob, bridge, "ada", "Ada", bridgeUrl), (brynJob, lab, "bryn", "Bryn", labUrl) };
        foreach (var (job, scene, participant, name, url) in checks)
        {
            await Select(scene == bridge ? lab : bridge);
            BrowserReply(await Browser(job, "browser_navigate"), new() { ["snapshot"] = "Fixture page" });
            ReplyTool(engine, await Model("You are BrowserAgent", url), "activateSkill", new() { ["name"] = "minirp://skills/test.fetch.scope/Scope" });
            ReplyTool(engine, await Model("You are BrowserAgent", url), "inspect", new());
            var scoped = await Model("You are BrowserAgent", url);
            var context = LastResult(scoped);
            Assert.AreEqual(room, context.GetString("room"));
            Assert.AreEqual(scene, context.GetString("chat"));
            Assert.AreEqual(scene, context.GetString("actualScene"));
            Assert.AreEqual(participant, context.GetString("participant"));
            Assert.AreEqual("fetch-" + job, context.GetString("session"));
            ReplyTool(engine, scoped, "capturePage", new());
            BrowserReply(await Browser(job, "capture_page"), new()
                { ["title"] = name + " page", ["url"] = WebUrl.Parse(url)!.ToJson(), ["content"] = "# " + name + " fixture content" });
            ReplyTool(engine, await Model("You are BrowserAgent", url), "finishFetch", new() { ["complete"] = true });
            BrowserReply(await Browser(job, "browser_close"), new());
            var research = await Model("Research for " + name, url);
            var page = LastResult(research);
            StringAssert.Contains(page.GetString("content"), name + " fixture content");
            ReplyTool(engine, research, "submitPage", new() { ["ref"] = page.GetString("ref") });
            Reply(engine, await Model("Your character is " + name, url), "Read the page.");
            var fetched = trace.Where(item => item.GetString("agent") == "BrowserAgent" &&
                item.GetString("session") == "fetch-" + job).ToArray();
            Assert.IsTrue(fetched.Any(item => item.GetString("name") == "capturePage"));
            Assert.IsTrue(fetched.All(item => item.GetString("conversation") == scene &&
                item.GetString("preset") == preset && item.GetString("participant") == participant &&
                item.GetString("parent_agent") == "SearchAgent"));
            using var database = MemoryDb.ReadOnly(SessionFiles.Fetch(engine.Workspace.ChatRoot, job));
            StringAssert.Contains(database.Get("page/markdown")!, name + " fixture content");
            var snapshot = await Select(scene);
            Assert.IsTrue(snapshot.GetArray("blocks").All(EnsembleConversation.IsMessage));
            engine.Dispatch(new() { ["op"] = "ensemble_member_trace", ["preset"] = preset, ["chat"] = room, ["participant"] = participant });
            var debug = (await Until(engine, "ensemble_member_trace", scripts)).GetArray("blocks");
            Assert.IsTrue(debug.Any(item => item.GetString("tool") == "capturePage" &&
                item.GetString("session") == "fetch-" + job && item.GetString("participant") == participant &&
                item.GetString("parent_agent") == "SearchAgent"));
            Assert.IsTrue(debug.All(item => item.GetString("participant") == participant && !item!.AsObject().ContainsKey("conversation")));
        }
    }
}
