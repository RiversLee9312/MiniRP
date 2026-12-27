using System.Text.Json.Nodes;

namespace MiniRP.Core.Tests;

[TestClass]
public sealed class RunRecoveryTests
{
    [TestMethod]
    [DataRow(783)]
    [DataRow(20009)]
    public void CorruptJournalCannotRedirectDeltasOrShadowLaterRecovery(int seed)
    {
        var directory = Directory.CreateTempSubdirectory("minirp-journal-");
        try
        {
            var file = Path.Combine(directory.FullName, RunTraceJournal.FileName);
            var journal = new RunTraceJournal(file, directory.FullName);
            var random = new Random(seed);
            var snapshot = JsonValues.ParseObject("""{"blocks":[],"config":{"rules":[]},"foreign":{"_run_trace_position":12}}""");
            var lines = new List<string>();
            var expected = "";
            for (var i = 0; i < 128; i++)
            {
                var record = JsonValues.ParseObject("""
                    {"path":["blocks"],"event":{"kind":"delta","type":"content","block":"answer"},
                     "metadata":{"id":"invalid","content":"invalid","_trace_order":1}}
                    """);
                record["position"] = WorkspaceIds.New();
                var text = random.Next(10).ToString();
                record["event"]!["text"] = text;
                var good = record.ToJsonString();
                expected += text;
                switch (random.Next(9))
                {
                    case 0: record["path"] = new JsonArray("config", "rules"); break;
                    case 1: record["path"] = new JsonArray("unknown", "nested", "field"); break;
                    case 2: record["event"]!["type"] = "id"; break;
                    case 3: record["path"] = new JsonArray(random.Next()); break;
                    case 4: record.Remove("path"); break;
                    case 5: record["path"] = new JsonArray("config", "chats", new JsonObject { ["id"] = "a" }, "blocks"); break;
                    case 6: record["path"] = new JsonArray("ensemble", "private", new JsonObject { ["id"] = "a" }, "blocks"); break;
                    case 7: record["path"] = new JsonArray("ensemble", "chats", new JsonObject(), "blocks"); break;
                    default: record["event"] = null; break;
                }
                lines.Add(record.ToJsonString());
                lines.Add(good[..random.Next(good.Length)]);
                lines.Add(good.Insert(1, "\"event\":null,"));
                lines.Add(good);
                lines.Add(good);
            }
            lines.Add(lines[3]); // A repeated old write must not pin an already saved journal.
            File.WriteAllLines(file, lines);
            journal.Restore(snapshot);
            journal.Restore(snapshot);
            var answer = snapshot.GetArray("blocks").Single();
            Assert.AreEqual("answer", answer.GetString("id"));
            Assert.AreEqual(expected, answer.GetString("content"));
            Assert.AreEqual(1, answer.GetInt32("_trace_order"));
            Assert.IsFalse(snapshot.ContainsKey("unknown"));
            Assert.AreEqual(0, snapshot.GetObject("config").GetArray("rules").Count);
            journal.SnapshotWritten(snapshot);
            Assert.IsFalse(File.Exists(file));
        }
        finally { directory.Delete(true); }
    }

    [TestMethod]
    public void LockedTraceJournalReplaysOnceAcrossAllRoomDestinations()
    {
        var directory = Directory.CreateTempSubdirectory("minirp-locked-trace-");
        try
        {
            var path = Path.Combine(directory.FullName, RunTraceJournal.FileName);
            var journal = new RunTraceJournal(path, directory.FullName);
            var room = JsonValues.ParseObject("""
                {"blocks":[],"_copilot":{"trace":[]},"ensemble":{"room_traces":{"member":[]},
                 "chats":[{"id":"active","blocks":[]}],"archived_chats":[{"id":"archived","blocks":[]}]}}
                """);
            var saved = room.DeepClone();
            static IEnumerable<JsonArray> Destinations(JsonNode node)
            {
                yield return node.GetArray("blocks");
                yield return node.GetObject("_copilot").GetArray("trace");
                var ensemble = node.GetObject("ensemble");
                yield return ensemble.GetObject("room_traces").GetArray("member");
                yield return ensemble.GetArray("chats")[0].GetArray("blocks");
                yield return ensemble.GetArray("archived_chats")[0].GetArray("blocks");
            }
            var index = 0;
            foreach (var destination in Destinations(room))
                Assert.IsTrue(TranscriptTrace.Record(new JsonObject
                {
                    ["block"] = "same", ["kind"] = "delta", ["type"] = "content", ["text"] = (++index).ToString()
                }, new(), destination, journal, block => block["_trace_order"] = index));
            journal.SnapshotWritten(saved);
            Assert.IsTrue(File.Exists(path));
            File.AppendAllText(path, """{"position":"invalid","path":["a","b","c","d","e"],"event":{"block":"invalid"}}""");
            journal.Restore(new JsonArray());
            var partial = new JsonObject();
            journal.Restore(partial);
            Assert.AreEqual(2, partial.GetObject("_copilot").GetArray("trace").Single().GetInt32("_trace_order"));
            Assert.AreEqual(3, partial.GetObject("ensemble").GetObject("room_traces").GetArray("member").Single().GetInt32("_trace_order"));
            journal.Restore(saved);
            if (OperatingSystem.IsWindows())
            {
                using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                    journal.SnapshotWritten(saved);
                Assert.IsTrue(File.Exists(path));
                File.SetAttributes(path, FileAttributes.ReadOnly);
                try { journal.SnapshotWritten(saved); }
                finally { File.SetAttributes(path, FileAttributes.Normal); }
            }
            journal.Restore(saved);
            CollectionAssert.AreEqual(new[] { "1", "2", "3", "4", "5" },
                Destinations(saved).Select(blocks => blocks.Single().GetString("content")).ToArray());
            journal.SnapshotWritten(saved);
            Assert.IsFalse(File.Exists(path));
            File.WriteAllText(path, """{"position":"orphan","path":["blocks"],"event":{"kind":"turn_end","block":"absent"}}""");
            var before = saved.ToJsonString();
            journal.Restore(saved);
            Assert.AreEqual(before, saved.ToJsonString());
        }
        finally { directory.Delete(true); }
    }

    [TestMethod]
    public void InvalidOrUnfinishedReceiptsNeverReplaceTraceResults()
    {
        var directory = Directory.CreateTempSubdirectory("minirp-receipts-");
        try
        {
            var owner = $"conversations/{WorkspaceIds.New()}/{WorkspaceIds.New()}";
            var database = owner + "/agents/chat.sqlite";
            var root = directory.FullName;
            var journal = new RunTraceJournal(Path.Combine(root, owner, RunTraceJournal.FileName), root);
            var call = WorkspaceIds.New();
            var running = WorkspaceIds.New();
            var invalid = WorkspaceIds.New();
            using (var db = new MemoryDb(Path.Combine(root, database)))
                db.WriteInternal((AgentRun.Calls + call, """{"status":"failed","result":"Saved failure"}"""),
                    (AgentRun.Calls + running, """{"status":"running","result":"Partial"}"""),
                    (AgentRun.Calls + invalid, "{"));
            void Restore(string path, string id, bool recovered = false)
            {
                var block = new JsonObject
                {
                    [RunTraceJournal.Position] = WorkspaceIds.New(), [RunTraceJournal.Call] = id,
                    [RunTraceJournal.Database] = path, ["running"] = true, ["result"] = "Original"
                };
                journal.Restore(block);
                Assert.IsFalse(block.GetBoolean("running"));
                Assert.AreEqual(!recovered, block.GetBoolean("interrupted"));
                Assert.AreEqual(recovered ? "Saved failure" : "Original", block.GetString("result"));
            }
            var worker = new JsonObject { [RunTraceJournal.Position] = "saved", ["plugin_status"] = "running" };
            journal.Restore(worker);
            Assert.AreEqual("interrupted", worker.GetString("plugin_status"));
            foreach (var path in new[] { "", Path.Combine(root, database), "foreign/agent.sqlite", "conversations",
                owner + "/./agents/chat.sqlite", owner + "/agents//chat.sqlite", owner + "/agents/../agents/chat.sqlite",
                owner + "/agents\\chat.sqlite", owner + "/agents/chat.sqlite:stream.sqlite", owner + "/agents/chat.sqlite.bak",
                owner + "/agents/missing.sqlite" }) Restore(path, call);
            foreach (var id in new[] { "", "invalid", WorkspaceIds.New(), running, invalid }) Restore(database, id);
            Restore(database, call, recovered: true);
        }
        finally { directory.Delete(true); }
    }

    [TestMethod]
    public void ForegroundServiceKeepsOnlyPreviouslyStartedRuns()
    {
        var factory = new AgentSession.Factory(new HostPort(_ => { }), null, null, () => "");
        var running = factory.ForegroundToken();
        factory.SetForeground(false, keepActiveRuns: true);
        Assert.IsFalse(running.IsCancellationRequested);
        Assert.IsTrue(factory.ForegroundToken().IsCancellationRequested);
        factory.SetForeground(false);
        Assert.IsTrue(running.IsCancellationRequested);
        factory.SetForeground(true);
        Assert.IsFalse(factory.ForegroundToken().IsCancellationRequested);
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void JournalReplaysOnlyUnsavedDeltasAndRepairsCompletedToolReceipts(bool presetSession)
    {
        var directory = Directory.CreateTempSubdirectory("minirp-trace-journal-");
        try
        {
            var root = directory.FullName;
            var preset = WorkspaceIds.New();
            string Owner(string id) => presetSession ? $"preset_sessions/{id}" : $"conversations/{preset}/{id}";
            var owner = Owner(WorkspaceIds.New());
            var journalPath = Path.Combine(root, owner, RunTraceJournal.FileName);
            var journal = new RunTraceJournal(journalPath, root);
            var relative = owner + (presetSession ? "/agent.sqlite" : "/agents/chat.sqlite");
            var path = Path.Combine(root, relative);
            var call = WorkspaceIds.New();
            using (var outbox = new MemoryDb(path))
                outbox.WriteInternal((AgentRun.Calls + call, """{"status":"completed","result":"Recovered tool receipt","plain":true}"""));
            var sceneId = WorkspaceIds.New();
            var transcript = new JsonArray();
            JsonNode snapshot = presetSession ? transcript : new JsonObject
            {
                ["ensemble"] = new JsonObject
                {
                    ["chats"] = new JsonArray(new JsonObject { ["id"] = sceneId, ["blocks"] = transcript })
                }
            };
            JsonArray Blocks(JsonNode node) => presetSession ? node.AsArray() :
                node.GetObject("ensemble").GetArray("chats")[0].GetArray("blocks");
            var blocks = new Dictionary<string, JsonObject>();
            void Record(JsonObject item) => Assert.IsTrue(TranscriptTrace.Record(item, blocks, transcript, journal));
            JsonObject Delta(string text) => new() { ["kind"] = "delta", ["agent"] = "PresetAgent", ["block"] = "thought",
                ["type"] = "reasoning", ["text"] = text };
            Record(Delta("before"));
            var saved = snapshot.DeepClone();
            File.AppendAllText(journalPath, """{"position":"partial""");
            Record(Delta(" after"));
            Record(new() { ["kind"] = "turn_end", ["block"] = "thought", ["interrupted"] = true, ["retrying"] = true });
            Record(new() { ["kind"] = "tool_start", ["agent"] = "PresetAgent", ["block"] = "tool", ["name"] = "inspect_preset",
                [RunTraceJournal.Database] = relative, [RunTraceJournal.Call] = call });

            File.AppendAllText(journalPath, File.ReadAllText(journalPath));
            File.AppendAllText(journalPath, """{"position":"bad","path":[42],"event":{"block":"tool"}}""" + Environment.NewLine);
            var child = new RunTraceJournal(Path.Combine(root, Owner(WorkspaceIds.New()), RunTraceJournal.FileName), root);
            var inherited = snapshot.DeepClone();
            child.Restore(inherited);
            var pending = Blocks(inherited)[1];
            Assert.IsTrue(pending.GetBoolean("interrupted"));
            Assert.AreEqual("", pending.GetString("result"));

            journal.Restore(saved);
            journal.Restore(saved);
            var reopened = Blocks(saved);
            Assert.HasCount(2, reopened);
            Assert.AreEqual("before after", reopened[0].GetString("reasoning"));
            Assert.IsTrue(reopened[0].GetBoolean("retrying"));
            Assert.IsTrue(reopened[0].GetBoolean("interrupted"));
            Assert.AreEqual("Recovered tool receipt", reopened[1].GetString("result"));
            Assert.IsFalse(reopened[1].GetBoolean("running"));
        }
        finally { directory.Delete(recursive: true); }
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public Task PresetRecoversReasoningAndCommittedEditAfterNetworkFailureAndReopen(bool append) =>
        RecoverPresetEdit(append, null);

    [TestMethod]
    [DataRow("stop")]
    [DataRow("length")]
    public Task PresetKeepsFailureAndCommittedEditAcrossRestartAfterBlankOrTruncatedReply(string finishReason) =>
        RecoverPresetEdit(false, finishReason);

    [TestMethod]
    public Task SwitchingPresetsDuringGenerationPreservesTheCommittedEdit() =>
        RecoverPresetEdit(false, null, switchPreset: true);

    private static async Task RecoverPresetEdit(bool append, string? finishReason, bool switchPreset = false)
    {
        const string input = "Set the fixture subtitle.";
        const string partial = "I saved the proposed subtitle and am checking it.";
        const string subtitle = "Recovery fixture";
        var directory = Directory.CreateTempSubdirectory("minirp-interrupted-preset-");
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(18));
            var root = directory.FullName;
            string preset;
            string? failure = null;
            await using (var before = new Engine(root))
            {
                preset = before.Workspace.PresetId;
                Configure(before);
                before.Dispatch(new() { ["op"] = "open_preset", ["preset"] = preset });
                await Wait(before, "preset_opened", timeout.Token);
                before.Dispatch(new() { ["op"] = "message", ["agent"] = "preset", ["preset"] = preset, ["text"] = input });
                using var scripts = new MiniRP.Desktop.PluginScripts();
                var request = await ExtensionTestFixtures.NextModel(before, scripts);
                var call = ExtensionTestFixtures.CodeCall("exec", PresetScript.Edit("doc.subtitle = input.text;", new() { ["text"] = subtitle }),
                    JsonValues.ParseObject(request.GetString("body")), "staged-edit");
                Reply(before, request, new() { ["tool_calls"] = new JsonArray(call) }, done: true);
                request = await ExtensionTestFixtures.NextModel(before, scripts);
                Reply(before, request, new() { ["reasoning_content"] = partial }, done: false);
                Assert.AreEqual(partial, (await Wait(before, "delta", timeout.Token)).GetString("text"));
                if (switchPreset)
                {
                    var target = before.Workspace.CreatePreset("Another preset");
                    before.Dispatch(new() { ["op"] = "home", ["preset"] = target, ["switch_from"] = preset });
                    Assert.AreEqual(target, (await Wait(before, "home", timeout.Token)).GetString("preset"));
                    Assert.AreNotEqual(subtitle, before.Workspace.Config.GetString("subtitle"));
                }
                else if (finishReason is null)
                {
                    before.Dispatch(new() { ["op"] = "io_reply", ["id"] = request.GetString("id"),
                        ["error"] = "Fixture connection dropped.", ["network_error"] = true });
                    await Wait(before, "http_request", timeout.Token);
                    before.Dispatch(new() { ["op"] = "cancel", ["agent"] = "preset" });
                    await Wait(before, "cancelled", timeout.Token);
                }
                else
                {
                    var choice = new JsonObject { ["finish_reason"] = finishReason,
                        ["delta"] = new JsonObject { ["content"] = finishReason == "length" ? "unfinished answer" : " \n\t " } };
                    var frame = new JsonObject { ["choices"] = new JsonArray(choice) };
                    before.Dispatch(new() { ["op"] = "io_reply", ["id"] = request.GetString("id"),
                        ["data"] = "data: " + frame.ToJsonString() + "\n\ndata: [DONE]\n\n", ["done"] = true });
                    failure = (await Wait(before, "error", timeout.Token)).GetString("message");
                    StringAssert.Contains(failure, finishReason == "length" ? "finish_reason=length" : "without a visible reply");
                }
            }

            var database = SessionFiles.PresetDatabase(SessionFiles.PresetDirectory(root, preset));
            using (var inbox = new MemoryDb(database))
                AgentSession.StoreSteer(inbox, "fixture-callback", new() { ["role"] = "user", ["_harness_hidden"] = true,
                    ["content"] = "A notification received while the run was interrupted." });
            await using var after = new Engine(root);
            Configure(after);
            if (after.Workspace.PresetId != preset)
            {
                after.Dispatch(new() { ["op"] = "home", ["preset"] = preset });
                await Wait(after, "home", timeout.Token);
            }
            after.Dispatch(new() { ["op"] = "open_preset", ["preset"] = preset });
            JsonObject? reopened = null;
            JsonObject? recovery = null;
            while (reopened == null || recovery == null)
            {
                foreach (var item in after.Poll().OfType<JsonObject>())
                {
                    if (item.GetString("kind") == "preset_opened") reopened = item;
                    if (item.GetString("kind") == "run_recovery" && item.GetString("agent") == "preset" &&
                        item.GetBoolean("available")) recovery = item;
                }
                if (reopened == null || recovery == null) await Task.Delay(5, timeout.Token);
            }
            if (failure != null)
            {
                var diagnostic = recovery.GetObject("failure");
                Assert.AreEqual(failure, diagnostic.GetString("message"));
                Assert.IsTrue(diagnostic.GetBoolean("model_turn"));
                if (finishReason == "stop") Assert.AreEqual("core_error_empty_reply", diagnostic.GetString("message_key"));
            }
            Assert.IsTrue(reopened.GetArray("blocks").Any(item => item.GetString("reasoning") == partial));
            Assert.AreEqual(subtitle, reopened.GetObject("config").GetString("subtitle"));
            using (var db = MemoryDb.ReadOnly(database))
            {
                Assert.IsNotNull(db.Get(InteractiveRun.Pending));
                if (finishReason is not null)
                {
                    var row = db.Query("SELECT content FROM entries WHERE key GLOB ? ORDER BY rowid DESC LIMIT 1",
                        AgentRun.Measurements + "*").Single();
                    var measurement = JsonValues.ParseObject(row["content"]);
                    Assert.AreEqual(finishReason, measurement.GetString("finish_reason"));
                }
            }
            after.Dispatch(new() { ["op"] = append ? "message" : "resume_run", ["agent"] = "preset",
                ["text"] = "Keep the proposed subtitle.", ["preset"] = preset });
            var resumed = await Wait(after, "http_request", timeout.Token);
            var history = JsonValues.ParseObject(resumed.GetString("body")).GetArray("messages");
            Assert.HasCount(1, history.Where(item => item.GetString("content") == input).ToArray());
            Assert.HasCount(1, history.Where(item => item.GetString("tool_call_id") == "staged-edit").ToArray());
            Assert.IsTrue(history.Any(item => item.GetString("content").StartsWith("Continue the interrupted task", StringComparison.Ordinal)));
            var callback = history.ToList().FindIndex(item => item.GetString("content") == "A notification received while the run was interrupted.");
            Assert.IsTrue(callback >= 0);
            if (append)
            {
                Assert.AreEqual(1, history.Count(item => item.GetString("content") == "Keep the proposed subtitle."));
                Assert.IsTrue(history.ToList().FindIndex(item => item.GetString("content") == "Keep the proposed subtitle.") > callback);
            }
            Reply(after, resumed, new() { ["content"] = "The edit is complete." }, done: true);
            await Wait(after, "completed", timeout.Token);
            after.Dispatch(new() { ["op"] = "open_preset", ["preset"] = preset });
            reopened = await Wait(after, "preset_opened", timeout.Token);
            Assert.AreEqual(subtitle, reopened.GetObject("config").GetString("subtitle"));
            Assert.HasCount(1, reopened.GetArray("blocks").Where(item => item.GetString("content") == input).ToArray());
        }
        finally { directory.Delete(recursive: true); }
    }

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

    [TestMethod]
    public async Task AcceptedPausedPresetInputIsShownAndDeliveredAfterRestart()
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            string preset, id = WorkspaceIds.New();
            await using (var before = new Engine(directory.FullName))
            {
                Configure(before);
                preset = before.Workspace.PresetId;
                before.Dispatch(new() { ["op"] = "open_preset", ["preset"] = preset });
                await Wait(before, "preset_opened", timeout.Token);
                before.Dispatch(new() { ["op"] = "message", ["agent"] = "preset", ["preset"] = preset, ["text"] = "Original" });
                await Wait(before, "http_request", timeout.Token);
                before.Dispatch(new() { ["op"] = "cancel", ["agent"] = "preset" });
                await Wait(before, "cancelled", timeout.Token);
                using var db = new MemoryDb(SessionFiles.PresetDatabase(SessionFiles.PresetDirectory(directory.FullName, preset)));
                var plan = JsonValues.ParseObject(db.Get(InteractiveRun.Pending)!);
                var delivery = new JsonObject { ["role"] = "user", ["content"] = "Follow-up", [InteractiveRun.MessageKey] = plan.GetString("id") };
                plan["accepted_input"] = new JsonObject { ["block"] = new JsonObject { ["id"] = id, ["kind"] = "user",
                    ["agent"] = "preset", ["content"] = "Follow-up" }, ["message"] = new JsonObject { ["role"] = "user", ["content"] = "Follow-up" },
                    ["consume_draft"] = true, ["delivery"] = delivery.DeepClone() };
                SessionNotifications.StoreAccepted(db, "room-" + id, delivery, plan.ToJsonString());
            }
            await using var after = new Engine(directory.FullName);
            Configure(after);
            after.Dispatch(new() { ["op"] = "open_preset", ["preset"] = preset });
            var opened = await Wait(after, "preset_opened", timeout.Token);
            Assert.AreEqual(1, opened.GetArray("blocks").Count(item => item.GetString("id") == id));
            after.Dispatch(new() { ["op"] = "resume_run", ["agent"] = "preset", ["preset"] = preset });
            var request = await Wait(after, "http_request", timeout.Token);
            var messages = JsonValues.ParseObject(request.GetString("body")).GetArray("messages");
            Assert.AreEqual(1, messages.Count(item => item.GetString("content") == "Original"));
            Assert.AreEqual(1, messages.Count(item => item.GetString("content") == "Follow-up"));
            Reply(after, request, new() { ["content"] = "Finished" }, done: true);
            await Wait(after, "completed", timeout.Token);
        }
        finally { directory.Delete(recursive: true); }
    }

    [TestMethod]
    public void PausedEditsDoNotOverwriteIndependentNestedChangesOrResurrectDeletedKeys()
    {
        var initial = JsonValues.ParseObject("""
            {"appearance":{"theme_color":"old","avatars":{"one":"before","two":"before"},"gone":null},"unchanged":true}
            """);
        var staged = JsonValues.ParseObject("""
            {"appearance":{"theme_color":"new","avatars":{"one":"before","two":"after"},"added":null},"unchanged":true}
            """);
        var current = JsonValues.ParseObject("""
            {"appearance":{"theme_color":"old","avatars":{"one":"concurrent"},"gone":null,"background_url":"asset"}}
            """);
        var expected = JsonValues.ParseObject("""
            {"appearance":{"theme_color":"new","avatars":{"one":"concurrent","two":"after"},"added":null,"background_url":"asset"}}
            """);
        var merged = LegacyTurnEdits.Rebase(current, initial, staged);
        Assert.IsTrue(JsonNode.DeepEquals(expected, merged));
        Assert.IsTrue(JsonNode.DeepEquals(merged, LegacyTurnEdits.Rebase(merged, initial, staged)));
        merged["appearance"]!["avatars"]!["one"] = "detached";
        Assert.AreEqual("concurrent", current["appearance"]!["avatars"]!.GetString("one"));
        Assert.AreEqual("before", staged["appearance"]!["avatars"]!.GetString("one"));
    }

    [TestMethod]
    public void StalePlanCannotReplaceAnUnfinishedTurnOrAttachItsFailure()
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var model = new ModelClient(new HostPort(_ => { }), () => new("fixture", "Fixture", "openai", ProviderEndpoint.Parse("http://fixture.invalid")!, "", "fixture"));
            using var session = TestAgentSession.Open("preset", Path.Combine(directory.FullName, "session.sqlite"), model, _ => { });
            InteractiveRun Plan(string text) => InteractiveRun.Create(session, text, text, "user", new(), false, true, null);
            var first = Plan("first");
            var second = Plan("second");
            first.Begin();
            first.Begin();
            Assert.ThrowsExactly<InvalidOperationException>(second.Begin);
            second.RecordFailure(new IOException("late failure"));
            var pending = InteractiveRun.Read(session)!;
            Assert.AreEqual(first.Id, pending.Id);
            Assert.IsNull(pending.Plan["failure"]);
            first.Complete();
            first.RecordFailure(new IOException("after completion"));
            Assert.IsNull(InteractiveRun.Read(session));
        }
        finally { directory.Delete(true); }
    }

    [TestMethod]
    public void LegacyAbandonedStageIsIsolatedWithoutDiscardingTheOriginalEdit()
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var path = Path.Combine(directory.FullName, "session.sqlite");
            const string stages = InteractiveRun.Pending + "/stage/";
            const string archived = AgentRun.Prefix + "legacy-stages/";
            const string edit = """{"staged":{"name":"unsaved"}}""";
            using (var db = new MemoryDb(path))
            {
                db.WriteInternal((InteractiveRun.Pending, """{"id":"active"}"""),
                    (stages + "active", "{}"), (stages + "abandoned", edit), ("_inbox/accepted", "1"));
            }
            var model = new ModelClient(new HostPort(_ => { }), () => new("fixture", "Fixture", "openai", ProviderEndpoint.Parse("http://fixture.invalid")!, "", "fixture"));
            for (var i = 0; i < 2; i++)
            {
                using var session = TestAgentSession.Open("preset", path, model, _ => { });
                Assert.IsNull(session.Db.Get(stages + "abandoned"));
                Assert.AreEqual(edit, session.Db.Get(archived + "abandoned"));
                Assert.AreEqual("{}", session.Db.Get(stages + "active"));
                Assert.AreEqual("1", session.Db.Get("_inbox/accepted"));
            }
            using var original = new MemoryDb(path);
            original.WriteInternal((InteractiveRun.Pending, "invalid"));
            InteractiveRun.ArchiveAbandonedStages(original);
            Assert.AreEqual("{}", original.Get(stages + "active"));
            original.WriteInternal((InteractiveRun.Pending, null));
            InteractiveRun.ArchiveAbandonedStages(original);
            Assert.IsNull(original.Get(stages + "active"));
            Assert.AreEqual("{}", original.Get(archived + "active"));
        }
        finally { directory.Delete(true); }
    }

    [TestMethod]
    public void ForkKeepsReceiptsAndPausedStateWithoutReactivatingParentWorkers()
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var root = directory.FullName;
            using var db = new MemoryDb(Path.Combine(root, "parent.sqlite"));
            const string prefix = AgentRun.Prefix;
            var pending = InteractiveRun.Pending;
            db.WriteInternal((pending, """{"id":"turn"}"""), (pending + "/stage/turn", "{}"),
                (pending + "/stage/other", "{}"), (prefix + "active", "parent"), (prefix + "session", "original"),
                (prefix + "subscriptions/tool", "{}"), (prefix + "watches/one", "1"),
                (prefix + "children/done", """{"content":"done"}"""), (prefix + "children/wait", "{}"),
                (prefix + "runs/parent", """{"status":"running"}"""), (prefix + "calls/partial", """{"status":"running"}"""),
                (prefix + "calls/done", """{"status":"completed"}"""), (prefix + "measurements/one", "{}"),
                ("_inbox/done", "1"), (ProviderPlans.OpenCodeSessionKey, "external"));
            foreach (var paused in new[] { false, true })
            {
                var version = Path.Combine(root, "versions", paused ? "aaaaaaaaaaaa" : "bbbbbbbbbbbb", "chat.sqlite");
                Directory.CreateDirectory(Path.GetDirectoryName(version)!);
                ConversationStorage.Capture(db, version, paused: paused);
                var restored = Path.Combine(root, paused + ".sqlite");
                ConversationVersions.Restore(version, restored);
                using var child = new MemoryDb(restored);
                foreach (var key in new[] { "active", "session", "subscriptions/tool", "watches/one", "children/wait" })
                    Assert.IsNull(child.Get(prefix + key));
                Assert.IsNull(child.Get(ProviderPlans.OpenCodeSessionKey));
                Assert.AreEqual(paused, child.Get(pending) != null);
                Assert.AreEqual(paused, child.Get(pending + "/stage/turn") != null);
                Assert.IsNull(child.Get(pending + "/stage/other"));
                Assert.AreEqual("1", child.Get("_inbox/done"));
                Assert.AreEqual("{}", child.Get(prefix + "measurements/one"));
                Assert.IsNotNull(child.Get(prefix + "children/done"));
                Assert.AreEqual("interrupted", JsonValues.ParseObject(child.Get(prefix + "calls/partial")!).GetString("status"));
                Assert.AreEqual("completed", JsonValues.ParseObject(child.Get(prefix + "calls/done")!).GetString("status"));
                child.WriteInternal((prefix + "runs/new", "{}"));
                Assert.IsNull(db.Get(prefix + "runs/new"));
                db.WriteInternal((prefix + "children/wait", """{"content":"late"}"""));
                Assert.IsNull(child.Get(prefix + "children/wait"));
                db.WriteInternal((prefix + "children/wait", "{}"));
            }
            var compact = Path.Combine(root, "compact.sqlite");
            db.SnapshotSession(compact);
            using var scratch = MemoryDb.ReadOnly(compact);
            Assert.IsNull(scratch.Get(prefix + "calls/done"));
        }
        finally { directory.Delete(true); }
    }

    [TestMethod]
    [DataRow("openai", """{"choices":[{"finish_reason":"length"}]}""")]
    [DataRow("ollama", """{"done_reason":"length"}""")]
    [DataRow("gemini", """{"candidates":[{"finishReason":"MAX_TOKENS"}]}""")]
    [DataRow("anthropic", """{"delta":{"stop_reason":"max_tokens"}}""")]
    public void TruncatedRepliesNeverCommitPartialText(string protocol, string frame)
    {
        var stream = new ChatCompletionStream(protocol, (_, _) => { }, null);
        var error = Assert.Throws<IOException>(() => stream.Read(JsonValues.ParseObject(frame)));
        StringAssert.Contains(error.Message, "finish_reason=");
        Assert.IsNotNull(stream.FinishReason);
        StringAssert.Contains(error.Message, "finish_reason=" + stream.FinishReason);
    }

    [TestMethod]
    [DataRow("openai", """{"choices":[{"finish_reason":"stop"}]}""", "stop")]
    [DataRow("openai", """{"choices":[{"finish_reason":"arbitrary provider text"}]}""", "other")]
    [DataRow("anthropic", """{"delta":{"stop_reason":"end_turn"}}""", "end_turn")]
    [DataRow("gemini", """{"candidates":[{"finishReason":"STOP"}]}""", "STOP")]
    [DataRow("ollama", """{"done_reason":"stop"}""", "stop")]
    public void TerminalReasonSurvivesTrailingUsageWithoutEnteringModelHistory(string protocol, string frame, string expected)
    {
        var stream = new ChatCompletionStream(protocol, (_, _) => { }, null);
        stream.Read(JsonValues.ParseObject(frame));
        stream.Read(new() { ["usage"] = new JsonObject() });
        Assert.IsFalse(stream.Finish().ContainsKey("finish_reason"));
        var metrics = new ModelRequestMetrics(new Provider("fixture", "Fixture", protocol, ProviderEndpoint.Parse("https://fixture.invalid")!, "", "demo"), 1);
        metrics.EndRequest(stream.FinishReason);
        Assert.AreEqual(expected, metrics.Describe("completed").GetString("finish_reason"));
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void ResponsesRetainsTheSpecificIncompleteReason(bool checkpoint)
    {
        var checkpointFailure = new IOException("Checkpoint was incomplete.");
        var stream = new ResponsesProtocol((_, _) => { }, checkpoint ? () => checkpointFailure : null);
        stream.Read(JsonValues.ParseObject(
            """{"type":"response.output_item.done","item":{"type":"function_call","call_id":"partial","name":"fixture","arguments":"{","status":"incomplete"}}"""));
        var error = Assert.ThrowsExactly<IOException>(() => stream.Read(JsonValues.ParseObject(
            """{"type":"response.incomplete","response":{"incomplete_details":{"reason":"max_output_tokens"}}}""")));
        if (checkpoint) Assert.AreSame(checkpointFailure, error);
        else StringAssert.Contains(error.Message, "max_output_tokens");
        Assert.AreEqual("max_output_tokens", stream.FinishReason);
    }

    private static void Configure(Engine engine) => engine.Dispatch(new()
    {
        ["op"] = "configure",
        ["provider"] = new JsonObject { ["url"] = WebUrl.Parse("http://fixture.invalid/v1")!.ToJson(), ["protocol"] = "openai", ["model"] = "fixture" }
    });

    private static void Reply(Engine engine, JsonObject request, JsonObject delta, bool done)
    {
        var frame = new JsonObject { ["choices"] = new JsonArray(new JsonObject { ["delta"] = delta }) };
        engine.Dispatch(new() { ["op"] = "io_reply", ["id"] = request.GetString("id"),
            ["data"] = "data: " + frame.ToJsonString() + "\n\n", ["done"] = done });
    }

    private static async Task<JsonObject> Wait(Engine engine, string kind, CancellationToken token)
    {
        while (true)
        {
            var item = engine.Poll().OfType<JsonObject>().FirstOrDefault(item => item.GetString("kind") == kind);
            if (item is not null) return item;
            await Task.Delay(5, token);
        }
    }
}
