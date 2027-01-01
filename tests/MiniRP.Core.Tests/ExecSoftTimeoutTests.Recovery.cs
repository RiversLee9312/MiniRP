using System.Text.Json.Nodes;

namespace MiniRP.Core.Tests;

public sealed partial class ExecSoftTimeoutTests
{
    [TestMethod]
    public async Task QueuedExecWaitsForBackgroundSnapshotAndSeesItsCommittedClosure()
    {
        using var fixture = new Fixture();
        var gate = fixture.Gate("commit");
        string backgroundId = "", queuedId = "";
        fixture.Respond(
            request =>
            {
                fixture.ReplyTool(request, Fixture.ToolCall(CodeMode.Name, new()
                {
                    ["code"] = """
                        let shared = 5;
                        console.log("start");
                        await api.Fixture.wait({tag:"commit"});
                        shared = 9;
                        console.log("committed");
                        return shared;
                        """,
                    ["timeoutSeconds"] = 1.8
                }));
            },
            request =>
            {
                backgroundId = JsonValues.ParseObject(LastToolContent(request)).GetString("id");
                fixture.ReplyTool(request, Fixture.ToolCall(CodeMode.Name, new()
                {
                    ["code"] = "return shared;",
                    ["timeoutSeconds"] = 1.8
                }));
            },
            request =>
            {
                var queued = JsonValues.ParseObject(LastToolContent(request));
                queuedId = queued.GetString("id");
                Assert.AreNotEqual(backgroundId, queuedId);
                Assert.AreEqual("queued", queued.GetString("phase"));
                Assert.AreEqual(0, queued.GetInt32("cursor"));
                Assert.HasCount(0, queued.GetArray("output"));
                fixture.ReplyTool(request, Fixture.ToolCall(CodeMode.Name, new()
                {
                    ["mode"] = "control",
                    ["code"] = "const task = await api.Outbox.getTask({id:" +
                        JsonValues.Serialize(JsonValue.Create(queuedId)) + "}); return {status:task.status};"
                }));
            },
            request =>
            {
                var status = JsonValues.ParseObject(LastToolContent(request));
                Assert.AreEqual("running", status.GetString("status"), status.ToJsonString());
                fixture.ReplyText(request, "Queued.");
            });
        using var session = fixture.Open(skills: () => [fixture.FixtureSkill()]);
        var reply = await session.Run("Fixture.", "Queue behind background.", fixture.Token);
        Assert.AreEqual("Queued.", reply.GetString("content"));
        Assert.AreEqual("running", AgentOutbox.Find(session.Db, backgroundId)?.Status);
        Assert.AreEqual("running", AgentOutbox.Find(session.Db, queuedId)?.Status);
        gate.SetResult("go");
        var background = await WaitHistory(session, backgroundId, fixture.Token);
        var queued = await WaitHistory(session, queuedId, fixture.Token);
        Assert.AreEqual("finished", background.GetString("status"), background.ToJsonString());
        Assert.AreEqual("finished", queued.GetString("status"), queued.ToJsonString());
        Assert.AreEqual("9", background.GetString("result"));
        Assert.AreEqual("9", queued.GetString("result"),
            "A queued exec must read the snapshot committed by the preceding background exec.");
    }

    [TestMethod]
    public async Task CancellingTheOldTurnDoesNotCancelOrRollBackADetachedBackgroundExec()
    {
        using var fixture = new Fixture();
        using var turn = CancellationTokenSource.CreateLinkedTokenSource(fixture.Token);
        var gate = fixture.Gate("after-cancel");
        string execId = "";
        fixture.Respond(
            request =>
            {
                fixture.ReplyTool(request, Fixture.ToolCall(CodeMode.Name, new()
                {
                    ["code"] = """
                        console.log("detached");
                        const value = await api.Fixture.wait({tag:"after-cancel"});
                        return "after-" + value;
                        """,
                    ["timeoutSeconds"] = 0.8
                }));
            },
            request =>
            {
                var receipt = JsonValues.ParseObject(LastToolContent(request));
                execId = receipt.GetString("id");
                Assert.AreEqual("running", receipt.GetString("status"));
                // Leave the model request pending until the test cancels the turn.
            });
        using var session = fixture.Open(skills: () => [fixture.FixtureSkill()]);
        var run = session.Run("Fixture.", "Detach then cancel turn.", turn.Token);
        await Until(() => execId.Length > 0 ? execId : null, id => id is not null, fixture.Token);
        turn.Cancel();
        await Assert.ThrowsExactlyAsync<OperationCanceledException>(() => run);
        Assert.AreEqual("running", AgentOutbox.Find(session.Db, execId)?.Status);
        gate.SetResult("value");
        var history = await WaitHistory(session, execId, fixture.Token);
        Assert.AreEqual("finished", history.GetString("status"));
        Assert.AreEqual("after-value", history.GetString("result"));
        Assert.AreEqual(1, fixture.Calls.GetValueOrDefault("wait:after-cancel"));
    }

    [TestMethod]
    public async Task ReopeningWithoutTheVmRecoversAcceptedExecAsInterrupted()
    {
        var root = Directory.CreateTempSubdirectory("minirp-exec-reopen-");
        try
        {
            var source = Path.Combine(root.FullName, "source.sqlite");
            var restored = Path.Combine(root.FullName, "restored.sqlite");
            var restoredWithBlock = Path.Combine(root.FullName, "restored-with-block.sqlite");
            using var fixture = new Fixture();
            var gate = fixture.Gate("orphan");
            string execId = "";
            fixture.Respond(
                request =>
                {
                    fixture.ReplyTool(request, Fixture.ToolCall(CodeMode.Name, new()
                    {
                        ["code"] = "await api.Fixture.wait({tag:\"orphan\"}); return \"late\";",
                        ["timeoutSeconds"] = 1.8
                    }));
                },
                request =>
                {
                    execId = JsonValues.ParseObject(LastToolContent(request)).GetString("id");
                    fixture.ReplyText(request, "Left running.");
                });
            using var session = fixture.Open(path: source, skills: () => [fixture.FixtureSkill()]);
            await session.Run("Fixture.", "Orphan background.", fixture.Token);
            Assert.AreEqual("running", AgentOutbox.Find(session.Db, execId)?.Status);
            session.Db.Snapshot(restored);
            session.Db.Snapshot(restoredWithBlock);
            using (var committed = new MemoryDb(restoredWithBlock))
            {
                ExecOutputStore.Append(committed, execId, 0, JsonValues.Serialize(new JsonObject
                {
                    ["type"] = ExecOutput.LogVerbose, ["text"] = "committed-before-crash"
                }), terminal: false);
            }
            var provider = FixtureProvider;
            using (var reopened = TestAgentSession.Open("preset", restored,
                new ModelClient(new HostPort(item => Assert.AreNotEqual("http_request", item.GetString("kind"))), () => provider), _ => { }))
            {
                var run = new AgentRun(reopened, null);
                var receipt = AgentOutbox.GetTask(run.OutboxContext(), execId);
                Assert.AreEqual("interrupted", receipt.Status);
                var pending = (await run.InboxStatus(new(), fixture.Token)).Pending;
                Assert.IsFalse(pending.Any(item => item.Id == "run-" + execId));
                Assert.IsTrue(pending.Any(item => item.Id.StartsWith("exec-output-" + execId + "-", StringComparison.Ordinal)));
                var terminalNotifications = SessionNotifications.Pending(reopened.Db)
                    .Where(item => item.Input.GetString("_notification_type") == "exec_output" &&
                        item.Input.GetObject("_outbox_task").GetString("status") != "running")
                    .Where(item => JsonValues.ParseObject(item.Input.GetString("content").Split('\n', 2)[1]).GetString("exec") == execId)
                    .ToList();
                Assert.HasCount(1, terminalNotifications);
                var terminalPayload = JsonValues.ParseObject(terminalNotifications[0].Input.GetString("content").Split('\n', 2)[1]);
                Assert.AreEqual(0, terminalPayload.GetInt32("cursor"));
                Assert.AreEqual(0, terminalPayload.GetInt32("next_cursor"));
                // Reading the authoritative Outbox record again neither regenerates
                // the terminal notification nor changes its cursor.
                _ = AgentOutbox.GetTask(run.OutboxContext(), execId);
                Assert.HasCount(1, SessionNotifications.Pending(reopened.Db)
                    .Where(item => item.Input.GetString("_notification_type") == "exec_output" &&
                        item.Input.GetObject("_outbox_task").GetString("status") == "interrupted" &&
                        item.Input.GetString("content").Contains(execId, StringComparison.Ordinal))
                    .ToList());
                AssertNoOutboxNotice(reopened, execId);
                run.End(AgentRun.TerminalStatus.Completed);
            }
            using (var reopened = TestAgentSession.Open("preset", restoredWithBlock,
                new ModelClient(new HostPort(item => Assert.AreNotEqual("http_request", item.GetString("kind"))), () => provider), _ => { }))
            {
                var run = new AgentRun(reopened, null);
                var receipt = AgentOutbox.GetTask(run.OutboxContext(), execId);
                Assert.AreEqual("interrupted", receipt.Status);
                var terminalEntry = SessionNotifications.Pending(reopened.Db)
                    .Single(item => item.Input.GetString("_notification_type") == "exec_output" &&
                        item.Input.GetObject("_outbox_task").GetString("status") == "interrupted" &&
                        JsonValues.ParseObject(item.Input.GetString("content").Split('\n', 2)[1]).GetString("exec") == execId);
                var terminal = JsonValues.ParseObject(terminalEntry.Input.GetString("content").Split('\n', 2)[1]);
                Assert.AreEqual(0, terminal.GetInt32("cursor"));
                Assert.AreEqual(1, terminal.GetInt32("next_cursor"));
                Assert.IsFalse(terminalEntry.Input.GetString("content").Contains("committed-before-crash", StringComparison.Ordinal));
                var history = await AgentOutbox.ReadHistory(run.OutboxContext(), execId, 0, 16, fixture.Token);
                var blocks = history.Items.OfType<JsonObject>().ToList();
                Assert.HasCount(1, blocks);
                Assert.AreEqual("committed-before-crash", blocks[0].GetString("text"));
                AssertNoOutboxNotice(reopened, execId);
                run.End(AgentRun.TerminalStatus.Completed);
            }
            var background = AgentOutbox.Find(session.Db, execId);
            Assert.IsNotNull(background);
            AgentOutbox.Cancel(session.Db, background.Owner, background.Session, execId);
            gate.SetResult("cleanup");
            await WaitHistory(session, execId, fixture.Token);
        }
        finally { root.Delete(true); }
    }
}
