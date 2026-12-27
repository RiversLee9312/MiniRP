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
public sealed class CopilotConversationTests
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
    [DataRow(true)]
    [DataRow(false)]
    public async Task EnsembleIdleNotifiesOnlyWithCopilotAndRetriesAfterAQuietTurn(bool copilotEnabled)
    {
        const string firstNotice = "The room is idle.";
        const string followUp = "The room is still idle after the previous notification.";
        const string pauseNotice = "Room playback paused.";
        const string resumeNotice = "Room playback resumed.";
        var root = NewRoot();
        var preset = WriteEnsemblePreset(root);
        var workspace = new Workspace(root, seedDefaultPreset: false);
        workspace.UsePreset(preset);
        var config = (JsonObject)workspace.Config.DeepClone();
        config["copilot"] = new JsonObject { ["enabled"] = copilotEnabled };
        workspace.CommitConfig(config);

        await using var engine = new Engine(root, seedDefaultPreset: false);
        using var scripts = new PluginScripts();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var events = new List<JsonObject>();
        static bool Has(JsonObject item, string text) => item.GetString("body").Contains(text, StringComparison.Ordinal);
        void Poll()
        {
            foreach (var item in engine.Poll().OfType<JsonObject>())
            {
                if (item.GetString("kind") != "http_request")
                {
                    Process(engine, item, scripts, timeout.Token);
                    events.Add(item);
                }
                else if (Offers(item, "roomProgress")) CompletePreparation(engine, item);
                else events.Add(item);
            }
        }
        async Task<JsonObject> Next(string kind, Func<JsonObject, bool>? match = null)
        {
            while (true)
            {
                Poll();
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
        async Task NoIdleRequest()
        {
            var until = Environment.TickCount64 + 250;
            do
            {
                Poll();
                Assert.IsFalse(events.Any(item => Has(item, firstNotice) || Has(item, followUp)));
                await Task.Delay(8, timeout.Token);
            } while (Environment.TickCount64 < until);
        }
        async Task Silence(JsonObject request)
        {
            events.RemoveAll(item => item.GetString("kind") == "generating");
            Reply(engine, request, "");
            await Next("generating", item => item.GetString("agent") == "env" && !item.GetBoolean("value"));
        }

        Configure(engine);
        engine.Dispatch(new() { ["op"] = "select_chat", ["preset"] = preset });
        var loaded = await Next("loaded");
        var room = loaded.GetObject("chat").GetString("id");
        void Pause(bool paused) => engine.Dispatch(new()
            { ["op"] = "set_room_paused", ["preset"] = preset, ["chat"] = room, ["paused"] = paused });
        if (copilotEnabled)
        {
            var copilotRequest = await Next("http_request", item => Offers(item, "updateCopilotStatus"));
            await NoIdleRequest();
            Reply(engine, copilotRequest, "");
            var first = await Next("http_request", item => Has(item, firstNotice));
            Assert.IsTrue(HasSkill(first, "WorldState"), "The notification belongs to EnvAgent.");

            // Let the first reminder finish quietly while playback is paused.
            Pause(true);
            await Next("room_pause", item => item.GetBoolean("paused"));
            Reply(engine, first, "");
        }
        else Pause(true);

        var paused = await Next("http_request", item => Has(item, pauseNotice));
        await Silence(paused);
        await NoIdleRequest();
        Pause(false);
        var resumed = await Next("http_request", item => Has(item, resumeNotice));
        Assert.IsFalse(Has(resumed, followUp), "A reminder must wait for the EnvAgent's resume turn.");
        await Silence(resumed);

        if (copilotEnabled)
        {
            var recovery = await Next("http_request", item => Has(item, followUp));
            Assert.IsTrue(HasSkill(recovery, "WorldState"));
            await Silence(recovery);
        }
        await NoIdleRequest();
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task CopilotExplicitPrivateAudienceNeverFallsBackToSharedScene(bool privateRoute)
    {
        var root = NewRoot();
        var preset = WriteEnsemblePreset(root);
        var workspace = new Workspace(root, seedDefaultPreset: false);
        workspace.Select(preset, null);
        var config = (JsonObject)workspace.Config.DeepClone();
        config["agentic_search"] = false;
        config["copilot"] = new JsonObject { ["enabled"] = true };
        config.GetObject("ensemble")["private_chat_group"] = privateRoute
            ? new JsonObject { ["name"] = "Private fixture", ["prompt"] = "Private exchanges stay with their audience." } : null;
        workspace.CommitConfig(config);
        workspace.Chat["_copilot"] = new JsonObject { ["started"] = true };
        workspace.Save();
        var room = workspace.ChatId;

        await using var engine = new Engine(root, seedDefaultPreset: false);
        using var scripts = new PluginScripts();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        const string blocked = "fixture-silver-magnet";
        const string delivered = "fixture-ceramic-needle";
        var events = new List<JsonObject>();
        Configure(engine);
        engine.Dispatch(new() { ["op"] = "select_chat", ["preset"] = preset, ["id"] = room });
        async Task<JsonObject> Next(string kind, Func<JsonObject, bool>? match = null)
        {
            while (true)
            {
                foreach (var item in engine.Poll().OfType<JsonObject>())
                {
                    switch (item.GetString("kind"))
                    {
                        case "plugin_script" or "plugin_isolate_close": Process(engine, item, scripts, timeout.Token); break;
                        case "http_request" when Offers(item, "roomProgress"): CompletePreparation(engine, item); break;
                        default: events.Add(item); break;
                    }
                }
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

        var loaded = await Next("loaded");
        var shared = loaded.GetArray("ensemble_chats").First(chat => chat.GetString("private_participant").Length == 0).GetString("id");
        await Next("copilot_state", item => item.GetBoolean("enabled"));
        engine.Dispatch(new() { ["op"] = "copilot_input", ["chat"] = room, ["preset"] = preset,
            ["text"] = "Tell Ada alone. Keep the shared scene out of it." });
        Task<JsonObject> Copilot() => Next("http_request", item => Offers(item, "updateCopilotStatus"));
        JsonObject ToolResult(JsonObject request) => JsonValues.ParseObject(JsonValues.ParseObject(request.GetString("body"))
            .GetArray("messages").Last(item => item.GetString("role") == "tool").GetString("content"));
        void Send(JsonObject request, string text, string audience, string? to = "ada")
        {
            var args = new JsonObject { ["chat"] = shared, ["text"] = text, ["audience"] = audience };
            if (to is not null) args["to"] = to;
            ReplyTool(engine, request, CodeMode.Name, new()
            {
                ["code"] = "try { return await api.Communications.chatSend(" + JsonValues.Serialize(args) +
                    "); } catch (error) { return error.toolResult; }"
            });
        }
        var turn = await Copilot();
        var response = CopilotResponseId(turn);
        ReplyTool(engine, turn, "updateCopilotStatus", new() { ["responseId"] = response, ["text"] = "I’ll check the private route." });
        ReplyTool(engine, await Copilot(), CodeMode.Name, new() { ["code"] = """
            try { return await api.Communications.chatSend({ audience: "private", to: "ada", text: null }); }
            catch (error) { return error.toolResult; }
            """ });
        var invalid = await Copilot();
        Assert.AreEqual("invalid_arguments", ToolResult(invalid).GetString("code"));
        Send(invalid, blocked, "scene", to: null);
        var rejected = await Copilot();
        Assert.AreEqual("private_audience_required", ToolResult(rejected).GetString("code"));
        // A private route does not depend on a public scene identifier.
        var privateRequest = JsonValues.Serialize(new JsonObject { ["text"] = delivered, ["audience"] = "private", ["to"] = "ada" });
        ReplyTool(engine, rejected, CodeMode.Name, new() { ["code"] =
            "try { return await api.Communications.chatSend(" + privateRequest + "); } catch (error) { return error.toolResult; }" });
        var retry = await Copilot();
        var outcome = ToolResult(retry);
        Assert.AreEqual(privateRoute, outcome.GetBoolean("sent"));
        var ensemble = engine.Workspace.Chat.GetObject("ensemble");
        Assert.DoesNotContain(blocked, JsonValues.Serialize(ensemble));
        if (!privateRoute)
        {
            Assert.AreEqual("private_route_unavailable", outcome.GetString("code"));
            Send(retry, delivered, "scene", to: null);
            Assert.AreEqual("private_audience_required", ToolResult(await Copilot()).GetString("code"));
            Assert.DoesNotContain(delivered, JsonValues.Serialize(ensemble));
            return;
        }

        Assert.AreEqual("ada", outcome.GetString("to"));
        var reopened = new Workspace(root, seedDefaultPreset: false);
        reopened.Select(preset, room);
        var recovered = new EnsembleConversation(reopened);
        var privateChat = outcome.GetString("chat");
        Assert.AreEqual("ada", recovered.PrivateParticipant(privateChat));
        var message = recovered.Chat(privateChat).GetArray("messages").Single(item => item.GetString("content") == delivered);
        CollectionAssert.AreEqual(new[] { "ada" }, message.GetArray("_deliver_to").Select(item => JsonValues.GetText(item)).ToArray());
        Assert.IsFalse(message.GetBoolean("_deliver_env"));
        Assert.DoesNotContain(delivered, JsonValues.Serialize(recovered.Chat(shared)));
        Assert.DoesNotContain(delivered, JsonValues.Serialize(reopened.Chat.GetArray("messages")));

        string Restored(string participant)
        {
            var model = new ModelClient(new HostPort(_ => { }), () => new Provider("fixture", "Fixture", "openai", null, "", "fixture"));
            using var session = TestAgentSession.Open("chat", ":memory:", model, _ => { });
            recovered.RestoreDeliveries(participant, session);
            recovered.RestoreRoomMail(participant, session);
            return JsonValues.Serialize(new JsonArray(session.PendingSteers().Select(item => JsonValues.Clone(item.Input)).ToArray()));
        }
        StringAssert.Contains(Restored("ada"), delivered);
        Assert.DoesNotContain(delivered, Restored("bryn"));
        Assert.DoesNotContain(delivered, Restored(EnsembleConversation.EnvironmentAgent));
    }

    [TestMethod]
    public async Task CopilotFollowsSceneChangesAcrossDebugChatsAndQuestionsSurviveReopening()
    {
        var root = NewRoot();
        var preset = WriteEnsemblePreset(root);
        var workspace = new Workspace(root, seedDefaultPreset: false);
        workspace.UsePreset(preset);
        var config = (JsonObject)workspace.Config.DeepClone();
        config["copilot"] = new JsonObject { ["enabled"] = true, ["player_prompt"] = "Find the lost key." };
        config["ensemble"] = JsonNode.Parse("""
            {"agents":[{"id":"ada","name":"Ada"},{"id":"bryn","name":"Bryn"}],"groups":[{"id":"places","name":"Places","singleThreaded":true}],
             "private_chat_group":{"name":"Direct","prompt":"Keep messages private."},
             "player":{"id":"navigator","name":"Navigator","prompt":"Read the maps."},
             "chats":[{"name":"Bridge","group":"places","members":["ada"]},{"name":"Lab","group":"places","members":["ada"]}]}
            """);
        workspace.CommitConfig(config);

        await using var engine = new Engine(root, seedDefaultPreset: false);
        using var scripts = new PluginScripts();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var events = new List<JsonObject>();
        Configure(engine);
        async Task<JsonObject> Next(string kind, Func<JsonObject, bool>? match = null)
        {
            while (true)
            {
                foreach (var item in engine.Poll().OfType<JsonObject>())
                {
                    if (item.GetString("kind") == "error" && item.GetString("request") == "branch-while-copilot-runs")
                        Assert.Fail(item.GetString("message"));
                    if (item.GetString("kind") == "http_request")
                    {
                        if (Offers(item, "askQuestion") || Offers(item, "readyForCopilot")) events.Add(item);
                        else if (Offers(item, "roomProgress")) CompletePreparation(engine, item);
                        else Reply(engine, item, "");
                    }
                    else if (item.GetString("kind") is "plugin_script" or "plugin_isolate_close")
                        Process(engine, item, scripts, timeout.Token);
                    else events.Add(item);
                }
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

        engine.Dispatch(new() { ["op"] = "select_chat", ["preset"] = preset });
        var loaded = await Next("loaded");
        Assert.IsTrue(loaded.GetBoolean("copilot_enabled"));
        var room = loaded.GetObject("chat").GetString("id");
        string Scene(string name) => loaded.GetArray("ensemble_chats").Single(i => i.GetString("name") == name).GetString("id");
        var bridge = Scene("Bridge");
        var lab = Scene("Lab");
        void Dispatch(string op, string request, string conversation = "") => engine.Dispatch(new()
            { ["op"] = op, ["request"] = request, ["chat"] = room, ["preset"] = preset, ["conversation"] = conversation });
        Task<JsonObject> Selection(string request) => Next("ensemble_chat_loaded", item => item.GetString("request") == request);
        Task<JsonObject> Model() => Next("http_request", item => Offers(item, "askQuestion"));
        async Task ConfirmReadiness(string id, string? message = null, bool omitBrynConfirmation = false)
        {
            Task<JsonObject> Character(string name) => Next("http_request", item => Offers(item, "readyForCopilot") &&
                item.GetString("body").Contains("barrierId " + id, StringComparison.Ordinal) &&
                item.GetString("body").Contains("Your character is " + name + ".", StringComparison.Ordinal));
            ReplyTool(engine, await Character("Ada"), "readyForCopilot", new() { ["barrierId"] = id });
            var bryn = await Character("Bryn");
            bool WaitingOnlyForBryn()
            {
                var world = engine.Workspace;
                lock (world.RoomGate)
                {
                    var barrier = world.Chat.GetObject("_copilot").GetObject("readiness");
                    var pending = barrier.GetArray("pending");
                    return barrier.GetString("id") == id && pending.Count == 1 && JsonValues.GetText(pending[0]) == "bryn";
                }
            }
            var confirmed = await Next("tool_end", item => item.GetString("name") == "readyForCopilot" && WaitingOnlyForBryn());
            StringAssert.Contains(confirmed.GetString("text"), "\"ready\":true");
            Assert.IsFalse(events.Any(item => item.GetString("kind") == "http_request" && Offers(item, "askQuestion")),
                "Copilot must wait for the second character after the first character confirms.");
            if (omitBrynConfirmation)
            {
                Reply(engine, bryn, "");
                bryn = await Character("Bryn");
                Assert.IsFalse(events.Any(item => item.GetString("kind") == "http_request" && Offers(item, "askQuestion")),
                    "Finishing without the readiness tool must request another confirmation without releasing Copilot.");
            }
            if (message is not null)
            {
                ReplyTool(engine, bryn, "sendMessage", new() { ["to"] = "navigator", ["text"] = message });
                bryn = await Character("Bryn");
            }
            ReplyTool(engine, bryn, "readyForCopilot", new() { ["barrierId"] = id });
        }
        var first = await Model();
        StringAssert.Contains(first.GetString("body"), "Find the lost key.");
        StringAssert.Contains(first.GetString("body"), "Your character is Navigator. Your agent ID is navigator.");
        Assert.IsFalse(first.GetString("body").Contains("CopilotAgent", StringComparison.Ordinal));

        Dispatch("select_ensemble_chat", "spectate", bridge);
        Assert.IsFalse((await Selection("spectate")).GetBoolean("copilot_camera"));
        ReplyTool(engine, first, "chatJoin", new() { ["chat"] = lab, ["note"] = "I walk to the lab." });
        var second = await Model();
        var focus = await Next("copilot_state", item => item.GetString("scene") == lab);
        Assert.AreEqual("Lab", focus.GetString("scene_name"));
        var refocused = await Next("ensemble_chat_loaded", item => item.GetBoolean("copilot_refocus"));
        Assert.IsTrue(refocused.GetBoolean("copilot_camera"));
        Assert.AreEqual(lab, refocused.GetString("conversation"));
        var membership = await Next("ensemble_chats", item => item.GetArray("items").Any(
            chat => chat.GetString("id") == lab && chat.GetBoolean("player_joined")));
        Assert.IsFalse(membership.GetArray("items").Single(chat => chat.GetString("id") == bridge).GetBoolean("player_joined"));

        Dispatch("show_copilot", "camera");
        var camera = await Selection("camera");
        Assert.IsTrue(camera.GetBoolean("copilot_camera"));
        Assert.AreEqual(lab, camera.GetString("conversation"));
        engine.Dispatch(new() { ["op"] = "open_ensemble_dm", ["request"] = "debug", ["chat"] = room,
            ["preset"] = preset, ["participant"] = "ada" });
        Assert.AreEqual("ada", (await Selection("debug")).GetString("private_participant"));
        ReplyTool(engine, second, "chatJoin", new() { ["chat"] = bridge });
        var third = await Model();
        var moved = await Next("ensemble_chat_loaded", item => item.GetBoolean("copilot_camera") && item.GetString("conversation") == bridge);
        Assert.AreEqual(room, moved.GetString("chat"));
        Assert.IsTrue(moved.GetBoolean("copilot_refocus"));
        Assert.IsFalse(moved.ContainsKey("private_participant"));
        ReplyTool(engine, third, "askQuestion", new()
        {
            ["question"] = "How should we proceed?",
            ["pauseType"] = "visible",
            ["options"] = JsonNode.Parse("""[{"id":"crew","text":"Ask the crew"},{"id":"cabinet","text":"Open the cabinet"}]""")
        });
        var question = await Next("copilot_state", item => item["question"] is JsonObject);
        var prompt = question.GetObject("question");
        var questionId = prompt.GetString("id");
        Assert.IsGreaterThan(0, prompt.GetInt32("reveal_ms"));
        var firstOption = prompt.GetArray("options")[0];
        Assert.IsGreaterThan(0, firstOption.GetInt32("label_reveal_ms"));
        Assert.AreEqual("crew", firstOption.GetString("id"));
        Assert.IsFalse(prompt.ContainsKey("_reveal_started_ms"));
        engine.Dispatch(new() { ["op"] = "room_reading_speed", ["characters_per_second"] = 80 });
        var steer = new JsonObject { ["op"] = "copilot_input", ["chat"] = room, ["preset"] = preset, ["text"] = "Search the lockers instead." };
        Assert.ThrowsExactly<InvalidOperationException>(() => engine.Dispatch(steer));

        engine.Dispatch(new() { ["op"] = "home", ["preset"] = preset });
        await Next("home");
        events.RemoveAll(item => item.GetString("kind") is "copilot_state" or "http_request");
        engine.Dispatch(new() { ["op"] = "select_chat", ["preset"] = preset, ["id"] = room });
        await Next("loaded");
        await Next("copilot_state", item => item.GetObject("question").GetString("id") == questionId && !item.GetBoolean("working"));
        void Pause(bool paused) => engine.Dispatch(new() { ["op"] = "set_room_paused", ["preset"] = preset, ["chat"] = room, ["paused"] = paused });
        Pause(true);
        await Next("room_pause", item => item.GetBoolean("paused"));
        var decisionInput = (JsonObject)steer.DeepClone();
        decisionInput["op"] = "answer_room_question";
        decisionInput["question"] = questionId;
        Assert.ThrowsExactly<InterfaceError>(() => engine.Dispatch(decisionInput));
        Pause(false);
        await Next("room_pause", item => !item.GetBoolean("paused"));
        engine.Dispatch(decisionInput);
        var recovered = await Next("http_request", item => Offers(item, "askQuestion") &&
            item.GetString("body").Contains("A player decision was restored.", StringComparison.Ordinal));
        var taskId = engine.Workspace.Pacing.CurrentQuestion!.TaskId;
        ReplyTool(engine, recovered, CodeMode.Name, new() { ["code"] = $$"""
            const task = await (await api.Skills.open('Outbox')).getTask({id:'{{taskId}}'});
            const decision = await task.controller.waitForAnswer();
            await task.controller.proceed();
            return decision;
            """ });
        var recoveredDecision = await Model();
        StringAssert.Contains(recoveredDecision.GetString("body"), "Search the lockers instead.");
        Assert.IsFalse(recoveredDecision.GetString("body").Contains("Current responseId:", StringComparison.Ordinal));
        engine.Dispatch(steer);
        var answer = await Model();
        StringAssert.Contains(answer.GetString("body"), "Search the lockers instead.");
        StringAssert.Contains(answer.GetString("body"), "call resumeRoom");
        await Next("copilot_state", item => item.GetBoolean("awaiting_status") && item.GetBoolean("response_started"));
        const string acknowledgement = "I'll search the lockers first.";
        var responseId = CopilotResponseId(answer);
        StringAssert.Contains(answer.GetString("body"), "brief, specific acknowledgment");
        foreach (var update in new[] { "Got it, the lockers.", "I'm checking the locker numbers." })
        {
            ReplyTool(engine, answer, "updateCopilotStatus", new()
                { ["text"] = update, ["responseId"] = responseId });
            var progress = await Next("copilot_state", item => item.GetString("status") == update);
            Assert.AreEqual("temporary", progress.GetString("status_style"));
            Assert.IsTrue(progress.GetBoolean("awaiting_status"));
            Assert.IsTrue(progress.GetBoolean("response_acknowledged"));
            Assert.IsFalse(progress.GetBoolean("waiting_for_characters"));
            answer = await Model();
        }
        ReplyTool(engine, answer, "updateCopilotStatus", new() { ["style"] = "detailed", ["text"] = acknowledgement, ["responseId"] = responseId });
        await Next("copilot_state", item => item.GetBoolean("awaiting_status") && item.GetString("status") == acknowledgement);
        var inFlight = await Model();
        Pause(true);
        await Next("room_pause", item => item.GetBoolean("paused"));
        ReplyTool(engine, inFlight, "chatSend", new() { ["chat"] = bridge, ["text"] = "I search the lockers.", ["audience"] = "scene" });
        Assert.IsTrue(engine.Workspace.Pacing.PlayerPaused);
        Pause(false);
        await Next("room_pause", item => !item.GetBoolean("paused"));
        Assert.IsTrue(engine.Workspace.Pacing.IsPaused, "The response still holds the room after the independent manual pause is released.");
        var posted = await Next("ensemble_message", item => item.GetObject("item").GetString("content") == "I search the lockers.");
        Assert.AreEqual("navigator", posted.GetObject("item").GetString("participant"));
        await Next("copilot_state", item => item.GetBoolean("awaiting_status") && item.GetString("preview") == "I search the lockers.");
        ReplyTool(engine, await Model(), "resumeRoom", new() { ["responseId"] = responseId });
        await Next("copilot_state", item => !item.GetBoolean("awaiting_status") && item.GetString("status") == acknowledgement);
        Assert.ThrowsExactly<InvalidOperationException>(() => engine.Dispatch(decisionInput));
        Dispatch("copilot_history", "history");
        var history = (await Next("copilot_history")).GetArray("items");
        CollectionAssert.AreEqual(new[] { "Lab", "Bridge" }, history.Where(row => row.GetString("kind") == "copilot_scene")
            .Select(row => row.GetString("name")).ToArray());
        Assert.AreEqual("Lab", history[0].GetArray("locations")[0]!.GetValue<string>());
        var checkpoint = history.Single(row => row.GetObject("block").GetString("content") == "I search the lockers.");
        Assert.AreEqual(bridge, checkpoint.GetString("branch_conversation"));
        Assert.IsTrue(history.Any(row => row.GetString("kind") == "copilot_status" &&
            row.GetString("style") == "detailed" && row.GetString("text") == acknowledgement));
        Assert.IsFalse(history.Any(row => row.GetObject("block").GetString("tool").Length > 0));
        engine.Dispatch(new() { ["op"] = "copilot_history", ["chat"] = room, ["preset"] = preset, ["trace"] = true });
        var trace = (await Next("copilot_history")).GetArray("items");
        Assert.IsTrue(trace.Any(row => row.GetObject("block").GetString("tool") == "askQuestion"));
        Assert.IsTrue(trace.Any(row => row.GetObject("block").GetString("tool") == "updateCopilotStatus"));
        Assert.AreEqual(bridge, trace.Single(row => row.GetString("id") == checkpoint.GetString("id"))
            .GetString("branch_conversation"));

        steer["text"] = "Find whoever has the key.";
        engine.Dispatch(steer);
        await Next("copilot_state", item => item.GetBoolean("response_queued") && item.GetBoolean("waiting_for_characters"));
        steer["text"] = "Keep the lockers open for the crew.";
        engine.Dispatch(steer);
        await ConfirmReadiness(responseId, omitBrynConfirmation: true);
        await Next("copilot_state", item => item.GetBoolean("response_queued") && item.GetBoolean("awaiting_status") &&
            !item.GetBoolean("waiting_for_characters"));
        var next = await Model();
        await Next("copilot_state", item => item.GetBoolean("working") && item.GetBoolean("awaiting_status") &&
            item.GetBoolean("response_started") && !item.GetBoolean("response_queued") && !item.GetBoolean("waiting_for_characters"));
        StringAssert.Contains(next.GetString("body"), "Find whoever has the key.");
        StringAssert.Contains(next.GetString("body"), "Keep the lockers open for the crew.");
        var steerId = CopilotResponseId(next);
        Assert.AreNotEqual(responseId, steerId);
        ReplyTool(engine, next, "updateCopilotStatus", new() { ["text"] = "I'll ask the crew.", ["responseId"] = steerId });
        ReplyTool(engine, await Model(), "resumeRoom", new() { ["responseId"] = responseId });
        ReplyTool(engine, await Model(), "chatSend", new() { ["chat"] = bridge, ["text"] = "Who has the key?", ["audience"] = "scene" });
        await Next("ensemble_message", item => item.GetObject("item").GetString("content") == "Who has the key?");
        await Next("copilot_state", item => item.GetBoolean("awaiting_status") && item.GetString("preview") == "Who has the key?");
        ReplyTool(engine, await Model(), "resumeRoom", new() { ["responseId"] = steerId });
        await Next("copilot_state", item => !item.GetBoolean("awaiting_status") && item.GetString("status") == "I'll ask the crew.");
        steer["text"] = "Ask me to choose whom to question.";
        engine.Dispatch(steer);
        await ConfirmReadiness(steerId);
        var nextSteer = await Model();
        var nextSteerId = CopilotResponseId(nextSteer);
        ReplyTool(engine, nextSteer, "updateCopilotStatus", new() { ["text"] = "I'll offer you a choice.", ["responseId"] = nextSteerId });
        ReplyTool(engine, await Model(), "resumeRoom", new() { ["responseId"] = nextSteerId });
        await Next("copilot_state", item => !item.GetBoolean("awaiting_status") && item.GetString("status") == "I'll offer you a choice.");
        // A subsequent autonomous turn may ask a new question once the response pause ends.
        const string crewCue = "Ask which crew member should be questioned.";
        await ConfirmReadiness(nextSteerId, crewCue);
        var questionTurn = await Model();
        StringAssert.Contains(questionTurn.GetString("body"), crewCue);
        ReplyTool(engine, questionTurn, CodeMode.Name, new()
        {
            ["code"] = """
                const room = await api.Skills.open('EnsembleChats');
                const task = await room.askQuestion({question:'Whom should we ask?', pauseType:'visible',
                  options:[{id:'ada',text:'Ask Ada'},{id:'bryn',text:'Ask Bryn'}]});
                const decision = await task.controller.waitForAnswer();
                await task.controller.proceed();
                return decision;
                """
        });
        var choice = await Next("copilot_state", item => item.GetObject("question").GetString("question") == "Whom should we ask?");
        engine.Dispatch(new() { ["op"] = "answer_room_question", ["preset"] = preset, ["chat"] = room,
            ["question"] = choice.GetObject("question").GetString("id"), ["optionId"] = "bryn" });
        var selected = await Model();
        StringAssert.Contains(selected.GetString("body"), "Ask Bryn");
        engine.Dispatch(new() { ["op"] = "copilot_input", ["chat"] = room, ["preset"] = preset,
            ["text"] = "Keep me informed about Bryn." });
        var redirected = await Model();
        StringAssert.Contains(redirected.GetString("body"), "Keep me informed about Bryn.");
        Reply(engine, redirected, "I'll ask Bryn.");
        var completed = await Next("copilot_state", item => !item.GetBoolean("awaiting_status") && item.GetString("status") == "I'll ask Bryn.");
        Assert.AreEqual("detailed", completed.GetString("status_style"));
        Assert.IsFalse(completed.GetBoolean("waiting_for_characters"), "A private reply without a Room action must release the response without waking the characters.");
        using var replyTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await engine.Workspace.Pacing.WaitForRoom(replyTimeout.Token);

        engine.Dispatch(new() { ["op"] = "copilot_input", ["chat"] = room, ["preset"] = preset,
            ["text"] = "Please keep checking the lockers." });
        var activeReply = await Model();
        StringAssert.Contains(activeReply.GetString("body"), "Please keep checking the lockers.");
        engine.Dispatch(new() { ["op"] = "branch", ["chat"] = room, ["preset"] = preset,
            ["request"] = "branch-while-copilot-runs", ["block"] = checkpoint.GetString("id"),
            ["conversation"] = bridge, ["mode"] = "edit", ["agent"] = "chat" });
        var opened = await Next("ensemble_branch_opened");
        Assert.AreNotEqual(room, opened.GetString("chat"));
        Assert.AreEqual(bridge, opened.GetString("conversation"));
        var copied = new EnsembleConversation(engine.Workspace).Blocks(bridge);
        Assert.IsFalse(copied.Any(block => block.GetString("id") == checkpoint.GetString("id")));
        Assert.AreEqual("I search the lockers.", engine.Workspace.Chat.GetObject("draft").GetString("text"));
        Assert.AreEqual(bridge, engine.Workspace.Chat.GetObject("draft").GetString("conversation"));
        Assert.IsFalse(copied.Any(block => block.GetString("content") == "Who has the key?"));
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

    [TestMethod]
    public async Task LongDirectCopilotRepliesKeepTheCompletePrivateHistory()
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
        var opening = await NextModel(engine, scripts, events.Add);
        var room = events.Single(item => item.GetString("kind") == "loaded").GetObject("chat").GetString("id");
        Reply(engine, opening, "");
        engine.Dispatch(new() { ["op"] = "copilot_input", ["chat"] = room, ["preset"] = preset, ["text"] = "What did you find?" });
        var request = await NextPrivateRequest(engine, scripts, events, "What did you find?");
        StringAssert.Contains(request.GetString("body"), "What did you find?");
        var head = new string('A', 1198);
        var reply = head + "🧪 The lab is ready.";
        Reply(engine, request, reply);
        JsonObject finished;
        do { finished = await Until(engine, "copilot_state", scripts); }
        while (finished.GetBoolean("awaiting_status") || finished.GetString("status_id").Length == 0);
        Assert.AreEqual(head + "…", finished.GetString("status"));
        engine.Dispatch(new() { ["op"] = "copilot_history", ["chat"] = room, ["preset"] = preset });
        var history = (await Until(engine, "copilot_history", scripts)).GetArray("items");
        Assert.AreEqual(reply, history.Single(item => item.GetString("kind") == "copilot_status").GetString("text"));
    }

    [TestMethod]
    public async Task CopilotResponsePausesRoomPeersButLetsCopilotUseItsTools()
    {
        var world = new Workspace(NewRoot(), seedDefaultPreset: false);
        world.Config["copilot"] = new JsonObject { ["enabled"] = true };
        var player = new JsonObject { ["awaiting_status"] = true };
        world.Chat["_copilot"] = player;
        var pacing = world.Pacing;
        pacing.Activate();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var ordinaryModel = pacing.WaitForRoom(timeout.Token);
        var environmentTool = pacing.Execute(RoomPacing.Effect.None, () => Task.FromResult("searched"), timeout.Token);
        Assert.IsFalse(ordinaryModel.IsCompleted);
        Assert.IsFalse(environmentTool.IsCompleted);
        Assert.IsTrue(pacing.WaitForRoom(timeout.Token, copilotResponse: true).IsCompletedSuccessfully);
        Assert.AreEqual("sent", await pacing.Execute(RoomPacing.Effect.Post, () => Task.FromResult("sent"), timeout.Token,
            copilotResponse: true));
        Assert.IsFalse(environmentTool.IsCompleted);
        lock (world.RoomGate)
        {
            player.Remove("awaiting_status");
            pacing.Changed();
        }
        await ordinaryModel;
        Assert.AreEqual("searched", await environmentTool);
    }

    [TestMethod]
    [DataRow(null, false)]
    [DataRow("compact", false)]
    [DataRow("full", true)]
    [DataRow("temporary", false)]
    [DataRow("detailed", true)]
    public async Task PreviousUpdateControlsRevealAndCancellation(string? legacyStyle, bool waits)
    {
        var world = new Workspace(NewRoot(), seedDefaultPreset: false);
        world.Config["copilot"] = new JsonObject { ["enabled"] = true };
        var state = new JsonObject { ["awaiting_status"] = true, ["status"] = "Prior update",
            ["status_started_ms"] = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), ["status_reveal_ms"] = 60_000 };
        if (legacyStyle is not null) state["status_style"] = legacyStyle;
        world.Chat["_copilot"] = state;
        var pacing = world.Pacing;
        pacing.Activate();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        Task<string> Update(string text, CancellationToken token) =>
            pacing.Execute(RoomPacing.Effect.Status, () =>
            {
                state["status"] = text;
                return Task.FromResult(text);
            }, token, copilotResponse: true);

        using var cancel = new CancellationTokenSource();
        if (!waits)
        {
            Assert.AreEqual("Next", await Update("Next", timeout.Token));
            return;
        }
        var cancelled = Update("Cancelled", cancel.Token);
        Assert.IsFalse(cancelled.IsCompleted);
        cancel.Cancel();
        await Assert.ThrowsAsync<OperationCanceledException>(() => cancelled);
        Assert.AreEqual("Prior update", state.GetString("status"));

        var next = Update("Next", timeout.Token);
        Assert.IsFalse(next.IsCompleted);
        lock (world.RoomGate)
        {
            state["status_reveal_ms"] = 0;
            state["status_read_until_ms"] = DateTimeOffset.UtcNow.AddMinutes(1).ToUnixTimeMilliseconds();
            pacing.Changed();
        }
        Assert.AreEqual("Next", await next);
        Assert.AreEqual("Final", await Update("Final", timeout.Token));
    }

    [TestMethod]
    public async Task FullReadingDelaysAutonomousStoryActionsButLetsCopilotCompleteTheActiveReply()
    {
        var world = new Workspace(NewRoot(), seedDefaultPreset: false);
        world.Config["copilot"] = new JsonObject { ["enabled"] = true };
        var response = new JsonObject { ["status_read_until_ms"] = DateTimeOffset.UtcNow.AddMinutes(1).ToUnixTimeMilliseconds() };
        world.Chat["_copilot"] = response;
        var pacing = world.Pacing;
        pacing.Activate();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));

        Task<string> CopilotTool(string name, SkillBehavior behavior = default) => pacing.Execute(behavior.Effect, () => Task.FromResult(name), timeout.Token, copilotResponse: true);
        var autonomousPost = CopilotTool("chatSend", EnsembleChatsSkill.MethodChatSend.Behavior);
        var autonomousMove = CopilotTool("chatJoin", EnsembleChatsSkill.MethodChatJoin.Behavior);
        var questionAction = EnsembleChatsSkill.MethodAskQuestion.Bind<QuestionController>(
            (_, _) => throw new InvalidOperationException());
        var question = CopilotTool("askQuestion", questionAction.Behavior);
        Assert.IsFalse(autonomousPost.IsCompleted);
        Assert.IsFalse(autonomousMove.IsCompleted);
        Assert.IsFalse(question.IsCompleted);
        Assert.AreEqual("view_asset", await CopilotTool("view_asset"));

        lock (world.RoomGate)
        {
            response["awaiting_status"] = true;
            pacing.Changed();
        }
        Assert.AreEqual("chatSend", await autonomousPost);
        Assert.AreEqual("chatJoin", await autonomousMove);
        Assert.AreEqual("resumeRoom", await CopilotTool("resumeRoom", PlayerChatsSkill.MethodResumeRoom.Behavior));
        Assert.IsFalse(question.IsCompleted);

        lock (world.RoomGate)
        {
            response.Remove("awaiting_status");
            response.Remove("status_read_until_ms");
            pacing.Changed();
        }
        Assert.AreEqual("askQuestion", await question);
    }

    [TestMethod]
    public async Task ManualPauseAndCopilotReadingTimeBothHaveToReleaseRoomPeers()
    {
        var world = new Workspace(NewRoot(), seedDefaultPreset: false);
        world.Config["copilot"] = new JsonObject { ["enabled"] = true };
        var pacing = world.Pacing;
        pacing.Activate();
        var state = new JsonObject { ["status_read_until_ms"] = DateTimeOffset.UtcNow.AddSeconds(10).ToUnixTimeMilliseconds() };
        world.Chat["_copilot"] = state;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var peer = pacing.WaitForRoom(timeout.Token);
        Assert.IsTrue(pacing.WaitForRoom(timeout.Token, copilotResponse: true).IsCompletedSuccessfully);
        pacing.SetPlayerPaused(true);
        var copilot = pacing.WaitForRoom(timeout.Token, copilotResponse: true);
        Assert.IsFalse(copilot.IsCompleted);
        pacing.SetPlayerPaused(false);
        await copilot;
        Assert.IsFalse(peer.IsCompleted);

        pacing.SetPlayerPaused(true);
        lock (world.RoomGate)
        {
            state["status_read_until_ms"] = DateTimeOffset.UtcNow.AddMilliseconds(200).ToUnixTimeMilliseconds();
            pacing.Changed();
        }
        pacing.SetPlayerPaused(false);
        await peer;
        Assert.IsFalse(pacing.IsPaused);
    }
}
