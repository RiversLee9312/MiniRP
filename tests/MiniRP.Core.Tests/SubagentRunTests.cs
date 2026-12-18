using System.Text.Json.Nodes;
using System.Threading.Channels;
using MiniRP.Desktop;
using static MiniRP.Core.Tests.ExtensionTestFixtures;

namespace MiniRP.Core.Tests;

[TestClass]
public sealed class SubagentRunTests
{
    [TestMethod]
    public async Task OrdinaryWorkerMessagesReachInboxBeforeTheTerminalReport()
    {
        var root = Directory.CreateTempSubdirectory("minirp-wait-messages-");
        try
        {
            using var scripts = new PluginScripts();
            await using var engine = new Engine(root.FullName);
            Configure(engine);
            engine.Dispatch(new() { ["op"] = "message", ["agent"] = "preset", ["text"] = "Delegate a check." });
            ReplyTool(engine, await NextModel(engine, scripts), "activateSkill", new() { ["name"] = "Subagents" });
            ReplyTool(engine, await NextModel(engine, scripts), "subagentSpawn", new()
            {
                ["template"] = AssetUrlValue.Write(AgentTemplate.BaseUrl("plugin")), ["name"] = "Worker", ["message"] = "Check the fixture."
            });
            var running = await NextModels(engine, scripts, 2);
            bool IsParent(JsonObject request) => Offers(request, "subagentSpawn");
            static JsonObject ReadResult(JsonObject request) => JsonValues.ParseObject(JsonValues.ParseObject(request.GetString("body"))
                .GetArray("messages").Last(m => m.GetString("role") == "tool").GetString("content"));
            var parent = running.Single(IsParent);
            var child = running.Single(request => !IsParent(request));
            var worker = ReadResult(parent);
            var runId = JsonValues.Serialize(worker["run"]);
            void Wait() => ReplyTool(engine, parent, CodeMode.Name, new() { ["code"] =
                "for await (const report of (await api.Skills.open('Subagents')).watchRun({run:" +
                runId + "})) { if (report.status !== 'running') return report; }" });
            void AssertReceipt(string status, string result)
            {
                var receipt = ReadResult(parent);
                Assert.AreEqual(worker.GetString("id"), receipt.GetString("id"));
                Assert.AreEqual(worker.GetString("run"), receipt.GetString("run"));
                Assert.AreEqual(status, receipt.GetString("status"), receipt.ToJsonString());
                Assert.AreEqual(result, receipt.GetString("result"));
            }

            foreach (var text in new[] { "Fixture loaded.", "Check in progress." })
            {
                Reply(engine, parent, "I will wait for the worker.");
                await Until(engine, "completed", scripts);
                ReplyTool(engine, child, "sendMessage", new() { ["to"] = "PresetAgent", ["text"] = text });
                var continued = await NextModels(engine, scripts, 2);
                parent = continued.Single(IsParent);
                child = continued.Single(request => !IsParent(request));
                var messages = JsonValues.ParseObject(parent.GetString("body")).GetArray("messages");
                Assert.HasCount(1, messages.Where(message => message.GetString("content").Contains(text, StringComparison.Ordinal)).ToArray());
            }

            Wait();
            Reply(engine, child, "Fixture checked.");
            parent = await NextModel(engine, scripts);
            AssertReceipt("finished", "Fixture checked.");
            Reply(engine, parent, "The check finished.");
            await Until(engine, "completed", scripts);
        }
        finally { root.Delete(true); }
    }

    [TestMethod]
    [DataRow("finished")]
    [DataRow("cancelled")]
    [DataRow("archived")]
    public async Task ClosingACollectorLeavesTheWorkerRunningAndTheReportRemainsAuthorized(string terminal)
    {
        var root = Directory.CreateTempSubdirectory("minirp-wait-receipts-");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var token = timeout.Token;
        try
        {
            var workspace = new Workspace(root.FullName);
            var preset = workspace.InitialPreset().Id;
            workspace.UsePreset(preset);
            var requests = Channel.CreateUnbounded<JsonObject>();
            var statuses = Channel.CreateUnbounded<JsonObject>();
            var port = new HostPort(item =>
            {
                if (item.GetString("kind") == "http_request") requests.Writer.TryWrite(item);
            }, token);
            await using var runtime = new PluginRuntime(root.FullName, port, _ => { },
                (_, _, _, _, _) => Task.FromResult<JsonNode?>(null));
            runtime.Load();
            var model = new ModelClient(port, () => new("fixture", "Fixture", "openai", ProviderEndpoint.Parse("http://fixture.invalid")!, "", "fixture"));
            var factory = new AgentSession.Factory(port, runtime, Path.Combine(root.FullName, "attachments"), () => "", () => workspace);
            var pages = new PageSource(port, new BrowserAgent(port, _ => throw new AssertFailedException("Unexpected browser job.")), () => new());
            var coordinator = new SubagentCoordinator(root.FullName, factory, runtime, _ => model.SelectedProvider,
                (_, _, _) => pages, () => { }, _ => { }, token);
            var context = new JsonObject { ["agent"] = "preset", ["preset"] = preset };
            void Trace(JsonObject item)
            {
                if (item.GetString("kind") == "plugin_agent_status") statuses.Writer.TryWrite(item);
            }
            Task<JsonNode?> Execute(JsonObject args, CancellationToken ct) => coordinator.Execute(context, args, Trace, ct);
            var created = await Execute(new() { ["action"] = "subagentSpawn", ["template"] = AssetUrlValue.Write(AgentTemplate.BaseUrl("plugin")),
                ["name"] = "Worker", ["message"] = "Check the fixture." }, token);
            var id = created.GetString("id");
            var run = created.GetString("run");
            var presetDatabase = SessionFiles.PresetDatabase(SessionFiles.PresetDirectory(root.FullName, preset));
            using var parent = MemoryDb.ReadOnly(presetDatabase);
            using var unrelated = new MemoryDb(":memory:");
            using var execution = HarnessExecution.Agent(WorkspaceIds.New(), "PresetAgent").Enter(token);
            Assert.ThrowsExactly<UnauthorizedAccessException>(() => coordinator.WatchRun(unrelated, preset, run));
            Assert.ThrowsExactly<UnauthorizedAccessException>(() => coordinator.WatchRun(parent, WorkspaceIds.New(), run));
            Assert.AreEqual("running", (await statuses.Reader.ReadAsync(token)).GetString("status"));
            var request = await requests.Reader.ReadAsync(token);
            using var cancelled = CancellationTokenSource.CreateLinkedTokenSource(token);
            JsonArray NextRequest(int id) => new(new JsonObject
            {
                ["id"] = id, ["reader"] = 1, ["mode"] = "state",
                ["source"] = new JsonObject { ["type"] = "subagentRun", ["id"] = run }
            });
            FlowSession Observe() => new(_ => throw new AssertFailedException(), resolveSubagent: id => coordinator.WatchRun(parent, preset, id));
            async Task AssertRunning(FlowSession flow)
            {
                var initial = await flow.Register(NextRequest(1));
                await flow.Drain(initial, token);
                Assert.AreEqual("running", initial.Single().GetObject("value").GetString("status"));
            }
            using (var flow = Observe())
            {
                await AssertRunning(flow);
                var waiting = flow.Drain(await flow.Register(NextRequest(2)), cancelled.Token);
                Assert.IsFalse(waiting.IsCompleted);
                cancelled.Cancel();
                await Assert.ThrowsAsync<OperationCanceledException>(async () => await waiting);
            }
            using var observing = Observe();
            await AssertRunning(observing);
            var replies = await observing.Register(NextRequest(2));
            var alsoWaiting = observing.Drain(replies, token);
            Assert.IsFalse(alsoWaiting.IsCompleted);
            Task<JsonNode?>? archive = null;
            if (terminal == "archived")
                archive = Execute(new() { ["action"] = "subagentArchive", ["id"] = id }, token);
            else if (terminal == "cancelled")
            {
                Assert.IsTrue((await coordinator.CancelRun(parent, preset, new(run), token)).Requested);
                Assert.IsFalse((await coordinator.CancelRun(parent, preset, new(run), token)).Requested);
            }
            else
            {
                var frame = new JsonObject { ["choices"] = new JsonArray(new JsonObject
                    { ["delta"] = new JsonObject { ["content"] = "Fixture checked." } }) };
                port.Reply(new() { ["id"] = request.GetString("id"), ["done"] = true,
                    ["data"] = "data: " + JsonValues.Serialize(frame) + "\n\n" });
            }
            await alsoWaiting;
            var result = replies[0]!.GetObject("value");
            Assert.AreEqual(terminal, result.GetString("status"));
            Assert.AreEqual(terminal == "finished" ? "Fixture checked." : "Agent run was cancelled.", result.GetString("result"));
            Assert.AreEqual(id, result.GetString("id"));
            Assert.AreEqual(run, result.GetString("run"));
            var saved = coordinator.WatchRun(parent, preset, run);
            using var current = saved.Topic.Open("current", () => { }, saved.Authorize);
            Assert.IsTrue(current.Read(out var receipt));
            Assert.IsTrue(JsonNode.DeepEquals(result, receipt!.Value));
            Assert.IsFalse((await coordinator.CancelRun(parent, preset, new(run), token)).Requested);
            await coordinator.Drain();
            var reopened = new SubagentCoordinator(root.FullName, factory, runtime, _ => model.SelectedProvider,
                (_, _, _) => pages, () => { }, _ => { }, token);
            using var reopenedParent = MemoryDb.ReadOnly(presetDatabase);
            var history = new List<SubagentRunUpdate>();
            await foreach (var item in reopened.ReadRun(reopenedParent, preset, new(run), token)) history.Add(item);
            var replay = history.Single();
            Assert.AreEqual(terminal, replay.Status);
            Assert.AreEqual(result.GetString("result"), replay.Result);
            if (archive is not null)
            {
                Assert.IsTrue((await archive).GetBoolean("archived"));
                var resumed = await Execute(new() { ["action"] = "subagentResume", ["id"] = id }, token);
                Assert.AreEqual("idle", resumed.GetString("status"));
                Assert.IsFalse(resumed.GetBoolean("archived"));
                Assert.AreEqual(replay, SubagentCoordinator.ReadRunReceipt(reopenedParent, run));
            }
        }
        finally { root.Delete(true); }
    }

    [TestMethod]
    [DataRow("archived", true, "archived")]
    [DataRow("archived", false, "archived")]
    [DataRow("idle", true, "interrupted")]
    [DataRow("running", false, "interrupted")]
    public async Task HostReopenSettlesAnUnfinishedArchiveOrRunExactlyOnce(string savedStatus, bool legacyFlag, string terminal)
    {
        var root = Directory.CreateTempSubdirectory("minirp-subagent-archive-recovery-");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var token = timeout.Token;
        try
        {
            var workspace = new Workspace(root.FullName);
            var preset = workspace.InitialPreset().Id;
            var run = WorkspaceIds.New();
            var id = WorkspaceIds.New();
            var file = Path.Combine(SessionFiles.PluginDirectory(root.FullName, preset), id, "worker.json");
            var state = new JsonObject { ["id"] = id, ["name"] = "Fixture worker", ["status"] = savedStatus,
                ["_run"] = run, ["template"] = AssetUrlValue.Write(AgentTemplate.BaseUrl("plugin")) };
            if (legacyFlag) state["archived"] = savedStatus == "archived";
            var original = state.ToJsonString();
            AtomicFile.Write(file, original);
            var database = SessionFiles.PresetDatabase(SessionFiles.PresetDirectory(root.FullName, preset));
            using (var parent = new MemoryDb(database))
                parent.WriteInternal((SubagentCoordinator.RunReceiptKey(run),
                    SubagentCoordinator.RunValue(new(id, run, "Fixture worker", "running", "")).ToJsonString()));

            var notifications = new List<string>();
            var port = new HostPort(_ => throw new AssertFailedException("Recovery must not start a new model request."));
            await using var runtime = new PluginRuntime(root.FullName, port, _ => { },
                (_, _, _, _, _) => Task.FromResult<JsonNode?>(null));
            var factory = new AgentSession.Factory(port, runtime, Path.Combine(root.FullName, "attachments"), () => "", () => workspace);
            SubagentCoordinator Reopen() => new(root.FullName, factory, runtime, _ => throw new AssertFailedException(),
                (_, _, _) => throw new AssertFailedException(), () => { }, notifications.Add, token);
            using var execution = HarnessExecution.Agent(WorkspaceIds.New(), "PresetAgent").Enter(token);
            SubagentRunUpdate? first = null;
            for (var reopen = 0; reopen < 3; reopen++)
            {
                using var parent = MemoryDb.ReadOnly(database);
                var coordinator = Reopen();
                var observed = new List<SubagentRunUpdate>();
                await foreach (var report in coordinator.ReadRun(parent, preset, new(run), token)) observed.Add(report);
                var current = observed.Single();
                Assert.AreEqual(id, current.Id);
                Assert.AreEqual(run, current.Run);
                Assert.AreEqual(terminal, current.Status);
                Assert.IsFalse(string.IsNullOrEmpty(current.Result));
                first ??= current;
                Assert.AreEqual(first, current);
                Assert.AreEqual(first, SubagentCoordinator.ReadRunReceipt(parent, run));
            }
            CollectionAssert.AreEqual(new[] { preset }, notifications);
            var migrated = JsonValues.ParseObject(File.ReadAllText(file));
            Assert.IsFalse(migrated.ContainsKey("archived"));
            Assert.AreEqual(terminal, migrated.GetString("status"));
            if (legacyFlag) Assert.AreEqual(original, File.ReadAllText(file + ".rollback"));
        }
        finally { root.Delete(true); }
    }

    [TestMethod]
    public async Task CodeModeWaitDoesNotPollTheModelWhileChildrenAreRunning()
    {
        var root = Directory.CreateTempSubdirectory("minirp-wait-");
        try
        {
            using var scripts = new PluginScripts();
            await using var engine = new Engine(root.FullName);
            Configure(engine);
            engine.Dispatch(new() { ["op"] = "message", ["agent"] = "preset", ["text"] = "Delegate two checks." });
            ReplyTool(engine, await NextModel(engine, scripts), "activateSkill", new() { ["name"] = "Subagents" });
            ReplyTool(engine, await NextModel(engine, scripts), "subagentSpawn", new()
            {
                ["template"] = AssetUrlValue.Write(AgentTemplate.BaseUrl("plugin")), ["name"] = "First", ["message"] = "First check."
            });
            var first = await NextModels(engine, scripts, 2);
            var parent = first.Single(r => Offers(r, "subagentSpawn"));
            var child1 = first.Single(r => r != parent);
            string SpawnResult(JsonObject request)
            {
                var messages = JsonValues.ParseObject(request.GetString("body")).GetArray("messages");
                return messages.Last(m => m.GetString("role") == "tool").GetString("content");
            }
            var worker1 = JsonValues.ParseObject(SpawnResult(parent));
            ReplyTool(engine, parent, "subagentSpawn", new()
            {
                ["template"] = AssetUrlValue.Write(AgentTemplate.BaseUrl("plugin")), ["name"] = "Second", ["message"] = "Second check."
            });
            var second = await NextModels(engine, scripts, 2);
            parent = second.Single(r => Offers(r, "subagentSpawn"));
            var child2 = second.Single(r => r != parent);
            var worker2 = JsonValues.ParseObject(SpawnResult(parent));
            Assert.IsTrue(worker1.GetString("run").Length > 0, worker1.ToJsonString());
            Assert.IsTrue(worker2.GetString("run").Length > 0, worker2.ToJsonString());
            string RunId(JsonObject worker) => JsonValues.Serialize(worker["run"]);
            var code = $$"""
                const workers = await api.Skills.open('Subagents');
                return await Promise.all([{{RunId(worker1)}}, {{RunId(worker2)}}].map(async run => {
                    for await (const report of workers.watchRun({run})) if (report.status !== "running") return report;
                }));
                """;
            ReplyTool(engine, parent, CodeMode.Name, new() { ["code"] = code });

            // Keep both child model responses outstanding past the old five-second pending threshold.
            using var hold = new CancellationTokenSource(TimeSpan.FromSeconds(6));
            try
            {
                while (true)
                {
                    foreach (var item in engine.Poll().OfType<JsonObject>())
                    {
                        Assert.AreNotEqual("http_request", item.GetString("kind"),
                            "The waiting parent must not ask the model to poll.");
                        Process(engine, item, scripts, hold.Token);
                    }
                    await Task.Delay(20, hold.Token);
                }
            }
            catch (OperationCanceledException) when (hold.IsCancellationRequested) { }
            Reply(engine, child2, "Second result.");
            Reply(engine, child1, "First result.");
            parent = await NextModel(engine, scripts);
            var results = JsonNode.Parse(SpawnResult(parent))!.AsArray();
            Assert.AreEqual(2, results.Count);
            Assert.AreEqual(worker1.GetString("id"), results[0].GetString("id"));
            Assert.AreEqual(worker1.GetString("run"), results[0].GetString("run"));
            Assert.AreEqual("finished", results[0].GetString("status"));
            Assert.AreEqual("First result.", results[0].GetString("result"));
            Assert.AreEqual(worker2.GetString("id"), results[1].GetString("id"));
            Assert.AreEqual("Second result.", results[1].GetString("result"));
            ReplyTool(engine, parent, CodeMode.Name, new() { ["code"] =
                "return await (await api.Skills.open('Subagents')).watchRun({run:" + RunId(worker1) + "}).current();" });
            parent = await NextModel(engine, scripts);
            var historical = JsonValues.ParseObject(SpawnResult(parent));
            Assert.AreEqual(results[0]!.ToJsonString(), historical.ToJsonString());
            Reply(engine, parent, "Both checks finished.");
            await Until(engine, "completed", scripts);
        }
        finally { root.Delete(true); }
    }
}
