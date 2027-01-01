using MiniRP.Desktop;
using System.Reflection;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace MiniRP.Core.Tests;

public sealed partial class AgentRuntimeTests
{
    [TestMethod]
    public void DurableBatchAndUsagePrefixPreserveExistingSerialization()
    {
        var provider = new Provider("fixture", "Fixture", "openai", ProviderEndpoint.Parse("http://fixture.invalid")!, "", "fixture");
        var model = new ModelClient(new HostPort(_ => { }), () => provider);
        using var session = TestAgentSession.Open("chat", ":memory:", model, _ => { });
        var history = new JsonArray(new JsonObject { ["role"] = "user", ["content"] = "中文 < & \" \n 👋" },
            new JsonObject { ["role"] = "assistant", ["tool_calls"] = new JsonArray(new JsonObject { ["id"] = "fixture" }) });
        var instructions = new JsonObject { ["base"] = "测试", ["active"] = new JsonArray("Library") };
        var run = new AgentRun(session, null);
        run.BeginBatch(history, "fixture summary", instructions, ["one", "two"]);
        var stored = session.Db.Get(AgentRun.Batch)!;
        var frame = JsonValues.ParseObject(stored);
        Assert.AreEqual(new JsonObject { ["id"] = frame.GetString("id"), ["history"] = history.DeepClone(),
            ["summary"] = "fixture summary", ["instructions"] = instructions.DeepClone(),
            ["deliveries"] = new JsonArray("one", "two") }.ToJsonString(), stored);
        var tools = new JsonArray(Tools.Define("fixture", "检查"));
        var usage = new ContextUsage(session.Db);
        usage.Observe(model, history, tools, 100, 130);
        var (_, record) = usage.Record();
        var expected = ContextUsage.Fingerprint(JsonValues.Serialize(tools) + "\n" + JsonValues.Serialize(history));
        Assert.AreEqual(expected, JsonValues.ParseObject(record).GetString("prefix"));
        history.AddNode(new JsonObject { ["role"] = "tool", ["content"] = "fixture result" });
        Assert.AreEqual(150, usage.Forecast(model, history, tools, 120));
        history[0]!["content"] = "changed";
        Assert.AreEqual(120, usage.Forecast(model, history, tools, 120));
        Assert.AreEqual(stored, session.Db.Get(AgentRun.Batch));
        run.End(AgentRun.TerminalStatus.Completed);
    }

    private static void SeedLegacyDeferredReceipt(MemoryDb db, JsonObject call)
    {
        call["deferred"] = true;
        call["hook"] = AgentRun.HookPrefix + "tool-" + call.GetString("id");
        db.WriteInternal((AgentRun.Calls + call.GetString("id"), call.ToJsonString()),
            (AgentRun.Prefix + "watches/" + call.GetString("hook"), "1"));
    }

    [TestMethod]
    public async Task TheFirstOutboxTerminalCommitSurvivesRestartsAndLaterOutcomes()
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            var path = Path.Combine(folder.FullName, "session.sqlite");
            var model = new ModelClient(new HostPort(_ => { }), () => Provider.From(new()));
            var random = new Random(149);
            var statuses = Enum.GetValues<AgentRun.TerminalStatus>();
            var outcomes = new Dictionary<string, (string Status, string Result)>();
            string[] terminal = ["finished", "failed", "cancelled", "interrupted"];
            using (var session = TestAgentSession.Open("chat", path, model, _ => { }))
            {
                var run = new AgentRun(session, null);
                var context = run.OutboxContext();
                for (var index = 0; index < 48; index++)
                {
                    using var source = new CancellationTokenSource();
                    var id = WorkspaceIds.New();
                    var handle = AgentOutbox.Begin(session.Db, id, AgentOutbox.SourceExec, context.Owner,
                        context.SessionId, "send", null, new(), default, source);
                    if (random.Next(2) == 0) Assert.IsTrue(AgentOutbox.CancelTask(context, id).Requested);
                    var chosen = terminal[random.Next(terminal.Length)];
                    var value = "first-" + index;
                    Assert.IsTrue(AgentOutbox.Complete(session.Db, id, context.Owner, context.SessionId, chosen, value).Changed);
                    for (var attempt = 0; attempt < 6; attempt++)
                        Assert.IsFalse(AgentOutbox.Complete(session.Db, id, context.Owner, context.SessionId,
                            terminal[random.Next(terminal.Length)], "duplicate").Changed);
                    Assert.IsFalse(AgentOutbox.CancelTask(context, id).Requested);
                    outcomes.Add(id, (chosen, value));
                    handle.Dispose();
                }
                run.End(AgentRun.TerminalStatus.Completed);
                run.End(AgentRun.TerminalStatus.Failed);
                var durableRun = JsonValues.ParseObject(session.Db.Get(AgentRun.Prefix + "runs/" + run.Id)!);
                Assert.AreEqual("completed", durableRun.GetString("status"));
            }
            using var reopened = TestAgentSession.Open("chat", path, model, _ => { });
            var next = new AgentRun(reopened, null);
            var reopenedContext = next.OutboxContext();
            Assert.HasCount(outcomes.Count, AgentOutbox.ListTasks(reopenedContext));
            foreach (var (id, expected) in outcomes)
            {
                var receipt = AgentOutbox.GetTask(reopenedContext, id);
                Assert.AreEqual(expected.Item1, receipt.Status);
                var record = AgentOutbox.Find(reopened.Db, id);
                Assert.AreEqual(expected.Item2, record?.Result);
            }
            next.End(AgentRun.TerminalStatus.Completed);
        }
        finally { folder.Delete(true); }
    }

    [TestMethod]
    public async Task ForkKeepsCompletedReceiptsWithoutInheritingSubscriptionsOrLiveChildren()
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            var model = new ModelClient(new HostPort(_ => { }), () => new("fixture", "Fixture", "openai", ProviderEndpoint.Parse("http://fixture.invalid")!, "", "fixture"));
            using var parent = TestAgentSession.Open("chat", Path.Combine(folder.FullName, "parent.sqlite"), model, _ => { });
            var original = new AgentRun(parent, null);
            using var cancel = new CancellationTokenSource();
            var id = WorkspaceIds.New();
            var handle = AgentOutbox.Begin(parent.Db, id, AgentOutbox.SourceExec, original.Execution.Subject,
                original.SessionId, "report", null, new JsonObject { ["parent_tool_call_id"] = "ancestor" }, default, cancel);
            var legacyWatch = AgentRun.Prefix + "watches/" + id;
            Assert.AreEqual(id, AgentOutbox.ListTasks(original.OutboxContext()).Single().Id);
            parent.Db.WriteInternal((legacyWatch, "1"));
            var result = new string('界', 30000);
            AgentOutbox.Complete(parent.Db, id, original.Execution.Subject, original.SessionId, "finished", result, notify: false);
            handle.Dispose();
            Assert.IsFalse(parent.PendingSteers().Any());
            Assert.IsTrue(AgentRun.PreviewResult(result).Length < result.Length);
            var done = WorkspaceIds.New();
            var pending = WorkspaceIds.New();
            AgentRun.RegisterChild(parent.Db, done);
            AgentRun.CompleteChild(parent.Db, done, new() { ["role"] = "user", ["content"] = "complete" });
            AgentRun.RegisterChild(parent.Db, pending);
            parent.Db.WriteInternal((SessionNotifications.NotificationPrefix + "run-" + done, null));
            var path = Path.Combine(folder.FullName, "fork.sqlite");
            parent.Db.SnapshotSession(path, branchHistory: true);
            AgentRun.CompleteChild(parent.Db, pending, new() { ["content"] = "future" });
            using var child = TestAgentSession.Open("chat", path, model, _ => { });
            var fork = new AgentRun(child, null);
            var inbox = await fork.InboxStatus(new(), default);
            Assert.AreNotEqual(original.SessionId, inbox.Session);
            Assert.IsEmpty(inbox.Subscriptions);
            Assert.IsNull(child.Db.Get(legacyWatch));
            var forkContext = fork.OutboxContext();
            Assert.IsEmpty(AgentOutbox.ListTasks(forkContext));
            Assert.ThrowsExactly<UnauthorizedAccessException>(() => AgentOutbox.GetTask(forkContext, id));
            Assert.IsFalse(AgentOutbox.CancelTask(forkContext, id).Requested);
            Assert.IsNull(child.Db.Get(AgentRun.Prefix + "children/" + pending));
            Assert.IsFalse(inbox.Pending.Any(entry => entry.Id == "run-" + pending));
            Assert.ThrowsExactly<ArgumentException>(() => AgentOutbox.GetTask(forkContext, "unknown"));
        }
        finally { folder.Delete(true); }
    }

    [TestMethod]
    public void PausedForkRecoversToolBatchBeforeSelectingInputWithoutParentHooks()
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            var model = new ModelClient(new HostPort(_ => { }), () => new("fixture", "Fixture", "openai", ProviderEndpoint.Parse("http://fixture.invalid")!, "", "fixture"));
            using var token = new CancellationTokenSource();
            using var parent = TestAgentSession.Open("chat", Path.Combine(folder.FullName, "parent.sqlite"), model, _ => { });
            var turn = InteractiveRun.Create(parent, "Original", "Original", "user", new(), false, false, null);
            turn.Begin();
            var run = new AgentRun(parent, null);
            var frame = JsonValues.ParseObject("""
                {"role":"assistant","tool_calls":[{"id":"a","type":"function","function":{"name":"deferred","arguments":"{}"}},
                 {"id":"b","type":"function","function":{"name":"saved","arguments":"{}"}}]}
                """);
            run.BeginBatch(new JsonArray(new JsonObject { ["role"] = "user", ["content"] = "Original" }, frame),
                "", new(), [turn.Delivery]);
            var slow = run.Start("a", "deferred", token);
            SeedLegacyDeferredReceipt(parent.Db, slow);
            run.Finish(run.Start("b", "saved", token), AgentRun.TerminalStatus.Completed, "saved-once");
            var version = Path.Combine(folder.FullName, "versions", JsonValues.NewId(), "chat.sqlite");
            Directory.CreateDirectory(Path.GetDirectoryName(version)!);
            ConversationStorage.Capture(parent.Db, version, paused: true);
            run.Finish(slow, AgentRun.TerminalStatus.Completed, "parent-only");
            var path = Path.Combine(folder.FullName, "child.sqlite");
            ConversationVersions.Restore(version, path);
            for (var attempt = 0; attempt < 2; attempt++)
            {
                using var child = TestAgentSession.Open("chat", path, model, _ => { });
                var resumed = new AgentRun(child, null, () =>
                {
                    Assert.IsTrue(InteractiveRun.Read(child)!.InputDelivered);
                    return default;
                });
                var history = AgentSession.ReadHistory(child.Db);
                Assert.AreEqual(4, history.Count);
                Assert.AreEqual("saved-once", history.Single(item => item.GetString("tool_call_id") == "b").GetString("content"));
                var result = history.Single(item => item.GetString("tool_call_id") == "a").GetString("content");
                StringAssert.Contains(result, "Check its effects");
                Assert.IsFalse(result.Contains(AgentRun.HookPrefix));
                Assert.IsFalse(child.PendingSteers().Any());
                resumed.End(AgentRun.TerminalStatus.Completed);
            }
            Assert.IsFalse(parent.PendingSteers().Any());
        }
        finally { folder.Delete(true); }
    }

    [TestMethod]
    public void ReopeningAfterToolCompletionRecoversOneResultForEveryCall()
    {
        var folder = Path.Combine(Path.GetTempPath(), "minirp-outbox-" + WorkspaceIds.New());
        Directory.CreateDirectory(folder);
        try
        {
            var path = Path.Combine(folder, "session.sqlite");
            var model = new ModelClient(new HostPort(_ => { }), () => new("fixture", "Fixture", "openai", ProviderEndpoint.Parse("http://fixture.invalid")!, "", "fixture"));
            using var token = new CancellationTokenSource();
            string longId;
            using (var original = TestAgentSession.Open("chat", path, model, _ => { }))
            {
                var run = new AgentRun(original, null);
                var frame = JsonValues.ParseObject("""
                    {"role":"assistant","tool_calls":[{"id":"a","type":"function","function":{"name":"long_task","arguments":"{}"}},
                     {"id":"b","type":"function","function":{"name":"lookup","arguments":"{}"}}]}
                    """);
                run.BeginBatch(new JsonArray(frame), "", new(), []);
                var slow = run.Start("a", "long_task", token);
                longId = slow.GetString("id");
                SeedLegacyDeferredReceipt(original.Db, slow);
                run.Finish(run.Start("b", "lookup", token), AgentRun.TerminalStatus.Completed, "917");
            }
            using var reopened = TestAgentSession.Open("chat", path, model, _ => { });
            var resumed = new AgentRun(reopened, null);
            var messages = AgentSession.ReadHistory(reopened.Db);
            Assert.AreEqual("917", messages.Single(item => item.GetString("tool_call_id") == "b").GetString("content"));
            var receipt = messages.Single(item => item.GetString("tool_call_id") == "a").GetString("content");
            StringAssert.Contains(receipt, "host stopped");
            Assert.IsFalse(reopened.PendingSteers().Any(item => item.Id == "tool-" + longId));
            resumed.End(AgentRun.TerminalStatus.Completed);
            var next = new AgentRun(reopened, null);
            Assert.AreEqual(3, AgentSession.ReadHistory(reopened.Db).Count);
            Assert.IsFalse(reopened.PendingSteers().Any(item => item.Id == "tool-" + longId));
            next.End(AgentRun.TerminalStatus.Completed);
        }
        finally { Directory.Delete(folder, recursive: true); }
    }
}
