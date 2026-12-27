using System.Text.Json.Nodes;
using System.Threading.Channels;
using MiniRP.Desktop;
using static MiniRP.Core.Tests.ExtensionTestFixtures;

namespace MiniRP.Core.Tests;

[TestClass]
public sealed class OutboxTaskTests
{
    private static Provider FixtureProvider() =>
        new("fixture", "Fixture", "openai", ProviderEndpoint.Parse("http://fixture.invalid")!, "", "fixture");

    private static void ReplyContent(HostPort port, JsonObject request, string text)
    {
        var frame = new JsonObject
        {
            ["choices"] = new JsonArray(new JsonObject { ["delta"] = new JsonObject { ["content"] = text } })
        };
        port.Reply(new()
        {
            ["id"] = request.GetString("id"), ["done"] = true,
            ["data"] = "data: " + JsonValues.Serialize(frame) + "\n\n"
        });
    }

    [TestMethod]
    public async Task CrossTurnOutboxTasksKeepForegroundRecoverySeparateAndUseOneTerminalOutcome()
    {
        var root = Directory.CreateTempSubdirectory("minirp-outbox-cross-turn-");
        try
        {
            var path = Path.Combine(root.FullName, "session.sqlite");
            var model = new ModelClient(new HostPort(_ => { }), FixtureProvider);
            var taskId = WorkspaceIds.New();
            OutboxTaskHandle handle;
            using (var session = TestAgentSession.Open("preset", path, model, _ => { }))
            {
                var first = new AgentRun(session, null);
                handle = AgentOutbox.Begin(session.Db, taskId, AgentOutbox.SourceExec, first.Execution.Subject,
                    first.SessionId, "exec", null, null, default);
                var firstContext = first.OutboxContext();
                var listed = AgentOutbox.ListTasks(firstContext);
                Assert.HasCount(1, listed);
                Assert.AreEqual(taskId, listed[0].Id);
                Assert.AreEqual("running", listed[0].Status);
                Assert.AreEqual(AgentOutbox.SourceExec, listed[0].Source);
                Assert.IsFalse(AgentOutbox.GetTask(firstContext, taskId).ToWire().ContainsKey("result"));

                // A second foreground turn recovers the previous turn's journal, never the
                // still-active background task registered under the same owner session.
                var second = new AgentRun(session, null);
                Assert.IsTrue(handle.Token.CanBeCanceled);
                var secondContext = second.OutboxContext();
                var stillRunning = AgentOutbox.GetTask(secondContext, taskId);
                Assert.AreEqual("running", stillRunning.Status);
                Assert.AreEqual(taskId, AgentOutbox.ListTasks(secondContext).Single().Id);
                Assert.IsTrue(AgentOutbox.CancelTask(secondContext, taskId).Requested);
                Assert.IsFalse(AgentOutbox.CancelTask(secondContext, taskId).Requested);
                var cancelled = AgentOutbox.Complete(session.Db, taskId, first.Execution.Subject, first.SessionId,
                    "cancelled", "stopped");
                Assert.IsTrue(cancelled.Changed);
                var late = AgentOutbox.Complete(session.Db, taskId, first.Execution.Subject, first.SessionId,
                    "finished", "late");
                Assert.IsFalse(late.Changed);
                Assert.AreEqual("cancelled", late.Record?.Status);
                Assert.AreEqual("stopped", late.Record?.Result);
                second.End(AgentRun.TerminalStatus.Completed);
            }
            handle.Dispose();
            var provider = FixtureProvider();
            var reopenModel = new ModelClient(new HostPort(_ => { }), () => provider);
            using (var reopened = TestAgentSession.Open("preset", path, reopenModel, _ => { }))
            {
                var next = new AgentRun(reopened, null);
                var context = next.OutboxContext();
                var receipt = AgentOutbox.ListTasks(context).Single();
                Assert.AreEqual(taskId, receipt.Id);
                Assert.AreEqual("cancelled", receipt.Status);
                Assert.AreEqual("cancelled", AgentOutbox.GetTask(context, taskId).Status);
                Assert.IsFalse(AgentOutbox.CancelTask(context, taskId).Requested);
                var inbox = await next.InboxStatus(new(), default);
                var notice = inbox.Pending.Single(item => item.Id == "run-" + taskId);
                Assert.AreEqual("outbox", notice.Type);
                using var db = new MemoryDb(path);
                var input = SessionNotifications.Pending(db).Single(item => item.Id == "run-" + taskId).Input;
                var payload = JsonValues.ParseObject(input.GetString("content").Split('\n', 2)[1]);
                Assert.AreEquivalent(new[] { "id", "source", "status" }, payload.Select(pair => pair.Key).ToArray());
                Assert.AreEqual(taskId, payload.GetString("id"));
                Assert.AreEqual(AgentOutbox.SourceExec, payload.GetString("source"));
                Assert.AreEqual("cancelled", payload.GetString("status"));
                Assert.IsFalse(input.ToJsonString().Contains("stopped", StringComparison.Ordinal));
                next.End(AgentRun.TerminalStatus.Completed);
            }
        }
        finally { root.Delete(true); }
    }

    [TestMethod]
    public async Task MissingActiveHandleRecoveryInterruptsWithoutStartingWorkAndRepeatsIdempotently()
    {
        var root = Directory.CreateTempSubdirectory("minirp-outbox-recovery-");
        try
        {
            var source = Path.Combine(root.FullName, "source.sqlite");
            var restored = Path.Combine(root.FullName, "recovery.sqlite");
            var taskId = WorkspaceIds.New();
            var model = new ModelClient(new HostPort(_ => { }), FixtureProvider);
            OutboxTaskHandle handle;
            using (var session = TestAgentSession.Open("preset", source, model, _ => { }))
            {
                var run = new AgentRun(session, null);
                handle = AgentOutbox.Begin(session.Db, taskId, AgentOutbox.SourceExec, run.Execution.Subject,
                    run.SessionId, "exec", null, null, default);
                session.Db.Snapshot(restored);
                run.End(AgentRun.TerminalStatus.Completed);
            }
            try
            {
                var requests = 0;
                var port = new HostPort(item =>
                {
                    if (item.GetString("kind") == "http_request") Interlocked.Increment(ref requests);
                });
                var provider = FixtureProvider();
                var recoverModel = new ModelClient(port, () => provider);
                for (var attempt = 0; attempt < 2; attempt++)
                {
                    using var session = TestAgentSession.Open("preset", restored, recoverModel, _ => { });
                    var run = new AgentRun(session, null);
                    var context = run.OutboxContext();
                    var receipt = AgentOutbox.GetTask(context, taskId);
                    Assert.AreEqual("interrupted", receipt.Status);
                    Assert.IsFalse(AgentOutbox.CancelTask(context, taskId).Requested);
                    Assert.AreEqual(taskId, AgentOutbox.ListTasks(context).Single().Id);
                    var pending = (await run.InboxStatus(new(), default)).Pending;
                    Assert.HasCount(1, pending.Where(item => item.Id == "run-" + taskId).ToArray());
                    run.End(AgentRun.TerminalStatus.Completed);
                }
                Assert.AreEqual(0, requests, "Recovery must not start another model request.");
            }
            finally { handle.Dispose(); }
        }
        finally { root.Delete(true); }
    }

    [TestMethod]
    public void TaskRecordsRequireTheOwningSessionForReadsAndCancellation()
    {
        var root = Directory.CreateTempSubdirectory("minirp-outbox-owner-");
        try
        {
            var path = Path.Combine(root.FullName, "session.sqlite");
            var model = new ModelClient(new HostPort(_ => { }), FixtureProvider);
            var taskId = WorkspaceIds.New();
            using var session = TestAgentSession.Open("preset", path, model, _ => { });
            var run = new AgentRun(session, null);
            using var handle = AgentOutbox.Begin(session.Db, taskId, AgentOutbox.SourceExec, run.Execution.Subject,
                run.SessionId, "exec", null, null, default);
            var otherOwner = HarnessExecution.Agent(WorkspaceIds.New(), "PresetAgent").Subject;
            Assert.IsNull(AgentOutbox.ReadForCaller(session.Db, otherOwner, run.SessionId, taskId));
            Assert.IsEmpty(AgentOutbox.ListRunning(session.Db, otherOwner, run.SessionId));
            Assert.IsFalse(AgentOutbox.Cancel(session.Db, otherOwner, run.SessionId, taskId).Requested);
            Assert.IsFalse(AgentOutbox.Complete(session.Db, taskId, otherOwner, run.SessionId,
                "finished", "spoofed").Changed);
            var context = run.OutboxContext();
            var current = AgentOutbox.GetTask(context, taskId);
            Assert.AreEqual("running", current.Status);
            Assert.IsTrue(AgentOutbox.CancelTask(context, taskId).Requested);
            AgentOutbox.Complete(session.Db, taskId, run.Execution.Subject, run.SessionId, "cancelled", "owner stopped");
            Assert.AreEqual("cancelled", AgentOutbox.GetTask(context, taskId).Status);
            run.End(AgentRun.TerminalStatus.Completed);
        }
        finally { root.Delete(true); }
    }

    [TestMethod]
    public async Task LegacyChildReceiptMigratesWithBackupAndRecoversAsInterrupted()
    {
        var root = Directory.CreateTempSubdirectory("minirp-outbox-legacy-");
        try
        {
            var run = WorkspaceIds.New();
            var savedRun = WorkspaceIds.New();
            var archivedRun = WorkspaceIds.New();
            var preset = WorkspaceIds.New();
            var worker = WorkspaceIds.New();
            var archivedWorker = WorkspaceIds.New();
            var path = SessionFiles.PresetDatabase(SessionFiles.PresetDirectory(root.FullName, preset));
            var profile = Path.Combine(SessionFiles.PluginDirectory(root.FullName, preset), worker);
            Directory.CreateDirectory(profile);
            File.WriteAllText(Path.Combine(profile, "worker.json"), "{}");
            SubagentCoordinator.EnsureOutboxSource();
            var legacy = SubagentCoordinator.RunValue(new(worker, run, "Legacy worker", "running", "")).ToJsonString();
            const string savedReport = "A saved report from before ValueTask history.";
            var finished = SubagentCoordinator.RunValue(new(worker, savedRun, "Legacy worker", "finished", savedReport));
            var archiveProfile = Path.Combine(SessionFiles.PluginDirectory(root.FullName, preset), archivedWorker);
            Directory.CreateDirectory(archiveProfile);
            File.WriteAllText(Path.Combine(archiveProfile, "worker.json"), new JsonObject
            {
                ["_run"] = archivedRun, ["status"] = "archived", ["result"] = savedReport
            }.ToJsonString());
            var staleReceipt = SubagentCoordinator.RunValue(new(archivedWorker, archivedRun, "Archived worker", "running", ""));
            using (var db = new MemoryDb(path))
                db.WriteInternal((SubagentCoordinator.RunReceiptKey(run), legacy),
                    (SubagentCoordinator.RunReceiptKey(savedRun), finished.ToJsonString()),
                    (SubagentCoordinator.RunReceiptKey(archivedRun), staleReceipt.ToJsonString()));
            var model = new ModelClient(new HostPort(item => Assert.AreNotEqual("http_request", item.GetString("kind"))),
                FixtureProvider);
            using var session = TestAgentSession.Open("preset", path, model, _ => { });
            var current = new AgentRun(session, null);
            var context = current.OutboxContext();
            var receipt = AgentOutbox.GetTask(context, run);
            Assert.AreEqual(run, receipt.Id);
            Assert.AreEqual("interrupted", receipt.Status);
            var interruption = (await AgentOutbox.ReadHistory(context, run)).Items.Single()!.GetString("result");
            StringAssert.Contains(interruption, "host stopped", StringComparison.OrdinalIgnoreCase);
            using var inspect = new MemoryDb(path);
            Assert.AreEqual(legacy, inspect.Get(AgentOutbox.RollbackPrefix + run));
            Assert.IsNotNull(inspect.Get(AgentOutbox.HistoryPrefix + run));
            // The legacy child entry stays as immutable read-only history, while
            // the validated terminal receipt lives only in the Outbox history.
            Assert.AreEqual(legacy, inspect.Get(SubagentCoordinator.RunReceiptKey(run)));
            Assert.AreEqual("interrupted", SubagentCoordinator.ReadRunReceipt(inspect, run)?.Status);
            Assert.IsNotEmpty(SubagentCoordinator.ReadRunReceipt(inspect, run)?.Result ?? "");
            var pending = SessionNotifications.Pending(inspect).Single(item => item.Id == "run-" + run).Input;
            Assert.IsFalse(pending.ToJsonString().Contains(interruption, StringComparison.Ordinal));
            for (var attempt = 0; attempt < 2; attempt++)
            {
                var page = await AgentOutbox.ReadHistory(context, savedRun, limit: 1);
                Assert.IsTrue(page.Finished);
                Assert.AreEqual(1L, page.NextCursor);
                var state = page.Items.Single()!;
                Assert.AreEqual(savedReport, state.GetString("result"));
                Assert.AreEqual(savedRun, state.GetString("run"));
                Assert.IsEmpty((await AgentOutbox.ReadHistory(context, savedRun, cursor: page.NextCursor)).Items);
            }
            Assert.IsNull(inspect.Get(AgentOutbox.HistoryPrefix + savedRun));
            Assert.IsNull(inspect.Get(AgentOutbox.RollbackPrefix + savedRun));
            var archived = (await AgentOutbox.ReadHistory(context, archivedRun)).Items.Single()!;
            Assert.AreEqual("archived", archived.GetString("status"));
            Assert.AreEqual(savedReport, archived.GetString("result"));
            current.End(AgentRun.TerminalStatus.Completed);
        }
        finally { root.Delete(true); }
    }

    [TestMethod]
    public async Task BranchSnapshotsDoNotInheritLiveTasksOrAllowTheirCancellation()
    {
        var root = Directory.CreateTempSubdirectory("minirp-outbox-branch-");
        try
        {
            var path = Path.Combine(root.FullName, "parent.sqlite");
            var branch = Path.Combine(root.FullName, "branch.sqlite");
            var history = Path.Combine(root.FullName, "history.sqlite");
            var taskId = WorkspaceIds.New();
            var model = new ModelClient(new HostPort(_ => { }), FixtureProvider);
            using (var parent = TestAgentSession.Open("preset", path, model, _ => { }))
            {
                var run = new AgentRun(parent, null);
                using var handle = AgentOutbox.Begin(parent.Db, taskId, AgentOutbox.SourceExec, run.Execution.Subject,
                    run.SessionId, "exec", null, null, default);
                parent.Db.SnapshotSession(branch, branchHistory: true);
                using var fork = TestAgentSession.Open("preset", branch, model, _ => { });
                var forkRun = new AgentRun(fork, null);
                Assert.ThrowsExactly<ArgumentException>(() => AgentOutbox.GetTask(forkRun.OutboxContext(), taskId));
                Assert.IsFalse(AgentOutbox.CancelTask(forkRun.OutboxContext(), taskId).Requested);
                Assert.AreEqual("running", AgentOutbox.GetTask(run.OutboxContext(), taskId).Status);
                AgentOutbox.Complete(parent.Db, taskId, run.Execution.Subject, run.SessionId, "finished", "history report");
                forkRun.End(AgentRun.TerminalStatus.Completed);
                parent.Db.SnapshotSession(history, branchHistory: true);
                using var past = TestAgentSession.Open("preset", history, model, _ => { });
                var pastRun = new AgentRun(past, null);
                // A branch gets a fresh session identity; foreign terminal records
                // must not leak through an optional source callback or legacy path.
                Assert.IsEmpty(AgentOutbox.ListTasks(pastRun.OutboxContext()));
                Assert.ThrowsExactly<UnauthorizedAccessException>(() =>
                    AgentOutbox.GetTask(pastRun.OutboxContext(), taskId));
                Assert.IsFalse(AgentOutbox.CancelTask(pastRun.OutboxContext(), taskId).Requested);
                var pending = (await pastRun.InboxStatus(new(), default)).Pending;
                Assert.IsEmpty(pending.Where(item => item.Id == "run-" + taskId).ToArray());
                pastRun.End(AgentRun.TerminalStatus.Completed);
                run.End(AgentRun.TerminalStatus.Completed);
            }
        }
        finally { root.Delete(true); }
    }

    [TestMethod]
    public async Task CancelAndCompleteRacesKeepOneTerminalOutcomeWithoutDisposedCancellationFailures()
    {
        var root = Directory.CreateTempSubdirectory("minirp-outbox-race-");
        try
        {
            var path = Path.Combine(root.FullName, "session.sqlite");
            var model = new ModelClient(new HostPort(_ => { }), FixtureProvider);
            using var session = TestAgentSession.Open("preset", path, model, _ => { });
            var run = new AgentRun(session, null);
            for (var attempt = 0; attempt < 24; attempt++)
            {
                var taskId = WorkspaceIds.New();
                var handle = AgentOutbox.Begin(session.Db, taskId, AgentOutbox.SourceExec, run.Execution.Subject,
                    run.SessionId, "exec", null, null, default);
                var status = attempt % 2 == 0 ? "cancelled" : "finished";
                var complete = Task.Run(() =>
                {
                    var result = AgentOutbox.Complete(session.Db, taskId, run.Execution.Subject, run.SessionId, status, "done");
                    handle.Dispose();
                    return result;
                });
                var cancel = Task.Run(() => AgentOutbox.Cancel(session.Db, run.Execution.Subject, run.SessionId, taskId));
                await Task.WhenAll(complete, cancel);
                var context = run.OutboxContext();
                var terminal = AgentOutbox.GetTask(context, taskId);
                Assert.AreEqual(status, terminal.Status);
                Assert.AreEqual("done", AgentOutbox.Find(session.Db, taskId)?.Result);
                Assert.IsFalse(AgentOutbox.CancelTask(context, taskId).Requested);
            }
            run.End(AgentRun.TerminalStatus.Completed);
        }
        finally { root.Delete(true); }
    }

    [TestMethod]
    public async Task ParentAuthorityRequiresTheTrustedPresetSessionAndRejectsPresetTemplates()
    {
        var root = Directory.CreateTempSubdirectory("minirp-outbox-parent-policy-");
        try
        {
            var workspace = new Workspace(root.FullName);
            var preset = workspace.InitialPreset().Id;
            workspace.UsePreset(preset);
            var port = new HostPort(_ => { });
            await using var runtime = new PluginRuntime(root.FullName, port, _ => { },
                (_, _, _, _, _) => Task.FromResult<JsonNode?>(null));
            runtime.Load();
            var model = new ModelClient(port, FixtureProvider);
            var factory = new AgentSession.Factory(port, runtime, Path.Combine(root.FullName, "attachments"), () => "", () => workspace);
            var pages = new PageSource(port, new LocalPageFetcher(port), () => new());
            var coordinator = new SubagentCoordinator(root.FullName, factory, runtime, _ => model.SelectedProvider, _ => { }, default);
            void Trace(JsonObject item) { }
            var workerContext = new JsonObject { ["agent"] = "preset", ["preset"] = preset, ["session"] = WorkspaceIds.New() };
            await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(() =>
                coordinator.Execute(workerContext, new() { ["action"] = "subagentList" }, Trace, default));
            await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(() =>
                coordinator.Execute(workerContext, new() { ["action"] = "subagentSpawn",
                    ["template"] = AssetUrlValue.Write(AgentTemplate.BaseUrl("temporary")), ["name"] = "Worker", ["message"] = "Task." }, Trace, default));
            var parentContext = new JsonObject { ["agent"] = "preset", ["preset"] = preset, ["session"] = "preset-" + preset };
            await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(() =>
                coordinator.Execute(parentContext, new() { ["action"] = "subagentSpawn",
                    ["template"] = AssetUrlValue.Write(AgentTemplate.BaseUrl("preset")), ["name"] = "Impostor", ["message"] = "Task." }, Trace, default));
        }
        finally { root.Delete(true); }
    }

    [TestMethod]
    public async Task ForegoingForegroundVisibilityDoesNotCancelTheBackgroundWorker()
    {
        var root = Directory.CreateTempSubdirectory("minirp-outbox-foreground-");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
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
            var model = new ModelClient(port, FixtureProvider);
            var factory = new AgentSession.Factory(port, runtime, Path.Combine(root.FullName, "attachments"), () => "", () => workspace);
            var pages = new PageSource(port, new LocalPageFetcher(port), () => new());
            var coordinator = new SubagentCoordinator(root.FullName, factory, runtime, _ => model.SelectedProvider, _ => { }, token);
            void Trace(JsonObject item)
            {
                if (item.GetString("kind") == "plugin_agent_status") statuses.Writer.TryWrite(item);
            }
            var created = await coordinator.Execute(new JsonObject { ["agent"] = "preset", ["preset"] = preset }, new()
            {
                ["action"] = "subagentSpawn",
                ["template"] = AssetUrlValue.Write(AgentTemplate.BaseUrl("temporary")),
                ["name"] = "Background worker", ["message"] = "Keep working."
            }, Trace, token);
            var run = created.GetString("id");
            Assert.AreEqual("running", (await statuses.Reader.ReadAsync(token)).GetString("status"));
            var request = await requests.Reader.ReadAsync(token);
            factory.SetForeground(false);
            ReplyContent(port, request, "Survived the foreground switch.");
            Assert.AreEqual("finished", (await statuses.Reader.ReadAsync(token)).GetString("status"));
            await coordinator.Drain();
            var database = SessionFiles.PresetDatabase(SessionFiles.PresetDirectory(root.FullName, preset));
            using var check = new MemoryDb(database);
            var terminal = JsonValues.ParseObject(check.Get(AgentOutbox.HistoryPrefix + run)!);
            Assert.AreEqual("finished", terminal.GetString("status"));
            Assert.AreEqual("Survived the foreground switch.", terminal.GetString("result"));
            factory.SetForeground(true);
        }
        finally { root.Delete(true); }
    }

    [TestMethod]
    public async Task LongReportPersistentSubscriptionReopenAndBranchKeepModelNoticesMinimalAndReadable()
    {
        var root = Directory.CreateTempSubdirectory("minirp-outbox-long-report-");
        try
        {
            using var scripts = new PluginScripts();
            var preset = "";
            string run = "", id = "";
            var presetDatabase = "";
            const string longReport = "LONG_REPORT_START:" + "long-report-body-" + ":LONG_REPORT_END";
            var longText = longReport + new string('x', 6000);
            await using (var engine = new Engine(root.FullName))
            {
                Configure(engine);
                preset = engine.Workspace.PresetId;
                engine.Dispatch(new() { ["op"] = "message", ["agent"] = "preset", ["preset"] = preset, ["text"] = "Delegate a long report." });
                ReplyTool(engine, await NextModel(engine, scripts), "activateSkill", new() { ["name"] = "Subagents" });
                ReplyTool(engine, await NextModel(engine, scripts), "subagentSpawn", new()
                {
                    ["template"] = AssetUrlValue.Write(AgentTemplate.BaseUrl("temporary")),
                    ["name"] = "LongReporter", ["message"] = "Produce the long report."
                });
                var running = await NextModels(engine, scripts, 2);
                var parent = running.Single(request => Offers(request, "subagentSpawn"));
                var child = running.Single(request => request != parent);
                var worker = JsonValues.ParseObject(JsonValues.ParseObject(parent.GetString("body"))
                    .GetArray("messages").Last(message => message.GetString("role") == "tool").GetString("content"));
                run = worker.GetString("id");
                id = run;
                presetDatabase = SessionFiles.PresetDatabase(SessionFiles.PresetDirectory(root.FullName, preset));
                Reply(engine, parent, "Waiting for the report.");
                await Until(engine, "completed", scripts, match: item => item.GetString("text") == "Waiting for the report.");

                Reply(engine, child, longText);
                parent = await NextModel(engine, scripts);
                var messages = JsonValues.ParseObject(parent.GetString("body")).GetArray("messages");
                Assert.IsFalse(messages.Any(message => message.GetString("content").Contains("LONG_REPORT_START", StringComparison.Ordinal)));
                var notices = messages.Where(message => message.GetString("content").StartsWith("Background task status changed.",
                    StringComparison.Ordinal) && message.GetString("content").Contains(run, StringComparison.Ordinal) &&
                    message.GetString("content").Contains("\"status\":\"finished\"", StringComparison.Ordinal)).ToArray();
                Assert.HasCount(1, notices, "One locator-only Outbox notice carries the terminal event.");
                Assert.IsFalse(notices[0].GetString("content").Contains("long-report-body", StringComparison.Ordinal));
                var payload = JsonValues.ParseObject(notices[0].GetString("content").Split('\n', 2)[1]);
                Assert.AreEqual(run, payload.GetString("id"));
                Assert.AreEqual("finished", payload.GetString("status"));
                Assert.IsFalse(payload.ContainsKey("result"));
                Assert.IsFalse(payload.ContainsKey("name"));

                ReplyTool(engine, parent, CodeMode.Name, new()
                {
                    ["code"] = "const task = await api.Outbox.getTask({id:" + JsonValues.Serialize(worker["id"]) +
                        "}); const page = await task.readHistory({limit:1024}); const states = page.items; return states[states.length - 1].result;"
                });
                parent = await NextModel(engine, scripts);
                var explicitRead = JsonValues.ParseObject(parent.GetString("body")).GetArray("messages")
                    .Last(message => message.GetString("role") == "tool").GetString("content");
                Assert.AreEqual(longText, explicitRead);
                Reply(engine, parent, "I read the long report.");
                await Until(engine, "completed", scripts, match: item => item.GetString("text") == "I read the long report.");

                // The persisted terminal receipt remains readable after reopening.
                using (var owner = MemoryDb.ReadOnly(presetDatabase))
                {
                    Assert.AreEqual(longText, SubagentCoordinator.ReadRunReceipt(owner, run)?.Result);
                    Assert.IsFalse(AgentSession.HasPendingSystemMessages(owner));
                }
            }
            await using (var reopened = new Engine(root.FullName))
            {
                Configure(reopened);
                reopened.Dispatch(new() { ["op"] = "open_preset", ["preset"] = preset });
                await Until(reopened, "preset_opened", scripts);
                reopened.Dispatch(new() { ["op"] = "message", ["agent"] = "preset", ["preset"] = preset, ["text"] = "Read it again." });
                var parent = await NextModel(reopened, scripts);
                ReplyTool(reopened, parent, CodeMode.Name, new()
                {
                    ["code"] = "const task = await api.Outbox.getTask({id:" + JsonValues.Serialize(run) +
                        "}); const page = await task.readHistory({limit:1024}); const states = page.items; return states[states.length - 1].result;"
                });
                parent = await NextModel(reopened, scripts);
                var explicitRead = JsonValues.ParseObject(parent.GetString("body")).GetArray("messages")
                    .Last(message => message.GetString("role") == "tool").GetString("content");
                Assert.AreEqual(longText, explicitRead);
                Reply(reopened, parent, "Read after reopen.");
                await Until(reopened, "completed", scripts, match: item => item.GetString("text") == "Read after reopen.");
            }

            // A branch keeps the terminal report read-only and cannot cancel or receive a callback.
            var branchPath = Path.Combine(root.FullName, "branch.sqlite");
            using (var parentDb = new MemoryDb(presetDatabase))
                parentDb.SnapshotSession(branchPath, branchHistory: true);
            var branchModel = new ModelClient(new HostPort(item => Assert.AreNotEqual("http_request", item.GetString("kind"))), FixtureProvider);
            using (var branchSession = TestAgentSession.Open("preset", branchPath, branchModel, _ => { }))
            {
                var branchRun = new AgentRun(branchSession, null);
                Assert.IsEmpty(AgentOutbox.ListTasks(branchRun.OutboxContext()));
                Assert.ThrowsExactly<UnauthorizedAccessException>(() =>
                    AgentOutbox.GetTask(branchRun.OutboxContext(), run));
                Assert.IsFalse(AgentOutbox.CancelTask(branchRun.OutboxContext(), run).Requested);
                var inbox = await branchRun.InboxStatus(new(), default);
                Assert.IsFalse(inbox.Pending.Any(item => item.Id == "run-" + run || item.Id.Contains(run, StringComparison.Ordinal)));
                branchRun.End(AgentRun.TerminalStatus.Completed);
            }
        }
        finally { root.Delete(true); }
    }

    [TestMethod]
    public async Task SubagentRunsRegisterOnceInOutboxAndNotifyOnlyTaskIdentity()
    {
        var root = Directory.CreateTempSubdirectory("minirp-outbox-subagent-");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(40));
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
            var model = new ModelClient(port, FixtureProvider);
            var factory = new AgentSession.Factory(port, runtime, Path.Combine(root.FullName, "attachments"), () => "", () => workspace);
            var pages = new PageSource(port, new LocalPageFetcher(port), () => new());
            var coordinator = new SubagentCoordinator(root.FullName, factory, runtime, _ => model.SelectedProvider, _ => { }, token);
            var context = new JsonObject { ["agent"] = "preset", ["preset"] = preset };
            void Trace(JsonObject item)
            {
                if (item.GetString("kind") == "plugin_agent_status") statuses.Writer.TryWrite(item);
            }
            var created = await coordinator.Execute(context, new()
            {
                ["action"] = "subagentSpawn",
                ["template"] = AssetUrlValue.Write(AgentTemplate.BaseUrl("temporary")),
                ["name"] = "Worker", ["message"] = "Check the fixture."
            }, Trace, token);
            var runId = created.GetString("id");
            var listedWorkers = (await coordinator.Execute(context, new() { ["action"] = "subagentList" }, Trace, token))!.AsArray();
            var workerId = listedWorkers.Select(node => node!.GetString("id")).First(id => id.Length > 0);
            Assert.AreEqual("running", (await statuses.Reader.ReadAsync(token)).GetString("status"));
            var firstRequest = await requests.Reader.ReadAsync(token);
            var presetDatabase = SessionFiles.PresetDatabase(SessionFiles.PresetDirectory(root.FullName, preset));
            const string fullReport = "Full fixture report that must stay out of automatic Inbox notices. " + "details";
            using (var parent = TestAgentSession.Open("preset", presetDatabase, model, _ => { }))
            {
                var parentRun = new AgentRun(parent, null);
                var outbox = parentRun.OutboxContext();
                var running = AgentOutbox.GetTask(outbox, runId);
                Assert.AreEqual(runId, running.Id);
                Assert.AreEqual("running", running.Status);
                Assert.AreEqual(AgentOutbox.SourceSubagent, running.Source);
                Assert.HasCount(1, AgentOutbox.ListTasks(outbox));

                ReplyContent(port, firstRequest, fullReport);
                while (true)
                {
                    var receipt = AgentOutbox.GetTask(outbox, runId);
                    if (receipt.Status != "running")
                    {
                        Assert.AreEqual("finished", receipt.Status);
                        break;
                    }
                    await Task.Delay(10, token);
                }
                Assert.AreEqual("finished", (await statuses.Reader.ReadAsync(token)).GetString("status"));
                var notice = (await parentRun.InboxStatus(new(), token)).Pending.Single(item => item.Id == "run-" + runId);
                Assert.AreEqual("outbox", notice.Type);
                using (var inspect = new MemoryDb(presetDatabase))
                {
                    var input = SessionNotifications.Pending(inspect).Single(item => item.Id == "run-" + runId).Input;
                    var payload = JsonValues.ParseObject(input.GetString("content").Split('\n', 2)[1]);
                    CollectionAssert.AreEquivalent(new[] { "id", "source", "status" }, payload.Select(pair => pair.Key).ToArray());
                    Assert.AreEqual(runId, payload.GetString("id"));
                    Assert.AreEqual(AgentOutbox.SourceSubagent, payload.GetString("source"));
                    Assert.AreEqual("finished", payload.GetString("status"));
                    Assert.IsFalse(input.ToJsonString().Contains("Full fixture report", StringComparison.Ordinal));
                }
                var history = await AgentOutbox.ReadHistory(outbox, runId, token: token);
                Assert.AreEqual(fullReport, history.Items.Last()!.GetString("result"),
                    "Full report remains readable by task ID.");
                using (var readonlyParent = MemoryDb.ReadOnly(presetDatabase))
                using (HarnessExecution.Agent(parentRun.SessionId, "PresetAgent").Enter(token))
                {
                    var binding = coordinator.WatchRun(readonlyParent, preset, runId);
                    using var current = binding.Topic.Open("current", () => { }, binding.Authorize);
                    Assert.IsTrue(current.Read(out var value));
                    var report = value!.Value!.AsObject();
                    Assert.AreEqual(runId, report.GetString("run"));
                    Assert.AreEqual(workerId, report.GetString("id"));
                    Assert.AreEqual(fullReport, report.GetString("result"));
                }

                // An idle worker receiving a message starts a new run for the same profile
                // and returns that real run ID in the sendMessage receipt.
                var mail = new AgentSkill.Turn([coordinator.Communication(preset, Trace)]);
                var secondReceipt = (await mail.Invoke("sendMessage", new() { ["to"] = workerId, ["text"] = "One more fixture check." }, token))!.AsObject();
                var secondStatus = await statuses.Reader.ReadAsync(token);
                Assert.AreEqual("running", secondStatus.GetString("status"));
                var secondRequest = await requests.Reader.ReadAsync(token);
                var currentRun = AgentOutbox.ListTasks(outbox).Single(task => task.Status == "running").Id;
                Assert.AreNotEqual(runId, currentRun, "A new run must have its own task ID.");
                Assert.AreEqual(currentRun, secondReceipt.GetString("run"));
                using (var inspect = new MemoryDb(presetDatabase))
                {
                    Assert.HasCount(1, inspect.Query("SELECT key FROM entries WHERE key GLOB ?", AgentOutbox.TaskPrefix + "*"));
                    Assert.HasCount(1, inspect.Query("SELECT key FROM entries WHERE key GLOB ?", AgentOutbox.HistoryPrefix + "*"));
                    Assert.AreEqual(workerId, JsonValues.ParseObject(inspect.Get(AgentOutbox.TaskKeyFor(currentRun))!).GetString("worker"));
                    var terminal = JsonValues.ParseObject(inspect.Get(AgentOutbox.HistoryPrefix + runId)!);
                    Assert.AreEqual("finished", terminal.GetString("status"));
                    Assert.AreEqual(fullReport, terminal.GetString("result"));
                    Assert.IsFalse(inspect.Get(SubagentCoordinator.RunReceiptKey(runId))!.Contains("Full fixture report", StringComparison.Ordinal));
                    var profile = JsonValues.ParseObject(File.ReadAllText(Path.Combine(SessionFiles.PluginDirectory(root.FullName, preset), workerId, "worker.json")));
                    Assert.AreEqual(2, profile.GetInt32("profile_version"));
                    Assert.IsFalse(profile.ContainsKey("status"));
                    Assert.IsFalse(profile.ContainsKey("result"));
                    Assert.AreEqual(currentRun, profile.GetString("_run"));
                }

                // Delivering a message to the running worker does not register another task.
                var runningReceipt = (await mail.Invoke("sendMessage", new() { ["to"] = workerId, ["text"] = "Keep running." }, token))!.AsObject();
                Assert.IsFalse(runningReceipt.ContainsKey("run"));
                Assert.HasCount(2, AgentOutbox.ListTasks(outbox));
                Assert.AreEqual(currentRun, AgentOutbox.ListTasks(outbox).Single(task => task.Status == "running").Id);
                Assert.IsTrue(AgentOutbox.CancelTask(outbox, currentRun).Requested);
                using var cancelRead = MemoryDb.ReadOnly(presetDatabase);
                Assert.IsFalse((await coordinator.CancelRun(cancelRead, preset, new(currentRun), token)).Requested);
                while (true)
                {
                    var cancelled = AgentOutbox.GetTask(outbox, currentRun);
                    if (cancelled.Status != "running")
                    {
                        Assert.AreEqual("cancelled", cancelled.Status);
                        var cancelledHistory = await AgentOutbox.ReadHistory(outbox, currentRun, token: token);
                        Assert.AreEqual("Agent run was cancelled.", cancelledHistory.Items.Last()!.GetString("result"));
                        break;
                    }
                    await Task.Delay(10, token);
                }
                Assert.IsFalse((await coordinator.CancelRun(cancelRead, preset, new(runId), token)).Requested);
                parentRun.End(AgentRun.TerminalStatus.Completed);
            }
            await coordinator.Drain();
        }
        finally { root.Delete(true); }
    }
}
