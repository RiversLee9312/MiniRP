using MiniRP.Desktop;
using System.Text.Json.Nodes;
using MiniRP.Core;

namespace MiniRP.Core.Tests;

public sealed partial class WorkspaceAgentTests
{
    [TestMethod]
    public async Task BackgroundCheckpointSurvivesReloadAndKeepsMessagesAddedAfterItsCut()
    {
        var world = NewWorld();
        var path = Path.Combine(world.ChatRoot, "background-compaction.sqlite");
        var provider = new Provider("test", "Test", "openai", ProviderEndpoint.Parse("http://fixture.invalid")!, "", "test",
            ContextWindow: 50000, MaxOutput: 19200);
        var largeWindow = new ContextBudget(provider with { ContextWindow = 1_000_000, MaxOutput = 384_000 });
        Assert.IsTrue(largeWindow.Background);
        Assert.AreEqual(700_000, largeWindow.Soft);
        Assert.AreEqual(800_000, largeWindow.Hard);
        var summaryRequest = new TaskCompletionSource<JsonObject>(TaskCreationOptions.RunContinuationsAsynchronously);
        var requests = new System.Collections.Concurrent.ConcurrentQueue<JsonObject>();
        var summaries = 0;
        HostPort? port = null;
        void Reply(JsonObject request, string text)
        {
            var data = new JsonObject { ["choices"] = new JsonArray(new JsonObject { ["delta"] = new JsonObject { ["content"] = text } }) };
            port!.Reply(new() { ["id"] = request.GetString("id"), ["data"] = "data: " + JsonValues.Serialize(data) + "\n\n", ["done"] = true });
        }
        port = new(request =>
        {
            if (request.GetString("kind") == "cancel_io") return;
            var body = JsonValues.ParseObject(request.GetString("body"));
            if (IsCheckpointRequest(body.GetArray("messages")))
            {
                Interlocked.Increment(ref summaries);
                if (!summaryRequest.TrySetResult(request)) Reply(request, "Unexpected second checkpoint.");
                return;
            }
            requests.Enqueue(body);
            Reply(request, "Reply after the cut.");
        });
        var model = new ModelClient(port, () => provider);
        var original = "Original state " + new string('x', 105000);
        const string coveredReply = "An old reply near the end of the snapshot.";
        var appended = "Keep replying above 80% " + new string('z', 18000);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        using (var originalSession = TestAgentSession.Open("chat", path, model, _ => { }))
        {
            originalSession.Db.Write("notes/retained", "Retained note body.");
            originalSession.Db.Write("notes/deleted", "Deleted note body.");
            originalSession.Restore(new JsonArray(new JsonObject { ["role"] = "user", ["content"] = original },
                new JsonObject { ["role"] = "assistant", ["content"] = coveredReply }));
            await originalSession.Run("Test", "Prepare without blocking", timeout.Token);
            Assert.AreEqual("", originalSession.Summary);
            Assert.AreEqual(original, originalSession.History[0].GetString("content"));
            var pending = await summaryRequest.Task.WaitAsync(timeout.Token);
            var snapshot = JsonValues.ParseObject(pending.GetString("body")).GetArray("messages");
            Assert.IsTrue(snapshot.Any(item => item.GetString("content") == coveredReply));
            Assert.IsTrue(snapshot.Any(item => item.GetString("content") == "Prepare without blocking"));
            Assert.IsFalse(snapshot.Any(item => item.GetString("content") == "Reply after the cut."));
            await originalSession.Run("Test", appended, timeout.Token);
            Assert.AreEqual("", originalSession.Summary);
            Reply(pending, "Checkpoint retained the original state.\n## Memory DB index\n" +
                IndexRow("notes/retained", "Read for the active state.") + "\n" + IndexRow("notes/deleted", "Read for the old state."));
            while (originalSession.Db.Get("_context/prepared-compaction") is null)
                await Task.Delay(10, timeout.Token);
            Assert.AreEqual("", originalSession.Summary);
            originalSession.Db.DeleteEntry("notes/deleted", 1);
        }

        var events = new List<JsonObject>();
        using var resumed = TestAgentSession.Open("chat", path, model, events.Add);
        var nextInput = "New input " + new string('y', 21000);
        await resumed.Run("Test", nextInput, timeout.Token);
        Assert.AreEqual(1, summaries);
        Assert.AreEqual(3, requests.Count);
        var pendingReply = requests.ElementAt(1);
        Assert.IsTrue(requests.Take(2).All(request => ReadbackReminders(request.GetArray("messages")) == 0));
        Assert.IsLessThan(provider.MaxOutput, pendingReply.GetInt32("max_tokens"));
        Assert.IsLessThanOrEqualTo(provider.ContextWindow, ContextBudget.Estimate(pendingReply) + pendingReply.GetInt32("max_tokens"));
        var messages = requests.Last().GetArray("messages");
        StringAssert.Contains(CheckpointData(messages), "Checkpoint retained the original state.");
        StringAssert.Contains(CheckpointData(messages), "notes/retained");
        Assert.DoesNotContain("notes/deleted", resumed.Summary);
        Assert.AreEqual(1, ReadbackReminders(messages));
        CollectionAssert.AreEqual(new[] { "Reply after the cut.", appended, "Reply after the cut.", nextInput },
            messages.Skip(3).Select(item => item.GetString("content")).ToArray());
        Assert.IsTrue(events.Any(e => e.GetString("text").StartsWith("Used the background checkpoint.", StringComparison.Ordinal)));
        var key = events.Single(e => e.GetString("kind") == "compacted").GetString("key");
        var archived = JsonValues.ParseObject(resumed.Db.Get(key)!).GetArray("history");
        CollectionAssert.AreEqual(new[] { original, coveredReply, "Prepare without blocking" },
            archived.Select(item => item.GetString("content")).ToArray());
        CollectionAssert.AreEqual(new[] { "Reply after the cut.", appended, "Reply after the cut.", nextInput, "Reply after the cut." },
            AgentSession.ReadHistory(resumed.Db).Select(item => item.GetString("content")).ToArray());
    }

    [TestMethod]
    public async Task BackgroundCheckpointWaitsUntilItsCoveredInputHasBeenProcessed()
    {
        using var db = new MemoryDb(":memory:");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var provider = new Provider("fixture", "Fixture", "openai", ProviderEndpoint.Parse("http://fixture.invalid")!, "", "fixture",
            ContextWindow: 2048, CompactAtPercent: 60, BackgroundCompaction: true, BackgroundCompactAtPercent: 50);
        var model = new ModelClient(new HostPort(_ => { }), () => provider);
        var history = new JsonArray(new JsonObject { ["role"] = "assistant", ["content"] = new string('x', 1100) });
        var undelivered = new JsonObject { ["role"] = "user", ["content"] = "Pending user input." };
        history.AddNode(undelivered);
        JsonArray? archived = null;
        using var compactor = new ContextCompactor(db, "preset", (snapshot, _) =>
        {
            archived = JsonValues.ParseObject(snapshot).GetArray("history");
            return ContextCheckpoint.ArchivePlaceholder;
        }, _ => { });
        const string checkpoint = "Prepared summary.";
        Task<string> Compact(JsonObject[] pending, bool prepareOnly = false) =>
            compactor.Compact(model, history, "", "Instructions.", new ContextBudget(provider),
                (records, summary, _) => records.Sum(item => item.GetString("content").Length) + summary.Length,
                pending, _ => true, (_, _) => { }, (records, _) => (JsonArray)records.DeepClone(),
                (_, _, _) => Task.FromResult(checkpoint), timeout.Token, prepareOnly);

        await Compact([undelivered], prepareOnly: true);
        while (db.Get("_context/prepared-compaction") is null) await Task.Delay(10, timeout.Token);
        var appended = new JsonObject { ["role"] = "user", ["content"] = new string('y', 300) };
        history.AddNode(appended);

        Assert.AreEqual("", await Compact([undelivered]));
        Assert.IsNull(archived);
        Assert.AreSame(undelivered, history[1]);

        StringAssert.Contains(await Compact([appended]), checkpoint);
        Assert.AreSame(appended, history.Single());
        Assert.IsNotNull(archived);
        Assert.AreEqual("Pending user input.", archived[1].GetString("content"));
    }

    [TestMethod]
    public async Task RepeatedCompactionCarriesProgressWithoutReplayingCoveredToolBatches()
    {
        var world = NewWorld();
        var requests = new List<JsonObject>();
        var modelCallIds = new List<string>();
        var checkpointSteps = new List<int>();
        var progress = 0;
        var completed = 0;
        var justCompacted = false;
        var compactedAfterTool = false;
        var model = Fixture(round =>
        {
            var messages = requests[^1].GetArray("messages");
            if (IsCheckpointRequest(messages))
            {
                checkpointSteps.Add(2 * completed);
                if (progress++ > 0)
                    StringAssert.Contains(CheckpointData(messages), "Checkpoint " + (progress - 1));
                Assert.AreEqual(0, ReadbackReminders(messages));
                if (completed > 0)
                {
                    Assert.IsTrue(messages.Any(message => message.GetString("role") == "tool" &&
                        message.GetString("content").StartsWith($"step-{2 * completed}", StringComparison.Ordinal)));
                    compactedAfterTool = true;
                }
                justCompacted = true;
                return new() { ["content"] = $"Checkpoint {progress}. Completed {2 * completed} steps." };
            }
            if (justCompacted)
            {
                Assert.HasCount(4, messages);
                Assert.AreEqual(1, ReadbackReminders(messages));
                StringAssert.Contains(CheckpointData(messages), $"Completed {2 * completed} steps.");
                Assert.AreEqual("user", messages[3].GetString("role"));
                if (completed == 0) Assert.AreEqual("Finish the current job", messages[3].GetString("content"));
                else Assert.AreNotEqual("Finish the current job", messages[3].GetString("content"));
                justCompacted = false;
            }
            var calls = messages.SelectMany(message => message.GetArray("tool_calls")).Select(call => call.GetString("id")).ToArray();
            var results = messages.Where(message => message.GetString("role") == "tool").Select(message => message.GetString("tool_call_id")).ToArray();
            CollectionAssert.AreEqual(calls, results);
            if (completed >= 4) return new() { ["content"] = "Done" };
            var batch = new[] { Call("step", new()), Call("step", new()) };
            modelCallIds.AddRange(batch.Select(call => call.GetString("id")));
            return Assistant(batch);
        }, requests.Add, new Provider("test", "Test", "openai", ProviderEndpoint.Parse("http://fixture.invalid")!, "", "test",
            CompactAt: 5400, BackgroundCompaction: false));
        var trace = new List<JsonObject>();
        using var session = TestAgentSession.Open("chat", Path.Combine(world.ChatRoot, "repeated-compaction.sqlite"), model, trace.Add);
        session.Restore(new JsonArray(new JsonObject { ["role"] = "user", ["content"] = new string('x', 22000) }));
        var callsExecuted = 0;
        var skill = new AgentSkill("FixtureSteps", "Complete the remaining steps.", new JsonArray(Tools.Define("step", "Complete one step.")), (_, _, _) =>
        {
            var step = ++callsExecuted;
            completed = step / 2;
            return Task.FromResult<JsonNode?>(JsonValue.Create($"step-{step} " + new string('p', 1880)));
        }, Required: true);
        await session.Run("Test", "Finish the current job", skill, CancellationToken.None);
        Assert.IsGreaterThanOrEqualTo(2, progress);
        Assert.IsTrue(compactedAfterTool);
        Assert.AreEqual(8, callsExecuted);
        var toolEvents = trace.Where(item => item.GetString("kind") is "tool_start" or "tool_end").ToArray();
        Assert.HasCount(32, toolEvents);
        Assert.HasCount(16, toolEvents.Select(item => item.GetString("block")).Distinct());
        Assert.HasCount(8, modelCallIds);
        for (var i = 0; i < modelCallIds.Count; i++)
        {
            var offset = 4 * i;
            var exec = AssertInvocation(toolEvents[offset], toolEvents[offset + 3], CodeMode.Name, CodeMode.Skill);
            var step = AssertInvocation(toolEvents[offset + 1], toolEvents[offset + 2], "step", skill.Name);
            Assert.AreEqual(modelCallIds[i], exec.GetString("tool_call_id"));
            Assert.AreEqual(modelCallIds[i], step.GetString("parent_tool_call_id"));
            Assert.AreEqual("completed", JsonValues.ParseObject(toolEvents[offset + 3].GetString("text")).GetString("status"));
            Assert.StartsWith($"step-{i + 1} ", toolEvents[offset + 2].GetString("text"));
        }
        var checkpoints = trace.Where(item => item.GetString("kind") == "context_trace").ToArray();
        Assert.HasCount(2 * progress, checkpoints);
        for (var i = 0; i < checkpointSteps.Count; i++)
        {
            var start = checkpoints[2 * i];
            var end = checkpoints[2 * i + 1];
            Assert.IsTrue(start.GetBoolean("running"));
            Assert.IsFalse(end.GetBoolean("running"));
            Assert.IsFalse(end.GetBoolean("compaction_failed"));
            Assert.AreEqual(start.GetString("block"), end.GetString("block"));
            var startIndex = trace.IndexOf(start);
            Assert.HasCount(4 * checkpointSteps[i], trace.Take(startIndex).Intersect(toolEvents));
            Assert.IsEmpty(trace.Skip(startIndex).Take(trace.IndexOf(end) - startIndex).Intersect(toolEvents));
        }
        StringAssert.Contains(session.Summary, "Checkpoint " + progress);

        JsonObject AssertInvocation(JsonObject start, JsonObject end, string name, string owner)
        {
            Assert.AreEqual("tool_start", start.GetString("kind"));
            Assert.AreEqual("tool_end", end.GetString("kind"));
            Assert.AreEqual(name, start.GetString("name"));
            Assert.AreEqual(name, end.GetString("name"));
            Assert.AreEqual(owner, start.GetObject(ToolTrace.Source).GetString("skill"));
            Assert.AreEqual(owner, end.GetObject(ToolTrace.Source).GetString("skill"));
            var block = start.GetString("block");
            Assert.IsTrue(WorkspaceIds.IsValid(block));
            Assert.AreEqual(block, end.GetString("block"));
            var receipt = JsonValues.ParseObject(session.Db.Get(AgentRun.Calls + block)!);
            Assert.AreEqual("completed", receipt.GetString("status"));
            return receipt;
        }
    }

    [TestMethod]
    public async Task CopilotRepliesWhileItsCheckpointIsStillGenerating()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var summaryRequest = new TaskCompletionSource<JsonObject>(TaskCreationOptions.RunContinuationsAsynchronously);
        HostPort? port = null;
        void Reply(JsonObject request, string text)
        {
            var data = new JsonObject { ["choices"] = new JsonArray(new JsonObject { ["delta"] = new JsonObject { ["content"] = text } }) };
            port!.Reply(new() { ["id"] = request.GetString("id"), ["data"] = "data: " + JsonValues.Serialize(data) + "\n\n", ["done"] = true });
        }
        port = new(request =>
        {
            if (request.GetString("kind") == "cancel_io") return;
            var messages = JsonValues.ParseObject(request.GetString("body")).GetArray("messages");
            if (IsCheckpointRequest(messages)) summaryRequest.TrySetResult(request);
            else Reply(request, "The gate is open.");
        });
        var provider = new Provider("test", "Test", "openai", ProviderEndpoint.Parse("http://fixture.invalid")!, "", "test",
            ContextWindow: 32768, MaxOutput: 1024);
        using var session = TestAgentSession.Open("copilot", Path.Combine(NewWorld().ChatRoot, "copilot-compaction.sqlite"),
            new ModelClient(port, () => provider), _ => { });
        session.Restore(new JsonArray(Enumerable.Range(0, 27).Select(index => (JsonNode)new JsonObject
        {
            ["role"] = index % 2 == 0 ? "user" : "assistant", ["content"] = $"Scene event {index} " + new string('s', 2900)
        }).ToArray()));

        var answer = session.Run("Continue the room", "Is the gate open?", timeout.Token);
        var checkpoint = await summaryRequest.Task.WaitAsync(timeout.Token);
        Assert.AreEqual("The gate is open.", (await answer.WaitAsync(timeout.Token)).GetString("content"));
        Reply(checkpoint, "The gate opened during the scene.");
        while (session.Db.Get("_context/prepared-compaction") is null)
            await Task.Delay(10, timeout.Token);
        await session.Run("Continue the room", "What happened?", timeout.Token);
        StringAssert.Contains(session.Summary, "The gate opened during the scene.");
    }
}
