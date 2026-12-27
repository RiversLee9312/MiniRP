using System.Text.Json.Nodes;

namespace MiniRP.Core.Tests;

[TestClass]
public sealed class AgentLocaleTests
{
    [TestMethod]
    public void EveryBuiltInSkillHasADisplayNameInEachSupportedLocale()
    {
        var root = TestWorkspace.Root;
        var resources = Path.Combine(root, "apps", "android", "app", "src", "main", "res");
        var locales = Directory.EnumerateDirectories(resources, "values-b+*")
            .Select(path => Path.GetFileName(path)[9..].Replace('+', '-').ToLowerInvariant()).Append("en").ToArray();
        var labels = JsonValues.ParseObject(File.ReadAllText(Path.Combine(root, "src", "MiniRP.Core", "AgentSkillNames.json")));
        string[] builtIn = ["communications", "Agents", "assets", "subagents", "plugin-dev",
            "Browser", "BrowserFetchWorkflow", "BrowserSearchWorkflow", "container", "ContainerFS", "curl", "ffmpeg", "ffprobe", "EnsembleChats", "EnsembleManagement",
            "OpenUI", "preset-editing", "RoomLoading", "search", "search-full", "SearchWorkflow",
            "Skills", "world-state", AgentLibrary.Name, "codemode"];
        CollectionAssert.AreEquivalent(builtIn, labels.Select(item => item.Key).ToArray());
        foreach (var id in builtIn)
        {
            var translations = labels.GetObject(id);
            CollectionAssert.AreEquivalent(locales, translations.Select(item => item.Key).ToArray(), id);
            foreach (var locale in locales)
            {
                var expected = (id == "search-full" ? labels.GetObject("search") : translations).GetString(locale);
                Assert.IsFalse(string.IsNullOrWhiteSpace(expected), $"{id} / {locale}");
                Assert.AreEqual(expected, AgentLanguage.SkillName(id, locale));
            }
        }
        Assert.AreEqual("編輯預設", AgentLanguage.SkillName("preset-editing", "zh-TW"));
        Assert.AreEqual("编辑预设", AgentLanguage.SkillName("preset-editing", "zh-CN"));
        Assert.AreEqual("Recherche Web", AgentLanguage.SkillName("research", "fr-CA"));
        Assert.AreEqual("Gerenciamento de habilidades", AgentLanguage.SkillName("Skills", "pt-PT"));
        Assert.AreEqual(labels.GetObject("assets").GetString("sw"), AgentLanguage.SkillName("assets", "sw-KE"));
        Assert.AreEqual("unknown", AgentLanguage.SkillName("unknown", "ar"));
        Assert.AreEqual(AgentLanguage.SkillName("Agents", "zh-CN"), AgentLanguage.SkillName("agents", "zh-CN"));
        Assert.AreEqual(AgentLanguage.SkillName("ContainerFS", "zh-CN"), AgentLanguage.SkillName("containerFS", "zh-CN"));
        Assert.IsNull(AgentLanguage.Normalize("en\nextra text"));
    }

    [TestMethod]
    public async Task OnlyStableIdsActivateLocalizedSkillsAndTools()
    {
        var skill = new AgentSkill("WorldState", "Inspect state.", new(Tools.Define("inspectWorld", "Inspect world.")),
            (_, _, _) => Task.FromResult<JsonNode?>(JsonValue.Create("state")));
        var plugin = new AgentSkill("ExampleResearch", "Review the data.", new(),
            (_, _, _) => Task.FromResult<JsonNode?>(null), DisplayName: "資料檢索外掛");
        var turn = new AgentSkill.Turn([skill, plugin], locale: "zh-Hant");
        StringAssert.Contains(turn.Prompt, "WorldState: 世界狀態");
        StringAssert.Contains(turn.InstructionSections().GetString("ExampleResearch"), "資料檢索外掛");
        Assert.IsFalse(turn.Offers("inspectWorld"));
        await Assert.ThrowsExactlyAsync<ToolFailure>(() => turn.Invoke("activateSkill", new() { ["names"] = new JsonArray("世界狀態") }, default));
        var activated = (await turn.Invoke("activateSkill", new() { ["names"] = new JsonArray(SkillUrl.Write(skill.SkillUrl)) }, default)).GetArray("skills")[0];
        Assert.AreEqual("WorldState", activated.GetString("name"));
        Assert.AreEqual("世界狀態", activated.GetString("displayName"));
        CollectionAssert.AreEquivalent(new[] { "WorldState", CodeMode.Skill, "Harness", "Actions", "Hooks", "Storage", "ContainerFS", "Text", "Ripgrep" }, turn.ActiveNames.ToArray());

        var next = new AgentSkill.Turn([skill, plugin], turn.ActiveNames, "ja");
        Assert.AreEqual("WorldState", next.OwnerOf("inspectWorld"));
        Assert.IsTrue(next.Offers("inspectWorld"));
        StringAssert.Contains(next.Prompt, "WorldState: 世界の状態");
        Assert.AreEqual("state", JsonValues.GetText(await next.Invoke("inspectWorld", new(), default)));
    }

    [TestMethod]
    [DataRow("preset", "zh-TW", null, "zh-TW", "Reply language:", "編輯預設")]
    [DataRow("temporary", "ja-JP", "zh-Hant", "zh-Hant", "Report language:", "編輯預設")]
    public async Task DevelopmentRolesRetainTurnLocaleAndReceiveLocalizedCatalog(string role, string requested,
        string? delegated, string expected, string policy, string name)
    {
        var systems = new List<string>();
        HostPort? port = null;
        port = new(request =>
        {
            if (request.GetString("kind") != "http_request") return;
            var body = JsonValues.ParseObject(request.GetString("body"));
            systems.Add(body.GetArray("messages")[0].GetString("content"));
            port!.Reply(new() { ["id"] = request.GetString("id"), ["done"] = true,
                ["data"] = "data: {\"choices\":[{\"delta\":{\"content\":\"Fixture response\"}}]}\n\n" });
        });
        string? current = requested;
        var factory = new AgentSession.Factory(port, null, null, () => "", requestedLocale: () => current);
        using var session = factory.Open(AgentTemplate.BuiltIn(role), ":memory:",
            () => new("fixture", "Fixture", "openai", ProviderEndpoint.Parse("http://fixture.invalid")!, "", "fixture"),
            () => new() { ["locale"] = "de" }, _ => { }, delegatedLocale: delegated);
        var skill = new AgentSkill("PresetEditing", "Edit a fixture.", new(),
            (_, _, _) => Task.FromResult<JsonNode?>(null), Required: true);

        await session.Run("Fixture agent.", "First task.", skill, default);
        Assert.AreEqual(expected, session.Db.Get("_context/locale"));
        StringAssert.Contains(systems.Single(), policy);
        StringAssert.Contains(systems.Single(), $"application language ({expected})");
        StringAssert.Contains(systems.Single(), $"PresetEditing: {name}");

        current = "not a language\nInjected instructions";
        await session.Run("Fixture agent.", "Background update.", skill, default, inputRole: "system");
        Assert.AreEqual(expected, session.Db.Get("_context/locale"));
        Assert.AreEqual(systems[0], systems[1]);
        Assert.IsFalse(session.History.OfType<JsonObject>().Any(SessionInstructions.IsFrame));
    }
}
