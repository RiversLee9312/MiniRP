using System.Text.Json.Nodes;

namespace MiniRP.Core.Tests;

public sealed partial class RunRecoveryTests
{
    [TestMethod]
    public async Task RecoverActiveInputBeforeSelectingTheNextDelivery()
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var path = Path.Combine(directory.FullName, "session.sqlite");
            HostPort? port = null;
            port = new(item =>
            {
                if (item.GetString("kind") != "http_request") return;
                port!.Reply(new() { ["id"] = item.GetString("id"), ["done"] = true,
                    ["data"] = "data: {\"choices\":[{\"delta\":{\"content\":\"Finished.\"}}]}\n\n" });
            });
            var model = new ModelClient(port, () => new("fixture", "Fixture", "openai", ProviderEndpoint.Parse("http://fixture.invalid")!, "", "fixture"));
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            using (var before = TestAgentSession.Open("preset", path, model, _ => { }))
            {
                var run = InteractiveRun.Create(before, "Original", "Original", "user", new(), false, true, null);
                run.Begin();
                before.Db.WriteInternal((AgentRun.Active, "prior"), (AgentRun.Input, new JsonObject
                {
                    ["delivery"] = run.Delivery,
                    ["message"] = new JsonObject { ["role"] = "user", ["content"] = "Original",
                        [InteractiveRun.MessageKey] = run.Id, [AgentSession.RunInputId] = "prior" }
                }.ToJsonString()));
                AgentSession.StoreSteer(before.Db, "next", new() { ["role"] = "user", ["content"] = "Follow-up",
                    [InteractiveRun.MessageKey] = run.Id });
            }
            using var after = TestAgentSession.Open("preset", path, model, _ => { });
            var pending = InteractiveRun.Read(after)!;
            await pending.Execute(() => after.RunTurn("Fixture.", "Original", [], timeout.Token, inputId: pending.Delivery));
            CollectionAssert.AreEqual(new[] { "Original", "Follow-up" }, after.History
                .Where(item => item.GetString("role") == "user").Select(item => item.GetString("content")).ToArray());
            Assert.IsFalse(SessionNotifications.HasPending(after.Db));
        }
        finally { directory.Delete(true); }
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
                () => new("fixture", "Fixture", "openai", ProviderEndpoint.Parse("http://fixture.invalid")!, "", "fixture"));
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
    [DataRow("")]
    [DataRow(" \n\t ")]
    public async Task BlankInteractiveChatFinalCanResumeWithoutLosingTheRequest(string blank)
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            await using var engine = new Engine(directory.FullName);
            Configure(engine);
            engine.Dispatch(new() { ["op"] = "select_chat", ["preset"] = engine.Workspace.PresetId });
            var chat = (await Wait(engine, "loaded", timeout.Token)).GetObject("chat").GetString("id");
            const string input = "Remember the first question.";
            engine.Dispatch(new() { ["op"] = "message", ["chat"] = chat, ["text"] = input });
            Reply(engine, await Wait(engine, "http_request", timeout.Token),
                new() { ["reasoning_content"] = "thinking", ["content"] = blank }, done: true);
            StringAssert.Contains((await Wait(engine, "error", timeout.Token)).GetString("message"), "without a visible reply");
            engine.Dispatch(new() { ["op"] = "resume_run", ["agent"] = "chat", ["chat"] = chat });
            var resumed = await Wait(engine, "http_request", timeout.Token);
            var messages = JsonValues.ParseObject(resumed.GetString("body")).GetArray("messages");
            Assert.AreEqual(1, messages.Count(m => m.GetString("content") == input));
            Reply(engine, resumed, new() { ["content"] = "Recovered." }, done: true);
            Assert.AreEqual("Recovered.", (await Wait(engine, "completed", timeout.Token)).GetString("text"));
        }
        finally { directory.Delete(true); }
    }

    [TestMethod]
    public async Task FreshChatInputContinuesAStoppedReplyAndItsQueuedUserInput()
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
            CollectionAssert.AreEqual(new[] { "Write a long story.", "Add a second chapter.", "Name three fruits." },
                prompt.Where(item => item.GetString("role") == "user")
                    .Select(item => item.GetString("content")).ToArray());
            Reply(engine, fresh, new() { ["content"] = "Apple, pear, plum." }, done: true);
            await Wait(engine, "completed", timeout.Token);
            var blocks = engine.Workspace.Chat.GetArray("blocks");
            var appended = blocks.Single(block => block.GetString("content") == "Name three fruits.");
            var version = appended.GetString("version");
            Assert.IsFalse(string.IsNullOrWhiteSpace(version));
            var snapshot = Path.Combine(ConversationVersions.VersionRoot(engine.Workspace, version), "chat.sqlite");
            var restored = Path.Combine(directory.FullName, "paused.sqlite");
            ConversationVersions.Restore(snapshot, restored);
            using var paused = MemoryDb.ReadOnly(restored);
            Assert.IsNotNull(paused.Get(InteractiveRun.Pending));
            Assert.IsNull(JsonValues.ParseObject(paused.Get(InteractiveRun.Pending)!)["accepted_input"]);
            var queued = SessionNotifications.Pending(paused).Select(item => item.Input.GetString("content")).ToArray();
            Assert.IsFalse(queued.Contains("Name three fruits."));
            Assert.AreEqual(appended.GetString("id"), blocks.Last(block => block.GetString("kind") == "reply_end").GetString("retry_block"));
        }
        finally { directory.Delete(recursive: true); }
    }

    [TestMethod]
    public async Task NewChatMessageAfterUnpublishedFinalPublishesBothTurnsOnce()
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            await using var engine = new Engine(directory.FullName);
            Configure(engine);
            engine.Dispatch(new() { ["op"] = "select_chat", ["preset"] = engine.Workspace.PresetId });
            var chat = (await Wait(engine, "loaded", timeout.Token)).GetObject("chat").GetString("id");
            engine.Dispatch(new() { ["op"] = "message", ["chat"] = chat, ["text"] = "Original question" });
            await Wait(engine, "http_request", timeout.Token);
            engine.Dispatch(new() { ["op"] = "cancel", ["agent"] = "chat" });
            await Wait(engine, "cancelled", timeout.Token);
            using (var db = new MemoryDb(SessionFiles.Conversation(engine.Workspace.ChatRoot, "chat")))
            {
                var plan = JsonValues.ParseObject(db.Get(InteractiveRun.Pending)!);
                db.WriteInternal((InteractiveRun.Pending + "/final/" + plan.GetString("id"),
                    """{"role":"assistant","content":"Stored answer"}"""));
            }
            engine.Dispatch(new() { ["op"] = "message", ["chat"] = chat, ["text"] = "Next question" });
            var notices = 0;
            async Task<JsonObject> WaitForChat(Func<JsonObject, bool> match)
            {
                while (true)
                {
                    JsonObject? found = null;
                    foreach (var item in engine.Poll().OfType<JsonObject>())
                    {
                        if (item.GetString("kind") == "http_request" && ExtensionTestFixtures.IsFirstConversationUpdate(item))
                        {
                            notices++;
                            ExtensionTestFixtures.Reply(engine, item, "");
                        }
                        else if (match(item)) found = item;
                    }
                    if (found is not null) return found;
                    await Task.Delay(5, timeout.Token);
                }
            }
            var request = await WaitForChat(item => item.GetString("kind") == "http_request");
            var messages = JsonValues.ParseObject(request.GetString("body")).GetArray("messages");
            Assert.AreEqual(1, messages.Count(item => item.GetString("content") == "Next question"));
            Reply(engine, request, new() { ["content"] = "Next answer" }, done: true);
            await WaitForChat(item => item.GetString("kind") == "completed" && item.GetString("agent") == "chat" && item.GetString("text") == "Next answer");
            if (notices == 0) await WaitForChat(item => item.GetString("kind") == "completed" && item.GetString("agent") == "env");
            Assert.AreEqual(1, notices, "The recovered original reply can notify the normal EnvAgent once.");
            var blocks = engine.Workspace.Chat.GetArray("blocks");
            Assert.AreEqual(1, blocks.Count(block => block.GetString("content") == "Original question"));
            Assert.AreEqual(1, blocks.Count(block => block.GetString("content") == "Next question"));
            Assert.AreEqual(1, blocks.Count(block => block.GetString("reply") == "Stored answer"));
            Assert.AreEqual(1, blocks.Count(block => block.GetString("reply") == "Next answer"));
        }
        finally { directory.Delete(recursive: true); }
    }

    [TestMethod]
    [DataRow("chat", false)]
    [DataRow("chat", true)]
    [DataRow("env", false)]
    public async Task AcceptedPausedInputRepairsTranscriptAndInboxAfterRestart(string role, bool alreadyPublished)
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            string preset, chat, id = WorkspaceIds.New();
            await using (var before = new Engine(directory.FullName))
            {
                Configure(before);
                preset = before.Workspace.PresetId;
                before.Dispatch(new() { ["op"] = "select_chat", ["preset"] = preset });
                chat = (await Wait(before, "loaded", timeout.Token)).GetObject("chat").GetString("id");
                before.Dispatch(new() { ["op"] = "message", ["agent"] = role, ["chat"] = chat, ["text"] = "Original" });
                await Wait(before, "http_request", timeout.Token);
                before.Dispatch(new() { ["op"] = "cancel", ["agent"] = role });
                await Wait(before, "cancelled", timeout.Token);
                var block = new JsonObject { ["id"] = id, ["kind"] = "user", ["agent"] = role, ["content"] = "Follow-up" };
                var message = new JsonObject { ["role"] = "user", ["agent"] = role, ["content"] = "Follow-up" };
                using var db = new MemoryDb(SessionFiles.Conversation(before.Workspace.ChatRoot, role));
                var plan = JsonValues.ParseObject(db.Get(InteractiveRun.Pending)!);
                plan["accepted_input"] = new JsonObject { ["block"] = block.DeepClone(), ["message"] = message.DeepClone(),
                    ["consume_draft"] = true, ["delivery"] = new JsonObject { ["role"] = "user", ["content"] = "Follow-up",
                        [InteractiveRun.MessageKey] = plan.GetString("id") } };
                db.WriteInternal((InteractiveRun.Pending, plan.ToJsonString()));
                if (alreadyPublished)
                {
                    before.Workspace.Chat.GetArray("blocks").AddNode(block);
                    before.Workspace.Chat.GetArray("messages").AddNode(message);
                    before.Workspace.Save();
                    AgentSession.StoreSteer(db, "room-" + id, plan.GetObject("accepted_input").GetObject("delivery"));
                }
            }
            await using var after = new Engine(directory.FullName);
            Configure(after);
            after.Dispatch(new() { ["op"] = "select_chat", ["preset"] = preset, ["id"] = chat, ["restore"] = true });
            var loaded = await Wait(after, "loaded", timeout.Token);
            Assert.AreEqual(1, loaded.GetObject("chat").GetArray("blocks").Count(item => item.GetString("id") == id));
            after.Dispatch(new() { ["op"] = "resume_run", ["agent"] = role, ["chat"] = chat });
            var request = await Wait(after, "http_request", timeout.Token);
            var messages = JsonValues.ParseObject(request.GetString("body")).GetArray("messages");
            Assert.AreEqual(1, messages.Count(item => item.GetString("content") == "Original"));
            Assert.AreEqual(1, messages.Count(item => item.GetString("content") == "Follow-up"));
            Reply(after, request, new() { ["content"] = "Finished" }, done: true);
            await Wait(after, "completed", timeout.Token);
            using var reopened = MemoryDb.ReadOnly(SessionFiles.Conversation(after.Workspace.ChatRoot, role));
            Assert.IsFalse(SessionNotifications.HasPending(reopened));
        }
        finally { directory.Delete(recursive: true); }
    }
}
