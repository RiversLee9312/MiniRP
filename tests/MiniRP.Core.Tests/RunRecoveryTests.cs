using System.Text.Json.Nodes;

namespace MiniRP.Core.Tests;

[TestClass]
public sealed partial class RunRecoveryTests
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
