using MiniRP.Desktop;
using System.Reflection;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace MiniRP.Core.Tests;

[TestClass]
public sealed partial class AgentRuntimeTests
{
    [TestMethod]
    public void OnlyTheAgentRuntimeCanConstructSessionsAndSendModelRequests()
    {
        const BindingFlags members = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
        Assert.IsTrue(typeof(AgentSession).GetConstructors(members).All(constructor => constructor.IsPrivate));
        Assert.IsTrue(typeof(AgentSession).GetMethod("Complete", members)!.IsPrivate);
        Assert.IsTrue(typeof(AgentSession).GetMethod("CompleteResponses", members)!.IsPrivate);
        Assert.IsNull(typeof(ModelClient).GetMethod("Complete", members));

        var core = Path.Combine(TestWorkspace.Root, "src", "MiniRP.Core");
        var allowed = new HashSet<string> { "AgentSession.Factory.cs", "AgentSession.Model.cs", "AgentSession.Responses.cs" };
        foreach (var source in Directory.EnumerateFiles(core, "*.cs"))
        {
            var name = Path.GetFileName(source);
            if (allowed.Contains(name)) continue;
            var text = File.ReadAllText(source);
            Assert.IsFalse(Regex.IsMatch(text, @"\b(?:new\s+AgentSession|ModelEvents\s*\.\s*Read)\s*\(", RegexOptions.CultureInvariant),
                $"{name} bypasses the agent session factory or model transport.");
        }
    }

    [TestMethod]
    public async Task RecordsModelUsageAndRunDurationWithoutChangingTheReplay()
    {
        var requests = new List<JsonObject>();
        var trace = new List<JsonObject>();
        var usage = """{"prompt_tokens":2400,"prompt_cache_hit_tokens":1800,"completion_tokens":42,"completion_tokens_details":{"reasoning_tokens":0}}""";
        HostPort? port = null;
        port = new(request =>
        {
            if (request.GetString("kind") != "http_request") return;
            requests.Add(JsonValues.ParseObject(request.GetString("body")));
            port!.Reply(new() { ["id"] = request.GetString("id"), ["done"] = true,
                ["data"] = "data: {\"choices\":[{\"delta\":{\"content\":\"Reply.\"}}]}\n\ndata: {\"usage\":" + usage + "}\n\n" });
        });
        var model = new ModelClient(port, () => new("fixture", "Fixture", "openai", ProviderEndpoint.Parse("http://fixture.invalid")!, "", "fixture"));
        using var session = TestAgentSession.Open("temporary", ":memory:", model, trace.Add);
        await session.Run("Follow the fixture.", "First input.", CancellationToken.None);
        await session.Run("Follow the fixture.", "Second input.", CancellationToken.None);

        var firstPrompt = requests[0].GetArray("messages");
        var nextPrompt = requests[1].GetArray("messages");
        Assert.IsTrue(firstPrompt.Zip(nextPrompt).All(pair => JsonNode.DeepEquals(pair.First, pair.Second)));
        Assert.IsTrue(JsonNode.DeepEquals(requests[0]["tools"], requests[1]["tools"]));
        var metrics = trace.Last(item => item.GetString("kind") == "turn_end").GetObject("metrics");
        var measured = metrics.GetObject("usage");
        Assert.AreEqual(2400, measured.GetInt32("input_tokens"));
        Assert.AreEqual(1800, measured.GetInt32("cached_input_tokens"));
        Assert.AreEqual(42, measured.GetInt32("output_tokens"));
        Assert.AreEqual(0, measured["reasoning_tokens"]!.GetValue<int>());
        Assert.IsNull(metrics["first_reasoning_ms"]);
        Assert.IsNotNull(metrics["first_text_ms"]);
        var records = session.Db.Query("SELECT content FROM entries WHERE key GLOB ?", AgentRun.Prefix + "runs/*");
        Assert.HasCount(2, records);
        Assert.IsTrue(records.Select(row => JsonValues.ParseObject(row["content"]))
            .All(run => run.GetInt32("model_requests") == 1 && run["elapsed_ms"] is not null));
        Assert.HasCount(2, session.Db.Query("SELECT key FROM entries WHERE key GLOB ?", AgentRun.Measurements + "*"));
    }

    [TestMethod]
    public void ModelUsagePreservesPartialProviderReportsAndUnknownCounts()
    {
        var anthropic = default(ModelUsage)
            .Observe("anthropic", JsonValues.ParseObject("""{"usage":{},"message":{"usage":{"input_tokens":100}}}"""))
            .Observe("anthropic", JsonValues.ParseObject("""{"usage":{"cache_read_input_tokens":800,"cache_creation_input_tokens":100}}"""))
            .Observe("anthropic", JsonValues.ParseObject("""{"usage":{"output_tokens":60,"output_tokens_details":{"thinking_tokens":19}}}"""));
        Assert.AreEqual(new ModelUsage(1000, 800, 100, 60, 19), anthropic);
        var gemini = default(ModelUsage)
            .Observe("gemini", JsonValues.ParseObject("""{"usageMetadata":{"promptTokenCount":900,"cachedContentTokenCount":0,"candidatesTokenCount":20}}"""))
            .Observe("gemini", JsonValues.ParseObject("""{"usageMetadata":{"thoughtsTokenCount":8}}"""));
        Assert.AreEqual(new ModelUsage(900, 0, null, 28, 8), gemini);
        var responses = default(ModelUsage).Observe("responses", JsonValues.ParseObject("""{"usage":{"input_tokens":800,"input_tokens_details":{"cached_tokens":0},"output_tokens":50,"output_tokens_details":{"reasoning_tokens":30}}}"""));
        Assert.AreEqual(new ModelUsage(800, 0, null, 50, 30), responses);
    }

    [TestMethod]
    [DataRow("temporary", false)]
    [DataRow("temporary", true)]
    [DataRow("plugin-generation", false)]
    [DataRow("plugin-generation", true)]
    public async Task LongToolRunsFinishOrHonorCancellation(string role, bool cancel)
    {
        using var scripts = new PluginScripts();
        const int steps = 64;
        var executed = 0;
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        HostPort? port = null;
        port = new(request =>
        {
            if (ExtensionTestFixtures.Script(port!, scripts, request)) return;
            if (request.GetString("kind") != "http_request") return;
            var delta = executed == steps ? new JsonObject { ["content"] = "Done." } : new JsonObject
            {
                ["tool_calls"] = new JsonArray(ExtensionTestFixtures.CodeCall("advance", new(),
                    JsonValues.ParseObject(request.GetString("body")), "step-" + executed))
            };
            var response = new JsonObject { ["choices"] = new JsonArray(new JsonObject { ["delta"] = delta }) };
            port!.Reply(new() { ["id"] = request.GetString("id"), ["data"] = "data: " + JsonValues.Serialize(response) + "\n\n",
                ["done"] = true });
        });
        var model = new ModelClient(port, () => new("fixture", "Fixture", "openai", ProviderEndpoint.Parse("http://fixture.invalid")!, "", "fixture",
            ContextWindow: 128000));
        using var session = TestAgentSession.Open(role, ":memory:", model, _ => { });
        var skill = new AgentSkill("Fixture", "Advance the task.", new JsonArray(Tools.Define("advance", "Advance the task.")),
            (_, _, _) =>
            {
                Assert.IsLessThanOrEqualTo(steps, ++executed);
                // Bound stalls per step. The test exercises 64 complete V8 calls
                // and explicit cancellation, independent of host throughput.
                if (cancel && executed == steps) cancellation.Cancel();
                else cancellation.CancelAfter(TimeSpan.FromSeconds(15));
                return Task.FromResult<JsonNode?>(JsonValue.Create("Advanced."));
            }, Required: true);
        Task<JsonObject> Run() => session.Run("Instructions.", "Run the task.", skill, cancellation.Token);
        if (cancel) await Assert.ThrowsExactlyAsync<OperationCanceledException>(Run);
        else Assert.AreEqual("Done.", (await Run()).GetString("content"));
        Assert.AreEqual(steps, executed);
    }

    [TestMethod]
    [DataRow("chat")]
    [DataRow("media-description")]
    [DataRow("env")]
    [DataRow("preset")]
    [DataRow("temporary")]
    [DataRow("model-help")]
    [DataRow("plugin-generation")]
    public async Task CancelledStreamingReplyIsAvailableToTheNextRequest(string role)
    {
        const string input = "The first request.";
        const string partial = "The displayed reply before stopping.";
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        JsonArray? nextPrompt = null;
        var requests = 0;
        HostPort? port = null;
        port = new(request =>
        {
            if (request.GetString("kind") != "http_request") return;
            var first = ++requests == 1;
            if (!first) nextPrompt = JsonValues.ParseObject(request.GetString("body")).GetArray("messages");
            var content = first ? partial : "The next reply.";
            var delta = new JsonObject { ["content"] = content };
            if (first) delta["reasoning_content"] = "Unfinished reasoning";
            var response = new JsonObject { ["choices"] = new JsonArray(new JsonObject { ["delta"] = delta }) };
            port!.Reply(new()
            {
                ["id"] = request.GetString("id"), ["data"] = "data: " + JsonValues.Serialize(response) + "\n\n",
                ["done"] = !first
            });
        });
        var model = new ModelClient(port, () => new("fixture", "Fixture", "openai", ProviderEndpoint.Parse("http://fixture.invalid")!, "", "fixture"));
        using var session = TestAgentSession.Open(role, ":memory:", model, item =>
        {
            if (item.GetString("kind") == "delta" && item.GetString("text") == partial)
                cancellation.Cancel();
        });
        await Assert.ThrowsExactlyAsync<OperationCanceledException>(() =>
            session.Run("Instructions.", input, cancellation.Token));
        var saved = AgentSession.ReadHistory(session.Db);
        CollectionAssert.AreEqual(new[] { input, partial }, saved.Select(item => item.GetString("content")).ToArray());
        Assert.IsFalse(session.HasAssistantReply, "An interrupted bootstrap reply must remain eligible for recovery.");
        Assert.IsFalse(JsonValues.Serialize(saved).Contains("Unfinished reasoning", StringComparison.Ordinal));
        await session.Run("Instructions.", "Please continue.", CancellationToken.None);
        Assert.IsNotNull(nextPrompt);
        CollectionAssert.AreEqual(new[] { input, partial, "Please continue." }, nextPrompt
            .Where(item => item.GetString("role") is "user" or "assistant").Select(item => item.GetString("content")).ToArray());
    }

    [TestMethod]
    public async Task ToolResultBudgetUsesTheRouteBoundAtTheStartOfTheTurn()
    {
        using var scripts = new PluginScripts();
        var root = ExtensionTestFixtures.NewRoot();
        var provider = new Provider("fixture", "Fixture", "openai", ProviderEndpoint.Parse("http://fixture.invalid")!, "", "first",
            ContextWindow: 12000, MaxOutput: 1024, CompactAt: 4000, BackgroundCompaction: false);
        var bodies = new List<JsonObject>();
        HostPort? port = null;
        port = new(request =>
        {
            if (ExtensionTestFixtures.Script(port!, scripts, request)) return;
            if (request.GetString("kind") != "http_request") return;
            bodies.Add(JsonValues.ParseObject(request.GetString("body")));
            var response = bodies.Count == 1
                ? FixtureCall("updateModel", "route")
                : """{"choices":[{"delta":{"content":"Done."}}]}""";
            port!.Reply(new() { ["id"] = request.GetString("id"), ["data"] = "data: " + response + "\n\n", ["done"] = true });
        });
        await using var runtime = new PluginRuntime(root, port, _ => { }, (_, _, _, _, _) => throw new NotSupportedException());
        var factory = new AgentSession.Factory(port, runtime, Path.Combine(root, "attachments"), () => "");
        using var session = factory.Open(AgentTemplate.BuiltIn("temporary"), Path.Combine(root, "session.sqlite"), () => provider, () => new(), _ => { });
        var output = new string('x', 3500);
        var skill = new AgentSkill("Fixture", "Change the configured model.", new JsonArray(Tools.Define("updateModel", "Update the route.")),
            (_, _, _) =>
            {
                provider = provider with { Model = "next", ContextWindow = 128000, CompactAt = 0 };
                return Task.FromResult<JsonNode?>(JsonValue.Create(output));
            }, Required: true);
        await session.Run("Instructions.", "Start.", skill, CancellationToken.None);
        Assert.AreEqual("first", bodies[1].GetString("model"));
        var projected = bodies[1].GetArray("messages").Single(item => item.GetString("tool_call_id") == "route").GetString("content");
        var url = AssetUrlValue.Read(JsonValues.ParseObject(projected)["assetUrl"]);
        Assert.IsTrue(AgentAssetStorage.IsUrl(url), projected);
        var asset = session.Assets!.Open(url, new());
        using var reader = new StreamReader(new AssetStream(asset, default));
        Assert.AreEqual(output, await reader.ReadToEndAsync());
    }

    private static string FixtureCall(string tool, string id) => JsonValues.Serialize(new JsonObject
    {
        ["choices"] = new JsonArray(new JsonObject { ["delta"] = new JsonObject
        {
            ["tool_calls"] = new JsonArray(ExtensionTestFixtures.CodeCall(tool, new(), id: id))
        } })
    });
}
