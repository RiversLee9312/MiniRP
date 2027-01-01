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
public sealed partial class CopilotConversationTests
{
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void LegacyRoomAdoptsAnExplicitPlayerWithoutTakingOverTheFormerNpcInbox(bool generatedIdentityAlreadyStored)
    {
        var root = NewRoot();
        var preset = WriteEnsemblePreset(root);
        var workspace = new Workspace(root, seedDefaultPreset: false);
        workspace.Select(preset, null);
        var original = (JsonObject)workspace.Config.DeepClone();
        original.GetObject("ensemble").GetArray("agents").AddNode(new JsonObject { ["id"] = "orin", ["name"] = "Orin" });
        workspace.CommitConfig(original);
        var legacy = new EnsembleConversation(workspace);
        var roomId = workspace.ChatId;
        var state = workspace.Chat.GetObject("ensemble");
        var bridgeId = legacy.List().Single(chat => chat.GetString("name") == "Bridge").GetString("id");
        var formerNpcChatId = legacy.OpenDirectChat("ada");
        legacy.Blocks(formerNpcChatId).AddNode(new JsonObject { ["role"] = "assistant", ["content"] = "Saved private conversation." });
        var brynChatId = legacy.OpenDirectChat("bryn");
        state.GetArray("groups")[0]!["singleThreaded"] = true;
        state["presence"] = new JsonObject { ["default"] = new JsonObject { [generatedIdentityAlreadyStored ? "player" : ""] = bridgeId } };
        state["disabled_characters"] = new JsonObject { ["ada"] = true };
        state["agent_mail"] = new JsonArray(
            EnsembleConversation.RoomMail("old-player", new() { ["content"] = "For the player." },
                [generatedIdentityAlreadyStored ? "player" : "CopilotAgent"]),
            EnsembleConversation.RoomMail("old-npc", new() { ["content"] = "For the autonomous character." }, ["ada", "bryn"]));
        if (!generatedIdentityAlreadyStored)
        {
            state.Remove("player");
            foreach (var chat in state.GetArray("chats")) chat.GetObject("members").Remove("player");
        }
        workspace.Save();

        var config = (JsonObject)workspace.Config.DeepClone();
        config.GetObject("ensemble")["player"] = new JsonObject { ["id"] = "ada", ["name"] = "Ada", ["prompt"] = "Play as Ada." };
        config.GetObject("ensemble").GetArray("agents").RemoveAt(0);
        workspace.CommitConfig(config);
        workspace.Select(preset, roomId);
        var upgraded = new EnsembleConversation(workspace);
        Assert.IsTrue(upgraded.Migrated);
        Assert.AreEqual("ada", upgraded.PlayerId);
        Assert.IsTrue(upgraded.IsEnabled("ada"));
        Assert.IsFalse(upgraded.Agents.Any(agent => agent.GetString("id") == upgraded.PlayerId));
        Assert.IsTrue(upgraded.List().Single(chat => chat.GetString("id") == bridgeId).GetBoolean("player_joined"));
        Assert.AreEqual("Saved private conversation.", upgraded.ArchivedBlocks(formerNpcChatId).Single().GetString("content"));
        Assert.AreEqual(brynChatId, upgraded.OpenDirectChat("bryn"));
        Assert.IsFalse(upgraded.List().Any(chat => chat.GetString("id") == formerNpcChatId));

        var model = new ModelClient(new HostPort(_ => { }), () => Provider.From(new()));
        using var inbox = TestAgentSession.Open("copilot", Path.Combine(workspace.ChatRoot, "upgraded-copilot.sqlite"), model, _ => { });
        upgraded.RestoreRoomMail("ada", inbox);
        CollectionAssert.AreEqual(new[] { "old-player" }, inbox.PendingSteers().Select(item => item.Id).ToArray());

        workspace.Save();
        workspace.Select(preset, roomId);
        var reopened = new EnsembleConversation(workspace);
        Assert.IsFalse(reopened.Migrated);
        Assert.AreEqual("ada", reopened.PlayerId);
        Assert.HasCount(1, reopened.ListArchived());
    }

    [TestMethod]
    [DataRow("disabled")]
    [DataRow("starting")]
    [DataRow("stopping")]
    public async Task ReopeningCopilotDropsUnavailableCharacters(string lifecycle)
    {
        var root = NewRoot();
        var preset = WriteEnsemblePreset(root);
        var workspace = new Workspace(root, seedDefaultPreset: false);
        workspace.Select(preset, null);
        var config = (JsonObject)workspace.Config.DeepClone();
        config["agentic_search"] = false;
        config["copilot"] = new JsonObject { ["enabled"] = true };
        workspace.CommitConfig(config);
        var saved = new EnsembleConversation(workspace);
        saved.SaveLifecycle("bryn", new() { ["state"] = lifecycle });
        workspace.Chat["_copilot"] = new JsonObject
        {
            ["started"] = true,
            ["readiness"] = new JsonObject { ["id"] = WorkspaceIds.New(), ["pending"] = new JsonArray(saved.PlayerId, "retired-actor", "bryn") }
        };
        workspace.Save();

        await using var engine = new Engine(root, seedDefaultPreset: false);
        using var scripts = new PluginScripts();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        Configure(engine);
        engine.Dispatch(new() { ["op"] = "select_chat", ["preset"] = preset, ["id"] = workspace.ChatId });
        JsonObject? model = null;
        while (model is null)
        {
            foreach (var item in engine.Poll().OfType<JsonObject>())
            {
                if (item.GetString("kind") == "http_request" && Offers(item, "askQuestion")) model = item;
                else if (item.GetString("kind") == "http_request" &&
                    (Offers(item, "confirmChatAgentStopped") || Offers(item, "confirmChatAgentEnabled"))) continue;
                else Process(engine, item, scripts, timeout.Token);
            }
            if (model is null) await Task.Delay(8, timeout.Token);
        }
        StringAssert.Contains(model.GetString("body"), "The character handoff is complete.");
        Assert.IsNull(engine.Workspace.Chat.GetObject("_copilot")["readiness"]);
        Reply(engine, model, "");
    }

    [TestMethod]
    public async Task CopilotResumeWaitsOnlyForEnabledCharactersAndReleasesWhenTheLastOneStartsStopping()
    {
        var root = NewRoot();
        var preset = WriteEnsemblePreset(root);
        var workspace = new Workspace(root, seedDefaultPreset: false);
        workspace.Select(preset, null);
        var config = (JsonObject)workspace.Config.DeepClone();
        config["agentic_search"] = false;
        config["copilot"] = new JsonObject { ["enabled"] = true };
        workspace.CommitConfig(config);
        new EnsembleConversation(workspace).SaveLifecycle("ada", new() { ["state"] = "disabled" });
        workspace.Chat["_copilot"] = new JsonObject { ["started"] = true };
        workspace.Save();
        var room = workspace.ChatId;

        await using var engine = new Engine(root, seedDefaultPreset: false);
        using var scripts = new PluginScripts();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        Configure(engine);
        engine.Dispatch(new() { ["op"] = "select_chat", ["preset"] = preset, ["id"] = room });
        var events = new List<JsonObject>();
        const string disableBryn = "Disable Bryn's character now.";
        async Task<JsonObject> Take(string kind, Func<JsonObject, bool>? match = null)
        {
            while (true)
            {
                foreach (var item in engine.Poll().OfType<JsonObject>())
                    if (item.GetString("kind") is "plugin_script" or "plugin_isolate_close") Process(engine, item, scripts, timeout.Token);
                    else if (item.GetString("kind") == "http_request" && Offers(item, "roomProgress")) CompletePreparation(engine, item);
                    else if (item.GetString("kind") == "http_request" && Offers(item, "disableChatAgent") &&
                        !item.GetString("body").Contains(disableBryn, StringComparison.Ordinal)) Reply(engine, item, "");
                    else events.Add(item);
                var index = events.FindIndex(item => item.GetString("kind") == kind && (match is null || match(item)));
                if (index >= 0)
                {
                    var item = events[index];
                    events.RemoveAt(index);
                    return item;
                }
                await Task.Delay(8, timeout.Token);
            }
        }
        Task<JsonObject> Model(string tool, string? text = null) => Take("http_request", item =>
            Offers(item, tool) && (text is null || item.GetString("body").Contains(text, StringComparison.Ordinal)));
        void Input(string text) => engine.Dispatch(new() { ["op"] = "copilot_input", ["chat"] = room, ["preset"] = preset, ["text"] = text });

        await Take("loaded");
        await Take("copilot_state", item => item.GetBoolean("enabled"));
        Input("Check the room.");
        var first = await Model("updateCopilotStatus", "Check the room.");
        var response = CopilotResponseId(first);
        ReplyTool(engine, first, "updateCopilotStatus", new() { ["responseId"] = response, ["text"] = "Ready." });
        ReplyTool(engine, await Model("resumeRoom"), "resumeRoom", new() { ["responseId"] = response });
        await Take("copilot_state", item => item.GetBoolean("waiting_for_characters"));
        lock (engine.Workspace.RoomGate)
            CollectionAssert.AreEqual(new[] { "bryn" }, engine.Workspace.Chat.GetObject("_copilot").GetObject("readiness")
                .GetArray("pending").Select(item => JsonValues.GetText(item)).ToArray());
        await Model("readyForCopilot", "Your character is Bryn.");
        Input("Keep going.");
        await Take("copilot_state", item => item.GetBoolean("response_queued") && item.GetBoolean("waiting_for_characters"));

        engine.Dispatch(new() { ["op"] = "message", ["agent"] = "env", ["chat"] = room, ["preset"] = preset, ["text"] = disableBryn });
        ReplyTool(engine, await Model("disableChatAgent", disableBryn), "disableChatAgent", new() { ["participant"] = "bryn" });
        await Take("tool_end", item => item.GetString("name") == "disableChatAgent");
        lock (engine.Workspace.RoomGate)
        {
            var chat = engine.Workspace.Chat;
            Assert.AreEqual("stopping", chat.GetObject("ensemble").GetObject("character_lifecycle").GetObject("bryn").GetString("state"));
            Assert.IsNull(chat.GetObject("_copilot")["readiness"], "Copilot must resume before Bryn confirms the shutdown.");
        }
        var queued = await Model("updateCopilotStatus", "Keep going.");
        var queuedId = CopilotResponseId(queued);
        Assert.AreNotEqual(response, queuedId);
        // The second promise must wait for the full reveal, then commit in this same exec.
        ReplyTool(engine, queued, CodeMode.Name, new() { ["code"] = $$"""
            const room = (await api.Skills.open('EnsembleChats'));
            const responseId = "{{queuedId}}";
            await room.updateCopilotStatus({ responseId, text: "Ready to go." });
            await room.updateCopilotStatus({ responseId, style: "detailed", text: "Moving on." });
            return await room.resumeRoom({ responseId });
            """ });
        var firstStatus = await Take("copilot_state", item => item.GetString("status") == "Ready to go.");
        Assert.AreEqual("temporary", firstStatus.GetString("status_style"));
        var noWait = await Take("copilot_state", item => item.GetString("status") == "Moving on." && !item.GetBoolean("awaiting_status"));
        Assert.AreEqual("detailed", noWait.GetString("status_style"));
        Assert.IsFalse(noWait.GetBoolean("waiting_for_characters"));
    }

    [TestMethod]
    [DataRow(false, false)]
    [DataRow(true, false)]
    [DataRow(true, true)]
    public async Task PrivateMailToChatAgentKeepsTextCardsAndToolsOutOfCopilotChat(bool afterPublicPost, bool search)
    {
        var root = NewRoot();
        var preset = WorkspaceIds.New();
        AtomicFile.Write(Path.Combine(root, "presets", preset + ".json"),
            JsonValues.Serialize(new JsonObject { ["name"] = "Private mail", ["agentic_search"] = search,
                ["copilot"] = new JsonObject { ["enabled"] = true } }));
        await using var engine = new Engine(root, seedDefaultPreset: false);
        using var scripts = new PluginScripts();
        engine.Dispatch(new() { ["op"] = "configure",
            ["provider"] = new JsonObject { ["url"] = WebUrl.Parse("http://fixture.invalid/v1")!.ToJson(), ["model"] = "fixture" },
            ["settings"] = new JsonObject { ["android_open_ui"] = "Use the test catalog." } });
        engine.Dispatch(new() { ["op"] = "start_chat", ["preset"] = preset });
        var copilot = await NextModel(engine, scripts);
        JsonObject chat;
        if (afterPublicPost)
        {
            ReplyTool(engine, copilot, "chatSend", new() { ["chat"] = engine.Workspace.ChatId, ["text"] = "Public post." });
            chat = await NextModel(engine, scripts);
            StringAssert.Contains(chat.GetString("body"), "Public post.");
            // Deliver during the tool round-trip, before the next model request reads the inbox.
            using (var db = new MemoryDb(SessionFiles.Conversation(engine.Workspace.ChatRoot, "chat")))
                Engine.DeliverAgentMessage("CopilotAgent", "ChatAgent", "Private note.", (_, id, message) =>
                {
                    AgentSession.StoreSteer(db, id, message);
                    return true;
                });
            ReplyTool(engine, chat, "exec", new() { ["code"] = "return 1;" });
            chat = await NextModel(engine, scripts);
        }
        else
        {
            ReplyTool(engine, copilot, "sendMessage", new() { ["to"] = "ChatAgent", ["text"] = "Private note." });
            var requests = await NextModels(engine, scripts, 2);
            chat = requests.Single(request => !Offers(request, "updateCopilotStatus"));
            Reply(engine, requests.Single(request => request != chat), "");
        }
        StringAssert.Contains(chat.GetString("body"), "Private note.");
        var events = new List<JsonObject>();
        if (search)
        {
            ReplyTool(engine, chat, "exec", new()
            {
                ["code"] = """
                    const web = await api.Skills.open("Search");
                    return { search: typeof web.search === "function", openUrl: typeof web.openUrl === "function" };
                    """
            });
            chat = await NextModel(engine, scripts, events.Add);
            var result = JsonValues.ParseObject(JsonValues.ParseObject(chat.GetString("body")).GetArray("messages")
                .Last(message => message.GetString("role") == "tool").GetString("content"));
            Assert.IsTrue(result.GetBoolean("search"));
            Assert.IsTrue(result.GetBoolean("openUrl"));
            Assert.IsFalse(File.Exists(SessionFiles.Conversation(engine.Workspace.ChatRoot, "search")));
        }
        ReplyTool(engine, chat, "activateSkill", new() { ["names"] = new JsonArray("OpenUI") });
        chat = await NextModel(engine, scripts, events.Add);
        Reply(engine, chat, "Private acknowledgement.\n```openui-lang\nroot = Title(\"Private card\")\n```");
        await Until(engine, "completed", scripts, events.Add, item => item.GetString("agent") == "chat");
        Assert.IsFalse(events.Any(item => item.GetString("agent") == "ChatAgent" &&
            item.GetString("kind") is "delta" or "open_ui_delta" or "open_ui_end" or "tool_start" or "tool_end"));
        foreach (var key in new[] { "blocks", "messages" })
        {
            var saved = engine.Workspace.Chat.GetArray(key).ToJsonString();
            Assert.IsFalse(saved.Contains("Private acknowledgement", StringComparison.Ordinal));
            Assert.IsFalse(saved.Contains("Private card", StringComparison.Ordinal));
        }
        using var history = MemoryDb.ReadOnly(SessionFiles.Conversation(engine.Workspace.ChatRoot, "chat"));
        var reply = AgentSession.ReadHistory(history).Single(item =>
            item.GetString("content").Contains("Private acknowledgement", StringComparison.Ordinal));
        Assert.IsFalse(SessionHistory.IsVisible(reply));
        Assert.IsFalse(history.Query("SELECT key FROM entries WHERE key GLOB '_history/messages/*' AND content LIKE ?",
            "%Private acknowledgement%").Any());
        using var environment = MemoryDb.ReadOnly(SessionFiles.Conversation(engine.Workspace.ChatRoot, "env"));
        Assert.IsFalse(SessionNotifications.Knows(environment, SessionNotifications.ConversationStartedId(engine.Workspace.ChatId)));
    }

    [TestMethod]
    public async Task SingleChatCopilotPostsThroughTheRoomInboxAndReceivesTheReply()
    {
        var root = NewRoot();
        var preset = WorkspaceIds.New();
        AtomicFile.Write(Path.Combine(root, "presets", preset + ".json"),
            """{"name":"Copilot fixture","agentic_search":false,"copilot":{"enabled":true}}""");
        await using var engine = new Engine(root, seedDefaultPreset: false);
        using var scripts = new PluginScripts();
        Configure(engine);
        engine.Dispatch(new() { ["op"] = "start_chat", ["preset"] = preset });
        var events = new List<JsonObject>();
        var copilot = await NextModel(engine, scripts, events.Add);
        var room = events.Single(item => item.GetString("kind") == "loaded").GetObject("chat").GetString("id");
        Assert.IsTrue(Offers(copilot, "askQuestion"));
        Assert.IsTrue(Offers(copilot, "updateCopilotStatus"));
        const string status = "I'll check the map before choosing a route.";
        ReplyTool(engine, copilot, "updateCopilotStatus", new() { ["text"] = status });
        copilot = await NextModel(engine, scripts, events.Add);
        Assert.IsTrue(events.Any(item => item.GetString("kind") == "copilot_state" &&
            item.GetString("status") == status && item.GetBoolean("working")));
        const string malformedPost = "Malformed destination must never be posted.";
        ReplyTool(engine, copilot, "chatSend", new() { ["chat"] = "The map room", ["text"] = malformedPost });
        copilot = await NextModel(engine, scripts, events.Add);
        StringAssert.Contains(copilot.GetString("body"), "canonical lowercase UUIDs");
        StringAssert.Contains(copilot.GetString("body"), "invalid_arguments");
        ReplyTool(engine, copilot, "chatSend", new() { ["chat"] = room, ["text"] = "Can I see the map?" });
        var ca = await NextModel(engine, scripts, events.Add);
        Assert.IsFalse(Offers(ca, "askQuestion"));
        Assert.IsFalse(Offers(ca, "updateCopilotStatus"));
        StringAssert.Contains(ca.GetString("body"), "Can I see the map?");
        Assert.IsFalse(ca.GetString("body").Contains(status, StringComparison.Ordinal));
        Assert.AreEqual(1, events.Count(item => item.GetString("kind") == "user" && item.GetString("text") == "Can I see the map?"));
        ReplyTool(engine, ca, "chatSend", new() { ["chat"] = room[..8], ["text"] = malformedPost });
        ca = await NextModel(engine, scripts, events.Add);
        StringAssert.Contains(ca.GetString("body"), "canonical lowercase UUIDs");
        StringAssert.Contains(ca.GetString("body"), "invalid_arguments");
        Assert.IsFalse(events.Any(item => item.GetString("kind") is "user" or "delta" && item.GetString("text") == malformedPost));
        ReplyTool(engine, ca, "exec", new() { ["code"] = "return 1;" });
        ca = await NextModel(engine, scripts, events.Add);
        Reply(engine, ca, "Here is the map.");
        var next = await NextModels(engine, scripts, 2, events.Add, includeBackground: IsFirstConversationUpdate);
        var environment = next.Single(IsFirstConversationUpdate);
        StringAssert.Contains(environment.GetString("body"), "Can I see the map?");
        StringAssert.Contains(environment.GetString("body"), "Here is the map.");
        copilot = next.Single(item => item != environment);
        ReplyTool(engine, environment, "set_room_title", new() { ["title"] = "Map and route" });
        Reply(engine, await NextModel(engine, scripts, events.Add, includeBackground: IsFirstConversationUpdate), "");
        await Until(engine, "completed", scripts, events.Add, item => item.GetString("agent") == "env");
        Assert.AreEqual("Map and route", engine.Workspace.RoomInfo.GetString("name"));
        StringAssert.Contains(copilot.GetString("body"), "Here is the map.");
        Assert.AreEqual("Here is the map.", string.Concat(events.Where(item =>
            item.GetString("kind") == "delta" && item.GetString("type") == "content" &&
            item.GetString("agent") == "ChatAgent").Select(item => item.GetString("text"))));
        Assert.AreEqual(1, engine.Workspace.Chat.GetArray("blocks").Count(block =>
            block.GetString("content") == "Here is the map."));
        ReplyTool(engine, copilot, CodeMode.Name, new()
        {
            ["code"] = """
                const room = await api.Skills.open('EnsembleChats');
                const task = await room.askQuestion({question:'How should we proceed?', pauseType:'visible',
                  options:[{id:'wait',text:'Wait'},{id:'continue',text:'Continue'}]});
                const decision = await task.controller.waitForAnswer();
                await task.controller.proceed();
                return decision;
                """
        });
        JsonObject question;
        var pauseObserved = false;
        bool IsPause(JsonObject item) => item.GetString("kind") == "http_request" && HasSkill(item, "WorldState") &&
            item.GetString("body").Contains("Room playback paused.", StringComparison.Ordinal);
        void ObservePause(JsonObject item) => pauseObserved |= IsPause(item);
        do { question = await Until(engine, "copilot_state", scripts, ObservePause); }
        while (question.GetObject("question").GetString("id").Length == 0);
        if (!pauseObserved) await Until(engine, "http_request", scripts, ObservePause, IsPause);
        Assert.IsTrue(pauseObserved, "EnvAgent receives the pause while Copilot is still waiting for the player.");
        var id = WorkspaceIds.New();
        Directory.CreateDirectory(Path.Combine(root, "attachments"));
        File.WriteAllText(Path.Combine(root, "attachments", id), "Fixture directions.");
        engine.Dispatch(new()
        {
            ["op"] = "answer_room_question", ["chat"] = room, ["preset"] = preset,
            ["question"] = question.GetObject("question").GetString("id"),
            ["attachments"] = new JsonArray(new JsonObject { ["id"] = id, ["name"] = "directions.txt", ["mime"] = "text/plain" })
        });
        copilot = await NextModel(engine, scripts);
        StringAssert.Contains(copilot.GetString("body"), MessageAttachments.AssetPrefix + id);
        engine.Dispatch(new() { ["op"] = "copilot_input", ["chat"] = room, ["preset"] = preset, ["text"] = "Follow that route." });
        copilot = await NextModel(engine, scripts);
        var responseId = CopilotResponseId(copilot);
        ReplyTool(engine, copilot, "updateCopilotStatus", new() { ["text"] = "I have your directions.", ["responseId"] = responseId });
        ReplyTool(engine, await NextModel(engine, scripts), "chatSend", new() { ["chat"] = room, ["text"] = "I'll follow this route." });
        var expectedResume = await NextModel(engine, scripts);
        Assert.IsTrue(Offers(expectedResume, "resumeRoom"), "Copilot can still complete its response while playback is paused.");
        ReplyTool(engine, expectedResume, "resumeRoom", new() { ["responseId"] = responseId });
        using var readinessTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        JsonObject? afterResume = null;
        while (afterResume is null)
        {
            foreach (var item in engine.Poll().OfType<JsonObject>())
            {
                if (item.GetString("kind") != "http_request") Process(engine, item, scripts, readinessTimeout.Token);
                else if (Offers(item, "readyForCopilot")) afterResume = item;
                else Reply(engine, item, "");
            }
            if (afterResume is null) await Task.Delay(8, readinessTimeout.Token);
        }
        Assert.IsFalse(Offers(afterResume, "resumeRoom"));
        Assert.IsTrue(Offers(afterResume, "readyForCopilot"));
        StringAssert.Contains(afterResume.GetString("body"), "I'll follow this route.");
        ReplyTool(engine, afterResume, "readyForCopilot", new() { ["barrierId"] = responseId });
    }

    [TestMethod]
    public async Task CopilotInputDuringOpeningWaitsWithoutBlockingTheChatAgentsGreeting()
    {
        var root = NewRoot();
        var preset = WorkspaceIds.New();
        AtomicFile.Write(Path.Combine(root, "presets", preset + ".json"), """
            {"name":"Opening fixture","agentic_search":false,"copilot":{"enabled":true},
             "chat_agent":{"greeting_system_message":"Welcome the player to the radio room."}}
            """);
        await using var engine = new Engine(root, seedDefaultPreset: false);
        using var scripts = new PluginScripts();
        Configure(engine);
        engine.Dispatch(new() { ["op"] = "start_chat", ["preset"] = preset });
        var events = new List<JsonObject>();
        var opening = await NextModel(engine, scripts, events.Add);
        var room = events.Single(item => item.GetString("kind") == "loaded").GetObject("chat").GetString("id");
        Assert.IsFalse(Offers(opening, "updateCopilotStatus"));

        engine.Dispatch(new() { ["op"] = "copilot_input", ["chat"] = room, ["preset"] = preset, ["text"] = "Check the radio." });
        Assert.IsFalse(engine.Workspace.Pacing.IsPaused, "The queued input must not hold the ChatAgent's opening.");
        Reply(engine, opening, "Welcome. The radio is at the back.");
        var copilot = await NextPrivateRequest(engine, scripts, events, "Check the radio.");
        StringAssert.Contains(copilot.GetString("body"), "Check the radio.");
        Assert.IsTrue(events.Any(item => item.GetString("kind") == "copilot_state" && item.GetBoolean("response_started")));
        Reply(engine, copilot, "");
        JsonObject finished;
        do { finished = await Until(engine, "copilot_state", scripts); }
        while (finished.GetBoolean("awaiting_status") || finished.GetBoolean("working") || finished.GetString("notice").Length == 0);
        Assert.IsFalse(finished.GetBoolean("waiting_for_characters"), "A failed response never yielded to the story characters.");
        Assert.IsFalse(engine.Workspace.Pacing.IsPaused);
    }

    private static async Task<JsonObject> NextPrivateRequest(Engine engine, PluginScripts scripts,
        List<JsonObject> events, string privateInput)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        while (true)
        {
            JsonObject? copilot = null;
            foreach (var item in engine.Poll().OfType<JsonObject>())
            {
                events.Add(item);
                if (item.GetString("kind") == "http_request")
                {
                    if (Offers(item, "updateCopilotStatus"))
                    {
                        Assert.IsNull(copilot, "Duplicate Copilot request.");
                        copilot = item;
                        continue;
                    }
                    Assert.IsFalse(item.GetString("body").Contains(privateInput, StringComparison.Ordinal),
                        "Private Copilot input leaked to a peer.");
                }
                Process(engine, item, scripts, timeout.Token);
            }
            if (copilot is not null) return copilot;
            await Task.Delay(8, timeout.Token);
        }
    }
}
