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
public sealed class RoomAgentLifecycleTests
{
    [TestMethod]
    public async Task EnsembleChatAndAgentMailSurviveRoomCloseBeforeTheReceiverFinishes()
    {
        var root = NewRoot();
        var preset = WriteEnsemblePreset(root);
        await using var engine = new Engine(root, seedDefaultPreset: false);
        using var scripts = new PluginScripts();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(35));
        var events = new List<JsonObject>();
        Configure(engine);

        async Task<JsonObject> Next(string kind, Func<JsonObject, bool>? matches = null)
        {
            while (true)
            {
                foreach (var item in engine.Poll().OfType<JsonObject>())
                {
                    var type = item.GetString("kind");
                    if (type is "loaded" or "home" or "ensemble_message" or "ensemble_chat_loaded" or "tool_end" or "cancel_io" ||
                        type == "http_request" && !Offers(item, "roomProgress")) events.Add(item);
                    else Process(engine, item, scripts, timeout.Token);
                }
                var index = events.FindIndex(item => item.GetString("kind") == kind && (matches is null || matches(item)));
                if (index >= 0)
                {
                    var result = events[index];
                    events.RemoveAt(index);
                    return result;
                }
                await Task.Delay(8, timeout.Token);
            }
        }

        Task<JsonObject> Model(string character, string marker) => Next("http_request", request =>
            request.GetString("body").Contains("Your character is " + character + ".", StringComparison.Ordinal) &&
            request.GetString("body").Contains(marker, StringComparison.Ordinal));
        static string[] MailIds(JsonObject request) => JsonValues.ParseObject(request.GetString("body")).GetArray("messages")
            .Select(message => message.GetString("content"))
            .Where(text => text.StartsWith("Message delivered from a chat you belong to.", StringComparison.Ordinal) ||
                text.StartsWith("Direct message from a room agent.", StringComparison.Ordinal))
            .Select(text => JsonValues.ParseObject(text[(text.IndexOf('\n') + 1)..]).GetString("id")).ToArray();

        engine.Dispatch(new() { ["op"] = "select_chat", ["preset"] = preset });
        var loaded = await Next("loaded");
        var room = loaded.GetObject("chat").GetString("id");
        string Chat(string name) => loaded.GetArray("ensemble_chats").Single(chat => chat.GetString("name") == name).GetString("id");
        void Post(string chat, string text) => engine.Dispatch(new()
            { ["op"] = "message", ["chat"] = room, ["conversation"] = chat, ["text"] = text });
        var bridge = Chat("Bridge");
        var lab = Chat("Lab");
        const string first = "Initial crew report.";
        Post(bridge, first);
        var ada = await Model("Ada", first);
        var bryn = await Model("Bryn", first);

        var ids = new List<string>();
        for (var repeat = 0; repeat < 2; repeat++)
        {
            ReplyTool(engine, ada, "sendMessage", new() { ["to"] = "bryn", ["text"] = "Identical direct report." });
            var receipt = await Next("tool_end", item => item.GetString("name") == "sendMessage");
            var result = JsonValues.ParseObject(receipt.GetString("text"));
            Assert.IsTrue(result.GetBoolean("accepted"));
            ids.Add(result.GetString("id"));
            ada = await Model("Ada", first);
        }
        Assert.AreNotEqual(ids[0], ids[1]);

        var posts = new[] { "Ada sent a group report.", "Lab burst 1.", "Lab burst 2.", "Lab burst 3.", "Lab burst 4." };
        ReplyTool(engine, ada, "chatSend", new() { ["chat"] = bridge, ["text"] = posts[0] });
        foreach (var text in posts.Skip(1)) Post(lab, text);
        engine.Dispatch(new() { ["op"] = "select_ensemble_chat", ["chat"] = room, ["conversation"] = lab });
        await Next("ensemble_chat_loaded", item => item.GetString("conversation") == lab);
        foreach (var text in posts)
            ids.Add((await Next("ensemble_message", item => item.GetObject("item").GetString("content") == text)).GetObject("item").GetString("id"));

        Reply(engine, await Model("Ada", first), "");
        Reply(engine, bryn, "");
        bryn = await Model("Bryn", posts[^1]);
        CollectionAssert.AreEquivalent(ids.ToArray(), MailIds(bryn).Where(ids.Contains).ToArray());

        engine.Dispatch(new() { ["op"] = "home", ["preset"] = preset });
        await Next("home");
        await Next("cancel_io", item => item.GetString("id") == bryn.GetString("id"));
        var keys = ids.Select(id => id.StartsWith("agent-", StringComparison.Ordinal) ? id : "room-" + id).ToArray();
        var saved = new Workspace(root, seedDefaultPreset: false);
        saved.Select(preset, room);
        using (var db = MemoryDb.ReadOnly(SessionFiles.Ensemble(saved.ChatRoot, "bryn", "chat")))
            foreach (var key in keys) Assert.IsNotNull(db.Get(SessionNotifications.NotificationPrefix + key));

        engine.Dispatch(new() { ["op"] = "select_chat", ["preset"] = preset, ["id"] = room });
        await Next("loaded");
        var retried = await Model("Bryn", posts[^1]);
        CollectionAssert.AreEquivalent(ids.ToArray(), MailIds(retried).Where(ids.Contains).ToArray());
        Reply(engine, retried, "");
        var session = engine.LoadedCharacterSession("bryn", "chat")!;
        while (keys.Any(key => session.Db.Get("_inbox/" + key) is null)) await Task.Delay(8, timeout.Token);

        engine.Dispatch(new() { ["op"] = "home", ["preset"] = preset });
        await Next("home");

        // Simulate a host stopping after the chat transcript was saved and before it published to the recipients.
        saved.Select(preset, room);
        const string storedOnly = "Persisted report awaiting fanout.";
        var storedId = new EnsembleConversation(saved).Post(lab, "", "user", storedOnly).GetString("id");
        ids.Add(storedId);

        engine.Dispatch(new() { ["op"] = "select_chat", ["preset"] = preset, ["id"] = room });
        await Next("loaded");
        var recovered = await Model("Bryn", storedOnly);
        CollectionAssert.AreEquivalent(ids.ToArray(), MailIds(recovered).Where(ids.Contains).ToArray());
        Reply(engine, recovered, "");
        session = engine.LoadedCharacterSession("bryn", "chat")!;
        while (session.Db.Get("_inbox/room-" + storedId) is null) await Task.Delay(8, timeout.Token);

        engine.Dispatch(new() { ["op"] = "home", ["preset"] = preset });
        await Next("home");
        engine.Dispatch(new() { ["op"] = "select_chat", ["preset"] = preset, ["id"] = room });
        await Next("loaded");
        session = engine.LoadedCharacterSession("bryn", "chat")!;
        Assert.IsFalse(session.PendingSteers().Any());
        Post(lab, "Verify the retained context.");
        var check = await Model("Bryn", "Verify the retained context.");
        CollectionAssert.AreEquivalent(ids.ToArray(), MailIds(check).Where(ids.Contains).ToArray());
        Reply(engine, check, "");
    }

    [TestMethod]
    public void EnsembleLifecycleRestoresPreviousStateWhenSavingFails()
    {
        var root = NewRoot();
        var preset = WriteEnsemblePreset(root);
        var workspace = new Workspace(root);
        workspace.Select(preset, null);
        var room = new EnsembleConversation(workspace);
        var path = Path.Combine(root, "conversations", preset, workspace.ChatId + ".library");
        Directory.CreateDirectory(path);
        lock (room.SyncRoot)
        {
            try
            {
                room.SaveLifecycle("bryn", new() { ["state"] = "stopping" });
                Assert.Fail("The room file could not replace a directory.");
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
            Assert.AreEqual("enabled", room.CharacterState("bryn"));
            Directory.Delete(path);
            room.SaveLifecycle("bryn", new() { ["state"] = "stopping" });
            Assert.AreEqual("stopping", room.CharacterState("bryn"));
        }
    }

    [TestMethod]
    public async Task EnsembleEnvAgentSteersStopAndWaitsForBothLifecycleConfirmations()
    {
        var root = NewRoot();
        var preset = WriteEnsemblePreset(root);
        await using var engine = new Engine(root);
        using var scripts = new PluginScripts();
        Configure(engine);
        engine.Dispatch(new() { ["op"] = "select_chat", ["preset"] = preset });
        var loaded = await Until(engine, "loaded", scripts);
        var room = loaded.GetObject("chat").GetString("id");
        var scene = loaded.GetArray("ensemble_chats").Single(item => item.GetString("name") == "Lab").GetString("id");
        engine.Workspace.Chat["name"] = "Station fixture";
        engine.Dispatch(new() { ["op"] = "message", ["chat"] = room, ["conversation"] = scene, ["text"] = "Wait for the lab crew." });
        var pending = await NextModel(engine, scripts);
        StringAssert.Contains(pending.GetString("body"), "Your character is Bryn");

        const string queuedMessage = "Also file the lab report.";
        const string pausedMessage = "A note while the lab is paused.";
        const string enabledMessage = "The night shift can resume.";
        async Task Post(string text, string request)
        {
            engine.Dispatch(new() { ["op"] = "message", ["chat"] = room, ["conversation"] = scene,
                ["request"] = request, ["text"] = text });
            await Until(engine, "message_accepted", scripts);
        }
        string State()
        {
            lock (engine.Workspace.RoomGate) return engine.Workspace.Chat.GetObject("ensemble")
                .GetObject("character_lifecycle").GetObject("bryn").GetString("state", "enabled");
        }
        async Task WaitState(string expected)
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            while (State() != expected)
            {
                foreach (var item in engine.Poll().OfType<JsonObject>())
                    Process(engine, item, scripts, timeout.Token);
                await Task.Delay(10, timeout.Token);
            }
        }
        async Task<JsonObject> Request(string tool, string confirmationTool, string expectedState, string custom = "")
        {
            engine.Dispatch(new() { ["op"] = "message", ["chat"] = room, ["agent"] = "env", ["text"] = "Adjust Bryn's participation." });
            var env = await NextModel(engine, scripts);
            Assert.IsTrue(Offers(env, tool));
            var arguments = new JsonObject { ["participant"] = "bryn" };
            if (custom.Length > 0) arguments["message"] = custom;
            ReplyTool(engine, env, tool, arguments);
            var requests = await NextModels(engine, scripts, 2);
            var character = requests.Single(request => Offers(request, confirmationTool));
            var followUp = requests.Single(request => request != character);
            var toolMessage = JsonValues.ParseObject(followUp.GetString("body")).GetArray("messages").Last();
            var receipt = JsonValues.ParseObject(toolMessage.GetString("content"));
            Assert.IsTrue(receipt.GetBoolean("accepted"));
            Assert.AreEqual(expectedState, receipt.GetString("lifecycle"));
            Reply(engine, followUp, "Lifecycle change requested.");
            await Until(engine, "completed", scripts);
            Assert.AreEqual(expectedState, State());
            return character;
        }
        async Task Reject(string tool, string current)
        {
            engine.Dispatch(new() { ["op"] = "message", ["chat"] = room, ["agent"] = "env", ["text"] = "Try the lifecycle change again." });
            var env = await NextModel(engine, scripts);
            ReplyTool(engine, env, tool, new() { ["participant"] = "bryn" });
            var followUp = await NextModel(engine, scripts);
            var result = JsonValues.ParseObject(followUp.GetString("body")).GetArray("messages").Last().GetString("content");
            StringAssert.Contains(result, "The character is " + current);
            Reply(engine, followUp, "The request was rejected.");
            await Until(engine, "completed", scripts);
            Assert.AreEqual(current, State());
        }
        await Post(queuedMessage, "queue-before-stop");
        var stop = await Request("disableChatAgent", "confirmChatAgentStopped", "stopping");
        var messages = JsonValues.ParseObject(stop.GetString("body")).GetArray("messages");
        var notice = messages.Single(message => message.GetString("role") == "system" &&
            message.GetString("content").Contains("Pending replies:", StringComparison.Ordinal));
        StringAssert.Contains(notice.GetString("content"), "Wait for the lab crew.");
        StringAssert.Contains(notice.GetString("content"), queuedMessage);
        await Reject("enableChatAgent", "stopping");
        await Reject("disableChatAgent", "stopping");
        ReplyTool(engine, stop, "chatSend", new() { ["chat"] = scene, ["text"] = "I finished the lab report before stopping." });
        ReplyTool(engine, await NextModel(engine, scripts), "confirmChatAgentStopped", new());
        await WaitState("disabled");
        await Post(pausedMessage, "post-while-disabled");

        engine.Dispatch(new() { ["op"] = "home", ["preset"] = preset });
        await Until(engine, "home", scripts);
        engine.Dispatch(new() { ["op"] = "select_chat", ["preset"] = preset, ["id"] = room });
        await Until(engine, "loaded", scripts);
        Assert.AreEqual("disabled", State());
        await Reject("disableChatAgent", "disabled");
        await Request("enableChatAgent", "confirmChatAgentEnabled", "starting", "Cancelled request");
        engine.Dispatch(new() { ["op"] = "cancel", ["agent"] = "chat" });
        await WaitState("disabled");
        var enable = await Request("enableChatAgent", "confirmChatAgentEnabled", "starting", enabledMessage);
        StringAssert.Contains(enable.GetString("body"), "You have no queued replies.");
        Assert.IsFalse(enable.GetString("body").Contains(enabledMessage, StringComparison.Ordinal));
        Assert.IsFalse(Offers(enable, "chatSend"));
        await Reject("enableChatAgent", "starting");
        ReplyTool(engine, enable, "confirmChatAgentEnabled", new());
        await WaitState("enabled");
        var enabled = await NextModel(engine, scripts);
        StringAssert.Contains(enabled.GetString("body"), enabledMessage);
        Reply(engine, enabled, "");
        await Reject("enableChatAgent", "enabled");
        engine.Dispatch(new() { ["op"] = "message", ["chat"] = room, ["conversation"] = scene, ["text"] = "The lab has reopened." });
        var resumed = await NextModel(engine, scripts);
        StringAssert.Contains(resumed.GetString("body"), "Your character is Bryn");
        StringAssert.Contains(resumed.GetString("body"), "The lab has reopened.");
        StringAssert.Contains(resumed.GetString("body"), enabledMessage);
        Assert.IsFalse(resumed.GetString("body").Contains(pausedMessage, StringComparison.Ordinal));
        Assert.IsFalse(Offers(resumed, "confirmChatAgentStopped") || Offers(resumed, "confirmChatAgentEnabled"));
        Reply(engine, resumed, "Ready.");
        await Request("disableChatAgent", "confirmChatAgentStopped", "stopping");
        engine.Dispatch(new() { ["op"] = "cancel", ["agent"] = "chat" });
        await WaitState("enabled");
        var retriedStop = await Request("disableChatAgent", "confirmChatAgentStopped", "stopping");
        ReplyTool(engine, retriedStop, "confirmChatAgentStopped", new());
        await WaitState("disabled");
    }

    [TestMethod]
    [DataRow("confirmed")]
    [DataRow("failed")]
    [DataRow("cancelled")]
    [DataRow("paused")]
    [DataRow("model-removed")]
    public async Task EnvAgentCanAwaitACharacterLifecycleRequest(string outcome)
    {
        var path = Directory.CreateTempSubdirectory();
        try
        {
            var preset = WriteEnsemblePreset(path.FullName);
            await using var engine = new Engine(path.FullName, seedDefaultPreset: false);
            using var scripts = new PluginScripts();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            var requests = new Queue<JsonObject>();
            Configure(engine);
            engine.Dispatch(new() { ["op"] = "select_chat", ["preset"] = preset });
            var loaded = await Until(engine, "loaded", scripts);
            var room = loaded.GetObject("chat").GetString("id");

            async Task<JsonObject> NextRequest(Func<JsonObject, bool>? predicate = null)
            {
                while (true)
                {
                    var buffered = requests.FirstOrDefault(request => predicate?.Invoke(request) != false);
                    if (buffered is not null)
                    {
                        for (var remaining = requests.Count; remaining > 0; remaining--)
                        {
                            var request = requests.Dequeue();
                            if (!ReferenceEquals(request, buffered)) requests.Enqueue(request);
                        }
                        return buffered;
                    }
                    foreach (var item in engine.Poll().OfType<JsonObject>())
                    {
                        var kind = item.GetString("kind");
                        if (kind == "http_request") requests.Enqueue(item);
                        else if (outcome != "failed" || kind != "error" || item.GetString("participant") != "bryn")
                            Process(engine, item, scripts, timeout.Token);
                    }
                    await Task.Delay(8, timeout.Token);
                }
            }
            void Pause(bool paused) => engine.Dispatch(new()
            {
                ["op"] = "set_room_paused", ["chat"] = room, ["preset"] = preset, ["paused"] = paused
            });
            string State()
            {
                lock (engine.Workspace.RoomGate)
                    return engine.Workspace.Chat.GetObject("ensemble").GetObject("character_lifecycle")
                        .GetObject("bryn").GetString("state", "enabled");
            }
            void Request(string text) => engine.Dispatch(new()
            {
                ["op"] = "message", ["agent"] = "env", ["chat"] = room, ["preset"] = preset, ["text"] = text
            });
            static string ToolResult(JsonObject modelRequest) => JsonValues.ParseObject(modelRequest.GetString("body")).GetArray("messages")
                .Last(message => message.GetString("role") == "tool").GetString("content");

            Request("Disable Bryn and wait for confirmation.");
            var parent = await NextRequest();
            ReplyTool(engine, parent, "disableChatAgent", new() { ["participant"] = "bryn" });
            parent = await NextRequest(request => Offers(request, "waitLifecycle"));
            var queued = JsonValues.ParseObject(ToolResult(parent));
            Assert.IsTrue(WorkspaceIds.IsValid(queued.GetString("request")));
            Assert.AreEqual("pending", queued.GetString("status"));
            ReplyTool(engine, parent, "waitLifecycle", new() { ["request"] = queued.GetString("request") });
            var child = await NextRequest(request => Offers(request, "confirmChatAgentStopped"));
            Assert.AreEqual("stopping", State());
            switch (outcome)
            {
                case "failed": Reply(engine, child, "I cannot confirm."); break;
                case "cancelled": engine.Dispatch(new() { ["op"] = "cancel", ["agent"] = "chat" }); break;
                case "paused": Pause(true); break;
                case "model-removed":
                    engine.Dispatch(new() { ["op"] = "configure",
                        ["provider"] = new JsonObject { ["url"] = WebUrl.Parse("http://fixture.invalid/v1")!.ToJson(), ["model"] = "fixture" },
                        ["agents"] = new JsonObject { ["chat"] = new JsonObject() } });
                    break;
                default: ReplyTool(engine, child, "confirmChatAgentStopped", new()); break;
            }
            parent = await NextRequest(request => Offers(request, "waitLifecycle"));
            var result = JsonValues.ParseObject(ToolResult(parent));
            Assert.AreEqual(queued.GetString("request"), result.GetString("request"));
            if (outcome is "failed" or "cancelled")
            {
                Assert.AreEqual(outcome, result.GetString("status"));
                if (outcome == "failed") StringAssert.Contains(result.GetString("error"), "did not confirm");
                Assert.AreEqual("enabled", State());
                Reply(engine, parent, "The character remains enabled.");
                return;
            }
            var deferred = outcome is "paused" or "model-removed";
            Assert.AreEqual(deferred ? "deferred" : "completed", result.GetString("status"));
            Assert.AreEqual(deferred ? "stopping" : "disabled", result.GetString("lifecycle"));
            Reply(engine, parent, "The request was handled.");
            if (deferred)
            {
                Assert.AreEqual("stopping", State());
                if (outcome == "paused") Pause(false);
                else Configure(engine);
                ReplyTool(engine, child, "confirmChatAgentStopped", new());
                while (State() != "disabled")
                {
                    foreach (var item in engine.Poll().OfType<JsonObject>())
                        Process(engine, item, scripts, timeout.Token);
                    await Task.Delay(8, timeout.Token);
                }
                return;
            }
            Assert.AreEqual("disabled", State());
            Request("Enable Bryn and wait for confirmation.");
            parent = await NextRequest();
            ReplyTool(engine, parent, "enableChatAgent", new() { ["participant"] = "bryn" });
            parent = await NextRequest(request => Offers(request, "waitLifecycle"));
            queued = JsonValues.ParseObject(ToolResult(parent));
            ReplyTool(engine, parent, CodeMode.Name, new() { ["code"] =
                "for await (const state of (await api.Skills.open('EnsembleManagement')).watchLifecycle({request:" +
                JsonValues.Serialize(queued["request"]) + "})) { if(state.status === 'completed') return state; }" });
            child = await NextRequest(request => Offers(request, "confirmChatAgentEnabled"));
            ReplyTool(engine, child, "confirmChatAgentEnabled", new());
            parent = await NextRequest(request => Offers(request, "waitLifecycle"));
            Assert.AreEqual("enabled", JsonValues.ParseObject(ToolResult(parent)).GetString("lifecycle"));
            Assert.AreEqual("enabled", State());
            Reply(engine, parent, "The character is enabled.");
        }
        finally { path.Delete(recursive: true); }
    }

    [TestMethod]
    public async Task PresetAgentCanSetAndExportACharacterAvatarFromAnAttachment()
    {
        var root = NewRoot();
        var preset = WriteEnsemblePreset(root);
        var image = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+a1ioAAAAASUVORK5CYII=");
        var input = WorkspaceIds.New();
        Directory.CreateDirectory(Path.Combine(root, "attachments"));
        File.WriteAllBytes(Path.Combine(root, "attachments", input), image);
        await using var engine = new Engine(root, seedDefaultPreset: false);
        Configure(engine);
        engine.Dispatch(new() { ["op"] = "open_preset", ["preset"] = preset });
        await Until(engine, "preset_opened");
        using var scripts = new PluginScripts();
        engine.Dispatch(new()
        {
            ["op"] = "message", ["agent"] = "preset", ["preset"] = preset, ["text"] = "Set Ada's avatar.",
            ["attachments"] = new JsonArray(new JsonObject { ["id"] = input, ["name"] = "ada.png", ["mime"] = "image/png" }),
        });
        var turn = await Until(engine, "http_request");
        Assert.IsTrue(HasSkill(turn, "PresetEditing") && !Offers(turn, "set_character_avatar"));
        ReplyTool(engine, turn, "exec", PresetScript.Edit("doc.appearance = {character_avatars:{ada:input.url}};",
            new() { ["url"] = AssetUrlValue.Write(MessageAttachments.AssetPrefix + input) }));
        Reply(engine, await NextModel(engine, scripts), "Avatar saved.");
        var saved = await Until(engine, "preset_config");
        var config = saved.GetObject("config");
        var avatar = PresetAvatars.Entries(config).GetObject("ada");
        Assert.AreNotEqual(input, avatar.GetString("id"));
        var url = MessageAttachments.AssetUrl(avatar);
        engine.Dispatch(new() { ["op"] = "preset_avatar_open", ["preset"] = preset, ["participant"] = "bryn", ["url"] = AssetUrlValue.Write(url) });
        await Until(engine, "error");
        engine.Dispatch(new() { ["op"] = "preset_avatar_open", ["preset"] = preset, ["participant"] = "ada", ["url"] = AssetUrlValue.Write(url) });
        var opened = (await Until(engine, "asset_result")).GetObject("result");
        Assert.AreEqual("image/png", opened.GetString("mimeType"));
        engine.Dispatch(new() { ["op"] = "asset_pull", ["handle"] = opened.GetString("handle") });
        var chunk = (await Until(engine, "asset_result")).GetObject("result");
        CollectionAssert.AreEqual(image, engine.Port.TakeBinary(chunk.GetString("transfer")));
        engine.Dispatch(new() { ["op"] = "asset_close", ["handle"] = opened.GetString("handle") });
        await Until(engine, "asset_result");
        var exported = Path.Combine(root, "fixture-avatar.preset");
        engine.Dispatch(new() { ["op"] = "archive_export", ["type"] = "preset", ["preset"] = preset, ["path"] = exported });
        await Until(engine, "archive_exported");
        using (var archive = System.IO.Compression.ZipFile.OpenRead(exported))
        {
            Assert.IsNotNull(archive.GetEntry("attachments/" + avatar.GetString("id")));
            Assert.IsNull(archive.GetEntry("attachments/" + input));
        }
        var target = new Workspace(NewRoot(), seedDefaultPreset: false);
        var port = new HostPort(_ => { });
        await using var runtime = new PluginRuntime(target.Root, port, _ => { },
            (_, _, _, _, _) => throw new InvalidOperationException());
        runtime.Load();
        var importer = new WorkspaceTransfer(target, runtime);
        Assert.AreEqual(preset, await importer.Import("preset", exported, default));
        target.UsePreset(preset);
        var imported = PresetAvatars.Open(target, runtime, preset, "ada", url);
        Assert.AreEqual("image/png", imported.GetString("mimeType"));
        var payload = await runtime.PullHostAsset(imported.GetString("handle"), default);
        CollectionAssert.AreEqual(image, port.TakeBinary(payload.GetString("transfer")));
        await runtime.CloseHostAsset(imported.GetString("handle"));
        using (var archive = System.IO.Compression.ZipFile.Open(exported, System.IO.Compression.ZipArchiveMode.Update))
        {
            using var unrelated = archive.CreateEntry("attachments/" + WorkspaceIds.New()).Open();
            unrelated.Write(image);
        }
        await Assert.ThrowsExactlyAsync<InvalidDataException>(() => importer.Import("preset", exported, default));
    }
}
