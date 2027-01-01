using MiniRP.Desktop;
using System.Reflection;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace MiniRP.Core.Tests;

public sealed partial class AgentRuntimeTests
{
    [TestMethod]
    [DataRow(false, false, 271)]
    [DataRow(false, true, 353)]
    [DataRow(true, false, 733)]
    [DataRow(true, true, 941)]
    public void SeededInboxSignalsMatchFinishAndGenerationCancellation(bool keepOpen, bool interruptGeneration, int seed)
    {
        using var db = new MemoryDb(":memory:");
        var random = new Random(seed);
        var accepted = 0;
        for (var run = 0; run < 16; run++)
        {
            var inbox = new TurnInbox("room", "chat", _ => null, keepOpen: keepOpen, interruptGeneration: interruptGeneration);
            inbox.Bind(db);
            var open = true;
            var signaled = false;
            for (var step = 0; step < 24; step++)
            {
                switch (random.Next(6))
                {
                    case 0:
                        var interrupt = random.Next(2) == 0;
                        try
                        {
                            var generation = inbox.BeginGeneration(default);
                            Assert.ThrowsExactly<InvalidOperationException>(() => inbox.BeginGeneration(default));
                            Assert.AreEqual(interruptGeneration && signaled, generation.IsCancellationRequested);
                            Assert.AreEqual(open, inbox.SignalInput(interrupt));
                            Assert.AreEqual(interruptGeneration && signaled || open && (interruptGeneration || interrupt),
                                generation.IsCancellationRequested);
                            signaled |= open;
                        }
                        finally { inbox.EndGeneration(); }
                        break;
                    case 1:
                        var selectedRoom = random.Next(2) == 0;
                        var posted = inbox.TryPost(selectedRoom ? "room" : "other", "chat", new() { ["text"] = "Fixture input" });
                        Assert.AreEqual(open && selectedRoom, posted);
                        if (posted) accepted++;
                        signaled |= posted;
                        break;
                    case 2:
                        inbox.ClearInputSignal();
                        signaled = false;
                        break;
                    case 3:
                        Assert.AreEqual(!signaled, inbox.TryFinish());
                        if (!signaled && !keepOpen) open = false;
                        break;
                    case 4:
                        inbox.Complete();
                        open = false;
                        break;
                    case 5:
                        Assert.AreEqual(open, inbox.SignalInput());
                        signaled |= open;
                        break;
                }
            }
        }
        Assert.HasCount(accepted, SessionNotifications.Pending(db).ToArray());
    }

    [TestMethod]
    public void LegacySessionHistoryAssetUrlsMigrateWithAnAtomicRecoveryCopy()
    {
        using var db = new MemoryDb(":memory:");
        const string href = "minirp://assets/test.fixture/guide";
        var history = new JsonArray(new JsonObject
        {
            ["role"] = "user", ["content"] = "Fixture",
            ["attachments"] = new JsonArray(new JsonObject { ["url"] = href, ["mime"] = "text/plain" })
        }).ToJsonString();
        db.WriteInternal(("_context/history", history));
        var read = AgentSession.ReadHistory(db);
        Assert.AreEqual(href, AssetUrlValue.Read(read[0].GetArray("attachments")[0]!["url"]));
        Assert.AreEqual(history, db.Get("_context/history"));
        read = AgentSession.ReadHistory(db, migrate: true);
        Assert.IsTrue(JsonNode.DeepEquals(read, JsonNode.Parse(db.Get("_context/history")!)));
        var backups = db.Query("SELECT content FROM entries WHERE key GLOB ?", "_context/migration/history-asset-urls/*");
        Assert.AreEqual(history, backups.Single()["content"]);
        AgentSession.ReadHistory(db, migrate: true);
        Assert.HasCount(1, db.Query("SELECT content FROM entries WHERE key GLOB ?", "_context/migration/history-asset-urls/*"));
    }

    [TestMethod]
    public async Task AcceptedSteerPreventsFinishWhileTranscriptCallbacksArePending()
    {
        using var db = new MemoryDb(":memory:");
        var callbackStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseCallback = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var inbox = new TurnInbox("room", "chat", _ => "accepted-steer", queued: _ =>
        {
            callbackStarted.SetResult();
            releaseCallback.Task.GetAwaiter().GetResult();
        });
        inbox.Bind(db);
        var generation = inbox.BeginGeneration(default);
        var posting = Task.Run(() => inbox.TryPost("room", "chat", new() { ["text"] = "Accepted input." }));
        try
        {
            await callbackStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.IsFalse(inbox.TryFinish(), "The committed input must prevent the current turn from finishing.");
            Assert.IsTrue(generation.IsCancellationRequested);
            Assert.AreEqual("accepted-steer", SessionNotifications.Pending(db).Single().Id);
        }
        finally
        {
            releaseCallback.TrySetResult();
            inbox.EndGeneration();
        }
        Assert.IsTrue(await posting.WaitAsync(TimeSpan.FromSeconds(5)));
        inbox.ClearInputSignal();
        Assert.IsTrue(inbox.TryFinish());
        Assert.IsFalse(inbox.TryPost("room", "chat", new() { ["text"] = "Too late." }));
    }

    [TestMethod]
    public async Task StoppingAfterASteerKeepsTheAcceptedConversationInOrder()
    {
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var inbox = new TurnInbox("", "chat", _ => "steer-fixture");
        var requests = 0;
        HostPort? port = null;
        port = new(request =>
        {
            if (request.GetString("kind") != "http_request") return;
            var text = ++requests == 1 ? "First reply fragment." : "Second reply fragment.";
            var response = new JsonObject
            {
                ["choices"] = new JsonArray(new JsonObject { ["delta"] = new JsonObject { ["content"] = text } })
            };
            port!.Reply(new()
            {
                ["id"] = request.GetString("id"), ["data"] = "data: " + JsonValues.Serialize(response) + "\n\n"
            });
        });
        var model = new ModelClient(port, () => new("fixture", "Fixture", "openai", ProviderEndpoint.Parse("http://fixture.invalid")!, "", "fixture"));
        using var session = TestAgentSession.Open("chat", ":memory:", model, item =>
        {
            if (item.GetString("kind") != "delta") return;
            if (item.GetString("text") == "First reply fragment.")
                Assert.IsTrue(inbox.TryPost("", "chat", new() { ["text"] = "An accepted steer." }));
            else
                cancellation.Cancel();
        });
        session.Inbox = inbox;
        await Assert.ThrowsExactlyAsync<OperationCanceledException>(() =>
            session.Run("Instructions.", "Start the reply.", cancellation.Token));
        session.CompleteInbox();
        session.Receive("steer-fixture", "An accepted steer.");
        CollectionAssert.AreEqual(
            new[] { "Start the reply.", "First reply fragment.", "An accepted steer.", "Second reply fragment." },
            AgentSession.ReadHistory(session.Db).Select(item => item.GetString("content")).ToArray());
    }

    [TestMethod]
    public void ClosingASessionInboxRetainsQueuedInputAndRejectsNewInput()
    {
        var model = new ModelClient(new HostPort(_ => { }), () => new("fixture", "Fixture", "openai", ProviderEndpoint.Parse("http://fixture.invalid")!, "", "fixture"));
        using var session = TestAgentSession.Open("temporary", ":memory:", model, _ => { });
        var inbox = new TurnInbox("", "temporary", _ => null);
        session.Inbox = inbox;
        Assert.IsTrue(inbox.TryPost("", "temporary", new() { ["text"] = "Queued follow-up" }));
        session.CompleteInbox();
        Assert.IsFalse(inbox.TryPost("", "temporary", new() { ["text"] = "Too late" }));
        Assert.IsNull(session.Inbox);
        Assert.AreEqual("Queued follow-up", session.PendingSteers().Single().Input.GetString("content"));
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task ADrainedSteerIsRetainedExactlyOnceEvenWhenTheModelFails(bool fail)
    {
        using var scripts = new PluginScripts();
        var inbox = new TurnInbox("", "temporary", _ => "room-fixture");
        var requests = 0;
        HostPort? port = null;
        port = new(request =>
        {
            if (ExtensionTestFixtures.Script(port!, scripts, request)) return;
            if (request.GetString("kind") != "http_request") return;
            if (++requests > 1 && fail)
            {
                port!.Reply(new() { ["id"] = request.GetString("id"), ["error"] = "Model unavailable.", ["done"] = true });
                return;
            }
            var response = requests == 1
                ? FixtureCall("queueSteer", "step")
                : """{"choices":[{"delta":{"content":"Done."}}]}""";
            port!.Reply(new() { ["id"] = request.GetString("id"), ["data"] = "data: " + response + "\n\n", ["done"] = true });
        });
        var model = new ModelClient(port, () => new("fixture", "Fixture", "openai", ProviderEndpoint.Parse("http://fixture.invalid")!, "", "fixture"));
        using var session = TestAgentSession.Open("temporary", ":memory:", model, _ => { });
        session.Inbox = inbox;
        var skill = new AgentSkill("Fixture", "Queue a new instruction.", new JsonArray(Tools.Define("queueSteer", "Queue the input.")),
            (_, _, _) =>
            {
                Assert.IsTrue(inbox.TryPost("", "temporary", new() { ["text"] = "Keep the exact steer." }));
                return Task.FromResult<JsonNode?>(JsonValue.Create("Queued"));
            }, Required: true);
        Task Run() => session.Run("Instructions.", "Original task.", skill, CancellationToken.None);
        if (fail) await Assert.ThrowsExactlyAsync<IOException>(Run);
        else await Run();
        Assert.AreEqual(2, requests);
        session.CompleteInbox();
        if (fail)
        {
            Assert.AreEqual("Keep the exact steer.", session.PendingSteers().Single(item => item.Id == "room-fixture").Input.GetString("content"));
            Assert.IsFalse(AgentSession.ReadHistory(session.Db).Any(message => message.GetString("_inbox_id") == "room-fixture"));
            return;
        }
        session.Receive("room-fixture", "Duplicate from the Room log.");
        var saved = AgentSession.ReadHistory(session.Db);
        Assert.AreEqual(1, saved.Count(item => item.GetString("content") == "Keep the exact steer."));
        Assert.IsFalse(saved.Any(item => item.GetString("content") == "Duplicate from the Room log."));
    }

    [TestMethod]
    [DataRow(false, false)]
    [DataRow(true, false)]
    [DataRow(false, true)]
    public async Task DurableSteerWaitsForTheDeclaredToolResult(bool subagentReply, bool synchronousTool)
    {
        using var scripts = new PluginScripts();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var output = "Completed fixture work.\n" + new string('x', 16_000);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var resume = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var processed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var requests = new List<JsonArray>();
        HostPort? port = null;
        port = new(request =>
        {
            if (ExtensionTestFixtures.Script(port!, scripts, request)) return;
            if (request.GetString("kind") != "http_request") return;
            requests.Add(JsonValues.ParseObject(request.GetString("body")).GetArray("messages"));
            var response = requests.Count switch
            {
                1 => FixtureCall("waitForWork", "work"),
                2 => FixtureCall("lookup", "fast"),
                3 => """{"choices":[{"delta":{"content":"The lookup returned 917."}}]}""",
                _ => """{"choices":[{"delta":{"content":"The tool has finished."}}]}"""
            };
            port!.Reply(new() { ["id"] = request.GetString("id"), ["data"] = "data: " + response + "\n\n", ["done"] = true });
            if (requests.Count == 3) processed.TrySetResult();
        });
        using var session = TestAgentSession.Open("chat", ":memory:",
            new(port, () => new Provider("fixture", "Fixture", "openai", ProviderEndpoint.Parse("http://fixture.invalid")!, "", "fixture")), _ => { });
        if (!subagentReply) session.Inbox = new TurnInbox("", "chat", _ => null, interruptGeneration: false);
        var skill = new AgentSkill("Fixture", "Wait for a background operation.", new(Tools.Define("waitForWork", "Wait for work."), Tools.Define("lookup", "Read the fixture value.")),
            async (name, _, token) =>
            {
                if (name == "lookup") return JsonValue.Create("917");
                started.TrySetResult();
                if (synchronousTool) resume.Task.Wait(token);
                else await resume.Task.WaitAsync(token);
                return JsonValue.Create(output);
            }, Required: true);
        var turn = session.Run("Instructions.", "Start work.", skill, deadline.Token);
        await started.Task.WaitAsync(deadline.Token);
        const string message = "New message while the tool runs.";
        if (subagentReply)
        {
            using var worker = TestAgentSession.Open("temporary", ":memory:",
                new(port, () => new Provider("fixture", "Fixture", "openai", ProviderEndpoint.Parse("http://fixture.invalid")!, "", "fixture")), _ => { });
            var tool = new AgentSkill.Turn([session.RepliesFrom(worker)]);
            var receipt = await tool.Invoke("sendMessage", new() { ["to"] = "ChatAgent", ["text"] = message }, deadline.Token);
            Assert.IsTrue(receipt.GetBoolean("accepted"));
            Assert.AreEqual("ChatAgent", receipt.GetString("to"));
        }
        else session.QueueSteer("fixture-steer", new() { ["role"] = "user", ["content"] = message });
        Assert.IsFalse(turn.IsCompleted);
        Assert.HasCount(1, requests);
        resume.TrySetResult();
        await processed.Task.WaitAsync(deadline.Token);
        await turn.WaitAsync(deadline.Token);
        Assert.HasCount(3, requests);
        Assert.IsTrue(requests[1].Any(input => input.GetString("content").Contains(message, StringComparison.Ordinal)));
        if (subagentReply) Assert.IsTrue(requests[1].Any(input => input.GetString("content").Contains("TemporaryAgent", StringComparison.Ordinal)));
        var result = requests[1].Single(message => message.GetString("tool_call_id") == "work");
        Assert.AreEqual(output, result.GetString("content"));
        Assert.IsTrue(requests[2].Any(item => item.GetString("tool_call_id") == "fast" && JsonValues.GetText(JsonNode.Parse(item.GetString("content"))) == "917"));
        Assert.IsFalse(session.PendingSteers().Any());
    }
}
