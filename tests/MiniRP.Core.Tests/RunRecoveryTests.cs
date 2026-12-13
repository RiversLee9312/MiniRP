using System.Text.Json.Nodes;

namespace MiniRP.Core.Tests;

[TestClass]
public sealed class RunRecoveryTests
{
    [TestMethod]
    public void ForegroundServiceKeepsOnlyPreviouslyStartedRuns()
    {
        var factory = new AgentSession.Factory(new HostPort(_ => { }), null, null, () => "");
        var running = factory.ForegroundToken();
        factory.SetForeground(false, keepActiveRuns: true);
        Assert.IsFalse(running.IsCancellationRequested);
        Assert.IsTrue(factory.ForegroundToken().IsCancellationRequested);
        factory.SetForeground(false);
        Assert.IsTrue(running.IsCancellationRequested);
        factory.SetForeground(true);
        Assert.IsFalse(factory.ForegroundToken().IsCancellationRequested);
    }

    [TestMethod]
    public void JournalReplaysOnlyUnsavedDeltasAndRepairsCompletedToolReceipts()
    {
        var directory = Directory.CreateTempSubdirectory("minirp-trace-journal-");
        try
        {
            var root = directory.FullName;
            var journalPath = Path.Combine(root, "trace.jsonl");
            var journal = new RunTraceJournal(journalPath, root);
            var preset = WorkspaceIds.New();
            var relative = $"preset_sessions/{preset}/agent.sqlite";
            var path = Path.Combine(root, relative);
            var call = WorkspaceIds.New();
            using (var outbox = new MemoryDb(path))
                outbox.WriteInternal((AgentRun.Calls + call, """{"status":"completed","result":"Recovered tool receipt","plain":true}"""));
            var sceneId = WorkspaceIds.New();
            var transcript = new JsonArray();
            var snapshot = new JsonObject { ["scenes"] = new JsonArray(new JsonObject { ["id"] = sceneId, ["blocks"] = transcript }) };
            var blocks = new Dictionary<string, JsonObject>();
            void Record(JsonObject item) => Assert.IsTrue(TranscriptTrace.Record(item, blocks, transcript, journal));
            JsonObject Delta(string text) => new() { ["kind"] = "delta", ["agent"] = "PresetAgent", ["block"] = "thought",
                ["type"] = "reasoning", ["text"] = text };
            Record(Delta("before"));
            var saved = snapshot.DeepClone();
            File.AppendAllText(journalPath, """{"position":"partial""");
            Record(Delta(" after"));
            Record(new() { ["kind"] = "turn_end", ["block"] = "thought", ["interrupted"] = true, ["retrying"] = true });
            Record(new() { ["kind"] = "tool_start", ["agent"] = "PresetAgent", ["block"] = "tool", ["name"] = "inspect_preset",
                [RunTraceJournal.Database] = relative, [RunTraceJournal.Call] = call });

            journal.Restore(saved);
            journal.Restore(saved);
            var reopened = saved.GetArray("scenes")[0].GetArray("blocks");
            Assert.HasCount(2, reopened);
            Assert.AreEqual("before after", reopened[0].GetString("reasoning"));
            Assert.IsTrue(reopened[0].GetBoolean("retrying"));
            Assert.IsTrue(reopened[0].GetBoolean("interrupted"));
            Assert.AreEqual("Recovered tool receipt", reopened[1].GetString("result"));
            Assert.IsFalse(reopened[1].GetBoolean("running"));
        }
        finally { directory.Delete(recursive: true); }
    }

    [TestMethod]
    public async Task PresetRecoversReasoningAndStagedEditAfterNetworkFailureAndReopen()
    {
        const string input = "Set the fixture subtitle.";
        const string partial = "I saved the proposed subtitle and am checking it.";
        const string subtitle = "Recovery fixture";
        var directory = Directory.CreateTempSubdirectory("minirp-interrupted-preset-");
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(18));
            var root = directory.FullName;
            string preset;
            await using (var before = new Engine(root))
            {
                preset = before.Workspace.PresetId;
                Configure(before);
                before.Dispatch(new() { ["op"] = "open_preset", ["preset"] = preset });
                await Wait(before, "preset_opened", timeout.Token);
                before.Dispatch(new() { ["op"] = "message", ["agent"] = "preset", ["preset"] = preset, ["text"] = input });
                using var scripts = new MiniRP.Desktop.PluginScripts();
                var request = await ExtensionTestFixtures.NextModel(before, scripts);
                var call = ExtensionTestFixtures.CodeCall("exec", PresetScript.Edit("doc.subtitle = input.text;", new() { ["text"] = subtitle }),
                    JsonValues.ParseObject(request.GetString("body")), "staged-edit");
                Reply(before, request, new() { ["tool_calls"] = new JsonArray(call) }, done: true);
                request = await ExtensionTestFixtures.NextModel(before, scripts);
                Reply(before, request, new() { ["reasoning_content"] = partial }, done: false);
                Assert.AreEqual(partial, (await Wait(before, "delta", timeout.Token)).GetString("text"));
                before.Dispatch(new() { ["op"] = "io_reply", ["id"] = request.GetString("id"),
                    ["error"] = "Fixture connection dropped.", ["network_error"] = true });
                await Wait(before, "http_request", timeout.Token);
                before.Dispatch(new() { ["op"] = "cancel", ["agent"] = "preset" });
                await Wait(before, "cancelled", timeout.Token);
            }

            var database = SessionFiles.PresetDatabase(SessionFiles.PresetDirectory(root, preset));
            using (var inbox = new MemoryDb(database))
                AgentSession.StoreSteer(inbox, "fixture-callback", new() { ["role"] = "user", ["_harness_hidden"] = true,
                    ["content"] = "A notification received while the run was interrupted." });
            await using var after = new Engine(root);
            Configure(after);
            after.Dispatch(new() { ["op"] = "open_preset", ["preset"] = preset });
            var reopened = await Wait(after, "preset_opened", timeout.Token);
            Assert.IsTrue(reopened.GetArray("blocks").Any(item => item.GetString("reasoning") == partial));
            Assert.AreNotEqual(subtitle, reopened.GetObject("config").GetString("subtitle"));
            using (var db = MemoryDb.ReadOnly(database)) Assert.IsNotNull(db.Get(InteractiveRun.Pending));
            after.Dispatch(new() { ["op"] = "resume_run", ["agent"] = "preset", ["preset"] = preset });
            var resumed = await Wait(after, "http_request", timeout.Token);
            var history = JsonValues.ParseObject(resumed.GetString("body")).GetArray("messages");
            Assert.HasCount(1, history.Where(item => item.GetString("content") == input).ToArray());
            Assert.HasCount(1, history.Where(item => item.GetString("tool_call_id") == "staged-edit").ToArray());
            Assert.IsTrue(history.Any(item => item.GetString("content").StartsWith("Continue the interrupted task", StringComparison.Ordinal)));
            Assert.IsTrue(history.Any(item => item.GetString("content") == "A notification received while the run was interrupted."));
            Reply(after, resumed, new() { ["content"] = "The edit is complete." }, done: true);
            await Wait(after, "completed", timeout.Token);
            after.Dispatch(new() { ["op"] = "open_preset", ["preset"] = preset });
            reopened = await Wait(after, "preset_opened", timeout.Token);
            Assert.AreEqual(subtitle, reopened.GetObject("config").GetString("subtitle"));
            Assert.HasCount(1, reopened.GetArray("blocks").Where(item => item.GetString("content") == input).ToArray());
        }
        finally { directory.Delete(recursive: true); }
    }

    [TestMethod]
    public async Task FinalModelResponseIsReusedWhenTheHostStopsBeforePublishingIt()
    {
        var directory = Directory.CreateTempSubdirectory("minirp-unpublished-final-");
        try
        {
            var path = Path.Combine(directory.FullName, "session.sqlite");
            var requests = 0;
            HostPort? port = null;
            port = new(item =>
            {
                if (item.GetString("kind") != "http_request") return;
                Interlocked.Increment(ref requests);
                port!.Reply(new() { ["id"] = item.GetString("id"), ["done"] = true,
                    ["data"] = "data: {\"choices\":[{\"delta\":{\"content\":\"Durable final.\"}}]}\n\n" });
            });
            var model = new ModelClient(port,
                () => new("fixture", "Fixture", "openai", "http://fixture.invalid", "", "fixture"));
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            var plan = new JsonObject { ["id"] = WorkspaceIds.New(), ["reply"] = WorkspaceIds.New() };
            using (var before = TestAgentSession.Open("preset", path, model, _ => { }))
            {
                var interaction = new InteractiveRun(before, plan, resuming: false);
                interaction.Begin();
                var result = await interaction.Execute(() =>
                    before.RunTurn("Fixture.", "Original user input.", [], timeout.Token, inputId: interaction.Delivery));
                Assert.AreEqual("Durable final.", result.GetString("content"));
            }

            using var after = TestAgentSession.Open("preset", path, model, _ => { });
            var reopened = InteractiveRun.Read(after);
            Assert.IsNotNull(reopened);
            var resultAfterRestart = await reopened.Execute(() =>
                after.RunTurn("Fixture.", "Original user input.", [], timeout.Token, inputId: reopened.Delivery));
            Assert.AreEqual("Durable final.", resultAfterRestart.GetString("content"));
            Assert.AreEqual(1, requests);
            Assert.HasCount(1, after.History.Where(item => item.GetString("content") == "Original user input.").ToArray());
            reopened.Complete();
            Assert.IsNull(InteractiveRun.Read(after));
        }
        finally { directory.Delete(recursive: true); }
    }

    [TestMethod]
    public async Task FreshChatInputSupersedesAStoppedReplyAndItsQueuedUserInput()
    {
        var directory = Directory.CreateTempSubdirectory("minirp-superseded-chat-");
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(12));
            await using var engine = new Engine(directory.FullName);
            Configure(engine);
            engine.Dispatch(new() { ["op"] = "select_chat", ["preset"] = engine.Workspace.PresetId });
            var chat = (await Wait(engine, "loaded", timeout.Token)).GetObject("chat").GetString("id");

            engine.Dispatch(new() { ["op"] = "message", ["chat"] = chat, ["text"] = "Write a long story." });
            var request = await Wait(engine, "http_request", timeout.Token);
            Reply(engine, request, new() { ["content"] = "A partial opening." }, done: false);
            await Wait(engine, "delta", timeout.Token);
            engine.Dispatch(new() { ["op"] = "steer", ["chat"] = chat, ["text"] = "Add a second chapter.", ["request"] = "steer" });
            engine.Dispatch(new() { ["op"] = "cancel", ["agent"] = "chat" });
            await Wait(engine, "cancelled", timeout.Token);

            engine.Dispatch(new() { ["op"] = "message", ["chat"] = chat, ["text"] = "Name three fruits." });
            var fresh = await Wait(engine, "http_request", timeout.Token);
            var prompt = JsonValues.ParseObject(fresh.GetString("body")).GetArray("messages");
            CollectionAssert.AreEqual(new[] { "Name three fruits." },
                prompt.Where(item => item.GetString("role") is "user" or "assistant")
                    .Select(item => item.GetString("content")).ToArray());
            Reply(engine, fresh, new() { ["content"] = "Apple, pear, plum." }, done: true);
            await Wait(engine, "completed", timeout.Token);
        }
        finally { directory.Delete(recursive: true); }
    }

    private static void Configure(Engine engine) => engine.Dispatch(new()
    {
        ["op"] = "configure",
        ["provider"] = new JsonObject { ["url"] = "http://fixture.invalid/v1", ["protocol"] = "openai", ["model"] = "fixture" }
    });

    private static void Reply(Engine engine, JsonObject request, JsonObject delta, bool done)
    {
        var frame = new JsonObject { ["choices"] = new JsonArray(new JsonObject { ["delta"] = delta }) };
        engine.Dispatch(new() { ["op"] = "io_reply", ["id"] = request.GetString("id"),
            ["data"] = "data: " + frame.ToJsonString() + "\n\n", ["done"] = done });
    }

    private static async Task<JsonObject> Wait(Engine engine, string kind, CancellationToken token)
    {
        while (true)
        {
            var item = engine.Poll().OfType<JsonObject>().FirstOrDefault(item => item.GetString("kind") == kind);
            if (item is not null) return item;
            await Task.Delay(5, token);
        }
    }
}
