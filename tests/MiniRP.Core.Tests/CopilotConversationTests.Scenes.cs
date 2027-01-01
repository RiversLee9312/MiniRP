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

public sealed partial class CopilotConversationTests
{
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
}
