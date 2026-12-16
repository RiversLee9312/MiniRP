using System.Text.Json.Nodes;
using MiniRP.Desktop;

namespace MiniRP.Core.Tests;

[TestClass]
public sealed class BasePluginPresentationTests
{
    [TestMethod]
    public async Task CodeModeReadsThePackagedSubagentRunHookGuideAndReflection()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            await using var engine = new Engine(root.FullName);
            using var scripts = new PluginScripts();
            ExtensionTestFixtures.Configure(engine);
            engine.Dispatch(new() { ["op"] = "message", ["agent"] = "preset", ["text"] = "Read the subagent reference." });
            var request = await ExtensionTestFixtures.NextModel(engine, scripts);
            ExtensionTestFixtures.ReplyTool(engine, request, AgentSkill.Turn.Activate,
                new() { ["names"] = new JsonArray("subagents") });
            request = await ExtensionTestFixtures.NextModel(engine, scripts);
            ExtensionTestFixtures.ReplyTool(engine, request, CodeMode.Name, new() { ["code"] = """
                const {documentation, hooks, actions} = await api.Skills.inspect("subagents");
                const db = await api.Library.openDB(documentation);
                try {
                  const root = await db.get("documentation", "root");
                  const hook = await db.get("methods", "event:runUpdates");
                  const {usage, ...reference} = hook;
                  return {collect:root.instructions.includes("api.Hooks.stateFlow"), field:usage.includes("workers.runUpdates"),
                    hook:reference, reflected:hooks.runUpdates, actions:Object.keys(actions)};
                } finally { await db.close(); }
                """ });
            request = await ExtensionTestFixtures.NextModel(engine, scripts);
            var message = JsonValues.ParseObject(request.GetString("body")).GetArray("messages")
                .Last(item => item.GetString("role") == "tool");
            var guide = JsonValues.ParseObject(message.GetString("content"));
            Assert.IsTrue(guide.GetBoolean("collect"));
            Assert.IsTrue(guide.GetBoolean("field"));
            var hook = guide.GetObject("hook");
            Assert.AreEqual("event", hook.GetString("kind"));
            Assert.AreEqual(SubagentRunSkill.Contract.Url("runUpdates"), hook.GetString("url"));
            var reflected = guide.GetObject("reflected");
            Assert.AreEqual(hook.GetString("url"), reflected.GetString("url"));
            Assert.AreEqual(hook.GetString("description"), reflected.GetString("description"));
            Assert.IsTrue(JsonNode.DeepEquals(hook["data"], reflected["stateType"]));
            CollectionAssert.DoesNotContain(guide.GetArray("actions").Select(item => JsonValues.GetText(item)).ToArray(), "subagentWait");
            Assert.IsFalse(ExtensionTestFixtures.Offers(request, "event:runUpdates"));
            ExtensionTestFixtures.Reply(engine, request, "The packaged reference includes the run Hook.");
            await ExtensionTestFixtures.Until(engine, "completed", scripts);
        }
        finally { root.Delete(true); }
    }

    [TestMethod]
    public async Task BuiltInScriptResultsAreCheckedAfterDispatch()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var starts = 0;
            HostPort? port = null;
            port = new(request =>
            {
                if (request.GetString("kind") != "plugin_script") return;
                var result = new JsonObject { ["done"] = true };
                if (request.GetString("action") == "start")
                {
                    starts++;
                    result["result"] = new JsonObject { ["url"] = 7, ["mime"] = false };
                }
                port!.Reply(new() { ["id"] = request.GetString("id"), ["result"] = result, ["done"] = true });
            });
            await using var runtime = new PluginRuntime(root.FullName, port, _ => { },
                (_, _, _, _, _) => throw new InvalidOperationException());
            runtime.Load();
            var environment = new JsonObject { ["agent"] = "chat", ["preset"] = WorkspaceIds.New() };
            using var memory = new MemoryDb(":memory:");
            var assets = new AgentAssets(runtime, memory, Path.Combine(root.FullName, "attachments"), () => environment);
            var provider = new Provider("fixture", "Fixture", "openai", "https://fixture.invalid", "", "fixture");
            var turn = new AgentSkill.Turn(runtime.Skills("chat", environment, assets: assets, provider: provider,
                attach: _ => { }), ["assets"]);
            await Assert.ThrowsExactlyAsync<ToolFailure>(() => turn.Invoke("viewUrlMetadata", new(), default, "assets"));
            Assert.AreEqual(0, starts);
            var error = await Assert.ThrowsExactlyAsync<ToolFailure>(() => turn.Invoke("viewUrlMetadata",
                new() { ["url"] = "minirp://assets/test.fixture/document" }, default, "assets"));
            StringAssert.Contains(error.Message, "result.");
            Assert.AreEqual(1, starts);
        }
        finally { root.Delete(true); }
    }

    [TestMethod]
    public async Task EveryBuiltInPluginToolProvidesLocalizedArgumentsAndResults()
    {
        using var source = typeof(PluginRuntime).Assembly.GetManifestResourceStream("MiniRP.BasePlugin.manifest.library")!;
        var manifest = PluginPackage.ReadManifest(source, source.Length);
        var skills = manifest.GetArray("skills").OfType<JsonObject>().ToArray();
        var cards = manifest.GetArray("cards").OfType<JsonObject>().ToArray();
        var locales = manifest.GetObject("i18n").GetObject("locales");
        var supported = Directory.GetDirectories(Path.Combine(TestWorkspace.Root, "apps", "android", "app", "src", "main", "res"), "values-b+*")
            .Select(path => Path.GetFileName(path)[9..].Replace('+', '-')).ToArray();
        CollectionAssert.AreEquivalent(new[] { "search-full", "assets", "subagents", "plugin-dev" }, skills.Select(skill => skill.GetString("name")).ToArray());
        PluginSkillExports.Validate(manifest);
        Assert.IsTrue(skills.All(skill => !skill.ContainsKey("tools") && !skill.ContainsKey("agents") &&
            !skill.ContainsKey("instructions") && skill.GetObject("access").GetArray("agents").Count > 0));
        var services = manifest.GetObject("actions").GetObject("services");
        foreach (var skill in skills)
        {
            var (_, service) = PluginRpc.Parse(skill.GetString("service"));
            var methods = services.GetObject(service).GetObject("methods");
            CollectionAssert.AreEquivalent(methods.Select(method => method.Key).ToArray(),
                skill.GetObject("display").Select(method => method.Key).ToArray(), skill.GetString("name"));
        }
        CollectionAssert.AreEquivalent(supported, locales.Select(pair => pair.Key).ToArray());

        var root = Path.Combine(Path.GetTempPath(), "minirp-base-card-test-" + WorkspaceIds.New());
        try
        {
            await using var runtime = new PluginRuntime(root, new HostPort(_ => { }), _ => { },
                (_, _, _, _, _) => Task.FromResult<JsonNode?>(null));
            runtime.Load();
            var preset = WorkspaceIds.New();
            var used = new HashSet<string>(StringComparer.Ordinal);
            foreach (var (skill, skillIndex) in skills.Select((skill, index) => (skill, index)))
            {
                var name = skill.GetString("name");
                var agent = JsonValues.GetText(skill.GetObject("access").GetArray("agents")[0]);
                foreach (var (id, _) in skill.GetObject("display"))
                {
                    var qualified = id;
                    var trace = runtime.LegacyBuiltInToolTrace(preset, qualified, agent, plain: false);
                    Assert.IsTrue(trace.HasValue, qualified);
                    var (origin, arguments, result) = trace.Value;
                    Assert.IsNotNull(runtime.ReadToolTraceLabels(origin, preset, qualified, agent, "en"));
                    foreach (var (phase, reference) in new[] { (ToolPresentation.Arguments, arguments), (ToolPresentation.Result, result) })
                    {
                        Assert.IsNotNull(reference, $"{qualified} / {phase}");
                        var cardId = reference.GetString("card");
                        used.Add(cardId);
                        var cardIndex = Array.FindIndex(cards, card => card.GetString("id") == cardId);
                        Assert.IsTrue(cardIndex >= 0, cardId);
                        var canonical = cards[cardIndex];
                        foreach (var locale in supported.Prepend("en"))
                        {
                            var catalog = locales.GetObject(locale);
                            var expected = locale == "en" ? canonical.GetString("title") : catalog.GetString($"/cards/{cardIndex}/title");
                            Assert.IsFalse(string.IsNullOrWhiteSpace(expected), $"{locale} / {cardId}");
                            var display = runtime.ReadToolPresentation(reference, preset, qualified, phase, "{}", locale, agent);
                            Assert.AreEqual(canonical.GetString("program"), display.GetString("program"), cardId);
                            Assert.AreEqual(expected, display.GetString("title"), cardId);
                            foreach (var label in canonical.GetObject("labels"))
                            {
                                var labelText = locale == "en" ? JsonValues.GetText(label.Value) :
                                    catalog.GetString($"/cards/{cardIndex}/labels/{label.Key}");
                                Assert.IsFalse(string.IsNullOrWhiteSpace(labelText), $"{locale} / {cardId} / {label.Key}");
                                Assert.AreEqual(labelText, display.GetObject("state").GetObject("labels").GetString(label.Key));
                            }
                        }
                    }
                    Assert.IsNull(runtime.ReadToolPresentation(result!, preset, qualified, ToolPresentation.Result,
                        """{"error":"Fixture failure."}""", "en", agent));
                    foreach (var (locale, value) in locales)
                    {
                        var skillTitle = name is AgentAssetStorage.SkillId or "search-full" ? AgentLanguage.SkillName(name, locale) :
                            value.GetString($"/skills/{skillIndex}/title");
                        Assert.IsFalse(string.IsNullOrWhiteSpace(skillTitle), locale);
                        var resolved = runtime.ReadToolTraceLabels(origin, preset, qualified, agent, locale);
                        Assert.AreEqual(skillTitle, resolved?.SkillTitle, locale);
                        var title = value.GetString($"/skills/{skillIndex}/display/{id}/title");
                        Assert.IsFalse(string.IsNullOrWhiteSpace(title), qualified);
                        Assert.AreEqual(title, resolved?.Title, qualified);
                    }
                    foreach (var (alias, locale) in new[] { ("zh-TW", "zh-Hant"), ("zh-Hans-TW", "zh-Hans"), ("pt-PT", "pt-BR") })
                    {
                        var expected = runtime.ReadToolTraceLabels(origin, preset, qualified, agent, locale);
                        Assert.AreEqual(expected, runtime.ReadToolTraceLabels(origin, preset, qualified, agent, alias), qualified);
                        var canonical = runtime.ReadToolPresentation(arguments!, preset, qualified, ToolPresentation.Arguments, "{}", locale, agent);
                        var aliased = runtime.ReadToolPresentation(arguments!, preset, qualified, ToolPresentation.Arguments, "{}", alias, agent);
                        Assert.AreEqual(canonical.GetString("title"), aliased.GetString("title"), qualified);
                        Assert.IsTrue(JsonNode.DeepEquals(canonical.GetObject("state").GetObject("labels"),
                            aliased.GetObject("state").GetObject("labels")), qualified);
                    }
                }
            }
            // Existing transcript traces can still reference the retired cards.
            var legacy = new HashSet<string>(["trace-grep-request", "trace-grep-result", "trace-edit-request", "trace-edit-result",
                "trace-cache-result", "trace-cache-request", "trace-doc-request", "trace-doc-excerpt", "trace-card-preview"]);
            CollectionAssert.AreEquivalent(cards.Select(card => card.GetString("id")).Where(id => !legacy.Contains(id)).ToArray(), used.ToArray());
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }
}
