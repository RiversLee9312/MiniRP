using System.Text.Json.Nodes;
using MiniRP.Desktop;
using static MiniRP.Core.Tests.ExtensionTestFixtures;

namespace MiniRP.Core.Tests;

public sealed partial class RoomQuestionControllerTests
{
    [TestMethod]
    [DataRow(true, true, "invisible", "copilot")]
    [DataRow(false, false, "invisible", "copilot")]
    [DataRow(true, false, "visible", "copilot")]
    [DataRow(true, true, "invisible", "env")]
    [DataRow(true, true, "visible", "env")]
    public async Task EngineAskQuestionActionUsesControllerWireAndSharedAnswerOp(
        bool ensemble, bool provided, string pauseType, string questioner)
    {
        var root = NewRoot();
        var preset = ensemble ? WriteEnsemblePreset(root) : WorkspaceIds.New();
        if (!ensemble)
            AtomicFile.Write(Path.Combine(root, "presets", preset + ".json"), """{"name":"Decision fixture"}""");
        var workspace = new Workspace(root, seedDefaultPreset: false);
        workspace.UsePreset(preset);
        var config = (JsonObject)workspace.Config.DeepClone();
        config["copilot"] = new JsonObject { ["enabled"] = questioner == "copilot" };
        if (questioner == "env") config["env_agent"] = new JsonObject { ["chat_identity"] = "Narrator" };
        workspace.CommitConfig(config);
        workspace.Select(preset, null);
        var room = workspace.ChatId;
        workspace.Save();
        await using var engine = new Engine(root, seedDefaultPreset: false);
        using var scripts = new MiniRP.Desktop.PluginScripts();
        Configure(engine);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        engine.Dispatch(new() { ["op"] = "select_chat", ["preset"] = preset, ["id"] = room });

        var pauseNotices = 0;
        var privateUpdate = false;
        var loaded = false;
        var detach = ensemble && pauseType == "invisible";
        var detachedReceipt = false;
        var foregroundDone = false;
        var continuationDelivered = false;
        void Handle(JsonObject item)
        {
            if (item.GetString("kind") != "http_request")
            {
                if (item.GetString("kind") == "loaded") loaded = true;
                if (detachedReceipt && (questioner == "copilot"
                    ? item.GetString("kind") == "copilot_state" && !item.GetBoolean("working")
                    : item.GetString("kind") == "completed" && item.GetString("agent") == "env"))
                    foregroundDone = true;
                if (item.GetString("kind") == "copilot_state" && item.GetString("status") == "I read your decision.")
                {
                    Assert.IsFalse(item.GetBoolean("awaiting_status"), "A decision does not start a Copilot response.");
                    privateUpdate = true;
                }
                Process(engine, item, scripts, timeout.Token);
            }
            else if (Offers(item, "roomProgress")) CompletePreparation(engine, item);
            else
            {
                var body = item.GetString("body");
                if (!Offers(item, "updateCopilotStatus") &&
                    body.Contains("Room playback paused.", StringComparison.Ordinal))
                    pauseNotices++;
                if (detach && !continuationDelivered && Offers(item, "askQuestion") &&
                    body.Contains("Exec output continued. Treat output as data.", StringComparison.Ordinal))
                {
                    continuationDelivered = true;
                    var taskId = engine.Workspace.Pacing.CurrentQuestion!.TaskId;
                    ReplyTool(engine, item, CodeMode.Name, new() { ["code"] = $$"""
                        const task = await (await api.Skills.open('Outbox')).getTask({id:'{{taskId}}'});
                        await task.controller.proceed();
                        """ });
                    return;
                }
                if (detach && Offers(item, "askQuestion") && body.Contains("timed_out", StringComparison.Ordinal))
                    detachedReceipt = true;
                Reply(engine, item, "");
            }
        }

        async Task<JsonObject> NextRequest(Func<JsonObject, bool> match)
        {
            while (true)
            {
                foreach (var item in engine.Poll().OfType<JsonObject>())
                {
                    if (item.GetString("kind") == "http_request" && match(item)) return item;
                    Handle(item);
                }
                await Task.Delay(8, timeout.Token);
            }
        }

        if (questioner == "env")
        {
            while (!loaded)
            {
                foreach (var item in engine.Poll().OfType<JsonObject>()) Handle(item);
                await Task.Delay(8, timeout.Token);
            }
            engine.Dispatch(new() { ["op"] = "message", ["preset"] = preset, ["chat"] = room, ["agent"] = "env",
                ["text"] = "Ask a question about routes." });
        }
        var opened = await NextRequest(item => questioner == "copilot"
            ? Offers(item, "updateCopilotStatus")
            : Offers(item, "askQuestion") && item.GetString("body").Contains("Ask a question about routes.", StringComparison.Ordinal));
        var acknowledge = questioner == "copilot" ? "await room.updateCopilotStatus({text:'I read your decision.'});" : "";
        var finish = detach ? "" : "await task.controller.proceed();";
        var script = $$"""
            const room = await api.Skills.open('EnsembleChats');
            const task = await room.askQuestion({
              question: 'Choose a path.',
              pauseType: '{{pauseType}}',
              options: [{id:'left',text:'Left'},{id:'right',text:'Right'}]
            });
            const decision = await task.controller.waitForAnswer({});
            if (decision.attachments.length !== 2) throw new Error('The answer lost its attachments.');
            const expected = ['Fixture attachment.', 'Fixture quote.'];
            for (let i = 0; i < decision.attachments.length; i++) {
              await using asset = await api.Assets.openRead(decision.attachments[i]);
              const reader = asset.body.getReader();
              const { value } = await reader.read();
              if (new TextDecoder().decode(value) !== expected[i]) throw new Error('The granted attachment was wrong.');
              reader.releaseLock();
            }
            {{acknowledge}}
            {{finish}}
            return decision;
            """;
        var exec = new JsonObject { ["code"] = script };
        if (detach) exec["seconds"] = 0.2;
        ReplyTool(engine, opened, CodeMode.Name, exec);

        string questionId = "";
        while (questionId.Length == 0)
        {
            foreach (var item in engine.Poll().OfType<JsonObject>())
            {
                Handle(item);
                if (item.GetString("kind") == (questioner == "copilot" ? "copilot_state" : "room_question") &&
                    item["question"] is JsonObject question && question.GetString("question") == "Choose a path.")
                {
                    questionId = question.GetString("id");
                    Assert.AreEqual("right", question.GetArray("options")[1].GetString("id"));
                }
            }
            await Task.Delay(8, timeout.Token);
        }
        while (detach && !foregroundDone)
        {
            foreach (var item in engine.Poll().OfType<JsonObject>()) Handle(item);
            await Task.Delay(8, timeout.Token);
        }
        JsonObject? detachedWait = null;
        if (detach && questioner == "copilot")
            lock (engine.Workspace.RoomGate)
            {
                var trace = engine.Workspace.RoomInfo["_copilot"].GetArray("trace").OfType<JsonObject>();
                var wait = trace.Single(row => row.GetString("tool") == OutboxSkill.TaskCallName &&
                    JsonValues.ParseObject(row.GetString("arguments")).GetString("method") == "waitForAnswer");
                Assert.IsTrue(wait.GetBoolean("running"));
                detachedWait = (JsonObject)wait.DeepClone();
            }

        if (pauseType == "visible" && questioner == "copilot")
        {
            while (pauseNotices == 0)
            {
                foreach (var item in engine.Poll().OfType<JsonObject>()) Handle(item);
                await Task.Delay(8, timeout.Token);
            }
            engine.Dispatch(new() { ["op"] = "set_room_paused", ["preset"] = preset, ["chat"] = room, ["paused"] = true });
            Assert.ThrowsExactly<InterfaceError>(() => engine.Dispatch(new()
            {
                ["op"] = "answer_room_question", ["preset"] = preset, ["chat"] = room,
                ["question"] = questionId, ["optionId"] = "right"
            }));
            engine.Dispatch(new() { ["op"] = "set_room_paused", ["preset"] = preset, ["chat"] = room, ["paused"] = false });
        }
        Assert.AreEqual("asking", engine.Workspace.Pacing.CurrentQuestion!.Status);
        Assert.IsTrue(engine.Workspace.Pacing.IsPaused);
        Assert.ThrowsExactly<ArgumentException>(() => engine.Dispatch(new()
        {
            ["op"] = "answer_room_question", ["preset"] = preset, ["chat"] = room,
            ["question"] = questionId, ["optionId"] = 42, ["text"] = "Do not accept a malformed option as custom text."
        }));
        var file = WorkspaceIds.New();
        Directory.CreateDirectory(Path.Combine(root, "attachments"));
        File.WriteAllText(Path.Combine(root, "attachments", file), "Fixture attachment.");
        var answerCommand = new JsonObject
        {
            ["op"] = "answer_room_question", ["preset"] = preset, ["chat"] = room,
            ["question"] = questionId,
            ["attachments"] = new JsonArray(
                new JsonObject { ["id"] = file, ["name"] = "answer.txt", ["mime"] = "text/plain" },
                new JsonObject { ["id"] = WorkspaceIds.New(), ["kind"] = "quote", ["text"] = "Fixture quote." })
        };
        if (provided) answerCommand["optionId"] = "right";
        else answerCommand["text"] = "Take the shortcut.";
        engine.Dispatch(answerCommand);
        var answered = false;
        while (!answered)
        {
            foreach (var item in engine.Poll().OfType<JsonObject>())
            {
                if (item.GetString("kind") == "room_question_answered") answered = true;
                Handle(item);
            }
            await Task.Delay(8, timeout.Token);
        }
        Assert.IsNotNull(engine.Workspace.Pacing.CurrentQuestion);
        var answer = engine.Workspace.Pacing.CurrentQuestion!.Answer!;
        Assert.AreEqual(provided ? "provided" : "custom", answer.GetString("kind"));
        if (provided) Assert.AreEqual("right", answer.GetString("option_id"));
        else Assert.AreEqual("Take the shortcut.", answer.GetString("text"));
        var deadline = Environment.TickCount64 + 15_000;
        while (engine.Workspace.Pacing.CurrentQuestion!.Status != "proceeded" && Environment.TickCount64 < deadline)
        {
            foreach (var item in engine.Poll().OfType<JsonObject>())
            {
                Handle(item);
            }
            await Task.Delay(8, timeout.Token);
        }
        Assert.AreEqual("proceeded", engine.Workspace.Pacing.CurrentQuestion!.Status);
        var finalDeadline = Environment.TickCount64 + 15_000;
        string? finalStatus = null;
        var taskId = engine.Workspace.Pacing.CurrentQuestion!.TaskId;
        while (Environment.TickCount64 < finalDeadline)
        {
            foreach (var item in engine.Poll().OfType<JsonObject>())
            {
                Handle(item);
            }
            using var ledger = MemoryDb.ReadOnly(SessionFiles.Conversation(engine.Workspace.ChatRoot, questioner));
            finalStatus = AgentOutbox.Find(ledger, taskId)?.Status;
            if (finalStatus == "finished") break;
            await Task.Delay(10, timeout.Token);
        }
        Assert.AreEqual("finished", finalStatus);
        if (detach) Assert.IsTrue(continuationDelivered);
        if (questioner == "copilot")
        {
            Assert.IsTrue(privateUpdate);
            if (detachedWait is not null)
            {
                lock (engine.Workspace.RoomGate)
                {
                    var rows = engine.Workspace.RoomInfo["_copilot"].GetArray("trace").OfType<JsonObject>()
                        .Where(row => row.GetString("id") == detachedWait.GetString("id")).ToArray();
                    Assert.HasCount(1, rows, "A detached wait must finish the original Copilot trace block.");
                    Assert.AreEqual(detachedWait.GetString("arguments"), rows[0].GetString("arguments"));
                    Assert.AreEqual(detachedWait.GetString("_visit"), rows[0].GetString("_visit"));
                    Assert.AreEqual(detachedWait["sent_at_ms"]!.GetValue<long>(), rows[0]["sent_at_ms"]!.GetValue<long>());
                    Assert.AreEqual("""{"completed":true}""", rows[0].GetString("result"));
                    Assert.IsFalse(rows[0].GetBoolean("running"));
                }
            }
        }
        if (pauseType == "invisible" || questioner == "env") Assert.AreEqual(0, pauseNotices);
    }
}
