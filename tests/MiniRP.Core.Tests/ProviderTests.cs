using System.Text;
using System.Text.Json.Nodes;
using MiniRP.Desktop;
using MiniRP.Core;

namespace MiniRP.Core.Tests;

[TestClass]
public sealed class ProviderTests
{
    [TestMethod]
    public void ProviderRoutingRequiresAValidatedWebUrlObject()
    {
        const string text = "HTTPS://Fixture.Invalid:443/v1?workspace=qa%2Btest";
        var url = WebUrl.Parse(text)!;
        Assert.AreEqual("https://fixture.invalid/v1?workspace=qa%2Btest", url.Href);
        Assert.AreEqual(url, WebUrl.Read(url.ToJson()));
        Assert.AreEqual(url.Href, Provider.From(new() { ["url"] = url.ToJson() }).Url);
        Assert.ThrowsExactly<ArgumentException>(() => Provider.From(new() { ["url"] = text }));
        Assert.ThrowsExactly<ArgumentException>(() => Provider.From(new() { ["url"] = new JsonObject
        {
            ["type"] = "asset", ["href"] = url.Href
        } }));
        var extra = url.ToJson();
        extra["access"] = "write";
        Assert.IsNull(WebUrl.Read(extra));
        Assert.IsNull(ProviderEndpoint.Parse(url.Href + "#fragment"));
        Assert.IsNotNull(ProviderEndpoint.Parse("http://[::1]:11434/v1"));
        Assert.IsTrue(Provider.Catalog().OfType<JsonObject>().Where(item => item.GetString("name") != "Custom")
            .All(item => ProviderEndpoint.Read(item["url"]) is not null));
    }

    [TestMethod]
    [DataRow("file:///parts")]
    [DataRow("https://fixture.invalid\\other.invalid/v1")]
    [DataRow("https://user@fixture.invalid/v1")]
    [DataRow("https://@fixture.invalid/v1")]
    [DataRow("https://fixture.invalid/v1\n")]
    [DataRow("https://fixture.invalid/%x1")]
    [DataRow("https:///fixture.invalid/v1")]
    [DataRow("https://fixture.invalid:65536/v1")]
    public void RejectsMalformedProviderUrls(string input) => Assert.IsNull(ProviderEndpoint.Parse(input));

    [TestMethod]
    public void DesktopMigratesProvidersOnceAndKeepsOtherProvidersUsable()
    {
        var folder = Directory.CreateTempSubdirectory("minirp-provider-migration-");
        try
        {
            var path = Path.Combine(folder.FullName, ".minirp-desktop.json");
            const string old = """
                {"providers":[
                  {"id":"good","protocol":"openai","url":"https://Fixture.Invalid/v1","key":"fixture-key"},
                  {"id":"repair","protocol":"openai","url":"broken endpoint","key":"repair-key"}
                ],"agents":{"chat":{"provider":"good","model":"fixture"}}}
                """;
            File.WriteAllText(path, old);
            var settings = new EnvironmentSettings(folder.FullName);
            settings.Load();
            Assert.AreEqual(old, File.ReadAllText(path + ".before-provider-endpoint-upgrade"));
            var projected = settings.DesktopForSettings();
            Assert.AreEqual("https://fixture.invalid/v1", WebUrl.Read(projected.GetArray("providers")[0]!["url"])?.Href);
            Assert.IsNull(projected.GetArray("providers")[1]!["url"]);
            Assert.AreEqual("fixture-key", settings.Configure().GetObject("provider").GetString("key"));
            settings.SaveDesktop(projected);
            var reopened = new EnvironmentSettings(folder.FullName);
            reopened.Load();
            Assert.AreEqual(old, File.ReadAllText(path + ".before-provider-endpoint-upgrade"));
            Assert.AreEqual("repair-key", reopened.Desktop().GetArray("providers")[1].GetString("key"));
            var changed = new JsonObject { ["id"] = "good", ["protocol"] = "openai",
                ["url"] = WebUrl.Parse("https://other.fixture.invalid/v1")!.ToJson() };
            reopened.ApplySavedProviderKey(changed);
            Assert.IsFalse(changed.ContainsKey("key"));
        }
        finally { folder.Delete(recursive: true); }
    }

    [TestMethod]
    [DataRow("{}")]
    [DataRow("""{"max_output":null}""")]
    [DataRow("""{"max_output":""}""")]
    [DataRow("""{"max_output":"unknown"}""")]
    public void OldResponsesOptionsKeepTheDefaultOutputBudget(string settings)
    {
        var options = JsonValues.ParseObject(settings);
        options["protocol"] = "responses";
        var provider = Provider.From(options);
        Assert.IsFalse(provider.UseProviderOutputDefault);
        Assert.AreEqual(8192, provider.MaxOutput);
    }

    [TestMethod]
    public void ProviderDefaultChangesOnlyTheResponsesOutputFieldAndContextRoute()
    {
        const string url = "https://opencode.ai/inference/go/openai/v1";
        var options = new JsonObject
        {
            ["id"] = "fixture", ["protocol"] = "responses", ["url"] = ProviderEndpoint.Parse(url)!.Url.ToJson(),
            ["model"] = "fixture", ["key"] = "fixture", ["reasoning_effort"] = "high"
        };
        var fixedBudget = Provider.From(options);
        options["max_output"] = " ProVider ";
        var providerDefault = Provider.From(options);
        Assert.IsTrue(providerDefault.UseProviderOutputDefault);
        Assert.AreEqual(ContextUsage.Fingerprint("""["fixture","responses","https://opencode.ai/inference/go/openai/v1","fixture",false,"high",128000,8192]"""),
            ContextUsage.Route(fixedBudget));
        Assert.AreNotEqual(ContextUsage.Route(fixedBudget), ContextUsage.Route(providerDefault));

        var messages = new JsonArray(new JsonObject { ["role"] = "user", ["content"] = "Fixture" });
        var model = new ModelClient(new HostPort(_ => { }), () => providerDefault);
        var fixedRequest = model.Request(fixedBudget, messages, null, "ses_fixture");
        var defaultRequest = model.Request(providerDefault, messages, null, "ses_fixture");
        Assert.AreEqual(url + "/responses", SkillUrlValue.Read(defaultRequest["url"], "web"));
        Assert.AreEqual("ses_fixture", defaultRequest.GetObject("headers").GetString("x-opencode-session"));
        var fixedBody = JsonValues.ParseObject(fixedRequest.GetString("body"));
        var defaultBody = JsonValues.ParseObject(defaultRequest.GetString("body"));
        Assert.AreEqual(8192, fixedBody.GetInt32("max_output_tokens"));
        Assert.IsFalse(defaultBody.ContainsKey("max_output_tokens"));
        fixedBody.Remove("max_output_tokens");
        Assert.IsTrue(JsonNode.DeepEquals(fixedBody, defaultBody));
    }

    [TestMethod]
    [DataRow(32768, null, 32768)]
    [DataRow(32768, 32768, 32768)]
    [DataRow(32768, 16384, 16384)]
    [DataRow(32768, 32769, 32768)]
    [DataRow(32768, 2048, 2048)]
    [DataRow(32768, 2047, 32768)]
    [DataRow(1024, null, 1024)]
    [DataRow(1024, 4096, 1024)]
    [DataRow(null, 12000, 12000)]
    [DataRow(null, 150000, 128000)]
    public void ContextWindowOverrideHonorsTheModelLimit(int? declared, int? custom, int effective)
    {
        var settings = new JsonObject { ["max_output"] = 1024, ["compact_at_percent"] = 75 };
        if (declared is { } limit) settings["context_window"] = limit;
        if (custom is { } window) settings["context_window_override"] = window;
        var provider = Provider.From(settings);

        Assert.AreEqual(effective, provider.ContextWindow);
        Assert.AreEqual(effective * 3 / 4, new ContextBudget(provider).Hard);
        Assert.AreEqual(1024, provider.MaxOutput);
        Assert.AreEqual(declared, settings["context_window"]?.GetValue<int>());
    }

    [TestMethod]
    public void DesktopAssignmentsUseTheSavedModelWindowWithinItsDeclaredLimit()
    {
        var folder = Directory.CreateTempSubdirectory("minirp-model-window-");
        try
        {
            var settings = new EnvironmentSettings(folder.FullName);
            settings.SaveDesktop(JsonValues.ParseObject("""
                {
                  "providers": [{"id": "fixture", "url": {"type":"web","href":"https://fixture.invalid/v1"}, "context_window": 128000, "model_options": {
                    "custom": {"context_window": 32768, "context_window_override": 16384},
                    "default": {"context_window": 48000}
                  }}],
                  "agents": {
                    "chat": {"provider": "fixture", "model": "custom"},
                    "search": {"provider": "fixture", "model": "custom", "options": {"context_window": 65536, "context_window_override": 65536}},
                    "preset": {"provider": "fixture", "model": "default"}
                  }
                }
                """));
            var configuration = settings.Configure();
            var agents = configuration.GetObject("agents");
            Assert.AreEqual(16384, Provider.From(configuration.GetObject("provider")).ContextWindow);
            Assert.AreEqual(16384, Provider.From(agents.GetObject("chat")).ContextWindow);
            Assert.AreEqual(32768, Provider.From(agents.GetObject("search")).ContextWindow);
            Assert.AreEqual(48000, Provider.From(agents.GetObject("preset")).ContextWindow);
        }
        finally { folder.Delete(recursive: true); }
    }

    [TestMethod]
    public void ExplicitCopilotModelDoesNotReplaceTheExistingChatProvider()
    {
        var folder = Directory.CreateTempSubdirectory("minirp-copilot-route-");
        try
        {
            var settings = new EnvironmentSettings(folder.FullName);
            settings.SaveDesktop(JsonValues.ParseObject("""
                {
                  "model_assignment_mode": "tiers",
                  "providers": [
                    {"id": "primary", "url": {"type":"web","href":"https://primary.fixture.invalid"}, "protocol": "anthropic"},
                    {"id": "alternate", "url": {"type":"web","href":"https://alternate.fixture.invalid"}, "protocol": "responses"}
                  ],
                  "agents": {
                    "tier:primary": {"provider": "primary", "model": "primary-model", "options": {"reasoning_effort": "high"}},
                    "copilot": {"provider": "alternate", "model": "copilot-model", "options": {"reasoning_effort": "low"}}
                  }
                }
                """));
            var configuration = settings.Configure();
            var agents = configuration.GetObject("agents");
            Assert.AreEqual("primary-model", configuration.GetObject("provider").GetString("model"));
            Assert.AreEqual("anthropic", agents.GetObject("chat").GetString("protocol"));
            Assert.AreEqual("high", agents.GetObject("chat").GetString("reasoning_effort"));
            Assert.AreEqual("copilot-model", agents.GetObject("copilot").GetString("model"));
            Assert.AreEqual("responses", agents.GetObject("copilot").GetString("protocol"));
            Assert.AreEqual("low", agents.GetObject("copilot").GetString("reasoning_effort"));
        }
        finally { folder.Delete(recursive: true); }
    }

    [TestMethod]
    [DataRow("openai", "after", "{\"data\":[{\"id\":\"accounts/vendor/models/a\"}],\"has_more\":true,\"last_id\":\"a/b+\"}")]
    [DataRow("responses", "after", "{\"data\":[{\"id\":\"accounts/vendor/models/a\"}],\"has_more\":true,\"last_id\":\"a/b+\"}")]
    [DataRow("anthropic", "after_id", "{\"data\":[{\"id\":\"accounts/vendor/models/a\"}],\"has_more\":true,\"last_id\":\"a/b+\"}")]
    [DataRow("gemini", "pageToken", "{\"models\":[{\"name\":\"models/accounts/vendor/models/a\"}],\"nextPageToken\":\"a/b+\"}")]
    public async Task ModelCatalogCollectsEveryPageWithoutChangingModelIds(string protocol, string parameter, string firstPage)
    {
        const string url = "https://fixture.invalid/v1?workspace=test";
        var provider = new Provider("fixture", "Fixture", protocol, ProviderEndpoint.Parse(url)!, "fixture-key", "");
        var model = Fixture(protocol, (request, round) =>
        {
            var endpoint = "https://fixture.invalid/v1/models?workspace=test";
            Assert.AreEqual(round == 0 ? endpoint : $"{endpoint}&{parameter}=a%2Fb%2B", SkillUrlValue.Read(request["url"], "web"));
            return round == 0 ? firstPage : """
                [{"id":"accounts/vendor/models/a"},{"id":"vendor/new-model","display_name":"New model","input_modalities":["text","image"]}]
                """;
        });
        var models = await model.Models(provider, default);
        CollectionAssert.AreEqual(new[] { "accounts/vendor/models/a", "vendor/new-model" }, models.Select(m => m.GetString("id")).ToArray());
        Assert.AreEqual("New model", models[1].GetString("name"));
        Assert.AreEqual("image", models[1].GetArray("input_modalities")[1]?.GetValue<string>());
    }

    [TestMethod]
    public async Task RepeatingCursorFailsInsteadOfPublishingAPartialCatalog()
    {
        var provider = new Provider("fixture", "Fixture", "gemini", ProviderEndpoint.Parse("https://fixture.invalid/v1beta")!, "", "");
        var model = Fixture("gemini", (_, round) =>
        {
            Assert.IsLessThan(2, round);
            return """{"models":[{"name":"models/fixture"}],"nextPageToken":"repeat"}""";
        });
        await Assert.ThrowsExactlyAsync<InvalidDataException>(() => model.Models(provider, default));
    }

    [TestMethod]
    public async Task GeminiSkipsEmbeddingOnlyPagesAndReplacesTheProvidedCursor()
    {
        var provider = new Provider("fixture", "Fixture", "gemini",
            ProviderEndpoint.Parse("https://fixture.invalid/v1beta?pageToken=initial&workspace=test")!, "fixture-key", "");
        var model = Fixture("gemini", (request, round) =>
        {
            Assert.AreEqual("fixture-key", request.GetObject("headers").GetString("x-goog-api-key"));
            Assert.AreEqual(round == 0
                ? "https://fixture.invalid/v1beta/models?pageToken=initial&workspace=test"
                : "https://fixture.invalid/v1beta/models?workspace=test&pageToken=next%2Bpage", SkillUrlValue.Read(request["url"], "web"));
            return round == 0
                ? """{"models":[{"name":"models/vectors","supportedGenerationMethods":["embedContent"]}],"nextPageToken":"next+page"}"""
                : """{"models":[{"name":"models/chat","supportedGenerationMethods":["generateContent","countTokens"]},{"name":"models/unspecified"}]}""";
        });
        CollectionAssert.AreEqual(new[] { "chat", "unspecified" },
            (await model.Models(provider, default)).Select(item => item.GetString("id")).ToArray());
    }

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

    [TestMethod]
    public void LargeFilesPassAttachmentValidationAndReachInlineMediaRequests()
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            JsonObject Attachment(string name, long length)
            {
                using var file = File.Create(Path.Combine(directory.FullName, name));
                file.SetLength(length);
                return new() { ["id"] = name, ["name"] = name + ".pdf", ["mime"] = "application/pdf" };
            }

            var large = Attachment("large", 129L * 1024 * 1024);
            var attachments = new MessageAttachments(directory.FullName);
            attachments.ValidateAssets(new JsonArray(large));

            const int inlineSize = 17_000_000;
            var files = new JsonArray(Attachment("inline", inlineSize));
            var provider = new Provider("fixture", "Fixture", "gemini", ProviderEndpoint.Parse("https://fixture.invalid/v1")!, "", "fixture");
            attachments.Validate(files, provider);
            var messages = new JsonArray(new JsonObject { ["role"] = "user", ["content"] = "Inspect the PDF.",
                ["_harness_asset"] = true, ["attachments"] = files });
            var (_, body) = ModelRequestEncoder.Build(directory.FullName, provider, messages, [], includeMediaData: true);
            var parts = body.GetArray("contents")[0].GetArray("parts");
            Assert.AreEqual(2, parts.Count);
            Assert.AreEqual((inlineSize + 2) / 3 * 4, parts[1].GetObject("inlineData").GetString("data").Length);
            files.Add(large.DeepClone());
            Assert.ThrowsExactly<InvalidOperationException>(() => attachments.Resolve(messages, provider));
        }
        finally { directory.Delete(recursive: true); }
    }

    [TestMethod]
    [DataRow("openai")]
    [DataRow("responses")]
    [DataRow("anthropic")]
    [DataRow("gemini")]
    [DataRow("ollama")]
    public void MediaSamplesHonorCatalogMimeTypesAndUseEachProtocolsImageFormat(string protocol)
    {
        var provider = Provider.From(new() { ["protocol"] = protocol, ["url"] = WebUrl.Parse("https://fixture.invalid/v1")!.ToJson(), ["model"] = "fixture",
            ["modalities"] = new JsonObject { ["input"] = new JsonArray("text", "image/PNG") } });
        Assert.IsTrue(MessageAttachments.Supports(provider, "image/png"));
        Assert.IsFalse(MessageAttachments.Supports(provider, "image/jpeg"));
        Assert.IsFalse(MessageAttachments.Supports(provider with { InputModalities = ["text"] }, "image/png"));
        Assert.IsTrue(MessageAttachments.Supports(provider with { InputModalities = ["image"] }, "image/png"));
        if (protocol != "ollama")
            Assert.IsTrue(MessageAttachments.Supports(provider with { InputModalities = ["file"] }, "application/pdf"));

        var directory = Directory.CreateTempSubdirectory();
        try
        {
            const string png = "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+a1ioAAAAASUVORK5CYII=";
            File.WriteAllBytes(Path.Combine(directory.FullName, "sample"), Convert.FromBase64String(png));
            var messages = new JsonArray(new JsonObject { ["role"] = "user", ["content"] = "Inspect the sample.",
                ["_harness_asset"] = true, ["attachments"] = new JsonArray(new JsonObject { ["id"] = "sample", ["mime"] = "image/png", ["name"] = "sample.png" }) });
            var model = new ModelClient(new HostPort(_ => { }), () => provider, directory.FullName);
            var body = JsonValues.ParseObject(model.Request(provider, messages, null).GetString("body"));
            var content = protocol switch
            {
                "responses" => body.GetArray("input")[0].GetArray("content")[1],
                "gemini" => body.GetArray("contents")[0].GetArray("parts")[1],
                "ollama" => body.GetArray("messages")[0].GetArray("images")[0],
                _ => body.GetArray("messages")[0].GetArray("content")[1]
            };
            var actual = protocol switch
            {
                "openai" => content.GetObject("image_url").GetString("url"),
                "responses" => content.GetString("image_url"),
                "anthropic" => content.GetObject("source").GetString("data"),
                "gemini" => content.GetObject("inlineData").GetString("data"),
                _ => content?.GetValue<string>()
            };
            Assert.AreEqual(protocol is "openai" or "responses" ? "data:image/png;base64," + png : png, actual);
        }
        finally { directory.Delete(recursive: true); }
    }

    [TestMethod]
    [DataRow("openai")]
    [DataRow("responses")]
    [DataRow("anthropic")]
    [DataRow("gemini")]
    [DataRow("ollama")]
    public void SystemMessagesKeepAttachmentReferencesInTheProviderRequest(string protocol)
    {
        var provider = new Provider("fixture", "Fixture", protocol, ProviderEndpoint.Parse("https://fixture.invalid/v1")!, "", "fixture");
        var model = new ModelClient(new HostPort(_ => { }), () => provider);
        var instructionsUrl = MessageAttachments.AssetPrefix + JsonValues.NewId();
        var diagnosticUrl = MessageAttachments.AssetPrefix + JsonValues.NewId();
        JsonObject SystemMessage(string text, string name, string url) => new()
        {
            ["role"] = "system", ["content"] = text,
            ["attachments"] = new JsonArray(new JsonObject { ["url"] = AssetUrlValue.Write(url), ["name"] = name, ["mime"] = "image/png" }),
        };
        var messages = new JsonArray(SystemMessage("Session guidance.", "instructions.png", instructionsUrl),
            new JsonObject { ["role"] = "user", ["content"] = "Start the session." },
            SystemMessage("", "character-diagnostic.png", diagnosticUrl));
        var body = JsonValues.ParseObject(model.Request(provider, messages, null).GetString("body"));
        var (instructions, diagnostic) = protocol switch
        {
            "responses" => (body.GetString("instructions"), body.GetArray("input")[1].GetString("content")),
            "anthropic" => (body.GetString("system"), body.GetString("system")),
            "gemini" => (body.GetObject("systemInstruction").GetArray("parts")[0].GetString("text"),
                body.GetObject("systemInstruction").GetArray("parts")[0].GetString("text")),
            _ => (body.GetArray("messages")[0].GetString("content"), body.GetArray("messages")[2].GetString("content")),
        };
        StringAssert.Contains(instructions, "Session guidance.");
        StringAssert.Contains(instructions, instructionsUrl);
        StringAssert.Contains(instructions, "instructions.png");
        StringAssert.Contains(diagnostic, diagnosticUrl);
        StringAssert.Contains(diagnostic, "character-diagnostic.png");
        Assert.IsFalse(JsonValues.Serialize(body).Contains("data:image/", StringComparison.Ordinal));
    }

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

    private static ModelClient Fixture(string protocol, Func<JsonObject, int, string> respond, bool splitBytes = false)
    {
        var round = 0;
        HostPort? port = null;
        port = new(request =>
        {
            if (request.GetString("kind") == "cancel_io")
            {
                return;
            }

            var data = respond(request, round++);
            var bytes = Encoding.UTF8.GetBytes(data);
            var step = splitBytes ? 1 : bytes.Length;
            for (var offset = 0; offset < bytes.Length; offset += step)
            {
                port!.Reply(new() { ["id"] = request.GetString("id"), ["data_base64"] = Convert.ToBase64String(bytes, offset, Math.Min(step, bytes.Length - offset)) });
            }
            port!.Reply(new() { ["id"] = request.GetString("id"), ["done"] = true });
        });
        return new(port, () => new("fixture", "Fixture", protocol, ProviderEndpoint.Parse("http://fixture.invalid/v1")!, "test", "model"));
    }
}
