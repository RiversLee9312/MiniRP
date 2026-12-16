using System.Text.Json.Nodes;
using MiniRP.Desktop;
using static MiniRP.Core.Tests.ExtensionTestFixtures;

namespace MiniRP.Core.Tests;

[TestClass]
public sealed class ConversationDetailsTests
{
    private static JsonObject Metric(string id, int? input, int? output) => new()
    {
        ["id"] = id, ["model"] = "fixture", ["context_window"] = 8192, ["estimated_input_tokens"] = 72,
        ["usage"] = new JsonObject { ["input_tokens"] = input, ["output_tokens"] = output,
            ["cached_input_tokens"] = 0, ["reasoning_tokens"] = 3 },
        ["first_text_ms"] = 0, ["request_ms"] = 42
    };

    [TestMethod]
    public void ReplyBoundsAndDuplicateToolRequestsAreIndependentOfPagination()
    {
        var items = Enumerable.Range(0, 150).Select(i => new JsonObject
        {
            ["id"] = "old" + i, ["role"] = "assistant", ["_measurement"] = Metric("old" + i, 10, 2)
        }).ToList();
        items.Add(new() { ["id"] = "input", ["kind"] = "user" });
        items.Add(new() { ["id"] = "tool", ["tool"] = "lookup", ["_measurement"] = Metric("a", 100, 12) });
        items.Add(new() { ["id"] = "tool2", ["tool"] = "read", ["_measurement"] = Metric("a", 100, 12) });
        items.Add(new() { ["id"] = "b", ["content"] = "Private content", ["_measurement"] = Metric("b", null, 9) });
        items.Add(new() { ["id"] = "reply", ["kind"] = "reply_end", ["first_block"] = "input" });
        items.Add(new() { ["id"] = "future", ["role"] = "assistant", ["_measurement"] = Metric("future", 50, 7) });
        var details = new ConversationDetails();
        details.ReadTranscript(items, "reply");
        var result = details.Describe();
        Assert.AreEqual(2, result.GetInt32("requests"));
        Assert.AreEqual(2, result.GetInt32("tools"));
        Assert.AreEqual(100, result.GetInt32("input_tokens"));
        Assert.AreEqual(21, result.GetInt32("output_tokens"));
        Assert.AreEqual(0, result.GetInt32("cached_tokens", -1));
        Assert.AreEqual(6, result.GetInt32("reasoning_tokens"));
        Assert.AreEqual(84, result.GetInt32("duration_ms"));
        Assert.AreEqual(0, result.GetInt32("first_text_ms", -1));
        Assert.AreEqual(72, result.GetInt32("context_tokens"));
        Assert.IsTrue(result.GetBoolean("estimated"));
        Assert.IsTrue(result.GetBoolean("partial"));
        Assert.IsFalse(result.ToJsonString().Contains("Private content", StringComparison.Ordinal));
        Assert.Throws<ArgumentException>(() => details.ReadTranscript(items, "missing"));
        var full = new ConversationDetails();
        full.ReadTranscript(items, "");
        Assert.AreEqual(153, full.Describe().GetInt32("requests"));
    }

    [TestMethod]
    public void HistoricalJournalReadsOnlyTheMatchingRunAndNeverInfersMissingUsage()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var path = Path.Combine(root.FullName, "chat.sqlite");
            using (var db = new MemoryDb(path))
                db.WriteInternal((AgentRun.Measurements + "one/hidden", Metric("hidden", null, null).ToJsonString()),
                    (AgentRun.Measurements + "one/visible", Metric("visible", 90, 4).ToJsonString()),
                    (AgentRun.Measurements + "two/other", Metric("other", 100, 12).ToJsonString()));
            var details = new ConversationDetails();
            details.ReadTranscript([new() { ["id"] = "visible", ["content"] = "Reply" }], "visible");
            details.ReadJournal(path, true);
            var result = details.Describe();
            Assert.AreEqual(2, result.GetInt32("requests"));
            Assert.AreEqual(90, result.GetInt32("context_tokens"));
            Assert.IsFalse(result.GetBoolean("estimated"));
            Assert.AreEqual(4, result.GetInt32("output_tokens"));
            Assert.IsTrue(result.GetBoolean("partial"));
            Assert.IsNull(new ConversationDetails().Describe()["input_tokens"]);
        }
        finally { root.Delete(true); }
    }

    [TestMethod]
    public void UsageSpansMultipleJournalPagesWithoutCountingTranscriptCopiesTwice()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var path = Path.Combine(root.FullName, "chat.sqlite");
            using (var db = new MemoryDb(path))
                db.WriteInternal(Enumerable.Range(0, 515).Select(i =>
                    (AgentRun.Measurements + "r" + i + "/" + i, (string?)Metric(i.ToString(), i, 7).ToJsonString())).ToArray());
            var details = new ConversationDetails();
            details.ReadTranscript([new() { ["id"] = "1", ["_measurement"] = Metric("1", 1, 7) }], "");
            details.ReadJournal(path, false);
            var result = details.Describe();
            Assert.AreEqual(515, result.GetInt32("requests"));
            Assert.AreEqual(514, result.GetInt32("context_tokens"));
            Assert.AreEqual(515 * 7, result.GetInt32("output_tokens"));
            var card = new ConversationDetails();
            card.ReadTranscript([new() { ["id"] = "card", ["_request_block"] = "257" }], "card");
            card.ReadJournal(path, true);
            Assert.AreEqual(257, card.Describe().GetInt32("context_tokens"));
        }
        finally { root.Delete(true); }
    }

    [TestMethod]
    public async Task TemporaryHelpDetailsDoNotCrossSessionsOrSurviveClosing()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            using var scripts = new PluginScripts();
            await using var engine = new Engine(root.FullName);
            Configure(engine);
            var session = WorkspaceIds.New();
            engine.Dispatch(new() { ["op"] = "model_help_send", ["session"] = session,
                ["turn"] = WorkspaceIds.New(), ["text"] = "What is a context window?" });
            var request = await NextModel(engine, scripts);
            Reply(engine, request, "The token budget for one request.");
            await Until(engine, "model_help_done", scripts);
            async Task<JsonObject> Read(string id)
            {
                engine.Dispatch(new() { ["op"] = "conversation_details", ["agent"] = "model-help",
                    ["run"] = id, ["request"] = "details" });
                return await Until(engine, "conversation_details", scripts);
            }
            var details = await Read(session);
            Assert.AreEqual(2, details.GetInt32("messages"));
            Assert.AreEqual(1, details.GetInt32("requests"));
            Assert.IsTrue(details.GetBoolean("estimated"));
            Assert.IsNull(details["input_tokens"]);
            Assert.AreEqual(0, (await Read(WorkspaceIds.New())).GetInt32("requests", -1));
            engine.Dispatch(new() { ["op"] = "model_help_close", ["session"] = session });
            Assert.AreEqual(0, (await Read(session)).GetInt32("requests", -1));
        }
        finally { root.Delete(true); }
    }

    [TestMethod]
    public async Task RealReplyAndConversationQueriesRespectRoomScope()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            using var scripts = new PluginScripts();
            await using var engine = new Engine(root.FullName);
            Configure(engine);
            var preset = engine.Workspace.PresetId;
            engine.Dispatch(new() { ["op"] = "select_chat", ["preset"] = preset });
            var room = (await Until(engine, "loaded", scripts)).GetObject("chat").GetString("id");
            engine.Dispatch(new() { ["op"] = "message", ["chat"] = room, ["text"] = "Private input" });
            var request = await NextModel(engine, scripts);
            engine.Dispatch(new() { ["op"] = "io_reply", ["id"] = request.GetString("id"), ["done"] = true,
                ["data"] = "data: " + """{"choices":[{"delta":{"content":"Answer"}}],"usage":{"prompt_tokens":234,"completion_tokens":7}}""" + "\n\n" });
            var reply = await Until(engine, "reply_end", scripts);
            async Task<JsonObject> Read(string id, string block)
            {
                engine.Dispatch(new() { ["op"] = "conversation_details", ["preset"] = preset, ["room"] = id,
                    ["agent"] = "chat", ["block"] = block, ["request"] = "details" });
                return await Until(engine, "conversation_details", scripts);
            }
            foreach (var block in new[] { "", reply.GetString("id") })
            {
                var result = await Read(room, block);
                Assert.AreEqual(1, result.GetInt32("requests"), result.ToJsonString());
                Assert.AreEqual(234, result.GetInt32("input_tokens"));
                Assert.AreEqual(7, result.GetInt32("output_tokens"));
                Assert.AreEqual(128000, result.GetInt32("context_window"));
                Assert.AreEqual("fixture", result.GetString("model"));
            }
            Assert.AreEqual("unavailable", (await Read(WorkspaceIds.New(), "")).GetString("error"));
        }
        finally { root.Delete(true); }
    }
}
