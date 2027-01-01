using System.IO.Compression;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.ClearScript;
using MiniRP.Desktop;
using MiniRP.Core;
using MiniRP.Protocol;

using static MiniRP.Core.Tests.ExtensionTestFixtures;

namespace MiniRP.Core.Tests;

[TestClass]
public sealed class PluginStateAndScopeTests
{
    [TestMethod]
    public async Task EditorActionsUseTheirDeclaredRouteWithoutStartingAPluginScript()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var executions = new List<HarnessExecution>();
            var scripts = 0;
            await using var runtime = new PluginRuntime(root.FullName, new HostPort(_ => scripts++),
                _ => { }, (_, _, operation, input, _) =>
                {
                    Assert.AreEqual(PluginRuntime.HostRoute.SubagentsSubagentList, operation);
                    Assert.AreEqual("subagentList", input.GetString("action"));
                    executions.Add(HarnessExecution.Current!);
                    return Task.FromResult<JsonNode?>(new JsonArray());
                });
            runtime.Load();
            var environment = new JsonObject { ["agent"] = "preset", ["preset"] = WorkspaceIds.New() };
            var skills = runtime.Skills("preset", environment).ToArray();
            Assert.IsTrue(skills.Any(s => s.Name == "PluginDev"));
            var turn = new AgentSkill.Turn(skills, ["Subagents"]);
            var input = new JsonObject();
            for (var i = 0; i < 2; ++i) await turn.Invoke("subagentList", input, default);
            Assert.IsEmpty(input);
            Assert.AreEqual(2, executions.Count);
            Assert.AreEqual(executions[0].Subject, executions[1].Subject);
            Assert.AreNotEqual(executions[0].Id, executions[1].Id);
            Assert.IsNull(HarnessExecution.Current);
            await Assert.ThrowsExactlyAsync<ToolFailure>(() =>
                turn.Invoke("subagentList", new() { ["action"] = "pluginPublish" }, default));
            await Assert.ThrowsExactlyAsync<ToolFailure>(() => turn.Invoke("subagentSpawn", new(), default));
            Assert.AreEqual(2, executions.Count);
            Assert.AreEqual(0, scripts);
        }
        finally { root.Delete(true); }
    }

    [TestMethod]
    public async Task OpenUiRequiresAnActiveDraftAndReadsThePlatformCatalogThroughLibrary()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            HostPort? port = null;
            var pages = new List<int>();
            port = new(request =>
            {
                if (request.GetString("kind") != "open_ui_catalog") return;
                var offset = request.GetInt32("offset");
                pages.Add(offset);
                var result = offset == 0
                    ? new JsonObject { ["available"] = true, ["text"] = "Button", ["next_offset"] = 6 }
                    : new JsonObject { ["available"] = true, ["text"] = "(label: string)" };
                port!.Reply(new() { ["id"] = request.GetString("id"), ["result"] = result, ["done"] = true });
            });
            int renders = 0;
            await using var runtime = new PluginRuntime(root.FullName, port, _ => { }, (package, ctx, op, request, token) =>
            {
                Assert.IsTrue(package.BuiltIn);
                Assert.AreEqual("preset", ctx.GetString("agent"));
                Assert.AreEqual(PluginRuntime.HostRoute.DevelopmentOpenUiPreview, op);
                Assert.AreEqual("openUiPreview", request.GetString("action"));
                Assert.AreEqual("demo", request.GetString("id"));
                ++renders;
                var result = new JsonObject
                {
                    ["available"] = true, ["rendered"] = true,
                    ["actions"] = new JsonArray(new JsonObject
                    {
                        ["type"] = "link", ["url"] = "https://fixture.invalid/manual"
                    })
                };
                if (ctx.GetString(PluginRuntime.CardPreviewOutput) is { Length: > 0 } id)
                {
                    var directory = Directory.CreateDirectory(Path.Combine(root.FullName, "attachments"));
                    File.WriteAllBytes(Path.Combine(directory.FullName, id), Convert.FromBase64String(
                        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNk+A8AAQUBAScY42YAAAAASUVORK5CYII="));
                    result["screenshot"] = new JsonObject { ["captured"] = true };
                }
                return Task.FromResult<JsonNode?>(result);
            });
            runtime.Load();
            var preset = WorkspaceIds.New();
            var environment = new JsonObject { ["agent"] = "preset", ["preset"] = preset, ["session"] = WorkspaceIds.New() };
            using var db = new MemoryDb(":memory:");
            var assets = new AgentAssets(runtime, db, Path.Combine(root.FullName, "attachments"), () => environment);
            using var draft = assets.BindProject(root.FullName, "fixture", preset, "Fixture");
            var plugins = runtime.Skills("preset", environment, assets: assets).ToArray();
            var development = plugins.Single(s => s.Name == BuiltInSkillIds.PluginDev);
            Assert.AreEqual(SkillResult.Verification, development.Behavior("pluginPublish").Result);
            Assert.AreEqual(SkillResult.Native, development.Behavior("pluginVerify").Result);
            var turn = new AgentSkill.Turn(plugins, [BuiltInSkillIds.PluginDev]);
            var inactive = new AgentSkill.Turn(plugins);
            var info = turn.CodeSkills().GetObject("OpenUI");
            Assert.IsFalse(inactive.CodeSkills().ContainsKey("OpenUI"));
            var url = info.GetObject("catalog").GetString("href");
            Assert.ThrowsExactly<UnauthorizedAccessException>(() => inactive.LibraryReference(url));
            var resource = turn.LibraryReference(url);
            Assert.IsNotNull(resource);
            var bytes = await LibraryDb.ReadBytes(resource, 1_000_000, default);
            var catalog = LibraryDb.ReadDocument("catalog", bytes);
            Assert.AreEqual("Button(label: string)", catalog.GetString("text"));
            CollectionAssert.AreEqual(new[] { 0, 6 }, pages);
            await Assert.ThrowsExactlyAsync<ToolFailure>(() => turn.Invoke("preview", new(), default, "OpenUI"));
            await Assert.ThrowsExactlyAsync<ToolFailure>(() => inactive.Invoke("preview", new() { ["id"] = "demo" }, default, "OpenUI"));
            await Assert.ThrowsExactlyAsync<ToolFailure>(() => turn.Invoke("preview",
                new() { ["id"] = "demo", ["handler"] = "minirp://hooks/example.fixture/echo" }, default, "OpenUI"));
            Assert.AreEqual(0, renders);
            var reply = await turn.Invoke("preview", new() { ["id"] = "demo", ["screenshot"] = true }, default, "OpenUI");
            Assert.IsTrue(reply.GetBoolean("rendered"));
            var link = reply.GetArray("actions").Single()!.GetObject("url");
            Assert.AreEqual("web", link.GetString("type"));
            Assert.AreEqual("https://fixture.invalid/manual", link.GetString("href"));
            Assert.IsFalse(reply.GetObject("screenshot").GetBoolean("captured", true));
            Assert.AreEqual(1, renders);
            var provider = new Provider("fixture", "Fixture", "openai", ProviderEndpoint.Parse("https://fixture.invalid")!, "", "fixture");
            JsonObject? attachment = null;
            var visual = new AgentSkill.Turn(runtime.Skills("preset", environment, assets: assets, provider: provider,
                attach: file => attachment = file), [BuiltInSkillIds.PluginDev]);
            var captured = await visual.Invoke("preview", new() { ["id"] = "demo", ["screenshot"] = true }, default, "OpenUI");
            Assert.IsNotNull(attachment);
            Assert.IsNotNull(captured);
            Assert.AreEqual(MessageAttachments.AssetUrl(attachment), AssetUrlValue.Read(captured["assetUrl"]));
            Assert.IsFalse(captured!.AsObject().ContainsKey("asset_url"));
            Assert.AreEqual(2, renders);
        }
        finally { root.Delete(true); }
    }

    [TestMethod]
    public async Task PluginWorkflowOwnsStateNotifiesWatchersAndRefreshesItsCard()
    {
        var root = NewRoot();
        var example = Path.Combine(TestWorkspace.Root, "artifacts", "libraries", "examples", "room-status", "plugin");
        Directory.CreateDirectory(root);
        using var signer = Certificate();
        var archive = Path.Combine(root, "room-status.plugin");
        PluginArchive.Pack(example, archive, signer);
        await using var engine = new Engine(root);
        using var scripts = new PluginScripts();
        engine.Dispatch(new() { ["op"] = "configure",
            ["provider"] = new JsonObject { ["url"] = WebUrl.Parse("http://fixture.invalid/v1")!.ToJson(), ["model"] = "fixture" },
            ["agents"] = new JsonObject { ["title"] = new JsonObject() } });
        engine.Dispatch(new() { ["op"] = "plugin_install", ["path"] = archive });
        await Until(engine, "plugin", scripts);
        engine.Dispatch(new() { ["op"] = "plugin_settings" });
        var about = (await Until(engine, "plugin_settings", scripts)).GetArray("items")
            .Single(item => item.GetString("key") == "about-status");
        var icon = AssetUrlValue.Read(about!["icon"]);
        Assert.AreEqual("minirp://assets/example.minichat.roomstatus/settings-icon", icon);
        engine.Dispatch(new() { ["op"] = "asset_open", ["url"] = AssetUrlValue.Write(icon) });
        var stream = (await Until(engine, "asset_result", scripts)).GetObject("result");
        Assert.AreEqual("image/png", stream.GetString("mimeType"));
        engine.Dispatch(new() { ["op"] = "asset_pull", ["handle"] = stream.GetString("handle") });
        var chunk = (await Until(engine, "asset_result", scripts)).GetObject("result");
        CollectionAssert.AreEqual(File.ReadAllBytes(Path.Combine(example, "settings-icon.png")), engine.Port.TakeBinary(chunk.GetString("transfer")));
        engine.Dispatch(new() { ["op"] = "asset_close", ["handle"] = stream.GetString("handle") });
        await Until(engine, "asset_result", scripts);
        engine.Dispatch(new() { ["op"] = "message", ["text"] = "Verify the station." });
        async Task Tool(string name, JsonObject args) =>
            ReplyTool(engine, await NextModel(engine, scripts), name, args);
        await Tool("activateSkill", new() { ["name"] = "minirp://skills/example.minichat.roomstatus/Status" });
        await Tool(CodeMode.Name, new() { ["code"] = """
            const info = await api.Skills.inspect({type:'skill',href:'minirp://skills/example.minichat.roomstatus/Status'});
            await using db = await api.Library.read(info.stateLibrary);
            const [state] = await Selector.where(Selector.key().eq("station")).select(db.tables.state).result();
            if (state.key !== "station" || Object.hasOwn(state, "db_key")) throw new Error("Invalid state record");
            await db.finish();
            return await api.OpenUI.show({skill:info.url,id:"station"});
            """ });
        var shown = await NextModel(engine, scripts);
        var cardReceipt = JsonValues.ParseObject(shown.GetString("body")).GetArray("messages")
            .Last(message => message.GetString("role") == "tool").GetString("content");
        Assert.IsTrue(JsonValues.ParseObject(cardReceipt).GetBoolean("shown"), cardReceipt);
        ReplyTool(engine, shown, CodeMode.Name, new() { ["code"] = """
            const url = {type:'skill',href:'minirp://skills/example.minichat.roomstatus/Status'};
            const {onStatusChanged} = await api.Skills.open(url);
            return await api.Communications.subscribeFlow({flow: api.Hooks.sharedFlow(onStatusChanged)});
            """ });
        await Tool(CodeMode.Name, new() { ["code"] = """
            const info=await api.Skills.inspect({type:'skill',href:'minirp://skills/example.minichat.roomstatus/Status'});
            await using db = await api.Library.modify(info.stateLibrary);
            await Transform.set(Selector.value(), {line:"Forged"}).apply(Selector.where(Selector.key().eq("station")).select(db.tables["state"]));
            await db.finish();
            """ });
        var denied = await NextModel(engine, scripts);
        StringAssert.Contains(denied.GetString("body"), "read-only");
        ReplyTool(engine, denied, "report", new() { ["line"] = "Gate closed." });
        var traceEvents = new List<JsonObject>();
        var notified = await NextModel(engine, scripts, item =>
        {
            if (item.GetString("name") == "report") traceEvents.Add(item);
        });
        var started = traceEvents.Single(item => item.GetString("kind") == "tool_start");
        var ended = traceEvents.Single(item => item.GetString("kind") == "tool_end");
        Assert.AreEqual("Report station status", started.GetString("tool_title"));
        Assert.AreEqual("Station status", ended.GetString("skill_title"));
        Assert.AreEqual("Gate closed.", started.GetObject("tool_arguments_ui").GetObject("state").GetObject("data").GetString("line"));
        Assert.AreEqual("Gate closed.", ended.GetObject("tool_result_ui").GetObject("state").GetObject("data").GetObject("value").GetString("line"));
        var history = JsonValues.ParseObject(notified.GetString("body")).GetArray("messages");
        var notice = history.Single(message => message.GetString("content").StartsWith("Flow notification.", StringComparison.Ordinal));
        StringAssert.Contains(notice.GetString("content"), "roomstatus/on-status-changed", StringComparison.Ordinal);
        var locator = JsonValues.ParseObject(notice.GetString("content").Split('\n', 2)[1]);
        var notificationId = locator.GetString("id");
        Assert.IsTrue(notificationId.StartsWith("flow-", StringComparison.Ordinal));
        Assert.AreEqual("hook", locator.GetObject("source").GetString("type"));
        Assert.AreEqual("minirp://hooks/example.minichat.roomstatus/on-status-changed", locator.GetObject("source").GetString("href"));
        Assert.IsFalse(locator.ContainsKey("value"));
        Assert.IsFalse(notice.GetString("content").Contains("\"line\"", StringComparison.Ordinal));
        ReplyTool(engine, notified, CodeMode.Name, new() { ["code"] = $$"""
            const id = {{JsonValues.Serialize(JsonValue.Create(notificationId))}};
            const info=await api.Skills.inspect({type:'skill',href:'minirp://skills/example.minichat.roomstatus/Status'});
            await using state = await api.Library.read(info.stateLibrary);
            const [station] = await Selector.where(Selector.key().eq("station")).select(state.tables.state).result();
            const flows = await api.Storage.getLibraryAssetURL("flows", {});
            await using db = await api.Library.read(flows);
            const [original] = await Selector.where(Selector.key().eq(id)).select(db.tables.values).result();
            return { station, original };
            """ });
        var read = await NextModel(engine, scripts);
        var readResult = JsonValues.ParseObject(JsonValues.ParseObject(read.GetString("body")).GetArray("messages")
            .Last(x => x.GetString("role") == "tool").GetString("content"));
        Assert.AreEqual("Gate closed.", readResult.GetObject("station").GetObject("value").GetString("line"));
        Assert.AreEqual(1, readResult.GetObject("original").GetInt32("revision"));
        Reply(engine, read, "Report saved.");
        var cardUpdated = false;
        var env = await NextModel(engine, scripts, item =>
        {
            if (item.GetString("kind") == "open_ui_card_update")
                cardUpdated |= item.GetObject("open_ui_state").GetString("line") == "Gate closed.";
        });
        Assert.IsTrue(cardUpdated);
        StringAssert.Contains(env.GetString("body"), "You are EnvAgent");
        StringAssert.Contains(env.GetString("body"), "A station report changed");
        Assert.IsFalse(Offers(env, "notify_chat"));
        ReplyTool(engine, env, "activateSkill", new() { ["name"] = "minirp://skills/example.minichat.roomstatus/Notifications" });
        ReplyTool(engine, await NextModel(engine, scripts), "notifyStatus",
            new() { ["text"] = "Gate closure has been confirmed." });
        var confirmation = await NextModel(engine, scripts);
        var receipt = JsonValues.ParseObject(JsonValues.ParseObject(confirmation.GetString("body")).GetArray("messages").Last(message => message.GetString("role") == "tool")
            .GetString("content"));
        Assert.IsTrue(receipt.GetBoolean("queued"));
        // Queue the next chat turn while EnvAgent is still waiting for its final model reply.
        // The notice has already been queued and must reach ChatAgent before this user input.
        engine.Dispatch(new() { ["op"] = "message", ["text"] = "Any update?" });
        Reply(engine, confirmation, "I notified the character.");
        var envCompleted = false;
        var next = await NextModel(engine, scripts, item =>
            envCompleted |= item.GetString("kind") == "completed" && item.GetString("agent") == "env");
        Assert.IsTrue(envCompleted);
        Assert.IsTrue(JsonValues.ParseObject(next.GetString("body")).GetArray("messages").Any(message =>
            message.GetString("role") == "system" && message.GetString("content") == "Gate closure has been confirmed."));
        Reply(engine, next, "The gate is closed.");
        await Until(engine, "completed", scripts);
        var saved = engine.Workspace.Chat.GetArray("blocks").OfType<JsonObject>()
            .Single(item => item.GetString("tool") == "report");
        Assert.IsFalse(saved.ContainsKey("tool_result_ui"));
        Assert.IsTrue(saved.ContainsKey("_tool_result_presentation"));
        engine.Dispatch(new() { ["op"] = "select_chat", ["preset"] = engine.Workspace.PresetId, ["id"] = engine.Workspace.ChatId });
        var loaded = await Until(engine, "loaded", scripts);
        var blocks = loaded.GetObject("chat").GetArray("blocks").OfType<JsonObject>().ToArray();
        var restored = blocks.Single(item => item.GetString("tool") == "report");
        var stationCard = blocks.Single(item => item.GetString("open_ui_title") == "Station status");
        Assert.IsFalse(restored.ContainsKey("_tool_result_presentation"));
        Assert.IsFalse(restored.ContainsKey(ToolTrace.Source));
        Assert.AreEqual("Gate closed.", restored.GetObject("tool_result_ui").GetObject("state").GetObject("data").GetObject("value").GetString("line"));
        async Task<JsonObject> ReadRefresh(Action<JsonObject>? observe = null)
        {
            JsonObject? update = null;
            while (update is null)
                await Until(engine, "tool_trace_update", scripts, item =>
                {
                    observe?.Invoke(item);
                    if (item.GetString("kind") == "tool_trace_update" && item.GetString("block") == restored.GetString("id"))
                        update = item;
                });
            return update;
        }
        JsonObject? localizedCard = null;
        void ObserveCard(JsonObject item)
        {
            if (item.GetString("kind") == "open_ui_card_update" && item.GetString("block") == stationCard.GetString("id"))
                localizedCard = item;
        }
        engine.Dispatch(new() { ["op"] = "plugin_locale", ["locale"] = "zh-Hans" });
        var localized = await ReadRefresh(ObserveCard);
        while (localizedCard is null) await Until(engine, "open_ui_card_update", scripts, ObserveCard);
        Assert.AreEqual("上报值班状态", localized.GetString("tool_title"));
        Assert.AreEqual("已保存的状态", localized.GetObject("tool_result_ui").GetString("title"));
        Assert.AreEqual("值班状态", localizedCard.GetString("open_ui_title"));
        Assert.AreEqual("最新上报", localizedCard.GetObject("open_ui_state").GetObject("labels").GetString("current"));
        Assert.AreEqual("Gate closed.", localizedCard.GetObject("open_ui_state").GetString("line"));
        Assert.AreEqual(stationCard.GetString("open_ui"), localizedCard.GetString("open_ui"));
        Assert.AreEqual(stationCard.GetInt32("open_ui_revision"), localizedCard.GetInt32("open_ui_revision"));
        engine.Dispatch(new() { ["op"] = "plugin_enabled", ["id"] = "room-status", ["enabled"] = false });
        var disabled = await ReadRefresh();
        foreach (var keyName in ToolTrace.DisplayFields)
        {
            Assert.IsTrue(disabled.ContainsKey(keyName));
            Assert.IsNull(disabled[keyName]);
        }
    }

    [TestMethod]
    public async Task PluginRoomStorageIsSharedWithinItsChatsAndOrdinaryScopesAlias()
    {
        var root = NewRoot();
        var castPreset = WriteEnsemblePreset(root);
        var regularPreset = Guid.NewGuid().ToString("D");
        AtomicFile.Write(Path.Combine(root, "presets", regularPreset + ".json"), """{"name":"Regular"}""");
        using var certificate = Certificate();
        var plugin = Pack(root, "scope-probe", certificate, """
            {"id":"scope-probe","packageName":"test.scopes","name":"Scopes","apiVersion":2,"entry":"index.js",
             "permissions":["harness.read"],"actions":{"handlers":{"run":"run"}},
             "hooks":{"plugin.command":"minirp://hooks/test.scopes/run"}}
            """, PluginLibraryProbe.Source + """
            globalThis.handlers = {
              async run(event, api) {
                if (event.write) await fixtureRecord(api, {scope:"room",key:"value",content:"room-value"});
                const room = await fixtureRecord(api, {scope:"room",key:"value"});
                const chat = await fixtureRecord(api, {scope:"chat",key:"value"});
                if (event.writeChat) await fixtureRecord(api, {scope:"chat",key:"value",content:"chat-value"});
                const parent = await sessionView(api, "room");
                const child = await sessionView(api, "chat");
                await fixtureRecord(api, {scope:"preset",key:event.report,content:JSON.stringify({
                  room:api.environment.room,chat:api.environment.chat, r:room.content,c:chat.content,
                  children:parent.chats.map(item=>item.id), child:child.id
                })});
              }
            };
            """);
        await using var engine = new Engine(root, seedDefaultPreset: false);
        using var scripts = new PluginScripts();
        Configure(engine);
        engine.Dispatch(new() { ["op"] = "plugin_install", ["path"] = plugin });
        await Until(engine, "plugin", scripts);
        async Task<(string Room, Dictionary<string, string> Chats)> Create(string preset)
        {
            engine.Dispatch(new() { ["op"] = "select_chat", ["preset"] = preset });
            var loaded = await Until(engine, "loaded", scripts);
            var room = loaded.GetObject("chat").GetString("id");
            AssertCanonicalUuid(room);
            var chats = loaded.GetArray("ensemble_chats").ToDictionary(item => item.GetString("name"), item => item.GetString("id"));
            foreach (var id in chats.Values) AssertCanonicalUuid(id);
            return (room, chats);
        }
        async Task Select(string room, string chat)
        {
            engine.Dispatch(new() { ["op"] = "select_ensemble_chat", ["chat"] = room, ["conversation"] = chat });
            await Until(engine, "ensemble_chat_loaded", scripts);
        }
        async Task<JsonObject> Report(string name, bool write = false, bool writeChat = false)
        {
            var workingPreset = engine.Workspace.PresetId;
            var db = new PluginLibraryProbe(root, "test.scopes", certificate, workingPreset);
            engine.Dispatch(new() { ["op"] = "plugin_command", ["id"] = "scope-probe",
                ["arguments"] = new JsonObject { ["report"] = name, ["write"] = write, ["writeChat"] = writeChat } });
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            while (true)
            {
                foreach (var item in engine.Poll().OfType<JsonObject>()) Process(engine, item, scripts, timeout.Token);
                if (db.Get(name) is { } value) return JsonValues.ParseObject(value);
                await Task.Delay(8, timeout.Token);
            }
        }

        var first = await Create(castPreset);
        var firstBridge = first.Chats["Bridge"];
        var firstLab = first.Chats["Lab"];
        await Select(first.Room, firstBridge);
        var bridge = await Report("bridge-one", write: true, writeChat: true);
        Assert.AreEqual(first.Room, bridge.GetString("room"));
        Assert.AreEqual(firstBridge, bridge.GetString("child"));
        Assert.AreEqual("", bridge.GetString("c"));
        await Select(first.Room, firstLab);
        var lab = await Report("lab");
        Assert.AreEqual(first.Room, lab.GetString("room"));
        Assert.AreEqual(firstLab, lab.GetString("chat"));
        Assert.AreEqual("room-value", lab.GetString("r"));
        Assert.AreEqual("", lab.GetString("c"));
        CollectionAssert.AreEquivalent(new[] { firstBridge, firstLab }, lab.GetArray("children").Select(item => JsonValues.GetText(item)).ToArray());
        var second = await Create(castPreset);
        var secondBridge = second.Chats["Bridge"];
        Assert.AreNotEqual(firstBridge, secondBridge);
        Assert.AreNotEqual(firstLab, second.Chats["Lab"]);
        await Select(second.Room, secondBridge);
        var isolated = await Report("bridge-two");
        Assert.AreNotEqual(first.Room, isolated.GetString("room"));
        Assert.AreEqual(secondBridge, isolated.GetString("chat"));
        Assert.AreEqual("", isolated.GetString("r"));
        Assert.AreEqual("", isolated.GetString("c"));
        var normal = await Create(regularPreset);
        var regular = await Report("regular", write: true);
        Assert.AreEqual(normal.Room, regular.GetString("room"));
        Assert.AreEqual(normal.Room, regular.GetString("chat"));
        Assert.AreEqual("room-value", regular.GetString("c"));
    }

    [TestMethod]
    public async Task ScopedPluginReadsAndAdvancesTheActiveRoomCalendarThroughHarness()
    {
        var root = NewRoot();
        using var signer = Certificate();
        var archive = Pack(root, "calendar", signer, """
            {"id":"calendar","packageName":"test.calendar","name":"Calendar","apiVersion":2,"entry":"index.js",
             "permissions":["harness.read","harness.write"],"actions":{"handlers":{"advance":"advance"}},
             "stateEntries":[{"key":"calendar","scope":"preset","description":"Calendar settings.","initial":{}}],
             "hooks":{"plugin.command":"minirp://hooks/test.calendar/advance"}}
            """, PluginLibraryProbe.Source + """
            globalThis.handlers = {
              async advance(_, api) {
                const { libraries, queries } = await api.Storage.listLibraries();
                const state = libraries.find(item => item.kind === "state" && item.scope.scope === "preset");
                if (!state || state.title === state.kind || !(await api.Storage.getLibraryAssetURL(state.kind, state.scope)).href)
                    throw new Error("Invalid state discovery");
                if (!queries.some(item => item.kind === "sessions" && item.modes.includes("read") &&
                    item.modes.includes("modify") && item.scopeSchema.properties.view.enum.includes("worldDate")) ||
                    !queries.some(item => item.kind === "sessions" && item.modes.join() === "modify" &&
                    item.scopeSchema.properties.writeOnly.const === true))
                    throw new Error("Missing scoped sessions queries");
                const containers = await api.Storage.listContainers();
                const plugin = containers.find(item => item.kind === "plugin" && Object.keys(item.scope).length === 0);
                if (!plugin || (await api.Storage.getContainerAssetURL(plugin.kind, plugin.scope)).type !== "container" ||
                    !containers.some(item => item.kind === "plugin" && item.scope.scope === "preset") ||
                    containers.some(item => item.kind === "workspace"))
                    throw new Error("Invalid plugin containers");
                for (const attempt of [
                    () => api.Storage.getLibraryAssetURL("state"),
                    () => api.Storage.getLibraryAssetURL("state", "preset"),
                    () => api.Storage.getLibraryAssetURL("sessions", null),
                    () => api.Storage.getContainerAssetURL("plugin", null),
                    () => api.Storage.getContainerAssetURL("plugin", "preset")
                ]) {
                    let rejectedScope = false;
                    try { await attempt(); } catch { rejectedScope = true; }
                    if (!rejectedScope) throw new Error("Accepted an invalid plugin storage scope");
                }
                for (const value of [null, true, 1.5, [], {}]) {
                    for (const [kind, scope] of [
                        ["state", {scope:value}],
                        ["sessions", {view:value}],
                        ["sessions", {view:"rooms", extra:value}],
                        ["sessions", {view:"rooms", offset:value}],
                        ["sessions", {view:"rooms", writeOnly:value, extra:true}],
                        ["knowledge", {context:"room"}]
                    ]) {
                        let rejectedScope = false;
                        try { await api.Storage.getLibraryAssetURL(kind, scope); }
                        catch { rejectedScope = true; }
                        if (!rejectedScope) throw new Error("Accepted malformed library scope " + JSON.stringify(scope));
                    }
                    let rejectedContainer = false;
                    try { await api.Storage.getContainerAssetURL("plugin", {scope:value}); }
                    catch { rejectedContainer = true; }
                    if (!rejectedContainer) throw new Error("Accepted malformed container scope");
                }
                const { mode, date } = await sessionView(api, "worldDate");
                let rejected = false;
                try { await sessionView(api, "worldDate", {}, { mode: "real" }); }
                catch { rejected = true; }
                if (!rejected) throw new Error("A plugin changed a protected field.");
                if (mode !== "plugin" || date !== "2032-02-29") throw new Error("Unexpected date " + date);
                return sessionView(api, "worldDate", {}, { date: "2032-03-01" });
              }
            };
            """);
        var world = new Workspace(root);
        world.UsePreset(world.InitialPreset().Id);
        var config = (JsonObject)world.Config.DeepClone();
        config["date_mode"] = "plugin";
        config["sim_date"] = "2032-02-29";
        world.CommitConfig(config);

        await using var engine = new Engine(root);
        using var scripts = new PluginScripts();
        engine.Dispatch(new() { ["op"] = "plugin_install", ["path"] = archive });
        await Until(engine, "plugin", scripts);
        engine.Dispatch(new() { ["op"] = "select_chat", ["preset"] = world.PresetId });
        var loaded = await Until(engine, "loaded", scripts);
        var room = loaded.GetObject("chat").GetString("id");
        engine.Dispatch(new() { ["op"] = "plugin_command", ["id"] = "calendar" });
        var changed = await Until(engine, "world_changed", scripts);
        Assert.AreEqual("plugin", changed.GetObject("calendar").GetString("mode"));
        Assert.AreEqual("2032-03-01", changed.GetObject("calendar").GetString("date"));
        world.Select(world.PresetId, room);
        Assert.AreEqual("2032-03-01", world.WorldDate);
    }

    [TestMethod]
    public async Task PermissionRevocationSurvivesAnUpdateAndReopen()
    {
        var root = NewRoot();
        using var signer = Certificate();
        const string id = "permission-fixture";
        const string manifest = """
            {"id":"permission-fixture","packageName":"test.permissionfixture","name":"Permission fixture",
             "apiVersion":2,"entry":"index.js","permissions":["http","harness.read"],"network":["https://fixture.invalid"]}
            """;
        var archive = Pack(root, id, signer, manifest, "globalThis.handlers = {};");
        PluginRuntime Open() => new(root, new HostPort(_ => { }), _ => { }, (_, _, _, _, _) => Task.FromResult<JsonNode?>(null));
        try
        {
            await using (var runtime = Open())
            {
                runtime.Load();
                var package = runtime.Install(archive, inspect: false);
                Assert.IsTrue(package.Has("http"));
                runtime.SetPermission(id, "http", false);
                var updated = runtime.Install(archive, inspect: false);
                Assert.IsFalse(updated.Has("http"));
                Assert.IsTrue(updated.Has("harness.read"));
                Assert.IsTrue(updated.Enabled);
                Assert.ThrowsExactly<InvalidOperationException>(() => runtime.SetPermission(id, "picker", true));
                Assert.ThrowsExactly<InvalidOperationException>(() => runtime.SetPermission("base", "http", true));
            }
            await using var reopened = Open();
            reopened.Load();
            JsonNode? Descriptor() => reopened.List().Single(item => item.GetString("id") == id);
            Assert.AreEqual("http", JsonValues.GetText(Descriptor().GetArray("deniedPermissions").Single()));
            reopened.SetPermission(id, "http", true);
            Assert.IsEmpty(Descriptor().GetArray("deniedPermissions"));
        }
        finally { Directory.Delete(root, true); }
    }

    [TestMethod]
    public async Task DisabledPluginRetainsItsPackageAndScopeButRevokesRuntimeAccess()
    {
        var root = NewRoot();
        using var signer = Certificate();
        var archive = PackSkill(root, "switchable", signer,
            "ping(): Promise<string>", "ping", """
            {"id":"switchable","packageName":"test.switchable","name":"Switchable","apiVersion":2,"entry":"index.js",
             "actions":{"handlers":{"ping":"ping"}},
             "settings":[{"key":"preview","type":"boolean","title":"Preview","default":true}],
             "assets":[{"id":"fixture","type":"file","path":"fixture.txt","mimeType":"text/plain"}],
             "skills":[{"name":"Check","description":"Check the test fixture.","access":{"agents":["chat"]}}]}
            """, "globalThis.handlers = { ping() { return 'ok'; } };",
            folder => File.WriteAllText(Path.Combine(folder, "fixture.txt"), "fixture"));
        var preset = WorkspaceIds.New();
        var environment = new JsonObject { ["preset"] = preset };
        const string url = "minirp://assets/test.switchable/fixture";
        PluginRuntime OpenRuntime() => new(root, new HostPort(_ => { }), _ => { },
            (_, _, _, _, _) => Task.FromResult<JsonNode?>(null));

        await using (var runtime = OpenRuntime())
        {
            runtime.Load();
            var installed = runtime.Install(archive, inspect: false, initialScope: PluginScope.Include(preset));
            Assert.IsTrue(runtime.Settings(preset).Any(item => item.GetString("plugin") == installed.Id));
            var queue = new WorkspaceCommandQueue(default);
            var other = WorkspaceIds.New();
            JsonObject Mutation(string target) => new() { ["_plugin"] = installed.Id, ["preset"] = target, ["request"] = WorkspaceIds.New() };
            Assert.ThrowsExactly<UnauthorizedAccessException>(() => runtime.QueueMutation(installed, preset, Mutation(other), queue));
            runtime.SetScope(installed.Id, PluginScope.Global);
            var retained = Mutation(preset);
            var lostOrigin = Mutation(preset);
            var lostTarget = Mutation(other);
            runtime.QueueMutation(installed, preset, retained, queue);
            runtime.QueueMutation(installed, other, lostOrigin, queue);
            runtime.QueueMutation(installed, preset, lostTarget, queue);
            runtime.SetScope(installed.Id, PluginScope.Include(preset));
            runtime.SetScope(installed.Id, PluginScope.Global);
            var fresh = Mutation(other);
            runtime.QueueMutation(installed, preset, fresh, queue);
            queue.Close();
            var processed = 0;
            await queue.Run((request, _) =>
            {
                Assert.ThrowsExactly<UnauthorizedAccessException>(() => runtime.RequireMutation((JsonObject)request.DeepClone()));
                if (request == retained || request == fresh) runtime.RequireMutation(request);
                else Assert.ThrowsExactly<UnauthorizedAccessException>(() => runtime.RequireMutation(request));
                Assert.ThrowsExactly<UnauthorizedAccessException>(() => runtime.RequireMutation(request));
                processed++;
                return Task.CompletedTask;
            });
            Assert.AreEqual(4, processed);
            runtime.SetScope(installed.Id, PluginScope.Include(preset));
            var turn = ExtensionTestFixtures.ActivatedTurn(runtime.Skills("chat", environment), ["minirp://skills/test.switchable/Check"]);
            Assert.IsTrue(turn.Offers("ping"));
            var handle = runtime.OpenHostAsset(url, environment, null).GetString("handle");

            runtime.SetEnabled(installed.Id, false, environment);
            CollectionAssert.AreEqual(File.ReadAllBytes(archive), File.ReadAllBytes(runtime.ExportablePlugin(installed.Id)));
            Assert.IsFalse(runtime.Settings(preset).Any(item => item.GetString("plugin") == installed.Id));
            Assert.IsFalse(runtime.Skills("chat", environment).Any(skill => skill.Name == "minirp://skills/test.switchable/Check"));
            Assert.ThrowsExactly<UnauthorizedAccessException>(() => runtime.OpenHostAsset(url, environment, null));
            await Assert.ThrowsExactlyAsync<IOException>(() => runtime.PullHostAsset(handle, default));
            var inactive = await Assert.ThrowsExactlyAsync<ToolFailure>(() => turn.Invoke("ping", new(), default));
            Assert.AreEqual("skill_inactive", inactive.Code);
            Assert.ThrowsExactly<InvalidOperationException>(() => runtime.SetEnabled("base", false, environment));
        }

        await using var reloaded = OpenRuntime();
        reloaded.Load();
        JsonNode? Descriptor() => reloaded.List().Single(item => item.GetString("id") == "switchable");
        Assert.IsFalse(Descriptor().GetBoolean("enabled"));
        reloaded.SetEnabled("switchable", true, environment);
        Assert.IsTrue(Descriptor().GetBoolean("enabled"));
        Assert.AreEqual(preset, JsonValues.GetText(Descriptor().GetObject("scope").GetArray("presets").Single()));
        reloaded.RequireScope("switchable", preset);
        Assert.ThrowsExactly<UnauthorizedAccessException>(() => reloaded.RequireScope("switchable", WorkspaceIds.New()));
        Assert.HasCount(1, reloaded.Skills("chat", environment).Where(skill => skill.Name == "minirp://skills/test.switchable/Check"));
    }
}
