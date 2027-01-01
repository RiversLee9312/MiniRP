using System.Text;
using System.Text.Json.Nodes;
using MiniRP.Desktop;
using MiniRP.Core;

namespace MiniRP.Core.Tests;

[TestClass]
public sealed partial class ProviderTests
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
