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
public sealed partial class PresetExtensionFlowTests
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
        var greetingInstructions = instruction.GetString("content");
        StringAssert.Contains(greetingInstructions, "zh-Hans");
        StringAssert.Contains(greetingInstructions, "Ask one question at a time");
        StringAssert.Contains(greetingInstructions, "preset-creation and roleplay-dialogue");
        StringAssert.Contains(greetingInstructions, "In this first reply, explicitly offer to import and adapt presets");
        StringAssert.Contains(greetingInstructions, "SillyTavern, RisuAI, Talemate, or other roleplaying apps");
        StringAssert.Contains(greetingInstructions, "attach the exported material here");
        const string greeting = "我可以帮你把 SillyTavern、RisuAI、Talemate 或其他角色扮演应用导出的预设、设定文档和角色卡导入 MiniRP。把文件附在这里就好。你想体验什么样的故事？";
        Reply(engine, request, greeting);
        await Until(engine, "completed", scripts);
        engine.Dispatch(new() { ["op"] = "open_preset", ["preset"] = opened.GetString("preset") });
        var reopened = await Until(engine, "preset_opened", scripts);
        var blocks = reopened.GetArray("blocks");
        var reply = blocks.Single(block => block.GetString("kind") != "reply_end" && block.GetString("tool") != "activateSkill");
        var boundary = blocks.Single(block => block.GetString("kind") == "reply_end");
        Assert.AreEqual(greeting, reply.GetString("content"));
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
}
