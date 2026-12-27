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
                ["template"] = AssetUrlValue.Write(AgentTemplate.BaseUrl("temporary")), ["name"] = "Worker", ["message"] = "Check the fixture."
            });
            var running = await NextModels(engine, scripts, 2);
            bool IsParent(JsonObject request) => Offers(request, "subagentSpawn");
            static JsonObject ReadResult(JsonObject request) => JsonValues.ParseObject(JsonValues.ParseObject(request.GetString("body"))
                .GetArray("messages").Last(m => m.GetString("role") == "tool").GetString("content"));
            var parent = running.Single(IsParent);
            var child = running.Single(request => !IsParent(request));
            var worker = ReadResult(parent);
            Assert.AreEqual("subagent", worker.GetString("kind"), worker.ToJsonString());
            Assert.AreEqual("running", worker.GetString("status"), worker.ToJsonString());
            var run = worker.GetString("id");
            var runId = JsonValues.Serialize(run);
            var presetDatabase = SessionFiles.PresetDatabase(SessionFiles.PresetDirectory(root.FullName, engine.Workspace.PresetId));
            string workerId;
            using (var owner = MemoryDb.ReadOnly(presetDatabase)) workerId = WorkerId(owner, run);
            void Wait() => ReplyTool(engine, parent, CodeMode.Name, new() { ["code"] =
                "const task = await api.Outbox.getTask({id:" + runId + "});" +
                "for await (const report of await task.watch()) { if (report.status !== 'running') return report; }" +
                "const page = await task.readHistory({limit:1024}); return page.items[page.items.length - 1];" });
            void AssertReceipt(string status, string result)
            {
                var receipt = ReadResult(parent);
                Assert.AreEqual(workerId, receipt.GetString("id"));
                Assert.AreEqual(run, receipt.GetString("run"));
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
        Exception? failure = null;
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
            var pages = new PageSource(port, new LocalPageFetcher(port), () => new());
            var coordinator = new SubagentCoordinator(root.FullName, factory, runtime, _ => model.SelectedProvider, _ => { }, token);
            var context = new JsonObject { ["agent"] = "preset", ["preset"] = preset };
            void Trace(JsonObject item)
            {
                if (item.GetString("kind") == "plugin_agent_status") statuses.Writer.TryWrite(item);
            }
            Task<JsonNode?> Execute(JsonObject args, CancellationToken ct) => coordinator.Execute(context, args, Trace, ct);
            var created = await Execute(new() { ["action"] = "subagentSpawn", ["template"] = AssetUrlValue.Write(AgentTemplate.BaseUrl("temporary")),
                ["name"] = "Worker", ["message"] = "Check the fixture." }, token);
            Assert.AreEqual("actionTask", created!.GetString("type"));
            Assert.IsTrue(created.GetBoolean("valueTask"));
            var run = created.GetString("id");
            var presetDatabase = SessionFiles.PresetDatabase(SessionFiles.PresetDirectory(root.FullName, preset));
            string id;
            using (var owner = MemoryDb.ReadOnly(presetDatabase)) id = WorkerId(owner, run);
            Assert.AreEqual("running", (await statuses.Reader.ReadAsync(token)).GetString("status"));
            var request = await requests.Reader.ReadAsync(token);
            using var parentSession = TestAgentSession.Open("preset", presetDatabase, model, _ => { });
            parentSession.HookPreset = () => preset;
            var parentContext = AgentOutbox.Context(parentSession);
            using var unrelatedSession = TestAgentSession.Open("preset", ":memory:", model, _ => { });
            AgentOutbox.EnsureSessionIdentity(unrelatedSession.Db, "PresetAgent");
            var unrelatedContext = AgentOutbox.Context(unrelatedSession);
            Assert.ThrowsExactly<ArgumentException>(() => AgentOutbox.GetTask(unrelatedContext, run));
            Assert.ThrowsExactly<ArgumentException>(() => AgentOutbox.ReadHistory(unrelatedContext, run).GetAwaiter().GetResult());
            Assert.IsFalse(AgentOutbox.CancelTask(unrelatedContext, run).Requested);
            var topic = new FlowTopic();
            var subscription = AgentOutbox.SubscribeValues(parentContext, run, topic);
            var reader = topic.Open("shared", () => { }, _ => { });
            Task<JsonNode?>? archive = null;
            if (terminal == "archived")
                archive = Execute(new() { ["action"] = "subagentArchive", ["id"] = id }, token);
            else if (terminal == "cancelled")
            {
                Assert.IsTrue(AgentOutbox.CancelTask(parentContext, run).Requested);
                Assert.IsFalse(AgentOutbox.CancelTask(parentContext, run).Requested);
            }
            else
            {
                var frame = new JsonObject { ["choices"] = new JsonArray(new JsonObject
                    { ["delta"] = new JsonObject { ["content"] = "Fixture checked." } }) };
                port.Reply(new() { ["id"] = request.GetString("id"), ["done"] = true,
                    ["data"] = "data: " + JsonValues.Serialize(frame) + "\n\n" });
            }
            JsonObject? result = null;
            for (var attempt = 0; attempt < 500 && result is null; attempt++)
            {
                if (reader.Read(out var value) && value?.Value is JsonObject state && state.GetString("status") != "running")
                    result = state;
                else
                {
                    var view = AgentOutbox.GetTask(parentContext, run);
                    if (view.Status != "running")
                    {
                        var terminalPage = await AgentOutbox.ReadHistory(parentContext, run, 0, 1024, token);
                        result = terminalPage.Items[^1]!.AsObject();
                    }
                    else await Task.Delay(10, token);
                }
            }
            Assert.IsNotNull(result);
            reader.Dispose();
            subscription.Dispose();
            Assert.AreEqual(terminal, result.GetString("status"));
            Assert.AreEqual(terminal == "finished" ? "Fixture checked." : "Agent run was cancelled.", result.GetString("result"));
            Assert.AreEqual(id, result.GetString("id"));
            Assert.AreEqual(run, result.GetString("run"));
            var page = await AgentOutbox.ReadHistory(parentContext, run, 0, 1024, token);
            Assert.IsTrue(JsonNode.DeepEquals(result, page.Items[^1]));
            Assert.IsFalse(AgentOutbox.CancelTask(parentContext, run).Requested);
            await coordinator.Drain();
            using var reopenedParent = MemoryDb.ReadOnly(presetDatabase);
            var replay = SubagentCoordinator.ReadRunReceipt(reopenedParent, run);
            Assert.IsNotNull(replay);
            Assert.AreEqual(terminal, replay.Status);
            Assert.AreEqual(result.GetString("result"), replay.Result);
            if (archive is not null)
            {
                Assert.IsTrue((await archive).GetBoolean("archived"));
                var resumed = await Execute(new() { ["action"] = "subagentResume", ["id"] = id }, token);
                Assert.AreEqual("idle", resumed.GetString("status"));
                Assert.IsFalse(resumed.GetBoolean("archived"));
                Assert.AreEqual(replay.Result, SubagentCoordinator.ReadRunReceipt(reopenedParent, run)?.Result);
            }
        }
        catch (Exception error)
        {
            failure = error;
            throw;
        }
        finally
        {
            try { root.Delete(true); }
            catch (IOException cleanup) when (failure is not null)
            {
                failure.Data["cleanup"] = cleanup.Message;
            }
        }
    }

    [TestMethod]
    public async Task ReopenedOutboxReadsCompleteLegacyTerminalReport()
    {
        var root = Directory.CreateTempSubdirectory("minirp-subagent-legacy-outbox-");
        try
        {
            var workspace = new Workspace(root.FullName);
            var preset = workspace.InitialPreset().Id;
            var database = SessionFiles.PresetDatabase(SessionFiles.PresetDirectory(root.FullName, preset));
            var run = WorkspaceIds.New();
            var worker = WorkspaceIds.New();
            var report = new string('x', 16000) + " complete legacy report";
            var profile = Path.Combine(SessionFiles.PluginDirectory(root.FullName, preset), worker, "worker.json");
            AtomicFile.Write(profile, new JsonObject
            {
                ["id"] = worker, ["name"] = "Legacy worker", ["_run"] = run,
                ["status"] = "finished", ["result"] = report,
                ["template"] = AssetUrlValue.Write(AgentTemplate.BaseUrl("plugin"))
            }.ToJsonString());
            using (var setup = new MemoryDb(database))
            {
                AgentOutbox.EnsureSessionIdentity(setup);
                setup.WriteInternal((SubagentCoordinator.RunReceiptKey(run),
                    SubagentCoordinator.RunValue(new(worker, run, "Legacy worker", "finished", report)).ToJsonString()));
            }
            var model = new ModelClient(new HostPort(_ => throw new AssertFailedException("No model request expected.")),
                () => new("fixture", "Fixture", "openai", ProviderEndpoint.Parse("http://fixture.invalid")!, "", "fixture"));
            for (var reopen = 0; reopen < 2; reopen++)
            {
                using var session = TestAgentSession.Open("preset", database, model, _ => { });
                session.HookPreset = () => preset;
                var context = AgentOutbox.Context(session);
                Assert.AreEqual("subagent", AgentOutbox.GetTask(context, run).Definition.PublicKind);
                var page = await AgentOutbox.ReadHistory(context, run);
                var state = page.Items.Single()!.AsObject();
                Assert.AreEqual(worker, state.GetString("id"));
                Assert.AreEqual(run, state.GetString("run"));
                Assert.AreEqual("finished", state.GetString("status"));
                Assert.AreEqual(report, state.GetString("result"));
            }
        }
        finally { root.Delete(true); }
    }

    [TestMethod]
    [DataRow("archived", true, "archived")]
    [DataRow("archived", false, "archived")]
    public async Task HostReopenReadsLegacyTerminalReportWithoutWrites(string savedStatus, bool legacyFlag, string terminal)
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
                notifications.Add, token);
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
            }
            Assert.IsEmpty(notifications);
            Assert.AreEqual(original, File.ReadAllText(file));
            Assert.IsFalse(File.Exists(file + ".rollback"));
            using var check = MemoryDb.ReadOnly(database);
            Assert.IsNull(check.Get(AgentOutbox.HistoryPrefix + run));
            Assert.IsNull(check.Get(AgentOutbox.RollbackPrefix + run));
            Assert.IsNull(check.Get(AgentOutbox.TaskPrefix + run));
        }
        finally { root.Delete(true); }
    }

    [TestMethod]
    [DataRow("idle", true)]
    [DataRow("running", false)]
    public async Task HostReopenRejectsUnfinishedLegacyRunsWithoutWrites(string savedStatus, bool legacyFlag)
    {
        var root = Directory.CreateTempSubdirectory("minirp-subagent-archive-unavailable-");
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
            using (var setup = new MemoryDb(database))
                setup.WriteInternal((SubagentCoordinator.RunReceiptKey(run),
                    SubagentCoordinator.RunValue(new(id, run, "Fixture worker", "running", "")).ToJsonString()));

            var notifications = new List<string>();
            var port = new HostPort(_ => throw new AssertFailedException("Recovery must not start a new model request."));
            await using var runtime = new PluginRuntime(root.FullName, port, _ => { },
                (_, _, _, _, _) => Task.FromResult<JsonNode?>(null));
            var factory = new AgentSession.Factory(port, runtime, Path.Combine(root.FullName, "attachments"), () => "", () => workspace);
            using var execution = HarnessExecution.Agent(WorkspaceIds.New(), "PresetAgent").Enter(token);
            using var parent = MemoryDb.ReadOnly(database);
            var coordinator = new SubagentCoordinator(root.FullName, factory, runtime, _ => throw new AssertFailedException(),
                notifications.Add, token);
            await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(async () =>
            {
                await foreach (var _ in coordinator.ReadRun(parent, preset, new(run), token)) { }
            });
            Assert.IsEmpty(notifications);
            Assert.AreEqual(original, File.ReadAllText(file));
            Assert.IsFalse(File.Exists(file + ".rollback"));
            using var check = MemoryDb.ReadOnly(database);
            Assert.IsNull(check.Get(AgentOutbox.HistoryPrefix + run));
            Assert.IsNull(check.Get(AgentOutbox.RollbackPrefix + run));
            Assert.IsNull(check.Get(AgentOutbox.TaskPrefix + run));
        }
        finally { root.Delete(true); }
    }

    [TestMethod]
    public async Task HostReopenRecoversANewWorkerTaskExactlyOnce()
    {
        var root = Directory.CreateTempSubdirectory("minirp-subagent-new-recovery-");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var token = timeout.Token;
        try
        {
            var workspace = new Workspace(root.FullName);
            var preset = workspace.InitialPreset().Id;
            workspace.UsePreset(preset);
            var run = WorkspaceIds.New();
            var id = WorkspaceIds.New();
            var database = SessionFiles.PresetDatabase(SessionFiles.PresetDirectory(root.FullName, preset));
            string owner;
            string session;
            using (var parent = new MemoryDb(database))
            {
                (owner, session) = AgentOutbox.EnsureSessionIdentity(parent);
                var running = new JsonObject
                {
                    ["version"] = 1, ["task"] = run, ["run"] = run, ["id"] = id, ["worker"] = id,
                    ["source"] = AgentOutbox.SourceSubagent, ["owner"] = owner, ["session"] = session,
                    ["name"] = "Fixture worker", ["status"] = "running", ["result"] = "",
                    ["mirror"] = true, ["preset"] = preset, ["depth"] = 1, ["parent_database"] = database
                };
                parent.WriteInternal((AgentOutbox.TaskKeyFor(run), running.ToJsonString()),
                    (SubagentCoordinator.RunReceiptKey(run), "{}"));
            }
            var file = Path.Combine(SessionFiles.PluginDirectory(root.FullName, preset), id, "worker.json");
            var state = new JsonObject
            {
                ["profile_version"] = 2, ["id"] = id, ["name"] = "Fixture worker",
                ["template"] = AssetUrlValue.Write(AgentTemplate.BaseUrl("temporary")),
                ["role"] = "temporary", ["template_role"] = "temporary", ["template_name"] = "Fixture worker",
                ["task"] = "Check the fixture.", ["_run"] = run, ["subagent_version"] = 2, ["depth"] = 1,
                ["preset"] = preset, ["parent_database"] = Path.GetFullPath(database),
                ["parent_address"] = "PresetAgent", ["parent_session"] = session, ["parent_owner"] = owner,
                ["parent_preset_root"] = true
            };
            var original = state.ToJsonString();
            AtomicFile.Write(file, original);

            var notifications = new List<string>();
            var port = new HostPort(_ => throw new AssertFailedException("Recovery must not start a new model request."));
            await using var runtime = new PluginRuntime(root.FullName, port, _ => { },
                (_, _, _, _, _) => Task.FromResult<JsonNode?>(null));
            var factory = new AgentSession.Factory(port, runtime, Path.Combine(root.FullName, "attachments"), () => "", () => workspace);
            SubagentCoordinator Reopen() => new(root.FullName, factory, runtime, _ => throw new AssertFailedException(),
                notifications.Add, token);
            using var execution = HarnessExecution.Agent(session, "PresetAgent").Enter(token);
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
                Assert.AreEqual("interrupted", current.Status);
                Assert.IsFalse(string.IsNullOrEmpty(current.Result));
                first ??= current;
                Assert.AreEqual(first, current);
            }
            CollectionAssert.AreEqual(new[] { preset }, notifications);
            Assert.AreEqual(original, File.ReadAllText(file));
            Assert.IsFalse(File.Exists(file + ".rollback"));
            using var check = MemoryDb.ReadOnly(database);
            Assert.IsNotNull(check.Get(AgentOutbox.HistoryPrefix + run));
            Assert.IsNull(check.Get(AgentOutbox.TaskPrefix + run));
            Assert.IsNotNull(SubagentCoordinator.ReadRunReceipt(check, run));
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
                ["template"] = AssetUrlValue.Write(AgentTemplate.BaseUrl("temporary")), ["name"] = "First", ["message"] = "First check."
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
            Assert.AreEqual("subagent", worker1.GetString("kind"), worker1.ToJsonString());
            Assert.AreEqual("running", worker1.GetString("status"), worker1.ToJsonString());
            ReplyTool(engine, parent, "subagentSpawn", new()
            {
                ["template"] = AssetUrlValue.Write(AgentTemplate.BaseUrl("temporary")), ["name"] = "Second", ["message"] = "Second check."
            });
            var second = await NextModels(engine, scripts, 2);
            parent = second.Single(r => Offers(r, "subagentSpawn"));
            var child2 = second.Single(r => r != parent);
            var worker2 = JsonValues.ParseObject(SpawnResult(parent));
            Assert.IsTrue(worker1.GetString("id").Length > 0, worker1.ToJsonString());
            Assert.IsTrue(worker2.GetString("id").Length > 0, worker2.ToJsonString());
            string RunId(JsonObject worker) => JsonValues.Serialize(worker["id"]);
            var code = $$"""
                const tasks = await Promise.all([{{RunId(worker1)}}, {{RunId(worker2)}}].map(id => api.Outbox.getTask({id})));
                return await Promise.all(tasks.map(async task => {
                    for await (const report of await task.watch()) if (report.status !== "running") return report;
                    const page = await task.readHistory({limit:1024});
                    return page.items[page.items.length - 1];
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
            Assert.AreEqual(worker1.GetString("id"), results[0].GetString("run"));
            Assert.AreEqual("finished", results[0].GetString("status"));
            Assert.AreEqual("First result.", results[0].GetString("result"));
            Assert.AreEqual(worker2.GetString("id"), results[1].GetString("run"));
            Assert.AreEqual("Second result.", results[1].GetString("result"));
            ReplyTool(engine, parent, CodeMode.Name, new() { ["code"] =
                "const task = await api.Outbox.getTask({id:" + RunId(worker1) +
                "}); const page = await task.readHistory({limit:1024}); return page.items[page.items.length - 1];" });
            parent = await NextModel(engine, scripts);
            var historical = JsonValues.ParseObject(SpawnResult(parent));
            Assert.AreEqual(results[0]!.ToJsonString(), historical.ToJsonString());
            Reply(engine, parent, "Both checks finished.");
            await Until(engine, "completed", scripts);
        }
        finally { root.Delete(true); }
    }

    private static string WorkerId(MemoryDb db, string run)
    {
        var initial = JsonValues.ParseObject(db.Get(AgentOutbox.ValueKey(run, 0)) ??
            throw new AssertFailedException("Missing initial subagent State."));
        return initial.GetString("id");
    }
}
