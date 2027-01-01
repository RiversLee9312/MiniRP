using System.Text.Json.Nodes;

namespace MiniRP.Core.Tests;

[TestClass]
public sealed partial class ExecSoftTimeoutTests
{
    [TestMethod]
    public async Task QuickExecCompletesWithLogsPersistedAndReusesHotVmSnapshot()
    {
        using var fixture = new Fixture();
        fixture.Respond(
            request =>
            {
                fixture.ReplyTool(request, Fixture.ToolCall(CodeMode.Name, new()
                {
                    ["code"] = "let counter = 1; console.log('quick'); return counter;"
                }));
            },
            request =>
            {
                Assert.AreEqual("1", LastToolContent(request));
                fixture.ReplyTool(request, Fixture.ToolCall(CodeMode.Name, new()
                {
                    ["code"] = "console.log('second'); return ++counter;"
                }));
            },
            request =>
            {
                Assert.AreEqual("2", LastToolContent(request));
                fixture.ReplyText(request, "Done.");
            });
        using var session = fixture.Open(skills: () => [fixture.FixtureSkill()]);
        var reply = await session.Run("Fixture.", "Run two quick execs.", fixture.Token);
        Assert.AreEqual("Done.", reply.GetString("content"));
        var histories = session.Db.Query("SELECT content FROM entries WHERE key GLOB ?", AgentOutbox.HistoryPrefix + "*");
        Assert.HasCount(2, histories);
        foreach (var row in histories)
        {
            var record = JsonValues.ParseObject(row["content"]);
            Assert.AreEqual("finished", record.GetString("status"));
            Assert.AreEqual("exec", record.GetString("name"));
            Assert.IsFalse(AgentOutbox.IsActive(session.Db.Path, record.GetString("task")));
            Assert.IsEmpty(AgentOutbox.ListRunning(session.Db, record.GetString("owner"), record.GetString("session")));
        }
        CollectionAssert.Contains(histories.Select(row => JsonValues.ParseObject(row["content"]).GetString("result")).ToArray(), "1");
        CollectionAssert.Contains(histories.Select(row => JsonValues.ParseObject(row["content"]).GetString("result")).ToArray(), "2");
        lock (fixture.Scripts)
        {
            var actions = string.Join(",", fixture.Scripts.Select(item => item.Action));
            Assert.AreEqual(1, fixture.Scripts.Count(item => item.Action == "load"), actions);
            Assert.AreEqual(2, fixture.Scripts.Count(item => item.Action == "start"), actions);
            Assert.AreEqual(1, fixture.Scripts.Count(item => item.Action == "close"), actions);
        }
        Assert.AreEqual(0, OutputNotifications(session).Count, "Foreground completion must not duplicate blocks into Inbox notifications.");
    }

    [TestMethod]
    public async Task SoftTimeoutReturnsCommittedPrefixAndContinuesInBackgroundWithIncrementalNotification()
    {
        using var fixture = new Fixture();
        var secondRequest = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        string execId = "";
        var gate = fixture.Gate("soft");
        fixture.Respond(
            request =>
            {
                fixture.ReplyTool(request, Fixture.ToolCall(CodeMode.Name, new()
                {
                    ["code"] = """
                        console.log("before");
                        const value = await api.Fixture.wait({tag:"soft"});
                        console.log("after-" + value);
                        try { throw new Error("handled in background"); } catch {}
                        return "done-" + value;
                        """,
                    ["timeoutSeconds"] = 1.8
                }));
            },
            request =>
            {
                var receipt = JsonValues.ParseObject(LastToolContent(request));
                Assert.AreEqual("running", receipt.GetString("status"));
                Assert.IsTrue(receipt.GetBoolean("timed_out"));
                execId = receipt.GetString("id");
                Assert.AreEqual(execId, receipt.GetString("exec"));
                ExtensionTestFixtures.AssertCanonicalUuid(execId);
                Assert.AreEqual(1, receipt.GetInt32("cursor"));
                var blocks = receipt.GetArray("output");
                Assert.HasCount(1, blocks);
                Assert.AreEqual(ExecOutput.LogVerbose, blocks[0].GetString("type"));
                Assert.AreEqual("before", blocks[0].GetString("text"));
                secondRequest.TrySetResult();
                fixture.ReplyText(request, "Waiting in background.");
            });
        using var session = fixture.Open(skills: () => [fixture.FixtureSkill()]);
        var reply = await session.Run("Fixture.", "Start background work.", fixture.Token);
        Assert.AreEqual("Waiting in background.", reply.GetString("content"));
        await secondRequest.Task.WaitAsync(fixture.Token);
        var running = AgentOutbox.Find(session.Db, execId);
        Assert.IsNotNull(running);
        Assert.AreEqual("running", running.Status);
        Assert.AreEqual(1, fixture.Calls.GetValueOrDefault("wait:soft"));
        var execTrace = fixture.ToolStart(CodeMode.Name);
        var waitTrace = fixture.ToolStart("wait");
        Assert.IsEmpty(fixture.ToolEnds(execTrace));
        Assert.IsEmpty(fixture.ToolEnds(waitTrace));
        gate.SetResult("value");
        var history = await WaitHistory(session, execId, fixture.Token);
        Assert.AreEqual("finished", history.GetString("status"));
        Assert.AreEqual("done-value", history.GetString("result"));
        Assert.AreEqual("completed", JsonValues.ParseObject((await fixture.ToolEnd(execTrace)).GetString("text")).GetString("status"));
        Assert.AreEqual("value", (await fixture.ToolEnd(waitTrace)).GetString("text"));
        Assert.AreEqual(1, fixture.Calls.GetValueOrDefault("wait:soft"), "Background continuation must not rerun the script.");
        var execNotifications = OutputNotifications(session).Where(item => item.GetString("exec") == execId)
            .OrderBy(item => item.GetInt32("cursor")).ToList();
        var nextCursor = 1L;
        foreach (var item in execNotifications)
        {
            Assert.AreEqual(nextCursor, (long)item.GetInt32("cursor"), item.ToJsonString());
            Assert.IsTrue(item.GetInt32("next_cursor") >= nextCursor, item.ToJsonString());
            nextCursor = item.GetInt32("next_cursor");
        }
        Assert.AreEqual(4L, nextCursor);
        var page = await ReadExecHistory(session, execId, 1, 64);
        var combined = page.Items.OfType<JsonObject>().ToList();
        Assert.HasCount(3, combined, JsonValues.Serialize(page.Items));
        Assert.AreEqual(ExecOutput.LogVerbose, combined[0].GetString("type"));
        Assert.AreEqual("after-value", combined[0].GetString("text"));
        Assert.AreEqual(ExecOutput.ErrorKind, combined[1].GetString("type"));
        Assert.AreEqual("caught", combined[1].GetString("code"));
        Assert.AreEqual("handled in background", combined[1].GetObject("diagnostic").GetArray("errors").Single().GetString("message"));
        Assert.AreEqual(ExecOutput.ResultKind, combined[2].GetString("type"));
        Assert.IsTrue(combined.Any(block => block.GetString("type") == ExecOutput.ResultKind &&
            block.GetString("value") == "done-value"),
            JsonValues.Serialize(new JsonArray(combined.Select(block => (JsonNode)block.DeepClone()).ToArray())));
        var terminalPayloads = TerminalPayloads(session, execId);
        Assert.HasCount(1, terminalPayloads);
        Assert.AreEqual("finished", terminalPayloads[0].GetString("status"));
        Assert.AreEqual(execNotifications[^1].GetInt32("cursor"), terminalPayloads[0].GetInt32("cursor"));
        Assert.AreEqual(execNotifications[^1].GetInt32("next_cursor"), terminalPayloads[0].GetInt32("next_cursor"));
        AssertNoOutboxNotice(session, execId);
    }

    [TestMethod]
    public void TimeoutSecondsParsingUsesDefaultRangeAndDoesNotClamp()
    {
        Assert.AreEqual(TimeSpan.FromSeconds(CodeMode.DefaultTimeoutSeconds), CodeMode.ReadTimeout(new()));
        Assert.AreEqual(TimeSpan.FromSeconds(CodeMode.DefaultTimeoutSeconds),
            CodeMode.ReadTimeout(new() { ["timeoutSeconds"] = null }));
        Assert.AreEqual(TimeSpan.FromSeconds(0.8), CodeMode.ReadTimeout(new() { ["timeoutSeconds"] = 0.8 }));
        Assert.AreEqual(TimeSpan.FromSeconds(CodeMode.MinTimeoutSeconds),
            CodeMode.ReadTimeout(new() { ["timeoutSeconds"] = CodeMode.MinTimeoutSeconds }));
        Assert.AreEqual(TimeSpan.FromSeconds(3601),
            CodeMode.ReadTimeout(new() { ["timeoutSeconds"] = 3601 }),
            "Values above the old 3600 second limit must not be silently clamped.");
        Assert.AreEqual(TimeSpan.FromSeconds(CodeMode.MaxTimeoutSeconds),
            CodeMode.ReadTimeout(new() { ["timeoutSeconds"] = CodeMode.MaxTimeoutSeconds }));
        JsonNode?[] invalid =
        [
            JsonValue.Create(0), JsonValue.Create(-1), JsonValue.Create(0.0009),
            JsonValue.Create(CodeMode.MaxTimeoutSeconds + 0.001),
            JsonValue.Create(double.NaN), JsonValue.Create(double.PositiveInfinity),
            JsonValue.Create("1"), JsonValue.Create(true), new JsonObject(), new JsonArray()
        ];
        foreach (var value in invalid)
        {
            var failure = Assert.ThrowsExactly<ToolFailure>(() => CodeMode.ReadTimeout(
                new() { ["timeoutSeconds"] = value }));
            Assert.AreEqual("invalid_arguments", failure.Code);
            Assert.AreEqual("timeoutSeconds", failure.Details!.GetString("field"));
        }
    }

    [TestMethod]
    public async Task MaximumTimeoutIsRepresentableByTaskDelay()
    {
        using var cancel = new CancellationTokenSource();
        var delay = Task.Delay(TimeSpan.FromSeconds(CodeMode.MaxTimeoutSeconds), cancel.Token);
        await cancel.CancelAsync();
        await Assert.ThrowsExactlyAsync<TaskCanceledException>(() => delay);
    }

    [TestMethod]
    public async Task ExecValidatesTimeoutArgumentsWithoutHangingOrAcceptingInvalidJobs()
    {
        using var fixture = new Fixture();
        fixture.Respond(
            request =>
            {
                fixture.ReplyTool(request, Fixture.ToolCall(CodeMode.Name, new()
                {
                    ["code"] = "return 1;"
                }));
            },
            request =>
            {
                Assert.AreEqual("1", LastToolContent(request));
                fixture.ReplyTool(request, Fixture.ToolCall(CodeMode.Name, new()
                {
                    ["code"] = "return 2;",
                    ["timeoutSeconds"] = 3601
                }));
            },
            request =>
            {
                Assert.AreEqual("2", LastToolContent(request));
                fixture.ReplyTool(request, Fixture.ToolCall(CodeMode.Name, new()
                {
                    ["code"] = "return 3;",
                    ["timeoutSeconds"] = 0
                }));
            },
            request =>
            {
                var zero = JsonValues.ParseObject(LastToolContent(request));
                Assert.AreEqual("invalid_arguments", zero.GetObject("diagnostic").GetString("code"), zero.ToJsonString());
                Assert.AreEqual("timeoutSeconds",
                    zero.GetObject("diagnostic").GetObject("details").GetString("field"));
                fixture.ReplyTool(request, Fixture.ToolCall(CodeMode.Name, new()
                {
                    ["code"] = "return 4;",
                    ["timeoutSeconds"] = CodeMode.MaxTimeoutSeconds + 1
                }));
            },
            request =>
            {
                var tooLarge = JsonValues.ParseObject(LastToolContent(request));
                Assert.AreEqual("invalid_arguments", tooLarge.GetObject("diagnostic").GetString("code"),
                    tooLarge.ToJsonString());
                Assert.AreEqual("timeoutSeconds",
                    tooLarge.GetObject("diagnostic").GetObject("details").GetString("field"));
                fixture.ReplyText(request, "Timeouts validated.");
            });
        using var session = fixture.Open(skills: () => [fixture.FixtureSkill()]);
        var started = DateTime.UtcNow;
        var reply = await session.Run("Fixture.", "Validate exec timeouts.", fixture.Token);
        Assert.AreEqual("Timeouts validated.", reply.GetString("content"));
        Assert.IsTrue(DateTime.UtcNow - started < TimeSpan.FromSeconds(5),
            "Timeout parsing or validation must not wait for the requested duration.");
        var histories = session.Db.Query("SELECT content FROM entries WHERE key GLOB ?", AgentOutbox.HistoryPrefix + "*");
        Assert.HasCount(2, histories, "Invalid timeout arguments must not accept background jobs.");
        foreach (var row in histories)
            Assert.AreEqual("finished", JsonValues.ParseObject(row["content"]).GetString("status"));
    }
}
