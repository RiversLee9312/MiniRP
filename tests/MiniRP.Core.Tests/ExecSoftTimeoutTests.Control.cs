using System.Text.Json.Nodes;

namespace MiniRP.Core.Tests;

public sealed partial class ExecSoftTimeoutTests
{
    [TestMethod]
    public async Task StreamingActionTracesOnlyThePublicCallWithoutItsItemsOrInput()
    {
        using var fixture = new Fixture();
        fixture.Respond(
            request =>
            {
                fixture.ReplyTool(request, Fixture.ToolCall(CodeMode.Name, new() { ["code"] = """
                    const values = [];
                    for await (const item of api.Fixture.items({text:"PRIVATE_STREAM_VALUE"})) values.push(item);
                    return values.length === 2 && values[0] === "PRIVATE_STREAM_VALUE";
                    """ }));
            },
            request =>
            {
                Assert.AreEqual("true", LastToolContent(request));
                fixture.ReplyText(request, "Done.");
            });
        using var session = fixture.Open(skills: () => [fixture.FixtureSkill()]);
        Assert.AreEqual("Done.", (await session.Run("Fixture.", "Read the stream.", fixture.Token)).GetString("content"));
        var start = fixture.ToolStart("items");
        var end = await fixture.ToolEnd(start);
        Assert.AreEqual("{}", start.GetString("arguments"));
        Assert.AreEqual("completed", JsonValues.ParseObject(end.GetString("text")).GetString("status"));
        Assert.IsFalse(fixture.Events.Any(item => item.GetString("kind") == "tool_start" && item.GetString("name") is "next" or "close"));
    }

    [TestMethod]
    public async Task OutboxControllerTraceKeepsItsPrivatePayloadInTheGuest()
    {
        using var fixture = new Fixture();
        using var session = fixture.Open();
        var schema = JsonValues.ParseObject("""
            {"type":"object","properties":{"value":{"type":"string"}},"required":["value"],"additionalProperties":false}
            """);
        var source = "trace" + WorkspaceIds.New().Replace("-", "")[..10];
        AgentOutbox.RegisterSource(new OutboxSourceDefinition(source, Kind: source,
            ControllerMembers: [new("echo", schema, schema,
                (_, _, args, _) => Task.FromResult<JsonNode?>(args.DeepClone()))]));
        AgentOutbox.EnsureSessionIdentity(session.Db, session.Name);
        var context = AgentOutbox.Context(session);
        using var task = AgentOutbox.Begin(session.Db, WorkspaceIds.New(), source, context.Owner, context.SessionId,
            "trace fixture", null, null, default);
        fixture.Respond(
            request =>
            {
                fixture.ReplyTool(request, Fixture.ToolCall(CodeMode.Name, new() { ["code"] = $$"""
                    const task = await api.Outbox.getTask({id:"{{task.TaskId}}"});
                    const result = await task.controller.echo({value:"PRIVATE_CONTROLLER_PAYLOAD"});
                    return result.value === "PRIVATE_CONTROLLER_PAYLOAD";
                    """ }));
            },
            request =>
            {
                Assert.AreEqual("true", LastToolContent(request));
                fixture.ReplyText(request, "Done.");
            });
        try
        {
            Assert.AreEqual("Done.", (await session.Run("Fixture.", "Use the fixture task.", fixture.Token)).GetString("content"));
            var start = fixture.ToolStart(OutboxSkill.TaskCallName);
            var end = await fixture.ToolEnd(start);
            var arguments = JsonValues.ParseObject(start.GetString("arguments"));
            Assert.HasCount(2, arguments);
            Assert.AreEqual(task.TaskId, arguments.GetString("id"));
            Assert.AreEqual("echo", arguments.GetString("method"));
            Assert.AreEqual("""{"completed":true}""", end.GetString("text"));
            Assert.IsFalse(fixture.Events.Any(item => item.ToJsonString().Contains("PRIVATE_CONTROLLER_PAYLOAD", StringComparison.Ordinal)));
        }
        finally { AgentOutbox.Complete(session.Db, task.TaskId, context.Owner, context.SessionId, "finished", "", notify: false); }
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task CancellingBackgroundRecordsAnExplicitTerminalState(bool controlMode)
    {
        using var fixture = new Fixture();
        using var session = fixture.Open(skills: () => [fixture.FixtureSkill()]);
        string execId = "";
        var gate = fixture.Gate("cancel");
        fixture.Respond(
            request =>
            {
                fixture.ReplyTool(request, Fixture.ToolCall(CodeMode.Name, new()
                {
                    ["code"] = """
                        console.log("before-cancel");
                        await api.Fixture.wait({tag:"cancel"});
                        return "unreachable";
                        """,
                    ["timeoutSeconds"] = 1.8
                }));
            },
            request =>
            {
                var receipt = JsonValues.ParseObject(LastToolContent(request));
                execId = receipt.GetString("id");
                Assert.AreEqual(1, receipt.GetInt32("cursor"));
                if (!controlMode)
                {
                    Assert.IsTrue(AgentOutbox.CancelTask(AgentOutbox.Context(session, session.ActiveRun), execId).Requested);
                    fixture.ReplyText(request, "Cancelled.");
                    return;
                }
                fixture.ReplyTool(request, Fixture.ToolCall(CodeMode.Name, new()
                {
                    ["mode"] = "control",
                    ["code"] = "const task = await api.Outbox.getTask({id:" +
                        JsonValues.Serialize(JsonValue.Create(execId)) + "}); return await task.controller.cancel();"
                }));
            },
            request =>
            {
                var cancellation = JsonValues.ParseObject(LastToolContent(request));
                Assert.IsTrue(cancellation.GetBoolean("requested"), cancellation.ToJsonString());
                fixture.ReplyText(request, "Cancelled.");
            });
        var reply = await session.Run("Fixture.", "Cancel background.", fixture.Token);
        Assert.AreEqual("Cancelled.", reply.GetString("content"));
        var history = await WaitHistory(session, execId, fixture.Token);
        Assert.AreEqual("cancelled", history.GetString("status"));
        var waitTrace = fixture.ToolStart("wait");
        Assert.AreEqual("Tool call cancelled.", (await fixture.ToolEnd(waitTrace)).GetString("text"));
        var execTrace = fixture.Events.Where(item => item.GetString("kind") == "tool_start" &&
            item.GetString("name") == CodeMode.Name).ToArray();
        Assert.HasCount(controlMode ? 2 : 1, execTrace);
        Assert.AreEqual("cancelled", JsonValues.ParseObject((await fixture.ToolEnd(execTrace[0])).GetString("text")).GetString("status"));
        if (controlMode)
        {
            Assert.AreEqual("completed", JsonValues.ParseObject((await fixture.ToolEnd(execTrace[1])).GetString("text")).GetString("status"));
            var cancelTrace = fixture.ToolStart(OutboxSkill.TaskCancelName);
            Assert.AreEqual(execId, JsonValues.ParseObject(cancelTrace.GetString("arguments")).GetString("id"));
            Assert.IsTrue(JsonValues.ParseObject((await fixture.ToolEnd(cancelTrace)).GetString("text")).GetBoolean("requested"));
        }
        Assert.AreEqual("Execution cancelled.", history.GetString("result"));
        Assert.AreEqual(1, fixture.Calls.GetValueOrDefault("wait:cancel"));
        // Cancellation is an outer status: existing logs stay committed and no
        // synthetic err/script-error block is appended.
        var persisted = ExecOutputStore.ReadRange(session.Db, execId, 0, 1024);
        Assert.IsTrue(persisted.Blocks.Count >= 1);
        Assert.IsTrue(persisted.Blocks.All(block => block.GetString("type") is ExecOutput.LogVerbose or ExecOutput.LogError),
            string.Join(",", persisted.Blocks.Select(block => block.GetString("type"))));
        Assert.IsTrue(persisted.Finished);
        // Cancellation must propagate to the real host Action; the gate never completed.
        Assert.IsFalse(gate.Task.IsCompleted);
        var output = AllExecOutputPayloads(session, execId);
        Assert.IsFalse(output.Any(item => JsonValues.Serialize(item).Contains("unreachable", StringComparison.Ordinal)));
        var terminals = TerminalPayloads(session, execId);
        Assert.HasCount(1, terminals);
        var payload = terminals[0];
        Assert.AreEqual("cancelled", payload.GetString("status"));
        Assert.AreEqual(1, payload.GetInt32("cursor"));
        Assert.AreEqual(1, payload.GetInt32("next_cursor"));
        AssertNoOutboxNotice(session, execId);
    }

    [TestMethod]
    public async Task OutboxPrivateCallsUseRedactedTraceAndControlRejectsDomainDispatch()
    {
        using var fixture = new Fixture();
        using var session = fixture.Open();
        var seed = new AgentRun(session, null);
        var outbox = seed.OutboxContext();
        var id = WorkspaceIds.New();
        var source = "traceTask" + id.Replace("-", "")[..10];
        var calls = 0;
        var input = new JsonObject
        {
            ["type"] = "object",
            ["properties"] = new JsonObject { ["value"] = new JsonObject { ["type"] = "string" } },
            ["required"] = new JsonArray("value"),
            ["additionalProperties"] = false
        };
        AgentOutbox.RegisterSource(new(source, ValueTask: true, ControllerMembers:
        [
            new("echo", input, new() { ["type"] = "string" }, (_, _, args, _) =>
            {
                Interlocked.Increment(ref calls);
                Assert.AreEqual("private-controller-input", args.GetString("value"));
                return Task.FromResult<JsonNode?>(JsonValue.Create("private-controller-result"));
            })
        ], StateSchema: new() { ["type"] = "string" }));
        using var handle = AgentOutbox.Begin(session.Db, id, source, outbox.Owner, outbox.SessionId,
            "trace task", null, null, default);
        Assert.IsTrue(AgentOutbox.Complete(session.Db, id, outbox.Owner, outbox.SessionId, "finished", "",
            state: JsonValue.Create("private-state-history"), notify: false).Changed);
        seed.End(AgentRun.TerminalStatus.Completed);

        fixture.Respond(
            request =>
            {
                fixture.ReplyTool(request, Fixture.ToolCall(CodeMode.Name, new()
                {
                    ["code"] = $$"""
                        const listed = (await api.Outbox.listTasks()).find(task => task.id === "{{id}}");
                        const task = await api.Outbox.getTask({id:"{{id}}"});
                        const result = await task.controller.echo({value:"private-controller-input"});
                        const history = await task.readHistory();
                        return listed === task && result === "private-controller-result" &&
                            history.items[0] === "private-state-history";
                        """
                }));
            },
            request =>
            {
                Assert.AreEqual("true", LastToolContent(request));
                fixture.ReplyTool(request, Fixture.ToolCall(CodeMode.Name, new()
                {
                    ["mode"] = "control",
                    ["code"] = $$"""
                        const task = await api.Outbox.getTask({id:"{{id}}"});
                        let denied = false;
                        try { await task.controller.echo({value:"private-controller-input"}); }
                        catch { denied = true; }
                        const history = await task.readHistory();
                        let count = 0;
                        for await (const state of await task.watch()) count++;
                        return denied && history.items[0] === "private-state-history" && count === 0;
                        """
                }));
            },
            request =>
            {
                Assert.AreEqual("true", LastToolContent(request));
                fixture.ReplyText(request, "Verified.");
            });
        var reply = await session.Run("Fixture.", "Verify Outbox authority.", fixture.Token);
        Assert.AreEqual("Verified.", reply.GetString("content"));
        Assert.AreEqual(1, calls);
        foreach (var operation in new[] { "taskCall", "taskHistory", "taskWatch" })
        {
            var events = fixture.Events.Where(item => item.GetString("name") == operation).ToArray();
            var starts = events.Where(item => item.GetString("kind") == "tool_start").ToArray();
            var ends = events.Where(item => item.GetString("kind") == "tool_end").ToArray();
            Assert.HasCount(operation == "taskHistory" ? 2 : 1, starts, operation);
            Assert.AreEqual(starts.Length, ends.Length, operation);
            Assert.IsTrue(starts.All(start => ends.Any(end => end.GetString("block") == start.GetString("block"))));
            Assert.IsFalse(events.Any(item => item.ToJsonString().Contains("private-", StringComparison.Ordinal)));
        }
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task QueuedCancellationReleasesTheVmExactlyOnceAfterBothTurnAndOwnerFinish(bool endTurnFirst)
    {
        using var fixture = new Fixture();
        using var session = fixture.Open();
        var run = new AgentRun(session, null);
        var started = fixture.Gate("owner-started");
        var release = fixture.Gate("release-owner");
        var owner = session.Exec.Accept(run, fixture.Port, run.Execution.CreateChild(), WorkspaceIds.New(),
            fixture.Token, async (_, vm, token) =>
            {
                Assert.IsNotNull(vm);
                vm.MarkLoading();
                started.SetResult(vm.Isolate);
                await release.Task.WaitAsync(token);
                return new(AgentSession.ExecJobStatus.Completed, "ok", JsonValue.Create("ok"), true, null);
            }, _ => { });
        var isolate = await started.Task.WaitAsync(fixture.Token);
        int Closes()
        {
            lock (fixture.Scripts)
                return fixture.Scripts.Count(item => item.Action == "close" && item.Isolate == isolate);
        }
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(fixture.Token);
        var queued = session.Exec.Accept(run, fixture.Port, run.Execution.CreateChild(), WorkspaceIds.New(),
            cancel.Token, (_, _, _) => throw new AssertFailedException("A queued cancellation must never run."),
            _ => { });
        await cancel.CancelAsync();
        Assert.AreEqual(AgentSession.ExecJobStatus.Cancelled, (await queued.Work.WaitAsync(fixture.Token)).Status);
        Assert.IsFalse(queued.Started);
        if (endTurnFirst) session.ReleaseExecVmIfIdle();
        Assert.AreEqual(0, Closes(), "The first job still owns this VM.");
        release.SetResult("ok");
        Assert.AreEqual(AgentSession.ExecJobStatus.Completed, (await owner.Work.WaitAsync(fixture.Token)).Status);
        if (!endTurnFirst)
        {
            Assert.AreEqual(0, Closes(), "The turn can still reuse this VM.");
            session.ReleaseExecVmIfIdle();
        }
        Assert.AreEqual(1, Closes());
        session.ReleaseExecVmIfIdle();
        Assert.AreEqual(1, Closes());
        run.End(AgentRun.TerminalStatus.Completed);
    }

    [TestMethod]
    public async Task SameBatchControlCancelsQueuedExecWithoutWaitingForItsTimeout()
    {
        using var fixture = new Fixture();
        var hold = fixture.Gate("hold");
        var queuedId = WorkspaceIds.New();
        string backgroundId = "";
        var secondBatchDone = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondBatchElapsed = TimeSpan.Zero;
        fixture.Respond(
            request =>
            {
                fixture.ReplyTool(request, Fixture.ToolCall(CodeMode.Name, new()
                {
                    ["code"] = "await api.Fixture.wait({tag:\"hold\"}); return \"held\";",
                    ["timeoutSeconds"] = 1.8
                }));
            },
            request =>
            {
                var receipt = JsonValues.ParseObject(LastToolContent(request));
                backgroundId = receipt.GetString("id");
                var queued = Fixture.ToolCall(CodeMode.Name, new()
                {
                    ["code"] = "await api.Fixture.note({value:\"queued-ran\"}); return \"ran\";",
                    ["timeoutSeconds"] = 10
                }, queuedId);
                var control = Fixture.ToolCall(CodeMode.Name, new()
                {
                    ["mode"] = "control",
                    ["code"] = """
                        const list = await api.Outbox.listTasks();
                        const target = list.find(item => item.kind === "exec" && item.status === "running" && item.id !== %BACKGROUND%);
                        if (!target) return { missing: list.map(item => ({id:item.id,kind:item.kind,status:item.status})) };
                        return await target.controller.cancel();
                        """.Replace("%BACKGROUND%", JsonValues.Serialize(JsonValue.Create(backgroundId)))
                });
                secondBatchDone.TrySetResult();
                fixture.ReplyTool(request, queued, control);
            },
            request =>
            {
                var body = JsonValues.ParseObject(request.GetString("body"));
                var toolMessages = body.GetArray("messages").Where(m => m.GetString("role") == "tool")
                    .TakeLast(2).ToArray();
                Assert.HasCount(2, toolMessages);
                var second = JsonValues.ParseObject(toolMessages[1].GetString("content"));
                Assert.IsTrue(second.GetBoolean("requested"), second.ToJsonString());
                var first = JsonValues.ParseObject(toolMessages[0].GetString("content"));
                Assert.AreEqual("operation_interrupted", first.GetObject("diagnostic").GetString("code"), first.ToJsonString());
                Assert.AreEqual(0, fixture.Calls.GetValueOrDefault("note:queued-ran"));
                if (!secondBatchDone.Task.IsCompleted) secondBatchDone.TrySetResult();
                fixture.ReplyText(request, "Same batch cancelled.");
            });
        using var session = fixture.Open(skills: () => [fixture.FixtureSkill()]);
        var started = DateTime.UtcNow;
        JsonObject reply;
        try { reply = await session.Run("Fixture.", "Use same-batch control.", fixture.Token); }
        catch (Exception error) { Assert.Fail($"requests={fixture.RequestCount}\n{error}"); throw; }
        secondBatchElapsed = DateTime.UtcNow - started;
        Assert.AreEqual("Same batch cancelled.", reply.GetString("content"));
        Assert.IsTrue(secondBatchElapsed < TimeSpan.FromSeconds(5),
            $"Control cancellation must not wait for the queued script's 10 second timeout: {secondBatchElapsed}.");
        Assert.IsTrue(secondBatchDone.Task.IsCompleted);
        var background = AgentOutbox.Find(session.Db, backgroundId);
        Assert.IsNotNull(background);
        AgentOutbox.Cancel(session.Db, background.Owner, background.Session, backgroundId);
        hold.SetResult("released");
        var backgroundHistory = await WaitHistory(session, backgroundId, fixture.Token);
        Assert.AreEqual("cancelled", backgroundHistory.GetString("status"));
        Assert.AreEqual(0, fixture.Calls.GetValueOrDefault("note:queued-ran"));
    }

    [TestMethod]
    public async Task DetachedBackgroundRechecksCurrentSkillDirectoryBeforeEachCall()
    {
        using var fixture = new Fixture();
        var gate = fixture.Gate("auth");
        var available = true;
        string execId = "";
        fixture.Respond(
            request =>
            {
                fixture.ReplyTool(request, Fixture.ToolCall(CodeMode.Name, new()
                {
                    ["code"] = """
                        await api.Fixture.wait({tag:"auth"});
                        return await api.Fixture.note({value:"stale"});
                        """,
                    ["timeoutSeconds"] = 1.8
                }));
            },
            request =>
            {
                execId = JsonValues.ParseObject(LastToolContent(request)).GetString("id");
                fixture.ReplyText(request, "Started.");
            },
            request =>
            {
                fixture.ReplyText(request, "Authorization refreshed.");
            });
        using var session = fixture.Open(skills: () => available ? [fixture.FixtureSkill()] : []);
        Assert.AreEqual("Started.", (await session.Run("Fixture.", "Start with fixture.", fixture.Token)).GetString("content"));
        Assert.AreEqual("running", AgentOutbox.Find(session.Db, execId)?.Status);
        await Until(() => fixture.Calls.ContainsKey("wait:auth") ? "waiting" : null,
            value => value is not null, fixture.Token);
        available = false;
        // A new turn refreshes the session's current activation/plugin directory
        // while the detached exec is still waiting in the background.
        Assert.AreEqual("Authorization refreshed.",
            (await session.Run("Fixture.", "Refresh directory.", fixture.Token)).GetString("content"));
        gate.SetResult("go");
        var history = await WaitHistory(session, execId, fixture.Token);
        Assert.AreEqual("failed", history.GetString("status"), history.ToJsonString());
        StringAssert.Contains(history.GetString("result"), "tool_unavailable");
        Assert.AreEqual(0, fixture.Calls.GetValueOrDefault("note:stale"),
            "Revoked background capabilities must not invoke the old turn's handler.");
        Assert.IsFalse(AgentOutbox.IsActive(session.Db.Path, execId));
    }
}
