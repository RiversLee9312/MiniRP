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
public sealed class PluginStateAndScopeTests
{
    [TestMethod]
    public async Task PluginWorkflowOwnsStateNotifiesWatchersAndRefreshesItsCard()
    {
        var root = NewRoot();
        var source = new DirectoryInfo(AppContext.BaseDirectory);
        while (source is not null && !File.Exists(Path.Combine(source.FullName, "MiniRP.slnx"))) source = source.Parent;
        Assert.IsNotNull(source);
        var example = Path.Combine(source.FullName, "examples", "room-status", "plugin");
        Directory.CreateDirectory(root);
        using var signer = Certificate();
        var archive = Path.Combine(root, "room-status.plugin");
        PluginArchive.Pack(example, archive, signer);
        await using var engine = new Engine(root);
        using var scripts = new PluginScripts();
        engine.Dispatch(new() { ["op"] = "configure",
            ["provider"] = new JsonObject { ["url"] = "http://fixture.invalid/v1", ["model"] = "fixture" },
            ["agents"] = new JsonObject { ["title"] = new JsonObject() } });
        engine.Dispatch(new() { ["op"] = "plugin_install", ["path"] = archive });
        await Until(engine, "plugin", scripts);
        engine.Dispatch(new() { ["op"] = "plugin_settings" });
        var icon = (await Until(engine, "plugin_settings", scripts)).GetArray("items")
            .Single(item => item.GetString("key") == "about-status").GetString("icon");
        Assert.AreEqual("minirp://assets/example.minichat.roomstatus/settings-icon", icon);
        engine.Dispatch(new() { ["op"] = "asset_open", ["url"] = icon });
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
        const string key = "_state/room-status/station";
        await Tool("activate_skill", new() { ["name"] = "room-status-status" });
        await Tool("plugin_room-status_status-card", new() { ["id"] = "station" });
        await Tool("db_watch", new() { ["key"] = key });
        await Tool("db_write", new() { ["key"] = key, ["content"] = """{"line":"Forged"}""" });
        var denied = await NextModel(engine, scripts);
        StringAssert.Contains(denied.GetString("body"), "Plugin state is read-only");
        ReplyTool(engine, denied, "plugin_room-status_report", new() { ["line"] = "Gate closed." });
        var traceEvents = new List<JsonObject>();
        var notified = await NextModel(engine, scripts, item =>
        {
            if (item.GetString("name") == "plugin_room-status_report") traceEvents.Add(item);
        });
        var started = traceEvents.Single(item => item.GetString("kind") == "tool_start");
        var ended = traceEvents.Single(item => item.GetString("kind") == "tool_end");
        Assert.AreEqual("Report station status", started.GetString("tool_title"));
        Assert.AreEqual("Station status", ended.GetString("skill_title"));
        Assert.AreEqual("Gate closed.", started.GetObject("tool_arguments_ui").GetObject("state").GetObject("data").GetString("line"));
        Assert.AreEqual("Gate closed.", ended.GetObject("tool_result_ui").GetObject("state").GetObject("data").GetObject("value").GetString("line"));
        var history = JsonValues.ParseObject(notified.GetString("body")).GetArray("messages");
        Assert.IsTrue(history.Any(message => message.GetString("role") == "system" &&
            message.GetString("content").Contains($"Watched DB entry {key} changed to revision 1", StringComparison.Ordinal)));
        ReplyTool(engine, notified, "db_read", new() { ["key"] = key });
        var read = await NextModel(engine, scripts);
        StringAssert.Contains(read.GetString("body"), "Gate closed.");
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
        ReplyTool(engine, env, "activate_skill", new() { ["name"] = "room-status-notifications" });
        ReplyTool(engine, await NextModel(engine, scripts), "plugin_room-status_notify_status",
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
            .Single(item => item.GetString("tool") == "plugin_room-status_report");
        Assert.IsFalse(saved.ContainsKey("tool_result_ui"));
        Assert.IsTrue(saved.ContainsKey("_tool_result_presentation"));
        engine.Dispatch(new() { ["op"] = "select_chat", ["preset"] = engine.Workspace.PresetId, ["id"] = engine.Workspace.ChatId });
        var loaded = await Until(engine, "loaded", scripts);
        var blocks = loaded.GetObject("chat").GetArray("blocks").OfType<JsonObject>().ToArray();
        var restored = blocks.Single(item => item.GetString("tool") == "plugin_room-status_report");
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
             "permissions":["db","harness.read"],"actions":{"handlers":{"run":"run"}},
             "hooks":{"plugin.command":"minirp://actions/test.scopes/hooks/run"}}
            """, """
            globalThis.handlers = {
              async run(event, api) {
                if (event.write) await api.db.put({scope:"room",key:"value",content:"room-value"});
                const room = await api.db.get({scope:"room",key:"value"});
                const chat = await api.db.get({scope:"chat",key:"value"});
                if (event.writeChat) await api.db.put({scope:"chat",key:"value",content:"chat-value"});
                const parent = await api.harness.readRoom();
                const child = await api.harness.readChat();
                await api.db.put({scope:"preset",key:event.report,content:JSON.stringify({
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
            var file = Path.Combine(root, "plugins", "data", "test.scopes." + certificate.GetCertHashString(HashAlgorithmName.SHA256),
                "preset", workingPreset + ".sqlite");
            engine.Dispatch(new() { ["op"] = "plugin_command", ["id"] = "scope-probe",
                ["arguments"] = new JsonObject { ["report"] = name, ["write"] = write, ["writeChat"] = writeChat } });
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            while (true)
            {
                foreach (var item in engine.Poll().OfType<JsonObject>()) Process(engine, item, scripts, timeout.Token);
                if (File.Exists(file))
                {
                    using var db = new MemoryDb(file);
                    if (db.Get(name) is { } value) return JsonValues.ParseObject(value);
                }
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
             "hooks":{"plugin.command":"minirp://actions/test.calendar/hooks/advance"}}
            """, """
            globalThis.handlers = {
              async advance(_, api) {
                const { mode, date } = await api.harness.getWorldDate();
                if (mode !== "plugin" || date !== "2032-02-29") throw new Error("Unexpected date " + date);
                return api.harness.setWorldDate({ date: "2032-03-01" });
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
    public async Task DisabledPluginRetainsItsPackageAndScopeButRevokesRuntimeAccess()
    {
        var root = NewRoot();
        using var signer = Certificate();
        var archive = Pack(root, "switchable", signer, """
            {"id":"switchable","packageName":"test.switchable","name":"Switchable","apiVersion":2,"entry":"index.js",
             "actions":{"handlers":{"ping":"ping"}},
             "settings":[{"key":"preview","type":"boolean","title":"Preview","default":true}],
             "assets":[{"id":"fixture","type":"file","path":"fixture.txt","mimeType":"text/plain"}],
             "skills":[{"name":"check","description":"Check the test fixture.","agents":["chat"],"tools":[
                 {"name":"ping","description":"Ping the fixture.","parameters":{"type":"object"},
                  "handler":"minirp://actions/test.switchable/hooks/ping"}]}]}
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
            var turn = new AgentSkill.Turn(runtime.Skills("chat", environment), ["switchable-check"]);
            Assert.IsTrue(turn.Offers("plugin_switchable_ping"));
            var handle = runtime.OpenHostAsset(url, environment, null).GetString("handle");

            runtime.SetEnabled(installed.Id, false, environment);
            CollectionAssert.AreEqual(File.ReadAllBytes(archive), File.ReadAllBytes(runtime.ExportablePlugin(installed.Id)));
            Assert.IsFalse(runtime.Settings(preset).Any(item => item.GetString("plugin") == installed.Id));
            Assert.IsFalse(runtime.Skills("chat", environment).Any(skill => skill.Name == "switchable-check"));
            Assert.ThrowsExactly<UnauthorizedAccessException>(() => runtime.OpenHostAsset(url, environment, null));
            await Assert.ThrowsExactlyAsync<IOException>(() => runtime.PullHostAsset(handle, default));
            await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => turn.Invoke("plugin_switchable_ping", new(), default));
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
        Assert.HasCount(1, reloaded.Skills("chat", environment).Where(skill => skill.Name == "switchable-check"));
    }
}
