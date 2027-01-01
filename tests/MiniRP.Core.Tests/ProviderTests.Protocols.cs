using System.Text;
using System.Text.Json.Nodes;
using MiniRP.Desktop;
using MiniRP.Core;

namespace MiniRP.Core.Tests;

public sealed partial class ProviderTests
{
    [TestMethod]
    public void KimiCodeReplaysTheReasoningReturnedWithToolCalls()
    {
        var provider = new Provider("fixture", "Kimi Code", "openai", ProviderEndpoint.Parse("https://api.kimi.com/coding/v1")!, "fixture-key", "k3.1-pro");
        var model = new ModelClient(new HostPort(_ => { }), () => provider);
        var messages = JsonNode.Parse("""
            [{"role":"assistant","reasoning_content":"Need the fixture.","tool_calls":[{"id":"call","function":{"name":"get","arguments":"{}"}}]},
             {"role":"tool","tool_call_id":"call","content":"fixture result"}]
            """)!.AsArray();
        var request = model.Request(provider, messages, null);
        var body = JsonValues.ParseObject(request.GetString("body"));
        Assert.AreEqual("Need the fixture.", body.GetArray("messages")[0].GetString("reasoning_content"));
        Assert.AreEqual("Bearer fixture-key", request.GetObject("headers").GetString("Authorization"));
        Assert.IsFalse(body.ContainsKey("thinking"));
    }

    [TestMethod]
    public async Task ArkPlanOffersItsDocumentedAliasOnMissingCatalogButSurfacesAuthErrors()
    {
        const string url = "https://ark.cn-beijing.volces.com/api/plan/v3";
        var provider = new Provider("fixture", "Fixture", "openai", ProviderEndpoint.Parse(url)!, "fixture-key", "");
        var status = 404;
        HostPort? port = null;
        port = new(request =>
        {
            if (request.GetString("kind") != "http_request") return;
            Assert.AreEqual(url + "/models", SkillUrlValue.Read(request["url"], "web"));
            port!.Reply(new() { ["id"] = request.GetString("id"), ["status"] = status, ["done"] = true });
        });
        var model = new ModelClient(port, () => provider);
        Assert.AreEqual("ark-code-latest", (await model.Models(provider, default)).Single().GetString("id"));
        status = 401;
        var error = await Assert.ThrowsExactlyAsync<HostPort.HttpError>(() => model.Models(provider, default));
        Assert.AreEqual(401, error.Status);
    }

    [TestMethod]
    public async Task Utf8SurvivesEveryPossibleByteBoundary()
    {
        var expected = "中文🙂é مرحبا";
        var model = Fixture("openai", (_, _) => Event(new JsonObject
        {
            ["choices"] = new JsonArray(new JsonObject { ["delta"] = new JsonObject { ["content"] = expected } })
        }), splitBytes: true);
        using var session = TestAgentSession.Open("model-help", ":memory:", model, _ => { });
        var result = await session.Run("Provider fixture", "test", CancellationToken.None);
        Assert.AreEqual(expected, result.GetString("content"));
    }

    [TestMethod]
    public async Task AnthropicThinkingSignatureIsReplayedBeforeToolResults()
    {
        var model = Fixture("anthropic", (request, round) =>
        {
            if (round == 0)
            {
                return Event(JsonValues.ParseObject("""{"type":"content_block_start","index":0,"content_block":{"type":"thinking","thinking":"","signature":""}}""")) +
                    Event(JsonValues.ParseObject("""{"type":"content_block_delta","index":0,"delta":{"type":"thinking_delta","thinking":"A thought"}}""")) +
                    Event(JsonValues.ParseObject("""{"type":"content_block_delta","index":0,"delta":{"type":"signature_delta","signature":"opaque-signature"}}"""));
            }
            var body = JsonValues.ParseObject(request.GetString("body"));
            Assert.AreEqual("opaque-signature", body.GetArray("messages")[1].GetArray("content")[0].GetString("signature"));
            return Event(JsonValues.ParseObject("""{"type":"content_block_delta","index":0,"delta":{"type":"text_delta","text":"done"}}"""));
        });
        using var session = TestAgentSession.Open("chat", ":memory:", model, _ => { });
        await session.Run("Provider fixture", "test", CancellationToken.None);
        var next = await session.Run("Provider fixture", "continue", CancellationToken.None);
        Assert.AreEqual("done", next.GetString("content"));
    }

    [TestMethod]
    public async Task GeminiThoughtSignaturesSurviveStatelessReplay()
    {
        var model = Fixture("gemini", (request, round) =>
        {
            if (round > 0)
            {
                var contents = JsonValues.ParseObject(request.GetString("body")).GetArray("contents");
                Assert.AreEqual("gemini-signature", contents[1].GetArray("parts")[0].GetString("thoughtSignature"));
            }
            return Event(JsonValues.ParseObject("""{"candidates":[{"content":{"parts":[{"text":"answer","thoughtSignature":"gemini-signature"}]}}]}"""));
        });
        using var session = TestAgentSession.Open("chat", ":memory:", model, _ => { });
        await session.Run("Provider fixture", "test", CancellationToken.None);
        await session.Run("Provider fixture", "continue", CancellationToken.None);
    }

    [TestMethod]
    public async Task GeminiRepliesToParallelCallsTogetherWithTheOriginalIds()
    {
        var model = Fixture("gemini", (request, round) =>
        {
            if (round == 0)
                return Event(JsonValues.ParseObject("""
                    {"candidates":[{"content":{"parts":[
                      {"functionCall":{"id":"first","name":"db_list","args":{}},"thoughtSignature":"signature"},
                      {"functionCall":{"id":"second","name":"db_list","args":{}}}
                    ]}}]}
                    """));
            var contents = JsonValues.ParseObject(request.GetString("body")).GetArray("contents");
            Assert.AreEqual("signature", contents[1].GetArray("parts")[0].GetString("thoughtSignature"));
            var results = contents[^1].GetArray("parts");
            CollectionAssert.AreEqual(new[] { "first", "second" }, results.Select(result => result.GetObject("functionResponse").GetString("id")).ToArray());
            return Event(JsonValues.ParseObject("""{"candidates":[{"content":{"parts":[{"text":"Done."}]}}]}"""));
        });
        using var session = TestAgentSession.Open("chat", ":memory:", model, _ => { });
        Assert.AreEqual("Done.", (await session.Run("Provider fixture", "test", CancellationToken.None)).GetString("content"));
    }

    [TestMethod]
    public async Task OllamaReplaysObjectArgumentsThinkingAndNamedToolResults()
    {
        var model = Fixture("ollama", (request, round) =>
        {
            Assert.EndsWith("/api/chat", SkillUrlValue.Read(request["url"], "web"));
            if (round == 0)
                return """
                    {"message":{"thinking":"Inspect memory.","tool_calls":[{"function":{"name":"db_list","arguments":{}}}]},"done":false}
                    {"message":{"tool_calls":[{"function":{"name":"db_read","arguments":{"key":"fixture"}}}]},"done":false}
                    {"done":true}
                    """;
            var messages = JsonValues.ParseObject(request.GetString("body")).GetArray("messages");
            var assistant = messages.Single(message => message.GetString("role") == "assistant");
            Assert.AreEqual("Inspect memory.", assistant.GetString("thinking"));
            var calls = assistant.GetArray("tool_calls");
            Assert.HasCount(2, calls);
            var function = calls[1].GetObject("function");
            Assert.AreEqual(1, function.GetInt32("index", -1));
            Assert.AreEqual("fixture", function.GetObject("arguments").GetString("key"));
            CollectionAssert.AreEqual(new[] { "db_list", "db_read" }, messages.Where(message => message.GetString("role") == "tool")
                .Select(message => message.GetString("tool_name")).ToArray());
            return """{"message":{"content":"Done."},"done":true}""";
        });
        using var session = TestAgentSession.Open("chat", ":memory:", model, _ => { });
        Assert.AreEqual("Done.", (await session.Run("Provider fixture", "test", CancellationToken.None)).GetString("content"));
    }

    [TestMethod]
    [DataRow(null)]
    [DataRow("""{"type":"function_call","id":"f1","call_id":"call-1","name":"db_list","arguments":"{}","status":"completed"}""")]
    [DataRow("""{"type":"function_call","call_id":"call-1","name":"db_list","arguments":"{}"}""")]
    public async Task ResponsesRetainsEncryptedReasoningAndFunctionCallIds(string? correction)
    {
        var model = Fixture("responses", (request, round) =>
        {
            Assert.EndsWith("/responses", SkillUrlValue.Read(request["url"], "web"));
            if (round > 0)
            {
                var input = JsonValues.ParseObject(request.GetString("body")).GetArray("input");
                Assert.IsTrue(input.Any(item => item.GetString("encrypted_content") == "encrypted-state"));
                Assert.IsTrue(input.Any(item => item.GetString("type") == "function_call_output" && item.GetString("call_id") == "call-1"));
                return Event(JsonValues.ParseObject("""{"type":"response.output_text.done","text":"done"}"""));
            }
            var initial = Event(JsonValues.ParseObject("""{"type":"response.output_item.done","output_index":0,"item":{"type":"reasoning","id":"r1","encrypted_content":"encrypted-state","summary":[]}}""")) +
                Event(JsonValues.ParseObject("""{"type":"response.output_item.added","output_index":1,"item":{"type":"function_call","id":"f1","call_id":"call-1","name":"db_list","arguments":"","status":"in_progress"}}""")) +
                Event(JsonValues.ParseObject("""{"type":"response.function_call_arguments.done","output_index":1,"item_id":"f1","arguments":"{}"}"""));
            if (correction is null)
                return initial + Event(JsonValues.ParseObject("""{"type":"response.completed","response":{"status":"completed"}}"""));
            return initial +
                Event(JsonValues.ParseObject("""{"type":"response.output_item.done","output_index":1,"item":{"type":"function_call","id":"f1","call_id":"call-1","name":"db_list","arguments":"{","status":"incomplete"}}""")) +
                Event(JsonValues.ParseObject($$$"""
                    {"type":"response.completed","response":{"status":"completed","output":[
                      {"type":"reasoning","id":"r1","encrypted_content":"encrypted-state","summary":[]},
                      {{{correction}}}
                    ]}}
                    """));
        });
        using var session = TestAgentSession.Open("chat", ":memory:", model, _ => { });
        Assert.AreEqual("done", (await session.Run("Provider fixture", "test", CancellationToken.None)).GetString("content"));
        Assert.AreEqual("call-1", session.History.Single(message => message.GetString("role") == "tool").GetString("tool_call_id"));
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task ResponsesReplaysInterruptedStreamsWithoutExecutingToolsAndRendersRefusals(bool incompleteCall)
    {
        var model = Fixture("responses", (request, round) =>
        {
            if (round == 0)
            {
                var ready = Event(JsonValues.ParseObject("""{"type":"response.output_item.done","output_index":0,"item":{"type":"function_call","call_id":"discarded","name":"db_list","arguments":"{}"}}"""));
                return incompleteCall ? ready +
                    Event(JsonValues.ParseObject("""{"type":"response.output_item.done","output_index":1,"item":{"type":"function_call","call_id":"partial","name":"db_list","arguments":"{","status":"incomplete"}}""")) +
                    Event(JsonValues.ParseObject("""{"type":"response.output_item.done","output_index":1,"item":{"type":"function_call","call_id":"partial","name":"db_list","arguments":"{}","status":"completed"}}"""))
                    : Event(JsonValues.ParseObject("""{"type":"response.created","response":{"status":"in_progress"}}""")) + ready;
            }
            Assert.AreEqual(1, round);
            var input = JsonValues.ParseObject(request.GetString("body")).GetArray("input");
            Assert.IsFalse(input.Any(item => item.GetString("type") is "function_call" or "function_call_output"));
            return Event(JsonValues.ParseObject("""{"type":"response.refusal.delta","delta":"Cannot "}""")) +
                Event(JsonValues.ParseObject("""{"type":"response.refusal.done","refusal":"Cannot comply."}""")) +
                Event(JsonValues.ParseObject("""{"type":"response.completed","response":{"status":"completed","output":[{"type":"message","content":[{"type":"refusal","refusal":"Cannot comply."}]}]}}"""));
        });
        var events = new List<JsonObject>();
        using var session = TestAgentSession.Open("chat", ":memory:", model, events.Add);
        Assert.AreEqual("Cannot comply.", (await session.Run("Provider fixture", "test", CancellationToken.None)).GetString("content"));
        Assert.IsFalse(events.Any(item => item.GetString("kind") == "tool_start"));
        Assert.IsFalse(session.History.Any(message => message.GetString("role") == "tool"));
    }

    [TestMethod]
    [DataRow("""{"type":"function_call","call_id":"partial","name":"db_list","arguments":"{}","status":"incomplete"}""")]
    [DataRow("""{"type":"function_call","call_id":"partial","name":"db_list","arguments":"{","status":"completed"}""")]
    [DataRow("""{"type":"function_call","call_id":"partial","name":"db_list","status":"completed"}""")]
    [DataRow("""{"type":"function_call","call_id":"unrelated","name":"db_list","arguments":"{}","status":"completed"}""")]
    [DataRow("null")]
    public async Task ResponsesRejectsCompletedBatchesWithUnresolvedCalls(string finalItem)
    {
        var model = Fixture("responses", (_, round) =>
        {
            Assert.AreEqual(0, round);
            const string ready = """{"type":"function_call","call_id":"ready","name":"db_list","arguments":"{}","status":"completed"}""";
            const string partial = """{"type":"function_call","call_id":"partial","name":"db_list","arguments":"{","status":"incomplete"}""";
            return Event(JsonValues.ParseObject($$"""{"type":"response.output_item.done","output_index":0,"item":{{ready}}}""")) +
                Event(JsonValues.ParseObject($$"""{"type":"response.output_item.done","output_index":1,"item":{{partial}}}""")) +
                Event(JsonValues.ParseObject($$$"""{"type":"response.completed","response":{"status":"completed","output":[{{{ready}}},{{{finalItem}}}]}}"""));
        });
        var events = new List<JsonObject>();
        using var session = TestAgentSession.Open("chat", ":memory:", model, events.Add);
        await Assert.ThrowsExactlyAsync<IOException>(() => session.Run("Provider fixture", "test", CancellationToken.None));
        Assert.IsFalse(events.Any(item => item.GetString("kind") == "tool_start"));
        Assert.IsFalse(session.History.Any(message => message.GetString("role") == "tool"));
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task ResponsesReportsIncompleteFunctionCallReasonAndUsage(bool useProviderOutputDefault)
    {
        var model = Fixture("responses", (_, round) =>
        {
            Assert.AreEqual(0, round);
            return Event(JsonValues.ParseObject("""{"type":"response.output_item.done","output_index":0,"item":{"type":"function_call","call_id":"ready","name":"db_list","arguments":"{}","status":"completed"}}""")) +
                Event(JsonValues.ParseObject("""{"type":"response.output_item.done","output_index":1,"item":{"type":"function_call","call_id":"partial","name":"db_list","arguments":"{","status":"incomplete"}}""")) +
                Event(JsonValues.ParseObject("""
                    {"type":"response.incomplete","response":{"status":"incomplete","incomplete_details":{"reason":"max_output_tokens"},
                      "usage":{"input_tokens":120,"input_tokens_details":{"cached_tokens":64},"output_tokens":20,
                        "output_tokens_details":{"reasoning_tokens":12},"total_tokens":140}}}
                    """));
        });
        model = model.Bind(model.SelectedProvider with { UseProviderOutputDefault = useProviderOutputDefault });
        var events = new List<JsonObject>();
        using var session = TestAgentSession.Open("chat", ":memory:", model, events.Add);
        var error = await Assert.ThrowsExactlyAsync<IOException>(() => session.Run("Provider fixture", "test", CancellationToken.None));
        StringAssert.Contains(error.Message, "max_output_tokens");
        var metrics = events.Single(item => item.GetString("kind") == "turn_end").GetObject("metrics");
        Assert.AreEqual("failed", metrics.GetString("outcome"));
        Assert.AreEqual("max_output_tokens", metrics.GetString("finish_reason"));
        var usage = metrics.GetObject("usage");
        Assert.AreEqual(120, usage.GetInt32("input_tokens"));
        Assert.AreEqual(64, usage.GetInt32("cached_input_tokens"));
        Assert.AreEqual(20, usage.GetInt32("output_tokens"));
        Assert.AreEqual(12, usage.GetInt32("reasoning_tokens"));
        Assert.IsFalse(events.Any(item => item.GetString("kind") == "tool_start"));
        Assert.IsFalse(session.History.Any(message => message.GetString("role") == "tool"));
    }

    [TestMethod]
    [DataRow("completed")]
    [DataRow("streamed")]
    [DataRow("json")]
    public async Task ResponsesEmitsSummaryOnceAcrossProviderFormats(string format)
    {
        const string output = """
            {"object":"response","output":[
              {"type":"reasoning","summary":[{"type":"summary_text","text":"Check the facts"}]},
              {"type":"message","content":[{"type":"output_text","text":"Done."}]}
            ]}
            """;
        var model = Fixture("responses", (_, _) =>
        {
            if (format == "json") return output;
            var completed = Event(new() { ["type"] = "response.completed", ["response"] = JsonValues.ParseObject(output) });
            return format == "completed" ? completed :
                Event(JsonValues.ParseObject("""{"type":"response.reasoning_summary_text.delta","output_index":0,"summary_index":0,"delta":"Check "}""")) +
                Event(JsonValues.ParseObject("""{"type":"response.reasoning_summary_text.done","output_index":0,"summary_index":0,"text":"Check the facts"}""")) +
                completed;
        });
        var trace = new StringBuilder();
        using var session = TestAgentSession.Open("model-help", ":memory:", model, item =>
        {
            if (item.GetString("type") == "reasoning") trace.Append(item.GetString("text"));
        });
        var response = await session.Run("Provider fixture", "test", CancellationToken.None);
        Assert.AreEqual("Check the facts", trace.ToString());
        Assert.AreEqual(trace.ToString(), response.GetString("reasoning_content"));
        Assert.AreEqual("Done.", response.GetString("content"));
    }

    private static string Event(JsonObject data) => "data: " + JsonValues.Serialize(data) + "\n\n";

    [TestMethod]
    [DataRow("openai")]
    [DataRow("responses")]
    [DataRow("anthropic")]
    [DataRow("gemini")]
    [DataRow("ollama")]
    public async Task CheckpointReadbackKeepsTheRuleAndCheckpointInTheirWireRoles(string protocol)
    {
        const string key = "notes/route";
        const string label = "Check the route before moving the crate.";
        var model = Fixture(protocol, (request, _) =>
        {
            var body = JsonValues.ParseObject(request.GetString("body"));
            var wireMessages = body.GetArray(protocol switch { "responses" => "input", "gemini" => "contents", _ => "messages" });
            var instructions = protocol switch
            {
                "anthropic" => body.GetString("system"),
                "gemini" => body.GetObject("systemInstruction").GetArray("parts")[0].GetString("text"),
                "responses" => body.GetString("instructions"),
                _ => string.Join('\n', wireMessages.Where(item => item.GetString("role") == "system")
                    .Select(item => item.GetString("content")))
            };
            Assert.HasCount(2, instructions.Split(ContextCheckpoint.ReadbackReminder, StringSplitOptions.None));
            Assert.DoesNotContain(label, instructions);
            Assert.DoesNotContain(key, instructions);
            var summary = wireMessages.Single(item => JsonValues.Serialize(item).Contains(label, StringComparison.Ordinal));
            Assert.AreEqual("user", summary.GetString("role"));
            StringAssert.Contains(JsonValues.Serialize(summary), key);
            Assert.DoesNotContain("route via blue arch", JsonValues.Serialize(body));
            return protocol switch
            {
                "responses" => Event(JsonValues.ParseObject("""{"type":"response.output_text.done","text":"Done."}""")),
                "anthropic" => Event(JsonValues.ParseObject("""{"type":"content_block_delta","index":0,"delta":{"type":"text_delta","text":"Done."}}""")),
                "gemini" => Event(JsonValues.ParseObject("""{"candidates":[{"content":{"parts":[{"text":"Done."}]}}]}""")),
                "ollama" => """{"message":{"content":"Done."},"done":true}""" + "\n",
                _ => Event(JsonValues.ParseObject("""{"choices":[{"delta":{"content":"Done."}}]}"""))
            };
        });
        using var session = TestAgentSession.Open("chat", ":memory:", model, _ => { });
        session.Db.Write(key, "Take the route via blue arch.");
        session.Restore([], "The crate needs moving.\n## Memory DB index\n" +
            JsonValues.Serialize(new JsonObject { ["key"] = key, ["when"] = label }));
        Assert.AreEqual("Done.", (await session.Run("Track state.", "Say hello.", CancellationToken.None)).GetString("content"));
    }
}
