using System.Text.Json.Nodes;
using MiniRP.Desktop;

namespace MiniRP.Core.Tests;

[TestClass]
public sealed class CodeModeLibraryTests
{
    [TestMethod]
    public void LibraryTransportRequiresAnExecutionScope()
    {
        foreach (var method in new[] { "open", "begin", "commit", "abort", "get", "put", "close" })
            Assert.ThrowsExactly<UnauthorizedAccessException>(() => AgentLibraryBridge.RequireGuestScope(method, new()));
        AgentLibraryBridge.RequireGuestScope("open", new() { ["scope"] = "readonly" });
        AgentLibraryBridge.RequireGuestScope("commit", new() { ["scopeId"] = WorkspaceIds.New() });
    }

    [TestMethod]
    public async Task RealPresetAgentWritesAndReadsSessionMemory()
    {
        var root = ExtensionTestFixtures.NewRoot();
        await using var engine = new Engine(root);
        using var scripts = new PluginScripts();
        ExtensionTestFixtures.Configure(engine);
        engine.Dispatch(new() { ["op"] = "message", ["agent"] = "preset", ["text"] = "Remember a fixture." });
        var request = await ExtensionTestFixtures.NextModel(engine, scripts);
        ExtensionTestFixtures.ReplyTool(engine, request, CodeMode.Name, new() { ["code"] = """
            const url = await api.Storage.getLibrary("memory");
            {
                const reader = api.Library.watch(url)[Symbol.asyncIterator]();
                const change = reader.next();
                {
                    await using edit = await api.Library.transform(url);
                    await edit.put("notes", {content:"automatically committed"}, "automatic");
                }
                {
                    await using check = await api.Library.read(url);
                    if ((await check.get("notes", "automatic")).content !== "automatically committed")
                        throw new Error("Disposal did not commit the successful write.");
                }
                await using write = await api.Library.transform(url);
                await write.put("notes", {content:"fixture memory"}, "fixture"); await write.finish();
                const update = await change;
                await reader.return();
                if (update.value.url.href !== url.href || update.value.kind !== "invalidate")
                    throw new Error("Wrong Library change source.");
            }
            await using read = await api.Library.read(url);
            const note = await read.get("notes", "fixture"); await read.finish();
            const found = await api.Ripgrep.search({asset:url, pattern:"fixture memory"});
            return note.content + ":" + found.total;
            """ });
        request = await ExtensionTestFixtures.NextModel(engine, scripts);
        var history = JsonValues.ParseObject(request.GetString("body")).GetArray("messages");
        Assert.AreEqual("fixture memory:1", history.Last(item => item.GetString("role") == "tool").GetString("content"));
        ExtensionTestFixtures.Reply(engine, request, "Remembered.");
        await ExtensionTestFixtures.Until(engine, "completed", scripts);
    }

    [TestMethod]
    public async Task ChatReadsUserAttachmentFromItsHistoryAfterTheUploadIsRemoved()
    {
        var root = ExtensionTestFixtures.NewRoot();
        using var scripts = new PluginScripts();
        await using var engine = new Engine(root);
        ExtensionTestFixtures.Configure(engine);
        engine.Dispatch(new() { ["op"] = "select_chat", ["preset"] = engine.Workspace.PresetId });
        await ExtensionTestFixtures.Until(engine, "ready", scripts);
        var id = WorkspaceIds.New();
        var href = MessageAttachments.AssetPrefix + id;
        var source = Path.Combine(Directory.CreateDirectory(Path.Combine(root, "attachments")).FullName, id);
        var data = new byte[HistoryAttachments.ChunkSize + 7];
        data[0] = 11;
        data[^1] = 29;
        File.WriteAllBytes(source, data);
        engine.Dispatch(new() { ["op"] = "message", ["text"] = "Read my attachment.",
            ["attachments"] = new JsonArray(new JsonObject { ["id"] = id, ["name"] = "fixture.bin",
                ["mime"] = "application/octet-stream" }) });
        var request = await ExtensionTestFixtures.NextModel(engine, scripts);
        StringAssert.Contains(request.GetString("body"), "Attachments in this session's History Library");
        StringAssert.Contains(request.GetString("body"), href);
        File.Delete(source);
        ExtensionTestFixtures.ReplyTool(engine, request, "activateSkill", new() { ["name"] = "Assets" });
        request = await ExtensionTestFixtures.NextModel(engine, scripts);
        ExtensionTestFixtures.ReplyTool(engine, request, CodeMode.Name, new() { ["code"] = $$"""
            await using history = await api.Library.read(await api.Storage.getLibrary("history"));
            const file = await history.get("attachments", "{{href}}");
            await using asset = await api.Assets.openRead(file.assetUrl);
            const reader = asset.body.getReader();
            let total = 0, first = 0, last = 0;
            while (true) {
                const {value, done} = await reader.read();
                if (done) break;
                if (total === 0) first = value[0];
                total += value.length;
                last = value[value.length - 1];
            }
            return file.name + ":" + file.length + ":" + total + ":" + first + ":" + last;
            """ });
        request = await ExtensionTestFixtures.NextModel(engine, scripts);
        var result = JsonValues.ParseObject(request.GetString("body")).GetArray("messages").Last(message => message.GetString("role") == "tool");
        Assert.AreEqual($"fixture.bin:{data.Length}:{data.Length}:11:29", result.GetString("content"));
        ExtensionTestFixtures.Reply(engine, request, "Read both chunks.");
        await ExtensionTestFixtures.Until(engine, "completed", scripts);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task MemorySubscriptionSurvivesAHostReopenAndDeliversEachCommitOnce(bool legacyReference)
    {
        var root = ExtensionTestFixtures.NewRoot();
        string database;
        string preset;
        using var scripts = new PluginScripts();
        await using (var engine = new Engine(root))
        {
            ExtensionTestFixtures.Configure(engine);
            engine.Dispatch(new() { ["op"] = "message", ["agent"] = "preset", ["text"] = "Subscribe to memory changes." });
            ExtensionTestFixtures.ReplyTool(engine, await ExtensionTestFixtures.NextModel(engine, scripts), CodeMode.Name, new()
            {
                ["code"] = """
                    const url = await api.Storage.getLibrary("memory");
                    const flow = api.Library.watch(url);
                    const receipt = await api.Communications.subscribeFlow({flow});
                    if ((await api.Communications.subscribeFlow({flow})).id !== receipt.id) throw Error("Duplicate subscription");
                    const source = (await api.Communications.inboxStatus()).subscriptions.find(row => row.id === receipt.id).source;
                    if (source.type !== "library" || source.url.type !== "asset" || source.url.href !== url.href)
                        throw Error("The Library subscription did not report its AssetURL.");
                    return 'subscribed';
                    """
            });
            var request = await ExtensionTestFixtures.NextModel(engine, scripts);
            StringAssert.Contains(request.GetString("body"), "subscribed");
            ExtensionTestFixtures.Reply(engine, request, "Subscription saved.");
            await ExtensionTestFixtures.Until(engine, "completed", scripts);
            preset = engine.Workspace.PresetId;
            database = SessionFiles.PresetDatabase(SessionFiles.PresetDirectory(root, preset));
        }
        string key;
        using (var db = new MemoryDb(database))
        {
            var entry = db.Query("SELECT key, content FROM entries WHERE key GLOB ?", AgentHookJournal.Subscriptions + "*").Single();
            key = entry["key"];
            var cursor = JsonValues.ParseObject(entry["content"]);
            Assert.AreEqual(AgentSessionLibrary.MemoryUrl, AssetUrlValue.Read(cursor.GetObject("source")["url"]));
            if (legacyReference)
            {
                cursor["source"] = new JsonObject { ["type"] = "library", ["href"] = AgentSessionLibrary.MemoryUrl };
                db.WriteInternal((key, cursor.ToJsonString()));
            }
            db.Write("offline-note", "New value");
            Assert.HasCount(1, SessionNotifications.Pending(db).ToArray());
        }
        await using var reopened = new Engine(root, false, TimeProvider.System, preset);
        ExtensionTestFixtures.Configure(reopened);
        reopened.Dispatch(new() { ["op"] = "message", ["agent"] = "preset", ["text"] = "Read the Inbox." });
        var delivered = await ExtensionTestFixtures.NextModel(reopened, scripts);
        var messages = JsonValues.ParseObject(delivered.GetString("body")).GetArray("messages");
        Assert.HasCount(1, messages.Where(message => message.GetString("content").Contains("Flow notification.", StringComparison.Ordinal)).ToArray());
        ExtensionTestFixtures.Reply(reopened, delivered, "Memory updated.");
        await ExtensionTestFixtures.Until(reopened, "completed", scripts);
        using var saved = new MemoryDb(database);
        Assert.IsFalse(SessionNotifications.HasPending(saved));
        var stored = JsonValues.ParseObject(saved.Get(key)!);
        Assert.AreEqual(AgentSessionLibrary.MemoryUrl, AssetUrlValue.Read(stored.GetObject("source")["url"]));
    }

    [TestMethod]
    public void LibraryFlowRejectsAnUntypedOrMismatchedTransportAddress()
    {
        var href = AgentSessionLibrary.MemoryUrl;
        Assert.ThrowsExactly<ArgumentException>(() => FlowSession.Source.Read(new JsonObject { ["type"] = "library", ["href"] = href }));
        Assert.ThrowsExactly<ArgumentException>(() => FlowSession.Source.Read(new JsonObject { ["type"] = "library",
            ["url"] = new JsonObject { ["type"] = "web", ["href"] = href } }));
        Assert.AreEqual(new FlowSession.Source("library", href), FlowSession.Source.Read(new JsonObject
            { ["type"] = "library", ["url"] = AssetUrlValue.Write(href) }));
    }

    [TestMethod]
    public async Task RealPresetAgentUsesAuthorizedKnowledgeLibrary()
    {
        var root = ExtensionTestFixtures.NewRoot();
        await using var engine = new Engine(root);
        using var scripts = new PluginScripts();
        ExtensionTestFixtures.Configure(engine);
        engine.Dispatch(new() { ["op"] = "message", ["agent"] = "preset", ["text"] = "Inspect knowledge." });
        var request = await ExtensionTestFixtures.NextModel(engine, scripts);
        ExtensionTestFixtures.ReplyTool(engine, request, CodeMode.Name, new() { ["code"] = """
            const url = await api.Storage.getLibrary("knowledge");
            await using db = await api.Library.read(url);
            const count = await db.count("entries");
            return count;
            """ });
        request = await ExtensionTestFixtures.NextModel(engine, scripts);
        var history = JsonValues.ParseObject(request.GetString("body")).GetArray("messages");
        Assert.AreEqual("0", history.Last(item => item.GetString("role") == "tool").GetString("content"));
        ExtensionTestFixtures.ReplyTool(engine, request, CodeMode.Name, new() { ["code"] = """
            const entry = (await api.Storage.listLibraries()).libraries.find(item => item.kind === "knowledge");
            if (!entry?.modes.includes("watch")) throw new Error("Knowledge Library observation was missing from discovery.");
            const knowledgeUrl = await api.Storage.getLibrary("knowledge");
            {
                const reader = api.Library.watch(knowledgeUrl)[Symbol.asyncIterator]();
                const changed = reader.next();
                await using db = await api.Library.transform(knowledgeUrl);
                await db.put("entries", {category:"Locations", title:"Harbor handbook",
                    body:"A dated sighting on the harbor pier.\n".repeat(150) + "The fixture bell rings at low tide."},
                    "10aa1111-1111-4111-8111-111111111111");
                await db.finish();
                const update = await changed;
                await reader.return();
                if (update.value?.kind !== "invalidate" || update.value.url.href !== knowledgeUrl.href)
                    throw new Error("The advertised knowledge feed did not observe its commit.");
            }
            return true;
            """ });
        request = await ExtensionTestFixtures.NextModel(engine, scripts);
        history = JsonValues.ParseObject(request.GetString("body")).GetArray("messages");
        Assert.AreEqual("true", history.Last(item => item.GetString("role") == "tool").GetString("content"));
        ExtensionTestFixtures.ReplyTool(engine, request, CodeMode.Name, new() { ["code"] = """
            const url = await api.Storage.getLibrary("knowledge");
            await using db = await api.Library.read(url);
            const entry = await db.get("entries", "10aa1111-1111-4111-8111-111111111111");
            if (entry.category !== "Locations" || !entry.body.includes("The fixture bell rings at low tide.")) throw Error("Missing entry");
            await db.finish();
            return (await api.Ripgrep.search({asset:url, pattern:"The fixture bell rings at low tide."})).total;
            """ });
        request = await ExtensionTestFixtures.NextModel(engine, scripts);
        history = JsonValues.ParseObject(request.GetString("body")).GetArray("messages");
        Assert.AreEqual("1", history.Last(item => item.GetString("role") == "tool").GetString("content"));
        ExtensionTestFixtures.Reply(engine, request, "Knowledge checked.");
        await ExtensionTestFixtures.Until(engine, "completed", scripts);
    }

    [TestMethod]
    public async Task RealPresetAgentWritesAndReopensValidatedLibrary()
    {
        var root = ExtensionTestFixtures.NewRoot();
        await using var engine = new Engine(root);
        using var scripts = new PluginScripts();
        ExtensionTestFixtures.Configure(engine);
        engine.Dispatch(new() { ["op"] = "message", ["agent"] = "preset", ["text"] = "Set the subtitle." });
        var request = await ExtensionTestFixtures.NextModel(engine, scripts);
        ExtensionTestFixtures.ReplyTool(engine, request, CodeMode.Name, new() { ["code"] = """
            const container = await api.Storage.getContainer("preset");
            const file = await api.ContainerFS.getFile(container, "preset.library");
            const asset = await api.ContainerFS.open(file, ["read","write"]);
            await using db = await api.Library.transform(asset);
            const doc = await db.get("preset", "root");
            doc.subtitle = "A fixture subtitle";
            await db.put("preset", doc, "root");
            await db.finish();
            await using reopened = await api.Library.read(asset);
            const result = await reopened.get("preset", "root");
            await reopened.finish();
            await api.ContainerFS.close(asset);
            return result.subtitle;
            """ });
        request = await ExtensionTestFixtures.NextModel(engine, scripts);
        var history = JsonValues.ParseObject(request.GetString("body")).GetArray("messages");
        var result = history.Last(item => item.GetString("role") == "tool").GetString("content");
        Assert.AreEqual("A fixture subtitle", result);
        ExtensionTestFixtures.Reply(engine, request, "Subtitle updated.");
        await ExtensionTestFixtures.Until(engine, "completed", scripts);
    }

    [TestMethod]
    public async Task RealPresetAgentReadsAuthorizedSkillLibraryThroughIdb()
    {
        var root = ExtensionTestFixtures.NewRoot();
        await using var engine = new Engine(root);
        using var scripts = new PluginScripts();
        ExtensionTestFixtures.Configure(engine);
        engine.Dispatch(new() { ["op"] = "message", ["agent"] = "preset", ["text"] = "Inspect the editing guide." });
        var request = await ExtensionTestFixtures.NextModel(engine, scripts);
        ExtensionTestFixtures.ReplyTool(engine, request, CodeMode.Name, new() { ["code"] = """
            const guide = await api.Skills.inspect("PresetEditing");
            await using db = await api.Library.read(guide.documentation);
            const guideDoc = await db.get("documentation", "root");
            return guideDoc.instructions;
            """ });
        request = await ExtensionTestFixtures.NextModel(engine, scripts);
        var history = JsonValues.ParseObject(request.GetString("body")).GetArray("messages");
        var result = history.Last(item => item.GetString("role") == "tool").GetString("content");
        StringAssert.Contains(result, "topics/preset-creation");
        Assert.DoesNotContain("async function editPresetFile", result);
        ExtensionTestFixtures.Reply(engine, request, "Guide checked.");
        await ExtensionTestFixtures.Until(engine, "completed", scripts);
    }

    [TestMethod]
    [DataRow("character", "Regular preset", false)]
    [DataRow("tabletop", "Regular preset", false)]
    [DataRow("ensemble", "Ensemble", false)]
    [DataRow("ensemble", "Ensemble", true)]
    public async Task PresetSetupExecutesTheManualExampleForTheChosenMode(string mode, string section, bool sharedChatTemplate)
    {
        var root = ExtensionTestFixtures.NewRoot();
        await using var engine = new Engine(root, seedDefaultPreset: false);
        using var scripts = new PluginScripts();
        ExtensionTestFixtures.Configure(engine);
        engine.Dispatch(new() { ["op"] = "create_preset", ["open"] = true, ["name"] = "Draft" });
        var preset = (await ExtensionTestFixtures.Until(engine, "preset_opened", scripts)).GetString("preset");
        ExtensionTestFixtures.Reply(engine, await ExtensionTestFixtures.NextModel(engine, scripts), "What would you like to create?");
        await ExtensionTestFixtures.Until(engine, "completed", scripts);

        const string sharedVoice = "Keep public dialogue grounded in the current scene.";
        engine.Dispatch(new()
        {
            ["op"] = "message", ["agent"] = "preset", ["preset"] = preset,
            ["text"] = $"Create the {mode} example, play manually with the Web off, and complete setup." +
                (sharedChatTemplate ? $" Before completing, put this line in the shared ChatAgent template: {sharedVoice}" : "")
        });
        var request = await ExtensionTestFixtures.NextModel(engine, scripts);
        var messages = JsonValues.ParseObject(request.GetString("body")).GetArray("messages");
        var prompt = messages.Select(item => item.GetString("content"))
            .Single(content => content.Contains("topics/preset-creation", StringComparison.Ordinal));
        static string[] Examples(string text) => text.Split("```js", StringSplitOptions.None).Skip(1)
            .Select(block => block.Split("```", StringSplitOptions.None)[0].Trim()).ToArray();

        async Task<string> Exec(string code)
        {
            ExtensionTestFixtures.ReplyTool(engine, request, CodeMode.Name, new() { ["code"] = code });
            request = await ExtensionTestFixtures.NextModel(engine, scripts);
            var history = JsonValues.ParseObject(request.GetString("body")).GetArray("messages");
            return history.Last(item => item.GetString("role") == "tool").GetString("content");
        }

        var read = Examples(prompt).Single().Replace("\"Ensemble\"", $"\"{section}\"", StringComparison.Ordinal);
        var manual = await Exec(read);
        StringAssert.Contains(manual, section);
        Assert.DoesNotContain(mode == "ensemble" ? "The Lantern Keeper" : "The Mountain Inn", manual);
        var examples = Examples(manual);
        Assert.HasCount(4, examples);
        var setup = mode == "tabletop"
            ? examples[3].Replace("\"character\"", "\"tabletop\"", StringComparison.Ordinal) : examples[3];
        var saved = JsonValues.ParseObject(await Exec(examples[0] + "\n" + setup));
        Assert.AreEqual(mode, saved.GetString("mode"), saved.ToJsonString());
        Assert.AreEqual(false, saved["search"]?.GetValue<bool>());
        Assert.IsNull(saved["diagnostic"], saved.ToJsonString());
        Assert.AreEqual("draft", engine.Workspace.Config.GetString("setup_status"));
        Assert.IsFalse(engine.Workspace.CopilotEnabled);
        if (mode == "ensemble")
        {
            Assert.AreEqual("guest", saved.GetString("player"));
            Assert.HasCount(2, saved.GetArray("chats"));
            Assert.IsTrue(saved.GetArray("chats").All(chat => WorkspaceIds.IsValid(chat.GetString("id"))));
            if (sharedChatTemplate)
            {
                var castBefore = engine.Workspace.Config.GetObject("ensemble").GetArray("agents").DeepClone();
                var assignmentsBefore = engine.Workspace.Config.GetObject("agentTemplates").DeepClone().AsObject();
                var template = JsonValues.ParseObject(await Exec(examples[1]));
                Assert.AreEqual("chat", template.GetString("role"), template.ToJsonString());
                StringAssert.Contains(template.GetString("instructions"), sharedVoice);
                Assert.IsNull(template["diagnostic"], template.ToJsonString());
                Assert.IsNull(template["presetDiagnostic"], template.ToJsonString());
                Assert.IsTrue(template.GetBoolean("assigned"), template.ToJsonString());
                Assert.IsTrue(JsonNode.DeepEquals(castBefore, engine.Workspace.Config.GetObject("ensemble")["agents"]));
                foreach (var (role, assignment) in assignmentsBefore.Where(pair => pair.Key != "chat"))
                    Assert.IsTrue(JsonNode.DeepEquals(assignment, engine.Workspace.Config.GetObject("agentTemplates")[role]));
            }
        }
        else if (mode == "character")
        {
            var template = JsonValues.ParseObject(await Exec("""
                return await editPresetFile("templates/preset.library", "template", t => {
                  t.instructions = "Answer in the voice of the watchtower keeper."
                })
                """));
            Assert.AreEqual("preset", template.GetObject("record").GetString("role"), template.ToJsonString());
            Assert.IsNull(template["diagnostic"], template.ToJsonString());
        }

        var completed = JsonValues.ParseObject(await Exec(examples[2]));
        Assert.AreEqual("complete", completed.GetString("setup"), completed.ToJsonString());
        Assert.IsNull(completed["diagnostic"], completed.ToJsonString());
        const string voice = "Answer in the voice of the watchtower keeper.";
        static string SystemMessages(JsonObject model) => string.Join("\n",
            JsonValues.ParseObject(model.GetString("body")).GetArray("messages")
                .Where(item => item.GetString("role") == "system").Select(item => item.GetString("content")));
        Assert.DoesNotContain(voice, SystemMessages(request));
        ExtensionTestFixtures.Reply(engine, request, "Preset ready.");
        await ExtensionTestFixtures.Until(engine, "completed", scripts);
        Assert.AreEqual("complete", engine.Workspace.Config.GetString("setup_status"));
        if (mode == "character")
        {
            engine.Dispatch(new()
            {
                ["op"] = "message", ["agent"] = "preset", ["preset"] = preset, ["text"] = "Use the saved voice."
            });
            request = await ExtensionTestFixtures.NextModel(engine, scripts);
            StringAssert.Contains(SystemMessages(request), voice);
            ExtensionTestFixtures.Reply(engine, request, "The saved template is active.");
            await ExtensionTestFixtures.Until(engine, "completed", scripts);
        }
        if (sharedChatTemplate)
        {
            var templatePath = Path.Combine(root, "preset_sessions", preset, "templates", "chat.library");
            using (var templates = MemoryDb.ReadOnly(templatePath))
            using (var configuration = MemoryDb.ReadOnly(Path.Combine(root, "presets", preset + ".library")))
            {
                static JsonObject ReadRecord(MemoryDb db, string store) => JsonValues.ParseObject(
                    db.Query("SELECT value FROM records WHERE store = ? AND original = ?", store, "\"root\"").Single()["value"]);
                var working = ReadRecord(templates, "template");
                var published = ReadRecord(templates, "runnable");
                var config = ReadRecord(configuration, "runnable");
                Assert.IsTrue(JsonNode.DeepEquals(working, published));
                Assert.AreEqual("chat", published.GetString("role"));
                StringAssert.Contains(published.GetString("instructions"), sharedVoice);
                Assert.AreEqual(JsonValues.Serialize(published["url"]), JsonValues.Serialize(config.GetObject("agentTemplates")["chat"]));
            }

            engine.Dispatch(new() { ["op"] = "open_preset", ["preset"] = preset });
            await ExtensionTestFixtures.Until(engine, "preset_opened", scripts);
            engine.Dispatch(new() { ["op"] = "message", ["agent"] = "preset", ["preset"] = preset, ["text"] = "Read back the shared template." });
            request = await ExtensionTestFixtures.NextModel(engine, scripts);
            var reopened = JsonValues.ParseObject(await Exec(examples[0] + "\n" + """
                return await editPresetFile("templates/chat.library", "template")
                """));
            Assert.IsNull(reopened["diagnostic"], reopened.ToJsonString());
            StringAssert.Contains(reopened.GetObject("record").GetString("instructions"), sharedVoice);
            ExtensionTestFixtures.Reply(engine, request, "The shared template is saved.");
            await ExtensionTestFixtures.Until(engine, "completed", scripts);

            engine.Dispatch(new() { ["op"] = "select_chat", ["preset"] = preset });
            var openings = await ExtensionTestFixtures.NextModels(engine, scripts, 2);
            foreach (var opening in openings)
            {
                StringAssert.Contains(SystemMessages(opening), sharedVoice);
                ExtensionTestFixtures.CompletePreparation(engine, opening);
            }
            await ExtensionTestFixtures.Until(engine, "loaded", scripts);
        }
    }

    [TestMethod]
    public async Task LibraryGetAllKeysReturnsPrimaryKeysForRangesAndCountAndRejectsClosedScopes()
    {
        using var scripts = new PluginScripts();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        HostPort? port = null;
        port = new(item => Assert.IsTrue(ExtensionTestFixtures.Script(port!, scripts, item, timeout.Token)));
        byte[] image;
        using (var seed = new LibraryDb(":memory:", true))
        {
            seed.Begin([], "versionchange", 1);
            seed.CreateStore("records", new() { ["keyPath"] = "id" });
            seed.CreateIndex("records", "group", new() { ["keyPath"] = "group" });
            foreach (var (id, group) in new[] { ("a", 2), ("b", 1), ("c", 2), ("d", 1) })
                seed.Put("records", null, new JsonObject { ["id"] = id, ["group"] = group, ["value"] = id });
            seed.Commit();
            image = seed.Image();
        }
        using var bridge = new AgentLibraryBridge((_, _) => Task.FromResult(
            LibraryProjectionFixture.Open(() => image, next => image = next)));
        var result = await CodeMode.Run(port, """
            await using db = await api.Library.read("fixture");
            const store = db.store("records");
            const order = await db.getAllKeys("records");
            const limited = await db.getAllKeys("records", undefined, 2);
            const range = await db.getAllKeys("records", {lower:"b", upper:"c"});
            const stored = await store.getAllKeys({upper:"b"});
            const indexed = await store.index("group").getAllKeys({only:2});
            const indexRange = await store.index("group").getAllKeys(undefined, 3);
            const none = await db.getAllKeys("records", undefined, 0);
            await db.finish();
            let closed = false;
            try { await db.getAllKeys("records"); } catch { closed = true; }
            let closedZero = false;
            try { await db.getAllKeys("records", undefined, 0); } catch { closedZero = true; }
            let gone = false;
            try { await store.getAllKeys(); } catch { gone = true; }
            return JSON.stringify([order, limited, range, stored, indexed, indexRange, none, closed, closedZero, gone]);
            """, new(), (_, name, args, _, ct) => name == "tick"
                ? Task.FromResult<JsonNode?>(null) : bridge.Call(name, args, ct), timeout.Token);
        Assert.AreEqual("[[\"a\",\"b\",\"c\",\"d\"],[\"a\",\"b\"],[\"b\",\"c\"],[\"a\",\"b\"],[\"a\",\"c\"],[\"b\",\"d\",\"a\"],[],true,true,true]",
            result!.GetValue<string>());
    }

    [TestMethod]
    public async Task SingleStoreShortcutsSettleBeforeTheNextOperation()
    {
        using var scripts = new PluginScripts();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        HostPort? port = null;
        port = new(item => Assert.IsTrue(ExtensionTestFixtures.Script(port!, scripts, item, timeout.Token)));
        var image = LibraryDb.Document("notes", new() { ["value"] = "initial" });
        using var bridge = new AgentLibraryBridge((_, _) => Task.FromResult(LibraryProjectionFixture.Open(() => image, next => image = next)));
        var result = await CodeMode.Run(port, """
            {
                await using seed = await api.Library.transform("fixture");
                await seed.add("notes", "first", "extra"); await seed.finish();
            }
            let rejected = false;
            try {
                await using duplicate = await api.Library.transform("fixture");
                await duplicate.add("notes", "duplicate", "extra");
                await duplicate.finish();
            }
            catch { rejected = true; }
            await using db = await api.Library.transform("fixture");
            if (!rejected || await db.get("notes", "extra") !== "first") throw new Error("Duplicate key changed data");
            await db.delete("notes", "extra");
            if (await db.count("notes") !== 1) throw new Error("Delete did not commit");
            await db.clear("notes");
            await db.put("notes", {value:"last"}, "root");
            const records = await db.getAll("notes");
            const key = await db.getKey("notes", "root");
            await db.finish();
            return key + ":" + records[0].value;
            """, new(), (skill, name, args, _, ct) => name == "tick"
                ? Task.FromResult<JsonNode?>(null) : bridge.Call(name, args, ct), timeout.Token);
        Assert.AreEqual("root:last", result!.GetValue<string>());
        Assert.AreEqual("last", LibraryDb.ReadDocument("notes", image).GetString("value"));
    }

    [TestMethod]
    public async Task LibraryScopesCommitOnDisposalAndReleaseAbandonedEdits()
    {
        using var scripts = new PluginScripts();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        HostPort? port = null;
        port = new(item => Assert.IsTrue(ExtensionTestFixtures.Script(port!, scripts, item, timeout.Token)));
        var image = LibraryDb.Document("notes", new() { ["value"] = "before" });
        async Task<JsonNode?> Execute(string code)
        {
            using var bridge = new AgentLibraryBridge((_, _) => Task.FromResult(LibraryProjectionFixture.Open(() => image, next => image = next)));
            return await CodeMode.Run(port, code, new(), (_, name, args, _, ct) =>
                bridge.Call(name, args, ct), timeout.Token);
        }

        var scopeError = await Assert.ThrowsExactlyAsync<ToolFailure>(() => Execute("""
            const abandoned = await api.Library.transform("fixture");
            await abandoned.put("notes", {value:"abandoned"}, "root");
            return true;
            """));
        StringAssert.Contains(scopeError.Message, "Release every Library scope");
        Assert.AreEqual("before", LibraryDb.ReadDocument("notes", image).GetString("value"));
        Assert.AreEqual("committed", (await Execute("""
            try {
                await using discarded = await api.Library.transform("fixture");
                await discarded.put("notes", {value:"discarded"}, "root");
                throw "abandon the edit";
            } catch (error) {
                if (error !== "abandon the edit") throw error;
            }
            {
                await using edit = await api.Library.transform("fixture");
                if ((await edit.get("notes", "root")).value !== "discarded") throw new Error("Missing automatic commit");
                await edit.put("notes", {value:"committed"}, "root");
                await edit.finish();
                await edit.finish();
            }
            await using read = await api.Library.read("fixture");
            if (read.store("notes").put !== undefined) throw new Error("Read scope exposes writes");
            return (await read.get("notes", "root")).value;
            """))!.GetValue<string>());
        Assert.AreEqual("committed", LibraryDb.ReadDocument("notes", image).GetString("value"));
        Assert.AreEqual("discarded", (await Execute("""
            const edit = await api.Library.transform("fixture");
            const write = edit.put("notes", {value:"queued"}, "root");
            await Promise.all([write, edit.finish()]);
            const discarded = await api.Library.transform("fixture");
            const pending = discarded.put("notes", {value:"discarded"}, "root");
            await Promise.all([pending, discarded[Symbol.asyncDispose]()]);
            if (discarded.finish !== discarded[Symbol.asyncDispose]) throw new Error("Different terminal methods");
            await discarded.finish();
            await using read = await api.Library.read("fixture");
            return (await read.get("notes", "root")).value;
            """))!.GetValue<string>());
        Assert.AreEqual("discarded", LibraryDb.ReadDocument("notes", image).GetString("value"));
    }

    [TestMethod]
    public async Task LibraryScopesExposePendingSchemaAndAllowIndependentReadsOfTheSameUrl()
    {
        var root = ExtensionTestFixtures.NewRoot();
        Directory.CreateDirectory(root);
        var path = Path.Combine(root, "scoped.library");
        File.WriteAllBytes(path, LibraryDb.Document("notes", new() { ["content"] = "fixture" }));
        using var scripts = new PluginScripts();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        HostPort? port = null;
        port = new(item => Assert.IsTrue(ExtensionTestFixtures.Script(port!, scripts, item, timeout.Token)));
        using var bridge = new AgentLibraryBridge((_, _) => Task.FromResult(new AgentLibraryBridge.Resource([], ReadOnlyPath: path, DirectWrite: true)));

        var result = await CodeMode.Run(port, """
            const url = "minirp://assets/test.fixture/scope";
            const edit = await api.Library.transform(url);
            const version = edit.version + 1;
            const schema = await edit.upgrade(version);
            await schema.createStore("topics");
            const topics = edit.store("topics");
            await schema.createIndex("topics", "labels", "label");
            if (!edit.objectStoreNames.includes("topics") || !topics.indexNames.includes("labels") || edit.version !== version)
                throw new Error("Scope metadata did not follow the schema transaction");
            await edit.put("topics", {label:"one"}, "first");
            await edit.finish();

            await using first = await api.Library.read(url);
            await using second = await api.Library.read(url);
            let denied = false;
            try { await api.Library.transform(url); } catch (error) { denied = error.message.includes("Finish the other scope"); }
            if (!denied) throw new Error("An edit overlapped this execution's read scopes");
            let replacementDenied = false;
            try { await api.Ripgrep.replace({asset:url, edits:[{find:"one", replace:"two"}]}); }
            catch (error) { replacementDenied = error.message.includes("Finish the other scope"); }
            if (!replacementDenied) throw new Error("A structural replacement ignored the read lease");
            const matches = await api.Ripgrep.search({asset:url, pattern:"one", stores:["topics"]});
            if (matches.total !== 1) throw new Error("A compatible structural search did not read the scope's data");
            await first.finish();
            return (await second.store("topics").index("labels").get("one")).label;
            """, new(), async (skill, name, args, _, ct) => skill == "Ripgrep"
                ? await bridge.Ripgrep(args.GetString("asset"), args, name == "replace", ct) : await bridge.Call(name, args, ct), timeout.Token);
        Assert.AreEqual("one", result!.GetValue<string>());
    }

    [TestMethod]
    public async Task GuestRunsRealSqliteTransactionAndFinishesItsEdit()
    {
        using var scripts = new PluginScripts();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        HostPort? port = null;
        port = new(item => Assert.IsTrue(ExtensionTestFixtures.Script(port!, scripts, item, timeout.Token)));
        byte[] image = LibraryDb.Document("notes", new() { ["value"] = "before" });
        using var bridge = new AgentLibraryBridge((_, _) => Task.FromResult(LibraryProjectionFixture.Open(() => image, next => image = next)));
        var result = await CodeMode.Run(port, """
            await using db = await api.Library.transform("fixture");
            const previous = await db.get("notes", "root");
            await db.put("notes", {value:previous.value + " after"}, "root");
            await db.finish();
            return "done";
            """, new JsonObject(), async (skill, name, args, _, ct) =>
            {
                Assert.AreEqual("Library", skill);
                return name == "tick" ? null : await bridge.Call(name, args, ct);
            }, timeout.Token);
        Assert.AreEqual("done", result!.GetValue<string>());
        Assert.AreEqual("before after", LibraryDb.ReadDocument("notes", image).GetString("value"));
    }

    [TestMethod]
    public async Task GuestFailureDoesNotDiscardCompletedWrite()
    {
        using var scripts = new PluginScripts();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        HostPort? port = null;
        port = new(item => Assert.IsTrue(ExtensionTestFixtures.Script(port!, scripts, item, timeout.Token)));
        byte[] image = LibraryDb.Document("notes", new() { ["value"] = "before" });
        using var bridge = new AgentLibraryBridge((_, _) => Task.FromResult(LibraryProjectionFixture.Open(() => image, next => image = next)));
        await Assert.ThrowsAsync<Exception>(() => CodeMode.Run(port, """
            await using db = await api.Library.transform("fixture");
            await db.put("notes", {value:"after"}, "root");
            await db.finish();
            throw new Error("Fixture failure");
            """, new JsonObject(), async (_, name, args, _, ct) =>
                await bridge.Call(name, args, ct), timeout.Token));
        Assert.AreEqual("after", LibraryDb.ReadDocument("notes", image).GetString("value"));
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task CancellationBetweenWriteAndGuestReceiptPreservesOnlyCommittedEdits(bool committedBeforeReply)
    {
        using var scripts = new PluginScripts();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        HostPort? port = null;
        port = new(item => Assert.IsTrue(ExtensionTestFixtures.Script(port!, scripts, item, timeout.Token)));
        var image = LibraryDb.Document("notes", new() { ["value"] = "original" });
        var writes = 0;
        var commits = 0;
        using (var bridge = new AgentLibraryBridge((_, _) => Task.FromResult(LibraryProjectionFixture.Open(() => image, next =>
        {
            image = next;
            commits++;
        }))))
        {
            await Assert.ThrowsAsync<OperationCanceledException>(() => CodeMode.Run(port, """
                await using first = await api.Library.transform("fixture");
                await first.put("notes", {value:"committed"}, "root");
                await first.finish();
                await using second = await api.Library.transform("fixture");
                await second.put("notes", {value:"unacknowledged"}, "root");
                await second.finish();
                """, new JsonObject(), async (_, name, args, _, ct) =>
                {
                    var result = await bridge.Call(name, args, ct);
                    if (name == "put" && ++writes == 2 && !committedBeforeReply ||
                        name == "commit" && committedBeforeReply && commits == 2) timeout.Cancel();
                    return result;
                }, timeout.Token));
        }
        Assert.AreEqual(2, writes);
        Assert.AreEqual(committedBeforeReply ? 2 : 1, commits);
        var expected = committedBeforeReply ? "unacknowledged" : "committed";
        Assert.AreEqual(expected, LibraryDb.ReadDocument("notes", image).GetString("value"));
        using var reopened = new AgentLibraryBridge((_, _) => Task.FromResult(LibraryProjectionFixture.Open(() => image,
            _ => throw new AssertFailedException("Reopening the resource must not repeat the write."))));
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        HostPort? recovery = null;
        recovery = new(item => Assert.IsTrue(ExtensionTestFixtures.Script(recovery!, scripts, item, deadline.Token)));
        var result = await CodeMode.Run(recovery, """
            await using read = await api.Library.read("fixture");
            return (await read.get("notes", "root")).value;
            """, new(), (_, name, args, _, ct) => reopened.Call(name, args, ct), deadline.Token);
        Assert.AreEqual(expected, JsonValues.GetText(result));
    }

    [TestMethod]
    public async Task GuestExceptionAfterSuccessfulLibraryOperationCommitsOnScopeExit()
    {
        using var scripts = new PluginScripts();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        HostPort? port = null;
        port = new(item => Assert.IsTrue(ExtensionTestFixtures.Script(port!, scripts, item, timeout.Token)));
        byte[] image = LibraryDb.Document("notes", new() { ["value"] = "before" });
        using var bridge = new AgentLibraryBridge((_, _) => Task.FromResult(LibraryProjectionFixture.Open(() => image, next => image = next)));
        await Assert.ThrowsAsync<Exception>(() => CodeMode.Run(port, """
            await using db = await api.Library.transform("fixture");
            await db.put("notes", {value:"after"}, "root");
            throw new Error("Fixture failure");
            """, new JsonObject(), async (_, name, args, _, ct) =>
                await bridge.Call(name, args, ct), timeout.Token));
        Assert.AreEqual("after", LibraryDb.ReadDocument("notes", image).GetString("value"));
    }

    [TestMethod]
    public async Task AsyncIteratorsSurviveHostCalls()
    {
        using var scripts = new PluginScripts();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        HostPort? port = null;
        port = new(item => Assert.IsTrue(ExtensionTestFixtures.Script(port!, scripts, item, timeout.Token)));
        var methods = new JsonObject { ["fixture"] = new JsonObject { ["tools"] = new JsonArray(new JsonObject { ["name"] = "next" }) } };
        var result = await CodeMode.Run(port, """
            async function* iterate() { yield await (await api.Skills.open('fixture')).next({n:1}); yield await (await api.Skills.open('fixture')).next({n:2}); }
            const seen = []; for await (const n of iterate()) seen.push(n); return seen;
            """, methods, (_, _, args, _, _) => Task.FromResult<JsonNode?>(args["n"]?.DeepClone()), timeout.Token);
        Assert.AreEqual("[1,2]", result!.ToJsonString());
    }
}
