using System.Text;
using System.Text.Json.Nodes;
using MiniRP.Desktop;
using MiniRP.Core;

namespace MiniRP.Core.Tests;

public sealed partial class ProviderTests
{
    [TestMethod]
    [DataRow(200, 0)]
    [DataRow(404, 1)]
    [DataRow(405, 1)]
    [DataRow(501, 1)]
    public async Task PlansWithKnownModelsOnlyFallBackIfListingIsUnsupported(int status, int expected)
    {
        var provider = new Provider("fixture", "Fixture", "openai", ProviderEndpoint.Parse("https://api.kimi.com/coding/v1")!, "fixture-key", "");
        HostPort? port = null;
        port = new(request =>
        {
            if (request.GetString("kind") != "http_request") return;
            port!.Reply(new() { ["id"] = request.GetString("id"), ["done"] = true, ["status"] = status,
                ["data"] = """{"data":[]}""" });
        });
        var models = await new ModelClient(port, () => provider).Models(provider, default);
        Assert.HasCount(expected, models);
        if (expected > 0) Assert.AreEqual("kimi-for-coding", models[0].GetString("id"));
    }

    [TestMethod]
    public async Task OllamaUsesTagsAndKeepsVersionedModelIds()
    {
        var provider = new Provider("fixture", "Fixture", "ollama", ProviderEndpoint.Parse("https://fixture.invalid")!, "fixture-key", "");
        var client = Fixture("ollama", (request, _) =>
        {
            Assert.AreEqual("https://fixture.invalid/api/tags", SkillUrlValue.Read(request["url"], "web"));
            Assert.AreEqual("Bearer fixture-key", request.GetObject("headers").GetString("Authorization"));
            return """{"models":[{"model":"family/model:cloud","name":"fallback"},{"name":"other:latest"}]}""";
        });
        CollectionAssert.AreEqual(new[] { "family/model:cloud", "other:latest" },
            (await client.Models(provider, default)).Select(item => item.GetString("id")).ToArray());
    }

    [TestMethod]
    [DataRow("openai", "https://api.deepseek.com", "max", "reasoning_effort", "max")]
    [DataRow("openai", "https://fixture.invalid/v1", "fixture-deliberate", "reasoning_effort", "fixture-deliberate")]
    [DataRow("openai", "https://openrouter.ai/api/v1", "low", "reasoning.effort", "low")]
    [DataRow("responses", "https://fixture.invalid/v1", "none", "reasoning.effort", "none")]
    [DataRow("anthropic", "https://fixture.invalid/v1", "medium", "output_config.effort", "medium")]
    [DataRow("gemini", "https://fixture.invalid/v1beta", "low", "generationConfig.thinkingConfig.thinkingLevel", "LOW")]
    [DataRow("ollama", "https://fixture.invalid", "high", "think", "high")]
    public void ModelEffortUsesTheProtocolField(string protocol, string url, string effort, string field, string expected)
    {
        var provider = new Provider("fixture", "Fixture", protocol, ProviderEndpoint.Parse(url)!, "", "fixture", ReasoningEffort: effort);
        var model = new ModelClient(new HostPort(_ => { }), () => provider);
        var body = JsonValues.ParseObject(model.Request(provider, new(), null).GetString("body"));
        Assert.AreEqual(expected, field.Split('.').Aggregate((JsonNode?)body, (node, key) => node?[key])?.GetValue<string>());
        if (url.Contains("deepseek")) Assert.AreEqual("enabled", body["thinking"].GetString("type"));

        var defaultBody = JsonValues.ParseObject(model.Request(provider with { ReasoningEffort = "" }, new(), null).GetString("body"));
        Assert.AreEqual(protocol == "ollama" ? "false" : null,
            field.Split('.').Aggregate((JsonNode?)defaultBody, (node, key) => node?[key])?.ToString());
    }

    [TestMethod]
    public async Task OllamaModelDetailsReturnOnlyAdvertisedEffortValues()
    {
        var model = Fixture("ollama", (request, _) =>
        {
            Assert.EndsWith("/api/show", SkillUrlValue.Read(request["url"], "web"));
            Assert.AreEqual("POST", request.GetString("method"));
            Assert.AreEqual("fixture", JsonValues.ParseObject(request.GetString("body")).GetString("model"));
            return """{"thinking":{"values":["low","high"],"default":"low"}}""";
        });
        var provider = new Provider("fixture", "Fixture", "ollama", ProviderEndpoint.Parse("http://fixture.invalid")!, "", "fixture");
        var levels = (await model.EffortLevels(provider, CancellationToken.None))!;
        CollectionAssert.AreEqual(new[] { "low", "high" }, levels.Select(level => level!.GetValue<string>()).ToArray());
    }

    [TestMethod]
    [DataRow("openai", "https://fixture.invalid/v1", """{"capabilities":{"reasoning":{"supported":true,"effort":[" low ","high","high","default",3]}}}""", "low/high")]
    [DataRow("responses", "https://fixture.invalid/v1", """{"api":{"responses":{"capabilities":{"reasoning":{"effort":["xhigh"]}}}},"capabilities":{"reasoning":{"effort":["low"]}}}""", "xhigh")]
    [DataRow("anthropic", "https://api.anthropic.com/v1", """{"capabilities":{"effort":{"supported":true,"high":{"supported":true},"max":{"supported":false},"adaptive":{"supported":false}}}}""", "high")]
    [DataRow("openai", "https://openrouter.ai/api/v1", """{"reasoning":{"supported_efforts":["none","high","minimal"],"mandatory":true}}""", "high/minimal")]
    [DataRow("openai", "https://openrouter.ai/api/v1", """{"reasoning":{"supported_efforts":null,"mandatory":true}}""", "minimal/low/medium/high/xhigh/max")]
    [DataRow("openai", "https://fixture.invalid/v1", """{"reasoning_options":[{"type":"toggle"},{"type":"effort","values":["fixture-deliberate","fixture-deep"]}]}""", "fixture-deliberate/fixture-deep")]
    [DataRow("openai", "https://fixture.invalid/v1", """{"reasoning_options":[{"type":"toggle"},{"type":"budget_tokens","max":4096}]}""", null)]
    [DataRow("openai", "https://fixture.invalid/v1", """{"capabilities":{"reasoning":{"supported":false}}}""", "")]
    public async Task ModelCatalogNormalizesDeclaredEffortWithoutInventingTiers(string protocol, string url, string metadata, string? expected)
    {
        var provider = new Provider("fixture", "Fixture", protocol, ProviderEndpoint.Parse(url)!, "", "fixture");
        var entry = JsonValues.ParseObject(metadata);
        entry["id"] = "fixture";
        var model = Fixture(protocol, (_, _) => new JsonArray(entry.DeepClone()).ToJsonString());
        var choice = (await model.Models(provider, default)).Single();
        Assert.AreEqual(expected, choice?["effort_levels"] is JsonArray levels ? string.Join('/', levels.Select(level => level!.GetValue<string>())) : null);
    }

    [TestMethod]
    [DataRow("gemini", "https://generativelanguage.googleapis.com/v1beta", "gemini-3-flash-preview", "minimal/low/medium/high")]
    [DataRow("openai", "https://api.deepseek.com", "deepseek-flash", "none/low/high/max")]
    [DataRow("responses", "https://api.openai.com/v1", "gpt-5.4", "none/low/medium/high/xhigh")]
    [DataRow("openai", "https://api.groq.com/openai/v1", "openai/gpt-oss-120b", "low/medium/high")]
    [DataRow("responses", "https://fixture.invalid/v1", "gpt-5.4", "")]
    public async Task CatalogFallbacksOnlyApplyToTheDocumentedProviderAndModel(string protocol, string url, string id, string expected)
    {
        var provider = new Provider("fixture", "Fixture", protocol, ProviderEndpoint.Parse(url)!, "", id);
        var model = Fixture(protocol, (_, _) => new JsonArray(new JsonObject { ["id"] = id }).ToJsonString());
        Assert.AreEqual(expected, string.Join('/', (await model.Models(provider, default)).Single()
            .GetArray("effort_levels").Select(level => level!.GetValue<string>())));
    }

    [TestMethod]
    public async Task ManualChoiceReadsDetailsThroughTheConfiguredProtocolAndEscapesItsId()
    {
        var provider = new Provider("fixture", "Fixture", "responses", ProviderEndpoint.Parse("https://fixture.invalid/v1?workspace=test")!, "fixture-key", "vendor/model");
        var client = Fixture(provider.Protocol, (request, _) =>
        {
            Assert.AreEqual("https://fixture.invalid/v1/models/vendor%2Fmodel?workspace=test", SkillUrlValue.Read(request["url"], "web"));
            Assert.AreEqual("GET", request.GetString("method"));
            Assert.AreEqual("Bearer fixture-key", request.GetObject("headers").GetString("Authorization"));
            return """{"capabilities":{"reasoning":{"effort":["low","max"]}}}""";
        });
        Assert.AreEqual("max", (await client.EffortLevels(provider, default))?[1]?.GetValue<string>());
        var generation = client.Request(provider with { ReasoningEffort = "low" }, new(), null);
        Assert.AreEqual("https://fixture.invalid/v1/responses?workspace=test", SkillUrlValue.Read(generation["url"], "web"));
        Assert.AreEqual("low", JsonValues.ParseObject(generation.GetString("body")).GetObject("reasoning").GetString("effort"));
    }

    [TestMethod]
    public void GeminiStreamingUsesTheQueryStringAndPreservesProviderParameters()
    {
        var provider = new Provider("fixture", "Fixture", "gemini", ProviderEndpoint.Parse("https://fixture.invalid/v1beta/?alt=json&tenant=qa%2Btest")!, "", "gemini-fixture");
        var client = new ModelClient(new HostPort(_ => { }), () => provider);
        var request = client.Request(provider, new(), null);
        Assert.AreEqual("https://fixture.invalid/v1beta/models/gemini-fixture:streamGenerateContent?tenant=qa%2Btest&alt=sse", SkillUrlValue.Read(request["url"], "web"));
    }

    [TestMethod]
    public async Task SparseOpenCodeGoChoiceUsesItsPublicEffortCatalog()
    {
        var provider = new Provider("fixture", "Fixture", "responses", ProviderEndpoint.Parse("https://opencode.ai/zen/go/v1")!, "fixture-key", "deepseek-v4.1-flash");
        var client = Fixture(provider.Protocol, (request, _) =>
        {
            Assert.AreEqual("https://opencode.ai/inference/go/v1/models", SkillUrlValue.Read(request["url"], "web"));
            Assert.IsFalse(request.GetObject("headers").ContainsKey("Authorization"));
            return """{"data":[{"id":"deepseek-v4.1-flash","name":"DeepSeek V4.1 Flash 1017","type":"chat","capabilities":{"reasoning":{"supported":true,"effort":["low","high","max"]}}}]}""";
        });
        CollectionAssert.AreEqual(new[] { "low", "high", "max" }, (await client.EffortLevels(provider, default))!
            .Select(level => level!.GetValue<string>()).ToArray());
    }

    [TestMethod]
    [DataRow("openai", "gpt-6-astra", "/chat/completions")]
    [DataRow("responses", "responses", "/responses")]
    [DataRow("anthropic", "claude", "/messages")]
    public async Task CommandCodeSelectsModelsForTheConfiguredProtocol(string protocol, string id, string suffix)
    {
        const string url = "https://api.commandcode.ai/provider/v1";
        var provider = new Provider("fixture", "Fixture", protocol, ProviderEndpoint.Parse(url)!, "fixture-key", id);
        var model = Fixture(protocol, (request, _) =>
        {
            Assert.AreEqual(url + "/models", SkillUrlValue.Read(request["url"], "web"));
            Assert.AreEqual("Bearer fixture-key", request.GetObject("headers").GetString("Authorization"));
            return """
                {"data":[{"id":"gpt-6-astra","supported_endpoints":["/chat/completions"]},
                {"id":"responses","supported_endpoints":["/v1/responses"]},
                {"id":"claude","supported_endpoints":["/messages"]},
                {"id":"decision","supported_endpoints":["/systemone"]}]}
                """;
        });
        Assert.AreEqual(id, (await model.Models(provider, default)).Single().GetString("id"));
        var request = model.Request(provider, new(), null);
        Assert.AreEqual(url + suffix, SkillUrlValue.Read(request["url"], "web"));
        Assert.AreEqual("Bearer fixture-key", request.GetObject("headers").GetString("Authorization"));
        Assert.IsFalse(request.GetObject("headers").ContainsKey("x-api-key"));
        if (protocol == "openai") Assert.AreEqual(provider.MaxOutput, JsonValues.ParseObject(request.GetString("body")).GetInt32("max_completion_tokens"));
    }

    [TestMethod]
    [DataRow("openai", "openai", "/chat/completions")]
    [DataRow("responses", "openai", "/responses")]
    [DataRow("anthropic", "anthropic", "/messages")]
    public async Task OpenCodeGoListsTranslatableChatModelsOnEverySupportedProtocol(string protocol, string api, string path)
    {
        var url = $"https://opencode.ai/inference/go/{api}/v1";
        var provider = new Provider("fixture", "Fixture", protocol, ProviderEndpoint.Parse(url)!, "fixture-key", "completions-native");
        var model = Fixture(protocol, (request, _) =>
        {
            Assert.AreEqual("https://opencode.ai/inference/go/v1/models", SkillUrlValue.Read(request["url"], "web"));
            Assert.AreEqual("Bearer fixture-key", request.GetObject("headers").GetString("Authorization"));
            return """
                {"data":[
                  {"id":"completions-native","type":"chat","api":{"chat-completions":{}},
                   "limit":{"context":262144,"output":32768},"modalities":{"input":["text","image/png"]},
                   "capabilities":{"reasoning":{"supported":true,"effort":["low","high"]}}},
                  {"id":"responses-native","type":"chat","api":{"responses":{}}},
                  {"id":"messages-native","api":{"messages":{}}},
                  {"id":"gemini-native","type":"chat","api":{"generate-content":{},"interactions":{}}},
                  {"id":"metadata-unavailable","object":"model"},
                  {"id":"vectors","type":"embedding","api":{"embeddings":{}}},
                  {"id":"decisions","api":{"systemone":{}}},
                  {"id":"image-only","type":"image"}
                ]}
                """;
        });
        var choices = await model.Models(provider, default);
        CollectionAssert.AreEqual(
            new[] { "completions-native", "responses-native", "messages-native", "gemini-native", "metadata-unavailable" },
            choices.Select(item => item.GetString("id")).ToArray());
        Assert.AreEqual(262144, choices[0].GetInt32("context_length"));
        Assert.AreEqual(32768, choices[0].GetInt32("max_output_tokens"));
        Assert.AreEqual("image/png", choices[0].GetArray("input_modalities")[1]?.GetValue<string>());
        Assert.AreEqual("high", choices[0].GetArray("effort_levels")[1]?.GetValue<string>());
        Assert.AreEqual(url + path, SkillUrlValue.Read(model.Request(provider, new(), null)["url"], "web"));
    }

    [TestMethod]
    [DataRow("https://opencode.ai/zen/go/v1/")]
    [DataRow("https://opencode.ai/inference/go/openai/v1")]
    public async Task OpenCodeGoUsesItsCatalogWithLegacyUrlsAndBaseQueryParameters(string baseUrl)
    {
        var provider = new Provider("fixture", "Fixture", "responses", ProviderEndpoint.Parse(baseUrl + "?workspace=test")!, "fixture-key", "");
        var model = Fixture("responses", (request, _) =>
        {
            Assert.AreEqual("https://opencode.ai/inference/go/v1/models?workspace=test", SkillUrlValue.Read(request["url"], "web"));
            return """{"data":[{"id":"chat","type":"chat"},{"id":"decision","type":"decision"}]}""";
        });
        Assert.AreEqual("chat", (await model.Models(provider, default)).Single().GetString("id"));
    }

    [TestMethod]
    public async Task OpenCodeGoUsesThePublicCatalogAndPersistsItsSessionAcrossTurnsAndReopen()
    {
        const string url = "https://opencode.ai/inference/go/openai/v1";
        var provider = new Provider("fixture", "Fixture", "openai", ProviderEndpoint.Parse(url)!, "fixture-key", "go-test");
        var requests = new List<string>();
        var fixture = Fixture("openai", (request, _) =>
        {
            if (request.GetString("method") == "GET")
            {
                Assert.AreEqual("https://opencode.ai/inference/go/v1/models", SkillUrlValue.Read(request["url"], "web"));
                return """{"data":[{"id":"go-test","type":"chat","api":{"chat-completions":{}}}]}""";
            }
            Assert.AreEqual(url + "/chat/completions", SkillUrlValue.Read(request["url"], "web"));
            requests.Add(request.GetObject("headers").GetString("x-opencode-session"));
            return "data: {\"choices\":[{\"delta\":{\"content\":\"Done.\"}}]}\n\ndata: [DONE]\n\n";
        });
        var choice = (await fixture.Models(provider, default)).Single();
        Assert.AreEqual("go-test", choice.GetString("id"));

        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var database = Path.Combine(directory.FullName, "session.sqlite");
            var branch = Path.Combine(directory.FullName, "branch.sqlite");
            var model = fixture.Bind(provider);
            using (var session = TestAgentSession.Open("model-help", database, model, _ => { }))
            {
                await session.Run("Fixture", "One", default);
                await session.Run("Fixture", "Two", default);
                session.Db.SnapshotSession(branch);
            }
            using (var session = TestAgentSession.Open("model-help", database, model, _ => { }))
                await session.Run("Fixture", "Three", default);
            using (var session = TestAgentSession.Open("model-help", branch, model, _ => { }))
                await session.Run("Fixture", "Branch", default);
        }
        finally { directory.Delete(recursive: true); }
        Assert.HasCount(4, requests);
        Assert.StartsWith("ses_", requests[0]);
        Assert.IsTrue(requests.Take(3).All(id => id == requests[0]));
        Assert.AreNotEqual(requests[0], requests[3]);
    }
}
