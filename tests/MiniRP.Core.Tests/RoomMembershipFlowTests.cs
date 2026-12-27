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
public sealed class RoomMembershipFlowTests
{
    [TestMethod]
    public void QuickReplyDoesNotActivateAnotherWebTabRoomOrScene()
    {
        var input = new JsonObject
        {
            ["op"] = "message", ["_web_client"] = "other", ["chat"] = WorkspaceIds.New(),
            ["conversation"] = WorkspaceIds.New(), ["preset"] = WorkspaceIds.New(), ["quick_reply"] = true
        };
        var quick = new EngineCommand(input);
        Assert.IsFalse(quick.ClaimsWebClient);
        Assert.AreEqual(EngineCommand.Lane.Workspace, quick.DispatchLane(false));
        input.Remove("quick_reply");
        Assert.IsTrue(new EngineCommand(input).ClaimsWebClient);
    }

    [TestMethod]
    [DataRow("user")]
    [DataRow("system")]
    public async Task PrivateGroupChatsUseTheSameDeliveryAndOnlyTheirMembersSeeTheConversation(string role)
    {
        var root = NewRoot();
        var preset = WriteEnsemblePreset(root);
        var presetPath = Path.Combine(root, "presets", preset + ".json");
        var config = JsonValues.ParseObject(File.ReadAllText(presetPath));
        config.GetObject("ensemble")["private_chat_group"] = new JsonObject
            { ["name"] = "Secure channel", ["prompt"] = "Send notes on the crew's encrypted radios." };
        config.GetObject("ensemble")["player"] = new JsonObject { ["id"] = "navigator", ["name"] = "Navigator" };
        AtomicFile.Write(presetPath, JsonValues.Serialize(config));
        await using var engine = new Engine(root, seedDefaultPreset: false);
        using var scripts = new PluginScripts();
        engine.Dispatch(new() { ["op"] = "configure",
            ["provider"] = new JsonObject { ["url"] = WebUrl.Parse("http://fixture.invalid/v1")!.ToJson(), ["model"] = "fixture" },
            ["agents"] = new JsonObject { ["title"] = new JsonObject() } });
        engine.Dispatch(new() { ["op"] = "select_chat", ["preset"] = preset });
        var loaded = await Until(engine, "loaded", scripts);
        var room = loaded.GetObject("chat").GetString("id");
        var publicChat = loaded.GetArray("ensemble_chats").Single(scene => scene.GetString("name") == "Bridge").GetString("id");
        var otherChat = loaded.GetArray("ensemble_chats").Single(scene => scene.GetString("name") == "Lab").GetString("id");

        async Task<JsonObject> OpenDirect()
        {
            var id = loaded.GetArray("ensemble_chats").Single(scene => scene.GetString("private_participant") == "ada").GetString("id");
            engine.Dispatch(new() { ["op"] = "select_ensemble_chat", ["preset"] = preset, ["chat"] = room, ["conversation"] = id });
            return await Until(engine, "ensemble_chat_loaded", scripts);
        }
        var first = await OpenDirect();
        var direct = first.GetString("conversation");
        AssertCanonicalUuid(direct);
        Assert.IsFalse(loaded.GetArray("ensemble_chats").Single(scene => scene.GetString("id") == direct)
            .GetBoolean("bubble_eligible"));
        Assert.AreEqual("ada", first.GetString("private_participant"));
        Assert.AreEqual("Secure channel", loaded.GetArray("ensemble_groups")
            .Single(group => group.GetString("id") == EnsembleConversation.PrivateGroup).GetString("name"));
        Assert.AreEqual(direct, (await OpenDirect()).GetString("conversation"));
        Assert.AreNotEqual(publicChat, direct);

        var file = WorkspaceIds.New();
        Directory.CreateDirectory(Path.Combine(root, "attachments"));
        File.WriteAllText(Path.Combine(root, "attachments", file), "A new diagnostic note.");
        void Send(string text) => engine.Dispatch(new()
        {
            ["op"] = "message", ["preset"] = preset, ["chat"] = room, ["conversation"] = direct, ["text"] = text, ["role"] = role,
            ["attachments"] = new JsonArray(new JsonObject { ["id"] = file, ["name"] = "diagnostic.txt", ["mime"] = "text/plain" })
        });
        engine.Dispatch(new() { ["op"] = "set_room_paused", ["preset"] = preset, ["chat"] = room, ["paused"] = true });
        await Until(engine, "room_pause", scripts, match: item => item.GetBoolean("paused"));
        Send("Blocked attachment");
        StringAssert.Contains((await Until(engine, "error", scripts)).GetString("message"), "Resume the room");
        engine.Dispatch(new() { ["op"] = "system_message", ["preset"] = preset, ["chat"] = room,
            ["conversation"] = direct, ["text"] = "Blocked system message" });
        StringAssert.Contains((await Until(engine, "error", scripts)).GetString("message"), "Resume the room");
        engine.Dispatch(new() { ["op"] = "set_room_paused", ["preset"] = preset, ["chat"] = room, ["paused"] = false });
        await Until(engine, "room_pause", scripts, match: item => !item.GetBoolean("paused"));
        const string privateMessage = "Fixture private question.";
        Send(privateMessage);
        var request = await NextModel(engine, scripts);
        var body = request.GetString("body");
        StringAssert.Contains(body, "Your character is Ada.");
        StringAssert.Contains(body, privateMessage);
        StringAssert.Contains(body, "out_of_character");
        StringAssert.Contains(body, MessageAttachments.AssetPrefix + file);
        StringAssert.Contains(body, "Message delivered from a chat you belong to.");
        StringAssert.Contains(body, "Send notes on the crew's encrypted radios.");
        StringAssert.Contains(body, "navigator");
        var invalidId = request;
        foreach (var invalid in new[] { "Bridge", direct[..^1], direct.ToUpperInvariant() })
        {
            ReplyTool(engine, invalidId, "chatSend", new() { ["chat"] = invalid, ["text"] = "Invalid closeout." });
            invalidId = await NextModel(engine, scripts);
            StringAssert.Contains(invalidId.GetString("body"), "identifiers must be canonical lowercase UUIDs");
            StringAssert.Contains(invalidId.GetString("body"), "invalid_arguments");
        }
        ReplyTool(engine, invalidId, "chatSend", new() { ["chat"] = otherChat, ["text"] = "Invalid forwarding" });
        var wrongTarget = await NextModel(engine, scripts);
        StringAssert.Contains(wrongTarget.GetString("body"), "not a member of the chat");
        ReplyTool(engine, wrongTarget, "chatSend", new() { ["chat"] = direct, ["text"] = "Fixture private answer." });
        var sent = await NextModel(engine, scripts);
        ReplyTool(engine, sent, "sendMessage", new() { ["to"] = "navigator", ["text"] = "Check your gauges." });
        var events = new List<JsonObject>();
        Reply(engine, await NextModel(engine, scripts, events.Add), "Done.");
        var personal = events.SingleOrDefault(item => item.GetString("kind") == "player_agent_message") ??
            await Until(engine, "player_agent_message", scripts);
        Assert.AreEqual("Ada", personal.GetString("sender"));
        Assert.AreEqual("Check your gauges.", personal.GetString("text"));
        await Until(engine, "ensemble_activity", scripts, match: item =>
            item.GetString("conversation") == direct && item.GetString("participant") == "ada" && !item.GetBoolean("running"));

        var reopened = await OpenDirect();
        Assert.IsTrue(reopened.GetArray("blocks").Any(block => block.GetString("content") == "Fixture private answer."));
        Assert.IsFalse(reopened.GetArray("blocks").Any(block => block.GetString("content") == "Invalid closeout."));
        engine.Dispatch(new() { ["op"] = "select_ensemble_chat", ["chat"] = room, ["conversation"] = publicChat });
        var publicLoaded = await Until(engine, "ensemble_chat_loaded", scripts);
        Assert.AreEqual(0, publicLoaded.GetArray("blocks").Count);
        engine.Dispatch(new() { ["op"] = "message", ["chat"] = room, ["conversation"] = publicChat, ["text"] = "Public follow-up." });
        foreach (var next in await NextModels(engine, scripts, 2))
        {
            var ada = next.GetString("body").Contains("Your character is Ada.", StringComparison.Ordinal);
            Assert.AreEqual(ada, next.GetString("body").Contains(privateMessage, StringComparison.Ordinal));
            Assert.AreEqual(ada, next.GetString("body").Contains("Fixture private answer.", StringComparison.Ordinal));
            Reply(engine, next, "");
        }
        var roomDocument = RoomLibrary.Read(Path.Combine(root, "conversations", preset, room + ".json"));
        var stored = StoredEnsemble(engine.Workspace);
        Assert.HasCount(4, stored.GetArray("chats"));
        Assert.IsFalse(stored.ContainsKey("private_chats"));
        Assert.IsFalse(roomDocument.ContainsKey("ensemble"));
        Assert.IsFalse(roomDocument.GetArray("messages").Any(item => item.GetString("content") == privateMessage));
        Assert.IsFalse(File.Exists(Path.Combine(engine.Workspace.ChatRoot, "ensemble", "ada", "direct-chat.sqlite")));
    }

    [TestMethod]
    public async Task EnsembleGroupsKeepPresenceIndependentOfViewingAndEnforceItForEveryone()
    {
        var root = NewRoot();
        var preset = WriteEnsemblePreset(root);
        var workspace = new Workspace(root, seedDefaultPreset: false);
        workspace.UsePreset(preset);
        var config = (JsonObject)workspace.Config.DeepClone();
        config["ensemble"] = JsonNode.Parse("""
            {"agents":[{"id":"ada","name":"Ada"},{"id":"bryn","name":"Bryn"}],
             "groups":[{"id":"places","name":"Places","singleThreaded":true},
                       {"id":"channels","name":"Channels","singleThreaded":false},
                       {"id":"map","name":"Second map","singleThreaded":true}],
             "chats":[{"name":"Bridge","group":"places","members":["ada","bryn"]},
                      {"name":"Lab","group":"places","members":["ada","bryn"]},
                      {"name":"Radio","group":"channels","members":["ada","bryn"]},
                      {"name":"Side location","group":"map","members":["ada","bryn"]}]}
            """);
        workspace.CommitConfig(config);
        workspace.Select(preset, null);
        var room = new EnsembleConversation(workspace);
        string Chat(string name) => room.List().Single(item => item.GetString("name") == name).GetString("id");
        var bridge = Chat("Bridge");
        var lab = Chat("Lab");
        var radio = Chat("Radio");
        var second = Chat("Side location");
        var delivered = new List<JsonObject>();
        var skill = new AgentSkill.Turn([room.CharacterSkill("ada", "", (_, _) => { }, (_, _, _) => new(),
            presenceChanged: delivered.Add)]);
        Task<JsonNode?> Use(string name, string chatId) => name is "chat_history" or "chat_participation"
            ? DataView(skill, name, new() { ["chat"] = chatId }, default)
            : skill.Invoke(name, new() { ["chat"] = chatId, [name == "chatSend" ? "text" : "note"] = "Report." }, default);

        Assert.ThrowsExactly<UnauthorizedAccessException>(() => room.Post(bridge, "", "user", "Outside."));
        await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(() => Use("chatSend", bridge));
        Assert.AreEqual("Radio report.", room.Post(radio, "", "user", "Radio report.").GetString("content"));
        Assert.IsTrue(room.ChangePresence(room.PlayerId, bridge, true, "I enter the bridge.", delivered.Add).GetBoolean("changed"));
        Assert.AreEqual("Bridge report.", room.Post(bridge, "", "user", "Bridge report.").GetString("content"));
        var bridgeHistory = await Use("chat_history", bridge);
        Assert.AreEqual("Bridge report.", bridgeHistory.GetArray("messages").Single().GetString("content"));
        room.ChangePresence(room.PlayerId, second, true, "", delivered.Add);
        room.ChangePresence(room.PlayerId, lab, true, "I walk to the lab.", delivered.Add);
        var presence = delivered[^1];
        CollectionAssert.AreEquivalent(new[] { "ada", "bryn", "EnvAgent" }, presence.GetArray("recipients").Select(item => JsonValues.GetText(item)).ToArray());
        StringAssert.Contains(presence.GetObject("input").GetString("content"), "I walk to the lab.");
        Assert.IsFalse(room.ChangePresence(room.PlayerId, bridge, false, "", delivered.Add).GetBoolean("changed"));
        Assert.ThrowsExactly<UnauthorizedAccessException>(() => room.Post(bridge, "", "user", "Moved away."));
        room.Post(second, "", "user", "Still here in the other group.");

        await Use("chatJoin", bridge);
        await Use("chatJoin", lab);
        var state = (await Use("chat_participation", ""))!.AsArray();
        Assert.IsFalse(state.Single(item => item.GetString("id") == bridge).GetBoolean("joined"));
        Assert.IsTrue(state.Single(item => item.GetString("id") == lab).GetBoolean("joined"));
        var post = room.Post(lab, "ada", "assistant", "Lab report.");
        CollectionAssert.AreEqual(new[] { room.PlayerId }, post.GetArray("_deliver_to").Select(item => JsonValues.GetText(item)).ToArray(),
            "Only the player is present with Ada.");

        var reopened = new Workspace(root, seedDefaultPreset: false);
        reopened.Select(preset, workspace.ChatId);
        var restored = new EnsembleConversation(reopened);
        Assert.IsTrue(restored.List().Single(item => item.GetString("id") == lab).GetBoolean("player_joined"));
        for (var i = 0; i < 7; i++) restored.Post(lab, "ada", "assistant", i + new string('x', 357) + "🌐end");
        JsonNode? Overview(string id) => restored.PlayerOverview().Single(item => item.GetString("id") == id);
        Assert.IsFalse(Overview(bridge).GetBoolean("bubble_eligible"));
        Assert.IsNull(Overview(bridge)!["recent_messages"]);
        Assert.IsTrue(Overview(lab).GetBoolean("bubble_eligible"));
        var preview = Overview(lab).GetArray("recent_messages");
        Assert.AreEqual(5, preview.Count);
        Assert.AreEqual("2" + new string('x', 357) + "…", preview[0].GetString("content"));
        Assert.IsFalse(preview.Any(item => item!["_deliver_to"] != null));
        Assert.IsFalse(restored.List().Any(item => item!["recent_messages"] != null));
        Assert.IsTrue(restored.ChangePresence(restored.PlayerId, lab, false, "Leaving.", delivered.Add).GetBoolean("changed"));
        Assert.IsNull(Overview(lab)!["recent_messages"]);
        Assert.ThrowsExactly<UnauthorizedAccessException>(() => restored.Post(lab, "", "user", "Outside again."));
    }

    [TestMethod]
    [DataRow("send")]
    [DataRow("steer")]
    public async Task EnsemblePluginGuidesEnvAgentToArchiveSelectedSceneAndChangeLiveMembership(string delivery)
    {
        var root = NewRoot();
        var preset = WriteEnsemblePreset(root);
        using var signer = Certificate();
        var manager = Pack(root, "scene-manager", signer, """
            {"id":"scene-manager","packageName":"test.scene_manager","name":"Scene manager","apiVersion":2,"entry":"index.js",
             "permissions":["harness.write"],"actions":{"handlers":{"advance":"advance"}},
             "hooks":{"plugin.command":"minirp://actions/test.scene_manager/hooks/advance"}}
            """, """
            globalThis.handlers = {
              advance(_, api) {
                return api.Sessions.send({ room: api.environment.room, agent: "env", text: "Close the lab and open a workshop." });
              }
            };
            """.Replace("harness.send", "harness." + delivery, StringComparison.Ordinal));
        await using var engine = new Engine(root);
        using var scripts = new PluginScripts();
        Configure(engine);
        engine.Dispatch(new() { ["op"] = "plugin_install", ["path"] = manager });
        await Until(engine, "plugin", scripts);
        engine.Dispatch(new() { ["op"] = "select_chat", ["preset"] = preset });
        var loaded = await Until(engine, "loaded", scripts);
        var room = loaded.GetObject("chat").GetString("id");
        var scene = loaded.GetArray("ensemble_chats").Single(item => item.GetString("name") == "Lab").GetString("id");
        engine.Workspace.Chat["name"] = "Station fixture";
        engine.Dispatch(new() { ["op"] = "select_ensemble_chat", ["chat"] = room, ["conversation"] = scene });
        await Until(engine, "ensemble_chat_loaded", scripts);
        engine.Dispatch(new() { ["op"] = "message", ["chat"] = room, ["conversation"] = scene, ["text"] = "Save this report." });
        var pending = await NextModel(engine, scripts);
        StringAssert.Contains(pending.GetString("body"), "Your character is Bryn");

        Task<JsonObject> NextWorld(Action<JsonObject>? observe = null) => NextModel(engine, scripts, observe,
            includeBackground: item => item.GetString("body").Contains("Close the lab and open a workshop.", StringComparison.Ordinal));
        engine.Dispatch(new() { ["op"] = "plugin_command", ["id"] = "scene-manager" });
        var world = await NextWorld();
        StringAssert.Contains(world.GetString("body"), "Close the lab and open a workshop.");
        Assert.IsTrue(HasSkill(world, "EnsembleManagement"));
        ReplyTool(engine, world, "delete_ensemble_chat", new() { ["chat"] = scene });
        var events = new List<JsonObject>();
        world = await NextWorld(events.Add);
        Assert.AreEqual(scene, events.Single(item => item.GetString("kind") == "ensemble_chats").GetString("removed"));
        Assert.AreEqual("", events.Single(item => item.GetString("kind") == "ensemble_chat_loaded").GetString("conversation"));
        ReplyTool(engine, world, "create_ensemble_chat", new() { ["name"] = "Workshop", ["members"] = new JsonArray("ada") });
        events.Clear();
        world = await NextWorld(events.Add);
        var workshop = events.Single(item => item.GetString("kind") == "ensemble_chats").GetArray("items")
            .Single(item => item.GetString("name") == "Workshop").GetString("id");
        ReplyTool(engine, world, "set_chat_members", new() { ["chat"] = workshop, ["members"] = new JsonArray("bryn") });
        Reply(engine, await NextWorld(), "The workshop is ready.");
        await Until(engine, "completed", scripts);

        var document = StoredEnsemble(engine.Workspace);
        var archived = document.GetArray("archived_chats").Single();
        Assert.AreEqual(scene, archived.GetString("id"));
        Assert.AreEqual("Save this report.", archived.GetArray("messages").Single().GetString("content"));
        Assert.IsFalse(document.GetArray("chats").Any(chat => chat.GetString("id") == scene));
        var members = document.GetArray("chats").Single(chat => chat.GetString("id") == workshop).GetObject("members");
        CollectionAssert.AreEquivalent(new[] { "bryn", "player" }, members.Select(item => item.Key).ToArray());

        var path = Path.Combine(root, "room.zip");
        engine.Dispatch(new() { ["op"] = "archive_export", ["type"] = "room", ["preset"] = preset, ["room"] = room, ["path"] = path });
        await Until(engine, "archive_exported", scripts);
        using var archive = ZipFile.OpenRead(path);
        using (var roomContents = archive.GetEntry($"conversations/{preset}/{room}.json")!.Open())
            Assert.IsFalse(JsonNode.Parse(roomContents)!.AsObject().ContainsKey("ensemble"));
        using var chatsContents = archive.GetEntry($"conversations/{preset}/{room}/chats.library")!.Open();
        var temp = Path.Combine(root, "archive-chats.library");
        using (var output = File.Create(temp)) chatsContents.CopyTo(output);
        var saved = ChatsLibrary.LoadEnsembleFile(temp).GetArray("archived_chats").Single();
        Assert.AreEqual(scene, saved.GetString("id"));
        Assert.AreEqual("Save this report.", saved.GetArray("messages").Single().GetString("content"));
    }

    [TestMethod]
    public async Task EnsembleArchiveReadsOnlyArchivedPublicMessagesWithoutSelectingTheChat()
    {
        var root = NewRoot();
        var preset = WriteEnsemblePreset(root);
        var workspace = new Workspace(root, seedDefaultPreset: false);
        workspace.Select(preset, null);
        workspace.Chat["name"] = "Archive fixture";
        var group = new EnsembleConversation(workspace);
        var active = group.List().First().GetString("id");
        var scene = group.List().Last(chat => chat.GetString("private_participant").Length == 0).GetString("id");
        var blocks = group.Blocks(scene);
        for (var index = 0; index < 84; index++)
            blocks.AddNode(new JsonObject { ["id"] = "message-" + index, ["role"] = "assistant", ["content"] = "Saved " + index });
        blocks.AddNode(new JsonObject { ["id"] = "trace", ["tool"] = "my_chats", ["content"] = "Internal tool result" });
        var skill = group.WorldSkill((_, _) => { }, _ => { });
        await DataView(new AgentSkill.Turn([skill]), "delete_ensemble_chat", new() { ["chat"] = scene }, CancellationToken.None);

        await using var engine = new Engine(root);
        using var scripts = new PluginScripts();
        Configure(engine);
        engine.Dispatch(new() { ["op"] = "select_chat", ["preset"] = preset, ["id"] = workspace.ChatId });
        await Until(engine, "loaded", scripts);
        engine.Dispatch(new() { ["op"] = "select_ensemble_chat", ["chat"] = workspace.ChatId, ["conversation"] = active });
        await Until(engine, "ensemble_chat_loaded", scripts);
        async Task<JsonObject> Read(string conversation = "", string before = "", string? room = null)
        {
            engine.Dispatch(new() { ["op"] = "ensemble_archive", ["preset"] = preset, ["room"] = room ?? workspace.ChatId,
                ["conversation"] = conversation, ["before"] = before });
            return await Until(engine, "ensemble_archive", scripts);
        }
        Assert.AreEqual(scene, (await Read()).GetArray("items").Single().GetString("id"));
        var latest = await Read(scene);
        Assert.AreEqual(80, latest.GetArray("blocks").Count);
        Assert.AreEqual("Saved 83", latest.GetArray("blocks").Last().GetString("content"));
        var older = await Read(scene, latest.GetString("before"));
        Assert.AreEqual(4, older.GetArray("blocks").Count);
        Assert.AreEqual("Saved 0", older.GetArray("blocks").First().GetString("content"));
        Assert.IsNull(older["before"]);
        Assert.IsFalse(string.IsNullOrWhiteSpace((await Read(active)).GetString("error")));
        Assert.IsFalse(string.IsNullOrWhiteSpace((await Read(scene, room: WorkspaceIds.New())).GetString("error")));

        engine.Dispatch(new() { ["op"] = "message", ["chat"] = workspace.ChatId, ["text"] = "Still in the current scene" });
        var request = await NextModel(engine, scripts);
        StringAssert.Contains(request.GetString("body"), "The triggering chat is Bridge (" + active + ")");
        var output = Path.Combine(root, "room-transcript.jsonl");
        engine.Dispatch(new() { ["op"] = "archive_export", ["type"] = "transcript", ["chat"] = workspace.ChatId,
            ["preset"] = preset, ["agent"] = "chat", ["path"] = output });
        await Until(engine, "archive_exported", scripts);
        var exported = File.ReadLines(output).Select(JsonValues.ParseObject).ToArray();
        Assert.AreEqual("room", exported[0].GetString("scope"));
        Assert.AreEqual(active, exported.Single(row => row.GetString("content") == "Still in the current scene").GetString("chat"));
        Assert.AreEqual(scene, exported.Single(row => row.GetString("content") == "Saved 83").GetString("chat"));
        Reply(engine, request, "");
    }

    [TestMethod]
    public async Task EnsembleSupportsMoreThanThirtyTwoPublicScenes()
    {
        var root = NewRoot();
        var preset = WriteEnsemblePreset(root);
        var workspace = new Workspace(root, seedDefaultPreset: false);
        workspace.UsePreset(preset);
        var config = (JsonObject)workspace.Config.DeepClone();
        var scenes = config.GetObject("ensemble").GetArray("chats");
        for (var i = scenes.Count; i < 33; i++)
            scenes.AddNode(new JsonObject { ["name"] = $"Scene {i}", ["members"] = new JsonArray("ada") });
        workspace.CommitConfig(config);
        workspace.Select(preset, null);
        var room = new EnsembleConversation(workspace);
        Assert.AreEqual(33, room.List().Count(chat => chat.GetString("private_participant").Length == 0));

        var skill = room.WorldSkill((_, _) => { }, _ => { });
        var result = await DataView(new AgentSkill.Turn([skill]), "create_ensemble_chat",
            new() { ["name"] = "Another scene", ["members"] = new JsonArray("bryn") }, CancellationToken.None);
        Assert.IsTrue(result.GetBoolean("updated"));
        Assert.AreEqual(34, room.List().Count(chat => chat.GetString("private_participant").Length == 0));
    }
}
