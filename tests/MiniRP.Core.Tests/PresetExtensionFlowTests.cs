using System.IO.Compression;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.ClearScript;
using MiniRP.Desktop;
using MiniRP.Core;

using static MiniRP.Core.Tests.ExtensionTestFixtures;

namespace MiniRP.Core.Tests;

[TestClass]
public sealed class PresetExtensionFlowTests
{
    [TestMethod]
    public void FailedWorkerDatabaseOpenReleasesTheFileForRepair()
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var file = Path.Combine(directory.FullName, "session.sqlite");
            File.WriteAllBytes(file, new byte[4096]);
            for (var attempt = 0; attempt < 32; attempt++)
                Assert.ThrowsExactly<InvalidOperationException>(() => { using var db = new MemoryDb(file); });
            File.Move(file, file + ".backup");
            using var repaired = new MemoryDb(file);
            Assert.IsTrue(repaired.HasEntriesTable());
            CollectionAssert.AreEqual(new byte[4096], File.ReadAllBytes(file + ".backup"));
        }
        finally { directory.Delete(true); }
    }

    [TestMethod]
    [DataRow("running", false)]
    [DataRow("running", true)]
    [DataRow("failed", true)]
    [DataRow("finished", true)]
    [DataRow("archived", true)]
    [DataRow("idle", false)]
    public async Task LegacyPortablePresetRepairUsesPresetAgentAndReadOnlyWorkers(string priorStatus, bool missingTemplate)
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var id = WorkspaceIds.New();
            var source = Path.Combine(directory.FullName, "preset.zip");
            using (var zip = ZipFile.Open(source, ZipArchiveMode.Create))
            {
                void Add(string path, JsonObject doc)
                {
                    using var writer = new StreamWriter(zip.CreateEntry(path).Open());
                    writer.Write(doc.ToJsonString());
                }
                Add("archive.json", new() { ["version"] = 1, ["kind"] = "preset", ["preset"] = id });
                Add($"presets/{id}.json", new()
                {
                    ["id"] = id, ["name"] = "Legacy", ["chat_mode"] = "character", ["setup_status"] = "complete",
                    ["appearance"] = new JsonObject { ["background_url"] = "minirp://assets/local.minirp.pfixture/sky" },
                    ["chat_agent"] = new JsonObject { ["system_prompt"] = "Fixture" }
                });
            }
            using var scripts = new PluginScripts();
            await using var engine = new Engine(directory.FullName, false);
            Configure(engine);
            engine.Dispatch(new() { ["op"] = "archive_import", ["type"] = "preset", ["path"] = source });
            var preset = (await Until(engine, "archive_imported", scripts)).GetString("preset");
            Assert.IsTrue(engine.Workspace.UpgradeRequired);
            var worker = JsonValues.NewId();
            var project = Path.Combine(SessionFiles.PluginDirectory(directory.FullName, preset), worker);
            AtomicFile.Write(Path.Combine(project, "worker.json"), new JsonObject
            {
                ["id"] = worker, ["status"] = priorStatus, ["name"] = "Upgrade fixture", ["role"] = "plugin",
                ["template"] = missingTemplate ? "minirp://assets/local.minirp.pmissing/worker.library" : AgentTemplate.BaseUrl("plugin")
            }.ToJsonString());
            var original = Path.Combine(project, "session.sqlite");
            File.WriteAllBytes(original, new byte[4096]);
            var legacySource = Path.Combine(project, "source");
            var packageName = PluginDevelopmentProject.DraftPackageName(worker, legacy: true);
            AtomicFile.Write(Path.Combine(legacySource, "manifest.json"), new JsonObject
            {
                ["id"] = "draft-" + worker, ["packageName"] = packageName, ["presetId"] = preset,
                ["name"] = "Upgrade fixture", ["apiVersion"] = 1, ["entry"] = "index.js"
            }.ToJsonString());
            AtomicFile.Write(Path.Combine(legacySource, "index.js"), "globalThis.handlers = {};\n");
            var originalManifest = File.ReadAllBytes(Path.Combine(legacySource, "manifest.json"));
            engine.Dispatch(new() { ["op"] = "open_preset", ["preset"] = preset });
            await Until(engine, "preset_opened", scripts);

            // The user explicitly selects the registered legacy project; the old
            // worker remains read-only history and its session file is untouched.
            engine.Dispatch(new() { ["op"] = "plugin_project_select", ["preset"] = preset, ["id"] = worker });
            var selected = await Until(engine, "plugin_projects", scripts, match: item => item.GetString("selected") == worker);
            Assert.AreEqual(worker, selected.GetString("selected"));
            var listedProject = selected.GetArray("items").Single()!;
            Assert.IsTrue(listedProject.GetBoolean("legacy"));
            Assert.AreEqual(worker, listedProject.GetString("id"));
            Assert.IsTrue(File.Exists(Path.Combine(PluginProjects.ProjectDirectory(directory.FullName, preset, worker), "source", "manifest.json")));

            engine.Dispatch(new() { ["op"] = "message", ["agent"] = "preset", ["text"] = "Check the legacy plugin",
                ["editor_turn"] = true, ["preset_upgrade"] = true });
            ReplyTool(engine, await NextModel(engine, scripts), "activateSkill",
                new() { ["names"] = new JsonArray("PluginDev", "Library", "Subagents") });
            var request = await NextModel(engine, scripts);
            ReplyTool(engine, request, "exec", new()
            {
                ["code"] = """
                    const container = await api.Storage.getContainer("pluginDraft");
                    const file = await api.ContainerFS.getFile(container, "manifest.library");
                    const url = await api.ContainerFS.open(file, ["read"]);
                    try {
                        await using db = await api.Library.read(url);
                        const manifest = await db.get("manifest", "root");
                        return { container, file, id: manifest.id, packageName: manifest.packageName };
                    } finally {
                        await api.ContainerFS.close(url);
                    }
                    """
            });
            request = await NextModel(engine, scripts);
            var draft = JsonValues.ParseObject(ToolResult(request));
            var container = SkillUrlValue.Read(draft["container"], "container");
            AssertCanonicalUuid(PluginUrls.Route(container, "containers"));
            Assert.AreEqual("minirp://files/" + PluginUrls.Route(container, "containers") + "/manifest.library",
                SkillUrlValue.Read(draft["file"], "path"));
            Assert.AreEqual("draft-" + worker, draft.GetString("id"));
            Assert.AreEqual(packageName, draft.GetString("packageName"));
            CollectionAssert.AreEqual(new byte[4096], File.ReadAllBytes(original));
            Assert.IsFalse(File.Exists(Path.Combine(project, "repair-v1.sqlite")));
            CollectionAssert.AreEqual(originalManifest, File.ReadAllBytes(Path.Combine(legacySource, "manifest.json")));

            // Ordinary subagents cannot resume or wake the read-only legacy worker.
            ReplyTool(engine, request, "subagentResume", new() { ["id"] = worker });
            request = await NextModel(engine, scripts);
            StringAssert.Contains(ToolResult(request), "Legacy plugin workers are read-only history.");
            Reply(engine, request, "Checked.");
            await Until(engine, "error", scripts);
            Assert.IsTrue(engine.Workspace.UpgradeRequired);

            static string ToolResult(JsonObject modelRequest) => JsonValues.ParseObject(modelRequest.GetString("body"))
                .GetArray("messages").Last(message => message.GetString("role") == "tool").GetString("content");
        }
        finally { directory.Delete(true); }
    }

    [TestMethod]
    public async Task LegacyUpgradeIsolatedFromBrokenWorkerAndMissingBackground()
    {
        var root = NewRoot();
        var id = WorkspaceIds.New();
        var path = Path.Combine(root, "presets", id + ".json");
        var config = new JsonObject
        {
            ["id"] = id, ["name"] = "Legacy", ["setup_status"] = "complete",
            ["appearance"] = new JsonObject { ["background_url"] = "minirp://assets/local.minirp.pfixture/sky" }
        };
        AtomicFile.Write(path, config.ToJsonString());
        var worker = Directory.CreateDirectory(Path.Combine(SessionFiles.PluginDirectory(root, id), "broken"));
        File.WriteAllBytes(Path.Combine(worker.FullName, "session.sqlite"), new byte[4096]);
        var database = SessionFiles.PresetDatabase(SessionFiles.PresetDirectory(root, id));
        const string brokenCache = """{"pages":{"https://fixture.invalid/missing":{"type":"asset","href":"minirp://assets/minirp.base/research-00000000000000000000000000000000"}}}""";
        using (var db = new MemoryDb(database)) db.WriteInternal((PresetResearch.StateKey, brokenCache));
        using var scripts = new PluginScripts();
        await using (var engine = new Engine(root, false))
        {
            Configure(engine);
            engine.Dispatch(new() { ["op"] = "start_chat", ["preset"] = id });
            Assert.IsTrue((await Until(engine, "home", scripts)).GetBoolean("upgrade_required"));
            Assert.AreEqual("", engine.Workspace.ChatId);
            engine.Dispatch(new() { ["op"] = "open_preset", ["preset"] = id });
            await Until(engine, "preset_opened", scripts);
            engine.Dispatch(new() { ["op"] = "message", ["agent"] = "preset", ["text"] = "Verify compatibility",
                ["editor_turn"] = true, ["preset_upgrade"] = true });
            Reply(engine, await NextModel(engine, scripts), "Checked.");
            await Until(engine, "error", scripts);
            Assert.IsTrue(engine.Workspace.UpgradeRequired);
            Assert.IsTrue(File.Exists(path));
        }
        // A verified edit removes the unavailable dependency. A subsequent request can now complete.
        var world = new Workspace(root, false);
        world.UsePreset(id);
        var revised = world.Config.DeepClone().AsObject();
        revised.Remove("appearance");
        world.CommitConfig(revised);
        await using (var engine = new Engine(root, false))
        {
            Configure(engine);
            engine.Dispatch(new() { ["op"] = "open_preset", ["preset"] = id });
            await Until(engine, "preset_opened", scripts);
            engine.Dispatch(new() { ["op"] = "message", ["agent"] = "preset", ["text"] = "Verify compatibility",
                ["editor_turn"] = true, ["preset_upgrade"] = true });
            Reply(engine, await NextModel(engine, scripts), "Verified.");
            Assert.IsFalse((await Until(engine, "preset_config", scripts)).GetBoolean("upgrade_required"));
        }
        world.UsePreset(id);
        Assert.IsFalse(world.UpgradeRequired);
        Assert.IsTrue(File.Exists(path));
        using var research = MemoryDb.ReadOnly(database);
        Assert.AreEqual(brokenCache, research.Get(PresetResearch.StateKey));
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task ReleasedPresetLibraryRequiresRepairOnlyForAnUnavailableDependency(bool previouslyVerified)
    {
        var root = NewRoot();
        var workspace = new Workspace(root, false);
        var legacy = workspace.CreatePreset("Needs repair");
        var compatible = workspace.CreatePreset("Compatible");
        workspace.UsePreset(legacy);
        var legacyConfig = workspace.Config.DeepClone().AsObject();
        legacyConfig["setup_status"] = "complete";
        legacyConfig["chat_agent"] = new JsonObject { ["greeting_system_message"] = "Greet the guest." };
        legacyConfig.GetObject("agentTemplates")["chat"] = "minirp://assets/test.removed/chat";
        workspace.CommitConfig(legacyConfig);
        Assert.IsFalse(File.Exists(Path.ChangeExtension(PresetLibrary.Location(root, legacy), ".json")));
        if (previouslyVerified)
            AtomicFile.Write(Path.Combine(SessionFiles.PresetDirectory(root, legacy), "verified-library-v1"), "1");
        workspace.UsePreset(compatible);
        var availableConfig = workspace.Config.DeepClone().AsObject();
        availableConfig["setup_status"] = "complete";
        // A preset without a greeting or Copilot intentionally opens home until the first send.
        availableConfig["chat_agent"] = new JsonObject { ["greeting_system_message"] = "Greet the guest." };
        AgentTemplate.Save(availableConfig, AgentTemplate.BuiltIn("chat"), "Use the preset's custom instructions.");
        workspace.CommitConfig(availableConfig);

        try
        {
            using var scripts = new PluginScripts();
            await using var engine = new Engine(root, false, TimeProvider.System, legacy);
            Configure(engine);
            Assert.IsTrue((await Until(engine, "preset_config", scripts)).GetBoolean("upgrade_required"));
            engine.Dispatch(new() { ["op"] = "start_chat", ["preset"] = legacy });
            Assert.IsTrue((await Until(engine, "home", scripts)).GetBoolean("upgrade_required"));
            engine.Dispatch(new() { ["op"] = "start_chat", ["preset"] = compatible });
            var loaded = await Until(engine, "loaded", scripts);
            Assert.AreEqual(compatible, loaded.GetString("preset"));
            Assert.IsFalse(loaded.GetBoolean("upgrade_required"));

            // The repair gate survives edits and a restart until verification.
            workspace.UsePreset(legacy);
            legacyConfig.GetObject("agentTemplates")["chat"] = AgentTemplate.BaseUrl("chat");
            workspace.CommitConfig(legacyConfig);
            Assert.IsTrue(new Workspace(root, false).NeedsUpgrade(legacy));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task PresetOpeningRunsAsPrivateSystemInputOnceForNewChats(bool agenticSearch)
    {
        var root = NewRoot();
        var workspace = new Workspace(root);
        var preset = workspace.InitialPreset().Id;
        workspace.UsePreset(preset);
        const string privateSetup = "Greet the user as the keeper of the lunar greenhouse.";
        var config = (JsonObject)workspace.Config.DeepClone();
        config["agentic_search"] = agenticSearch;
        config.GetObject("chat_agent")["greeting_system_message"] = privateSetup;
        workspace.CommitConfig(config);
        await using var engine = new Engine(root);
        using var scripts = new PluginScripts();
        Configure(engine);
        await Until(engine, "ready", scripts);
        Assert.AreEqual(0, engine.Workspace.Chats(preset).Count, "Opening the app does not create a conversation.");

        var chat = "";
        engine.Dispatch(new() { ["op"] = "start_chat", ["preset"] = preset });
        var openingRequest = await NextModel(engine, scripts, item =>
        {
            if (item.GetString("kind") == "loaded") chat = item.GetObject("chat").GetString("id");
            Assert.IsFalse(item.GetString("kind") is "system" or "user", "The setup must stay hidden.");
        });
        var opening = JsonValues.ParseObject(openingRequest.GetString("body")).GetArray("messages");
        Assert.IsTrue(opening.Any(message => message.GetString("role") == "system" &&
            message.GetString("content").Contains(privateSetup, StringComparison.Ordinal)));
        Reply(engine, openingRequest, "Welcome to the greenhouse.");
        await Until(engine, "completed", scripts);
        AssertCanonicalUuid(chat);

        engine.Dispatch(new() { ["op"] = "select_chat", ["preset"] = preset, ["id"] = chat });
        var loaded = (await Until(engine, "loaded", scripts)).GetObject("chat").GetArray("blocks");
        Assert.IsTrue(loaded.Any(block => block.GetString("content") == "Welcome to the greenhouse."));
        Assert.IsFalse(loaded.Any(block => block.GetString("content").Contains(privateSetup, StringComparison.Ordinal)));
        engine.Dispatch(new() { ["op"] = "message", ["preset"] = preset, ["chat"] = chat, ["text"] = "Show me the plants." });
        var followUp = await NextModel(engine, scripts);
        var messages = JsonValues.ParseObject(followUp.GetString("body")).GetArray("messages");
        Assert.AreEqual("Show me the plants.", messages.Last().GetString("content"), "Reopening did not start another greeting.");
        Assert.AreEqual(1, messages.Count(message => message.GetString("content").Contains(privateSetup, StringComparison.Ordinal)));
        Reply(engine, followUp, "Follow me.");
        await Until(engine, "completed", scripts);
    }

    [TestMethod]
    public async Task HomeStartsWithoutConversationAndDeletionRemovesChatAndPresetFromCatalog()
    {
        var root = NewRoot();
        await using var engine = new Engine(root);
        var preset = engine.Workspace.PresetId;
        AssertCanonicalUuid(preset);
        engine.Dispatch(new() { ["op"] = "home", ["preset"] = preset });
        await Until(engine, "home");
        Assert.AreEqual("", engine.Workspace.ChatId);
        Assert.IsFalse(Directory.Exists(Path.Combine(root, "conversations")));

        engine.Dispatch(new() { ["op"] = "system_message", ["text"] = "System note" });
        await Until(engine, "system");
        var chat = engine.Workspace.ChatId;
        AssertCanonicalUuid(chat);
        engine.Dispatch(new() { ["op"] = "delete_chat", ["preset"] = preset, ["id"] = chat });
        await Until(engine, "deleted");
        Assert.AreEqual("", engine.Workspace.ChatId);
        Assert.IsFalse(RoomLibrary.Exists(Path.Combine(root, "conversations", preset, chat + ".json")));
        engine.Dispatch(new() { ["op"] = "delete_preset", ["preset"] = preset, ["id"] = preset });
        await Until(engine, "deleted");
        Assert.AreNotEqual(preset, engine.Workspace.PresetId);
        AssertCanonicalUuid(engine.Workspace.PresetId);
        engine.Dispatch(new() { ["op"] = "library_page" });
        Assert.AreEqual(1, (await Until(engine, "library_page")).GetArray("items").Count);
    }

    [TestMethod]
    public async Task CreatingAPresetStartsAnInvisibleBaseHookTurn()
    {
        await using var engine = new Engine(NewRoot(), seedDefaultPreset: false);
        using var scripts = new PluginScripts();
        Configure(engine);
        engine.Dispatch(new() { ["op"] = "create_preset", ["open"] = true, ["name"] = "Draft", ["locale"] = "zh-Hans" });
        var opened = await Until(engine, "preset_opened", scripts);
        Assert.AreEqual(0, opened.GetArray("blocks").Count);
        var request = await NextModel(engine, scripts, item =>
        {
            Assert.AreNotEqual("system", item.GetString("kind"), "Setup is private.");
            Assert.AreNotEqual("user", item.GetString("kind"), "No synthetic user bubble.");
        });
        var body = JsonValues.ParseObject(request.GetString("body"));
        var instruction = body.GetArray("messages").Skip(1).First();
        Assert.AreEqual("system", instruction.GetString("role"));
        StringAssert.Contains(instruction.GetString("content"), "zh-Hans");
        StringAssert.Contains(instruction.GetString("content"), "Ask one question at a time");
        StringAssert.Contains(instruction.GetString("content"), "preset-creation and roleplay-dialogue");
        Assert.DoesNotContain("SillyTavern", instruction.GetString("content"));
        Reply(engine, request, "你想创造一个什么样的世界？");
        await Until(engine, "completed", scripts);
        engine.Dispatch(new() { ["op"] = "open_preset", ["preset"] = opened.GetString("preset") });
        var reopened = await Until(engine, "preset_opened", scripts);
        var blocks = reopened.GetArray("blocks");
        var reply = blocks.Single(block => block.GetString("kind") != "reply_end" && block.GetString("tool") != "activateSkill");
        var boundary = blocks.Single(block => block.GetString("kind") == "reply_end");
        Assert.AreEqual("你想创造一个什么样的世界？", reply.GetString("content"));
        Assert.AreEqual(blocks.First().GetString("id"), boundary.GetString("first_block"));
        Assert.AreEqual(reply.GetString("content"), boundary.GetString("reply"));
        Assert.AreNotEqual("", boundary.GetString("version"));
        Assert.AreEqual("", engine.Workspace.ChatId);
    }

    [TestMethod]
    public async Task ReopeningADraftRequiresPresetAgentToCompleteSetup()
    {
        await using var engine = new Engine(NewRoot(), seedDefaultPreset: false);
        using var scripts = new PluginScripts();
        Configure(engine);
        engine.Dispatch(new() { ["op"] = "create_preset", ["open"] = true, ["name"] = "Draft" });
        var preset = (await Until(engine, "preset_opened", scripts)).GetString("preset");
        Reply(engine, await NextModel(engine, scripts), "What would you like to create?");
        await Until(engine, "completed", scripts);

        async Task AssertOpensDraft(string operation)
        {
            engine.Dispatch(new() { ["op"] = operation, ["preset"] = preset });
            var opened = await Until(engine, "preset_opened", scripts);
            Assert.IsTrue(opened.GetBoolean("selected"));
            Assert.AreEqual("draft", opened.GetObject("config").GetString("setup_status"));
            Assert.IsTrue(opened.GetArray("blocks").Any(item => item.GetString("content") == "What would you like to create?"));
            Assert.AreEqual("", engine.Workspace.ChatId);
        }

        foreach (var operation in new[] { "home", "select_chat", "start_chat" }) await AssertOpensDraft(operation);
        engine.Dispatch(new() { ["op"] = "message", ["preset"] = preset, ["text"] = "Try to start a chat." });
        StringAssert.Contains((await Until(engine, "error", scripts)).GetString("message"), "Finish setting up the preset");
        Assert.AreEqual("", engine.Workspace.ChatId);

        engine.Dispatch(new() { ["op"] = "message", ["agent"] = "preset", ["preset"] = preset, ["text"] = "Use a single character and delegated search." });
        ReplyTool(engine, await NextModel(engine, scripts), "exec",
            PresetScript.Edit("doc.chat_mode = 'character'; doc.search_enabled = true;"));
        Reply(engine, await NextModel(engine, scripts), "The experience is ready to review.");
        await Until(engine, "completed", scripts);
        await AssertOpensDraft("home");

        engine.Dispatch(new() { ["op"] = "message", ["agent"] = "preset", ["preset"] = preset, ["text"] = "Complete the setup." });
        ReplyTool(engine, await NextModel(engine, scripts), "exec", PresetScript.Edit("doc.setup_status = 'complete';"));
        var finished = await NextModel(engine, scripts);
        StringAssert.Contains(finished.GetString("body"), "staged");
        Reply(engine, finished, "The preset is ready.");
        await Until(engine, "completed", scripts);
        engine.Dispatch(new() { ["op"] = "home", ["preset"] = preset });
        Assert.AreEqual("complete", (await Until(engine, "home", scripts)).GetObject("config").GetString("setup_status"));
        engine.Dispatch(new() { ["op"] = "open_preset", ["preset"] = preset });
        var card = (await Until(engine, "preset_opened", scripts)).GetArray("blocks")
            .Single(block => block.GetString("open_ui_host_action") == "preset-home");
        StringAssert.Contains(card.GetString("open_ui"), "@ToAssistant(\"preset-home\")");
        engine.Dispatch(new() { ["op"] = "select_chat", ["preset"] = preset });
        Assert.AreNotEqual("", (await Until(engine, "loaded", scripts)).GetObject("chat").GetString("id"));
    }

    [TestMethod]
    public async Task PresetReadsAnAttachedCardAndResearchesWithoutCreatingARoom()
    {
        var root = NewRoot();
        var id = Guid.NewGuid().ToString("D");
        Directory.CreateDirectory(Path.Combine(root, "attachments"));
        File.WriteAllText(Path.Combine(root, "attachments", id), """{"name":"Mira","description":"Keeps a blue lantern."}""");
        await using var engine = new Engine(root);
        using var scripts = new PluginScripts();
        var preset = engine.Workspace.PresetId;
        engine.Dispatch(new() { ["op"] = "configure", ["provider"] = new JsonObject
            { ["url"] = WebUrl.Parse("http://fixture.invalid/v1")!.ToJson(), ["model"] = "fixture" },
            ["settings"] = new JsonObject { ["search_key"] = "test", ["search_url"] = WebUrl.Parse("https://research.fixture.invalid")!.ToJson() } });
        engine.Dispatch(new() { ["op"] = "_curl_available" });
        engine.Dispatch(new() { ["op"] = "message", ["agent"] = "preset", ["preset"] = preset, ["text"] = "Import my card.",
            ["attachments"] = new JsonArray(new JsonObject { ["id"] = id, ["name"] = "character.json", ["mime"] = "application/json" }) });

        var model = await NextModel(engine, scripts);
        Assert.IsTrue(Offers(model, "search"));
        Assert.IsTrue(Offers(model, "openUrl"));
        Assert.IsFalse(Offers(model, "realSearch"));
        Assert.IsFalse(Offers(model, "realFetch"));
        StringAssert.Contains(model.GetString("body"), MessageAttachments.AssetPrefix + id);

        ReplyTool(engine, model, "activateSkill", new() { ["name"] = "Workspace" });
        var withContainer = await NextModel(engine, scripts);
        Assert.IsFalse(Offers(withContainer, "export_asset"));
        ReplyTool(engine, withContainer, "activateSkill", new() { ["name"] = "Curl" });
        var withCurl = await NextModel(engine, scripts);
        Assert.IsTrue(Offers(withCurl, "run"));
        ReplyTool(engine, withCurl, "activateSkill", new() { ["name"] = "Assets" });
        ReplyTool(engine, await NextModel(engine, scripts), "exec", new()
        {
            ["code"] = "return await api.Ripgrep.search({asset: " + JsonValues.Serialize(AssetUrlValue.Write(MessageAttachments.AssetPrefix + id)) + ", pattern: 'Keeps a blue lantern'});"
        });
        var card = await NextModel(engine, scripts);
        StringAssert.Contains(card.GetString("body"), "Keeps a blue lantern");

        const string url = "https://lore.fixture.invalid/lantern";
        ReplyTool(engine, card, "search", new() { ["query"] = "Lantern lore" });
        var apiSearch = await NextModel(engine, scripts);
        Assert.AreEqual("https://research.fixture.invalid/v1/tools/search", SkillUrlValue.Read(apiSearch["url"], "web"));
        engine.Dispatch(new() { ["op"] = "io_reply", ["id"] = apiSearch.GetString("id"), ["done"] = true,
            ["data"] = """{"results":[{"url":"https://lore.fixture.invalid/lantern","title":"Lantern lore","snippet":"Harbor signal"}]}""" });
        var hits = await NextModel(engine, scripts);
        StringAssert.Contains(hits.GetString("body"), "Harbor signal");
        ReplyTool(engine, hits, "openUrl", new() { ["url"] = WebUrl.Parse(url)!.ToJson() });
        var apiFetch = await NextModel(engine, scripts);
        Assert.AreEqual("https://research.fixture.invalid/v1/tools/fetch", SkillUrlValue.Read(apiFetch["url"], "web"));
        engine.Dispatch(new() { ["op"] = "io_reply", ["id"] = apiFetch.GetString("id"), ["done"] = true,
            ["data"] = """{"title":"Lantern lore","content":"Blue lanterns signal safe harbor."}""" });
        var page = await NextModel(engine, scripts);
        var lastTool = JsonValues.ParseObject(page.GetString("body")).GetArray("messages").Last(item => item.GetString("role") == "tool");
        var document = JsonValues.ParseObject(lastTool.GetString("content"));
        StringAssert.Contains(document.GetString("content"), "Blue lanterns signal safe harbor");
        ReplyTool(engine, page, "openUrl", new() { ["url"] = WebUrl.Parse(url)!.ToJson() });
        var cached = await NextModel(engine, scripts);
        StringAssert.EndsWith(SkillUrlValue.Read(cached["url"], "web"), "/chat/completions");
        var cachedPage = JsonValues.ParseObject(JsonValues.ParseObject(cached.GetString("body")).GetArray("messages")
            .Last(item => item.GetString("role") == "tool").GetString("content"));
        Assert.IsTrue(ResearchAssets.IsUrl(document.GetObject("assetUrl").GetString("href")));
        Assert.AreEqual(document.GetObject("assetUrl").GetString("href"), cachedPage.GetObject("assetUrl").GetString("href"));
        Assert.IsFalse(cachedPage.ContainsKey("asset_url"));
        ReplyTool(engine, cached, "exec",
            PresetScript.Edit("doc.instructions = 'You are Mira and carry a blue lantern.';", store: "template"));
        Reply(engine, await NextModel(engine, scripts), "I imported Mira.");
        await Until(engine, "completed", scripts);

        Assert.AreEqual("You are Mira and carry a blue lantern.", engine.Workspace.AgentPrompt("chat"));
        Assert.AreEqual("", engine.Workspace.ChatId);
        Assert.IsFalse(Directory.Exists(Path.Combine(root, "conversations")));
        using var database = MemoryDb.ReadOnly(SessionFiles.PresetDatabase(SessionFiles.PresetDirectory(root, preset)));
        var presetState = JsonValues.ParseObject(database.Get(PresetResearch.StateKey) ?? "{}");
        Assert.IsFalse(presetState.ContainsKey("pages"));
        Assert.IsFalse(presetState.ContainsKey("search_cache"));
        Assert.IsFalse(presetState.ContainsKey(ResearchAssets.Index));
        var cache = new PresetResearch(engine.Workspace, database).EnsureSearchCache();
        Assert.AreEqual(SearchCache.PresetLocation(root, preset), cache.FilePath);
        var retainedPage = cache.GetPage(url)!;
        Assert.AreEqual("Blue lanterns signal safe harbor.", retainedPage.GetString("content"));
        var assetUrl = AssetUrlValue.Read(retainedPage["assetUrl"]);
        Assert.AreEqual(document.GetObject("assetUrl").GetString("href"), assetUrl);
        var research = new ResearchAssets(engine.Workspace, new(), new PresetResearch(engine.Workspace, database));
        Assert.AreEqual("Blue lanterns signal safe harbor.", research.DocumentAt(assetUrl).GetString("content"));
        Assert.IsFalse(research.Open(assetUrl).Writable);
        Assert.ThrowsExactly<UnauthorizedAccessException>(() =>
            research.WriteEntry(assetUrl, new() { ["body"] = "# Changed" }, default));
    }

    [TestMethod]
    public async Task NewPresetCanBeNamedAndReopenedWithoutCreatingAChat()
    {
        var root = NewRoot();
        await using var engine = new Engine(root);
        using var scripts = new PluginScripts();
        var initialPreset = engine.Workspace.PresetId;
        Configure(engine);
        engine.Dispatch(new() { ["op"] = "create_preset", ["name"] = "New preset", ["open"] = true, ["interview"] = false });
        var created = await Until(engine, "preset_opened");
        var preset = created.GetString("preset");
        Assert.IsTrue(created.GetBoolean("created"));
        Assert.AreNotEqual(initialPreset, preset);
        AssertCanonicalUuid(preset);
        Assert.AreEqual("", engine.Workspace.ChatId);
        Assert.AreEqual(0, created.GetArray("blocks").Count);

        engine.Dispatch(new() { ["op"] = "message", ["preset"] = preset, ["agent"] = "preset",
            ["text"] = "Create an undersea research station preset called Pelagic." });
        var first = await Until(engine, "http_request");
        ReplyTool(engine, first, "exec", PresetScript.Edit("doc.name = 'Pelagic';"));
        var second = await NextModel(engine, scripts);
        StringAssert.Contains(second.GetString("body"), "staged");
        Reply(engine, second, "Pelagic is ready.");
        var changed = await Until(engine, "preset_config");
        Assert.AreEqual("Pelagic", changed.GetObject("config").GetString("name"));
        Assert.AreEqual("", engine.Workspace.ChatId);
        Assert.IsFalse(Directory.Exists(Path.Combine(root, "conversations")));

        engine.Dispatch(new() { ["op"] = "library_page", ["limit"] = 30 });
        var presetRows = (await Until(engine, "library_page")).GetArray("items");
        Assert.AreEqual("Pelagic", presetRows.Single(row => row.GetString("id") == preset).GetString("name"));
        engine.Dispatch(new() { ["op"] = "home", ["preset"] = preset });
        await Until(engine, "home");
        engine.Dispatch(new() { ["op"] = "open_preset", ["preset"] = preset });
        var reopened = await Until(engine, "preset_opened");
        Assert.IsTrue(reopened.GetArray("blocks").Any(block => block.GetString("content") == "Pelagic is ready."));
        Assert.AreEqual("", engine.Workspace.ChatId);
        Assert.IsFalse(Directory.Exists(Path.Combine(root, "conversations")));

        engine.Dispatch(new() { ["op"] = "select_chat", ["preset"] = preset });
        var loaded = await Until(engine, "loaded");
        Assert.IsTrue(loaded.GetObject("chat").GetArray("blocks").Any(block =>
            block.GetString("content") == "Pelagic is ready."));
        engine.Dispatch(new() { ["op"] = "home", ["preset"] = initialPreset });
        await Until(engine, "home");
        engine.Dispatch(new() { ["op"] = "open_preset", ["preset"] = initialPreset });
        Assert.AreEqual(0, (await Until(engine, "preset_opened")).GetArray("blocks").Count);
    }

    [TestMethod]
    public async Task PresetProcessesPersistedWorkerReportsAfterRestart()
    {
        var root = NewRoot();
        var preset = new Workspace(root).InitialPreset().Id;
        var database = SessionFiles.PresetDatabase(SessionFiles.PresetDirectory(root, preset));
        using (var db = new MemoryDb(database))
        {
            AgentSession.QueueSystemMessage(db, "plugin-agent-finished", "PluginAgent task status update. Worker A finished.");
            AgentSession.QueueSystemMessage(db, "plugin-agent-failed", "PluginAgent task status update. Worker B failed.");
        }
        await using var engine = new Engine(root);
        using var scripts = new PluginScripts();
        Configure(engine);
        var request = await NextModel(engine, scripts);
        var messages = JsonValues.ParseObject(request.GetString("body")).GetArray("messages");
        var reports = messages.Where(message => message.GetString("role") == "system" &&
            message.GetString("content").StartsWith("PluginAgent task status update.", StringComparison.Ordinal)).ToArray();
        Assert.HasCount(2, reports);
        Assert.IsTrue(reports.Any(message => message.GetString("content").EndsWith("Worker A finished.", StringComparison.Ordinal)));
        Assert.IsTrue(reports.Any(message => message.GetString("content").EndsWith("Worker B failed.", StringComparison.Ordinal)));
        Reply(engine, request, "I received both reports.");
        await Until(engine, "completed", scripts);
        using var saved = MemoryDb.ReadOnly(database);
        Assert.IsFalse(AgentSession.HasPendingSystemMessages(saved));
    }

    [TestMethod]
    public async Task PresetAppearanceOnlyAcceptsOwnedMediaAndRepairsSavedDiagnostics()
    {
        var root = NewRoot();
        await using var engine = new Engine(root);
        using var signer = Certificate();
        Configure(engine);
        engine.Dispatch(new() { ["op"] = "create_preset", ["name"] = "Backdrop", ["open"] = true, ["interview"] = false });
        var preset = (await Until(engine, "preset_opened")).GetString("preset");

        string PackBackground(string id, string owner) => Pack(root, id, signer, $$"""
            {"id":"{{id}}","packageName":"test.{{id}}","name":"Backdrop","apiVersion":2,"presetId":"{{owner}}","entry":"index.js",
             "assets":[{"id":"scene","type":"file","path":"scene.bin","mimeType":"image/png",
                        "backgroundVariants":{"square":"square","landscape":"wide","portrait":"tall"} },
                       {"id":"square","type":"file","path":"square.bin","mimeType":"image/png"},
                       {"id":"wide","type":"file","path":"wide.bin","mimeType":"image/jpeg"},
                       {"id":"tall","type":"file","path":"tall.bin","mimeType":"image/webp"},
                       {"id":"text","type":"file","path":"scene.bin","mimeType":"text/plain"}]}
            """, "globalThis.handlers = {};", folder =>
        {
            File.WriteAllText(Path.Combine(folder, "scene.bin"), "backdrop");
            File.WriteAllText(Path.Combine(folder, "square.bin"), "square");
            File.WriteAllText(Path.Combine(folder, "wide.bin"), "landscape");
            File.WriteAllText(Path.Combine(folder, "tall.bin"), "portrait");
        });
        const string background = "minirp://assets/test.owned/scene";
        using var scripts = new PluginScripts();
        foreach (var archive in new[] { PackBackground("owned", preset), PackBackground("foreign", Guid.NewGuid().ToString()) })
        {
            engine.Dispatch(new() { ["op"] = "plugin_install", ["path"] = archive });
            await Until(engine, "plugin");
        }

        engine.Dispatch(new() { ["op"] = "message", ["agent"] = "preset", ["text"] = "Set my chat background." });
        var request = await Until(engine, "http_request");
        string Result(JsonObject response) => JsonValues.ParseObject(response.GetString("body")).GetArray("messages")
            .Last(message => message.GetString("role") == "tool").GetString("content");
        async Task<JsonObject> Call(string tool, JsonObject args)
        {
            ReplyTool(engine, request, tool, args);
            return request = await NextModel(engine, scripts);
        }
        Task<JsonObject> Appearance(JsonObject values) => Call("exec", PresetScript.Edit(
            "doc.appearance = {...doc.appearance,...input};", values, result: "db.diagnostic ?? (await read()).appearance"));
        var listed = Result(await Call("exec", PresetScript.Edit("", store: "catalog", result: "doc.backgrounds")));
        StringAssert.Contains(listed, background);
        Assert.IsFalse(listed.Contains("test.foreign", StringComparison.Ordinal));
        Assert.IsFalse(listed.Contains("/text", StringComparison.Ordinal));
        var choice = JsonNode.Parse(listed)!.AsArray().Single()!.AsObject();
        Assert.AreEqual("minirp://assets/test.owned/tall", AssetUrlValue.Read(choice.GetObject("variants")["portrait"]));
        StringAssert.Contains(Result(await Appearance(new() { ["background_url"] = AssetUrlValue.Write("minirp://assets/test.foreign/scene") })),
            "owned by this preset");
        StringAssert.Contains(Result(await Appearance(new() { ["background_url"] = AssetUrlValue.Write("minirp://assets/test.owned/text") })),
            "Choose a declared image");
        var staged = JsonValues.ParseObject(Result(await Appearance(new() { ["background_url"] = AssetUrlValue.Write(background) })));
        Assert.AreEqual(background, AssetUrlValue.Read(staged["background_url"]), staged.ToJsonString());
        Assert.IsFalse(staged.ContainsKey("background_blur"));
        var edited = JsonValues.ParseObject(Result(await Appearance(new() { ["background_blur"] = false, ["theme_color"] = "#2277bc" })));
        Assert.AreEqual(background, AssetUrlValue.Read(edited["background_url"]), edited.ToJsonString());
        Assert.IsFalse(edited.GetBoolean("background_blur", true));
        Assert.AreEqual("#2277BC", edited.GetString("theme_color"));
        Reply(engine, request, "Backdrop saved.");
        await Until(engine, "preset_config");

        engine.Dispatch(new() { ["op"] = "home", ["preset"] = preset });
        var restored = (await Until(engine, "home")).GetObject("config").GetObject("appearance");
        Assert.AreEqual(background, AssetUrlValue.Read(restored["background_url"]));
        foreach (var (frame, mime, content) in new[]
        {
            ("", "image/png", "backdrop"), ("square", "image/png", "square"),
            ("landscape", "image/jpeg", "landscape"), ("portrait", "image/webp", "portrait"),
        })
        {
            engine.Dispatch(new() { ["op"] = "preset_background_open", ["preset"] = preset, ["url"] = AssetUrlValue.Write(background), ["frame"] = frame });
            var source = (await Until(engine, "asset_result")).GetObject("result");
            Assert.AreEqual(mime, source.GetString("mimeType"));
            var handle = source.GetString("handle");
            engine.Dispatch(new() { ["op"] = "asset_pull", ["handle"] = handle });
            var part = (await Until(engine, "asset_result")).GetObject("result");
            CollectionAssert.AreEqual(System.Text.Encoding.UTF8.GetBytes(content), engine.Port.TakeBinary(part.GetString("transfer")));
            engine.Dispatch(new() { ["op"] = "asset_close", ["handle"] = handle });
            await Until(engine, "asset_result");
        }
    }

    [TestMethod]
    public async Task SendingAsSystemFromHomeAcknowledgesTheInputAndRequestsAReply()
    {
        await using var engine = new Engine(NewRoot());
        Configure(engine);
        engine.Dispatch(new() { ["op"] = "message", ["role"] = "system",
            ["text"] = "Answer in French.", ["request"] = "send-from-home" });
        JsonObject? receipt = null;
        JsonObject? request = null;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (request is null)
        {
            foreach (var item in engine.Poll().OfType<JsonObject>())
            {
                var kind = item.GetString("kind");
                Assert.AreNotEqual("error", kind, item.GetString("message"));
                if (kind == "message_accepted") receipt = item;
                if (kind == "http_request") request = item;
            }
            if (request is null) await Task.Delay(8, timeout.Token);
        }
        Assert.IsNotNull(receipt);
        Assert.AreEqual("send-from-home", receipt.GetString("request"));
        Assert.AreEqual(engine.Workspace.ChatId, receipt.GetString("chat"));
        var messages = JsonValues.ParseObject(request.GetString("body")).GetArray("messages");
        Assert.AreEqual("system", messages[^2].GetString("role"));
        Assert.AreEqual("Answer in French.", messages[^2].GetString("content"));
        Assert.AreEqual("user", messages[^1].GetString("role"));
        Reply(engine, request, "Bonjour");
        Assert.AreEqual("Bonjour", (await Until(engine, "completed")).GetString("text"));
        Assert.AreEqual("system", engine.Workspace.Chat.GetArray("messages")[0].GetString("role"));
    }

    [TestMethod]
    public void ReopeningRoomNotifiesEnvironmentIfReadingEndedWhileClosed()
    {
        var world = new Workspace(NewRoot(), seedDefaultPreset: false);
        world.Config["copilot"] = new JsonObject { ["enabled"] = true };
        world.Chat["_copilot"] = new JsonObject { ["status_read_until_ms"] = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - 1 };
        var transitions = new List<bool>();
        try
        {
            world.Pacing.ObservePause(transitions.Add, lastReportedPause: true);
            world.Pacing.Changed();
            CollectionAssert.AreEqual(new[] { false }, transitions);
        }
        finally { world.Pacing.StopObserving(); }
    }

    [TestMethod]
    public async Task PluginPresetScopeFiltersSettingsAndHarnessAndPersistsAcrossRestarts()
    {
        var root = NewRoot();
        var workspace = new Workspace(root);
        var initialPreset = workspace.InitialPreset().Id;
        var outpost = workspace.CreatePreset("Outpost");
        workspace.Select(outpost, null);
        workspace.Save();
        var room = workspace.ChatId;
        using (var sessionDb = new MemoryDb(SessionFiles.Conversation(workspace.ChatRoot, "chat")))
            sessionDb.Write("_context/history", """
                [{"role":"user","content":"Visible message"},
                 {"role":"system","_harness_delta":true,"content":"Internal change"},
                 {"role":"user","content":"No result submitted. Complete with a submission tool or fail_request."}]
                """, internalWrite: true);
        using var signer = Certificate();
        using var scripts = new PluginScripts();
        var path = Pack(root, "scoped", signer, """
            {"id":"scoped","packageName":"test.scoped","name":"Scoped","apiVersion":2,"entry":"index.js",
             "permissions":["harness.read"], "actions":{"handlers":{"run":"run"}},
             "hooks":{"plugin.command":"minirp://actions/test.scoped/hooks/run"},
             "settings":[{"key":"preview","type":"boolean","title":"Preview","default":true}]}
            """, PluginLibraryProbe.Source + """
            globalThis.handlers = { async run(event, api) {
              const presets = await sessionView(api, "presets", {limit: 10});
              let denied = false;
              if (api.Sessions.getPreset || api.Sessions.setPrompt || api.Sessions.setSearchMode)
                throw new Error("Preset data must use an authorized Library.");
              try { await sessionView(api, "rooms", {preset: event.excludedPreset}); } catch { denied = true; }
              const badIds = [
                ["readRoom", {room: "old-room"}],
                ["readChat", {chat: "bridge"}],
                ["listRooms", {preset: "00000000-0000-0000-0000-000000000000"}]
              ];
              const malformed = [];
              for (const [method, args] of badIds) {
                try { await sessionView(api, ({readRoom:"room",readChat:"chat",listRooms:"rooms"})[method], args); }
                catch (error) { if (String(error.message).includes("UUID")) malformed.push(method); }
              }
              const session = await sessionView(api, "session", {room:event.room});
              let roomConflict = false, participantDenied = false;
              try { await sessionView(api, "session", {room:event.room, chat:event.otherRoom}); }
              catch (error) { roomConflict = String(error.message).includes("same."); }
              try { await sessionView(api, "session", {room:event.room, participant:"ada"}); }
              catch (error) { participantDenied = String(error.message).includes("no character sessions"); }
              await fixtureRecord(api, {scope: "preset", key: "result", content: JSON.stringify({presets, denied, malformed, session, roomConflict, participantDenied})});
            } };
            """);

        await using (var engine = new Engine(root))
        {
            engine.Dispatch(new() { ["op"] = "plugin_install", ["path"] = path });
            await Until(engine, "plugin", scripts);
            engine.Dispatch(new() { ["op"] = "plugin_scope", ["id"] = "scoped",
                ["scope"] = new JsonObject { ["mode"] = "include", ["presets"] = new JsonArray(outpost) } });
            var plugins = await Until(engine, "plugins", scripts);
            Assert.IsFalse(plugins.GetArray("items").Where(item => item.GetBoolean("builtIn"))
                .Any(item => item.GetObject("scope").GetString("mode") != "global"));
            engine.Dispatch(new() { ["op"] = "home", ["preset"] = initialPreset });
            await Until(engine, "home", scripts);
            engine.Dispatch(new() { ["op"] = "plugin_settings" });
            Assert.IsFalse((await Until(engine, "plugin_settings", scripts)).GetArray("items")
                .Any(item => item.GetString("plugin") == "scoped"));
        }

        await using var reloaded = new Engine(root);
        reloaded.Dispatch(new() { ["op"] = "plugins_list" });
        var installed = (await Until(reloaded, "plugins", scripts)).GetArray("items")
            .Single(item => item.GetString("id") == "scoped");
        Assert.AreEqual("include", installed.GetObject("scope").GetString("mode"));
        reloaded.Dispatch(new() { ["op"] = "home", ["preset"] = outpost });
        await Until(reloaded, "home", scripts);
        reloaded.Dispatch(new() { ["op"] = "plugin_settings" });
        Assert.IsTrue((await Until(reloaded, "plugin_settings", scripts)).GetArray("items")
            .Any(item => item.GetString("plugin") == "scoped"));

        reloaded.Dispatch(new() { ["op"] = "plugin_command", ["id"] = "scoped",
            ["arguments"] = new JsonObject { ["excludedPreset"] = initialPreset, ["room"] = room, ["otherRoom"] = WorkspaceIds.New() } });
        var db = new PluginLibraryProbe(root, "test.scoped", signer, outpost);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        string? text;
        while ((text = db.Get("result")) is null)
        {
            foreach (var item in reloaded.Poll().OfType<JsonObject>()) Process(reloaded, item, scripts, deadline.Token);
            await Task.Delay(8, deadline.Token);
        }
        var result = JsonValues.ParseObject(text);
        Assert.IsTrue(result.GetBoolean("denied"));
        Assert.IsTrue(result.GetBoolean("roomConflict"));
        Assert.IsTrue(result.GetBoolean("participantDenied"));
        Assert.AreEqual("Visible message", result.GetArray("session").Single().GetString("text"));
        Assert.AreEqual(outpost, result.GetArray("presets").Single().GetString("id"));
        CollectionAssert.AreEquivalent(new[] { "readRoom", "readChat", "listRooms" },
            result.GetArray("malformed").Select(item => JsonValues.GetText(item)).ToArray());
    }

    [TestMethod]
    public async Task DeclaredTemplateCanBeReadEditedAndAssignedWithinItsPreset()
    {
        var root = NewRoot();
        var world = new Workspace(root);
        world.UsePreset(world.InitialPreset().Id);
        using var signer = Certificate();
        const string url = "minirp://assets/test.templates/editor";
        var archive = Pack(root, "templates", signer, """
            {"id":"templates","name":"Templates","apiVersion":2,"packageName":"test.templates","entry":"index.js",
             "agentTemplates":["minirp://assets/test.templates/editor"],
             "assets":[{"id":"editor","type":"file","path":"editor.library","mimeType":"application/vnd.sqlite3","accessibility":"public"}]}
            """, "globalThis.handlers = {};", dir => File.WriteAllBytes(Path.Combine(dir, "editor.library"),
                LibraryDb.Document("template", new() { ["role"] = "temporary", ["name"] = "Editor", ["instructions"] = "Review the supplied draft." })));
        await using var runtime = new PluginRuntime(root, new HostPort(_ => { }), _ => { },
            (_, _, _, _, _) => Task.FromResult<JsonNode?>(null));
        runtime.Load();
        var installed = runtime.Install(archive, inspect: false, initialScope: PluginScope.Include(world.PresetId));
        var token = CancellationToken.None;
        var staged = (JsonObject)world.Config.DeepClone();
        using var mount = new PresetContainer(world, null, runtime, staged);
        var tools = new AgentSkill.Turn([mount.Editing()]);
        Assert.IsFalse(tools.Offers("edit_agent_template"));
        Assert.IsFalse(tools.Offers("set_value"));
        var container = await tools.ManagedFile("getContainer", new(), token);
        async Task<string> Open(string path)
        {
            var file = await tools.ManagedFile("getFile", new() { ["container"] = container!.DeepClone(), ["path"] = path }, token);
            return JsonValues.GetText(await tools.ManagedFile("open", new() { ["file"] = file }, token));
        }
        async Task<JsonObject> Read(string handle, string store)
        {
            using var bridge = new AgentLibraryBridge(async (url, ct) => await tools.LibraryFile(url, ct) ?? throw new UnauthorizedAccessException());
            var scoped = new LibraryProjectionFixture.Invocation(bridge, handle, token);
            await scoped.Start("readonly", store);
            var value = await scoped.Call("get", new() { ["store"] = store, ["key"] = "root" });
            await scoped.Finish();
            return value!.AsObject();
        }
        async Task Write(string handle, string store, JsonObject value)
        {
            using var bridge = new AgentLibraryBridge(async (url, ct) => await tools.LibraryFile(url, ct) ?? throw new UnauthorizedAccessException());
            var scoped = new LibraryProjectionFixture.Invocation(bridge, handle, token);
            await scoped.Start("readwrite", store);
            await scoped.Call("put", new() { ["store"] = store, ["key"] = "root", ["value"] = value.DeepClone() });
            await scoped.Finish();
        }
        var catalog = await Open("catalog.library");
        Assert.IsTrue((await Read(catalog, "catalog")).GetArray("templates").Any(item => AssetUrlValue.Read(item) == url));
        await tools.ManagedFile("close", new() { ["url"] = catalog }, token);
        await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(() => Read(catalog, "catalog"));
        var presetFile = await Open("preset.library");
        await Assert.ThrowsExactlyAsync<IOException>(() => Open("preset.library"));
        var document = await Read(presetFile, "preset");
        document.GetObject("agentTemplates")["temporary"] = AssetUrlValue.Write(url);
        await Write(presetFile, "preset", document);
        await tools.ManagedFile("close", new() { ["url"] = presetFile }, token);
        var handle = await Open("templates/temporary.library");
        var copy = await Read(handle, "template");
        copy["instructions"] = "Check chronology.";
        await Write(handle, "template", copy);
        var local = AssetUrlValue.Read((await Read(handle, "template"))["url"]);
        await tools.ManagedFile("close", new() { ["url"] = handle }, token);
        Assert.AreEqual(local, AssetUrlValue.Read(staged.GetObject("agentTemplates")["temporary"]));
        Assert.AreNotEqual(local, AssetUrlValue.Read(world.Config.GetObject("agentTemplates")["temporary"]));
        world.CommitConfig(staged);
        Assert.AreEqual("Check chronology.", (await AgentTemplate.Resolve(local, world, world.Config, runtime, token)).Instructions);
        Assert.AreEqual("Review the supplied draft.", (await runtime.ReadAgentTemplate(url, world.PresetId, token)).Instructions);
        foreach (var role in AgentTemplate.Roles)
        {
            var source = await runtime.ReadAgentTemplate(AgentTemplate.BaseUrl(role), world.PresetId, token);
            Assert.AreEqual(AgentTemplate.BuiltIn(role), source);
            var factory = new AgentSession.Factory(new HostPort(_ => { }), runtime, null, () => "");
            using var session = factory.Open(source, ":memory:", () => throw new AssertFailedException(),
                () => new JsonObject { ["agent"] = role }, _ => { });
            Assert.AreSame(source, session.Template);
        }
        var other = world.CreatePreset("Other");
        await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(() => runtime.ReadAgentTemplate(url, other, token));
        var assigned = (JsonObject)world.Config.DeepClone();
        assigned.GetObject("agentTemplates")["temporary"] = AssetUrlValue.Write(url);
        Assert.AreEqual(url, (await AgentTemplate.Assigned("temporary", world, assigned, runtime, token)).Url);
        runtime.SetEnabled(installed.Id, false, new() { ["preset"] = world.PresetId });
        await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(() => runtime.ReadAgentTemplate(url, world.PresetId, token));
        Assert.AreEqual(AgentTemplate.BuiltIn("temporary"), await AgentTemplate.Assigned("temporary", world, assigned, runtime, token));
        Assert.AreEqual(url, AssetUrlValue.Read(assigned.GetObject("agentTemplates")["temporary"]));
        runtime.SetEnabled(installed.Id, true, new() { ["preset"] = world.PresetId });
        Assert.AreEqual(url, (await AgentTemplate.Assigned("temporary", world, assigned, runtime, token)).Url);
        Assert.AreEqual("Check chronology.", (await AgentTemplate.Resolve(local, world, world.Config, runtime, token)).Instructions);
    }
}
