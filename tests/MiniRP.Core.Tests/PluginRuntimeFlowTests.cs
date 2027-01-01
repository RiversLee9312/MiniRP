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
public sealed class PluginRuntimeFlowTests
{
    [TestMethod]
    public async Task PackagedStreamExampleLoadsWithoutRepositoryImports()
    {
        var root = Directory.CreateTempSubdirectory("minirp-stream-example-");
        try
        {
            using var signer = Certificate();
            using var scripts = new PluginScripts();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            var source = Path.Combine(TestWorkspace.Root, "artifacts", "libraries", "examples", "stream-assets", "plugin");
            var archive = Path.Combine(root.FullName, "stream-assets.plugin");
            PluginArchive.Pack(source, archive, signer);
            HostPort? port = null;
            port = new(item => Assert.IsTrue(Script(port!, scripts, item, timeout.Token)));
            await using var runtime = new PluginRuntime(root.FullName, port, _ => { }, (_, _, _, _, _) => throw new AssertFailedException());
            runtime.Load();
            var package = runtime.Install(archive, inspect: false);
            var asset = runtime.OpenAgentAsset(PluginRuntime.AssetUrl(package, "sample"), package.PackageName, package.Signer,
                new() { ["preset"] = WorkspaceIds.New() });
            var bytes = await LibraryDb.ReadBytes(asset, 1_000_004, timeout.Token);
            Assert.HasCount(1_000_003, bytes);
            Assert.IsTrue(bytes.All(value => value == 42));
        }
        finally { root.Delete(true); }
    }

    [TestMethod]
    public void AndroidWatchManifestMatchesPublishedTypeScriptContract()
    {
        var root = NewRoot(); Directory.CreateDirectory(root);
        using var signer = Certificate();
        var archivePath = Path.Combine(root, "watch.plugin");
        PluginArchive.Pack(Path.Combine(TestWorkspace.Root, "artifacts", "libraries", "tests", "fixtures", "asset-watch"), archivePath, signer);
        using var archive = ZipFile.OpenRead(archivePath);
        var guidePath = Path.Combine(root, "guide.library");
        LibrarySource.Compile(Path.Combine(TestWorkspace.Root, "tests", "fixtures", "asset-watch-android", "guide.jsonl"), guidePath);
        var publishedGuide = Path.Combine(root, "published-guide.library");
        archive.GetEntry("guide.library")!.ExtractToFile(publishedGuide);
        var exportedGuide = Path.Combine(root, "published-guide.jsonl");
        LibrarySource.Export(publishedGuide, exportedGuide);
        Assert.AreEqual(File.ReadAllText(exportedGuide), File.ReadAllText(Path.Combine(TestWorkspace.Root, "tests", "fixtures", "asset-watch-android", "guide.jsonl")),
            "Android fixture documentation must match the published contract.");
        using var publishedStream = archive.GetEntry("manifest.library")!.Open();
        var published = PluginPackage.ReadManifest(publishedStream, archive.GetEntry("manifest.library")!.Length);
        var manifestPath = Path.Combine(root, "android-manifest.library");
        LibrarySource.Compile(Path.Combine(TestWorkspace.Root, "tests", "fixtures", "asset-watch-android", "manifest.jsonl"), manifestPath);
        using var fixtureStream = File.OpenRead(manifestPath);
        var fixture = PluginPackage.ReadManifest(fixtureStream, fixtureStream.Length);
        var decoded = PluginManifestEncoding.Decode(fixture);
        var declarations = PluginPackage.ReadAssets(decoded, path => path == "guide.library");
        SkillLibraries.Load(decoded, declarations, path => File.ReadAllBytes(Path.Combine(root, path)));
        PluginActions.Validate(decoded);
        Assert.IsFalse(fixture.GetObject("actions").ContainsKey("contracts"));
        Assert.IsTrue(JsonNode.DeepEquals(published, fixture), "Android fixture must match the TypeScript compiler's published manifest.");
        var androidArchive = Path.Combine(root, "android.plugin");
        using (var zip = ZipFile.Open(androidArchive, ZipArchiveMode.Create))
        {
            zip.CreateEntryFromFile(manifestPath, "manifest.library");
            var assets = Path.Combine(TestWorkspace.Root, "artifacts", "libraries", "tests", "fixtures", "asset-watch");
            zip.CreateEntryFromFile(Path.Combine(assets, "index.js"), "index.js");
            zip.CreateEntryFromFile(guidePath, "guide.library");
        }
        byte[] payload;
        using (var zip = ZipFile.OpenRead(androidArchive)) (payload, _) = PluginSignature.Payload(zip);
        using (var zip = ZipFile.Open(androidArchive, ZipArchiveMode.Update))
        {
            using var signature = zip.CreateEntry(PluginSignature.EntryName).Open();
            signature.Write(PluginSignature.Sign(payload, signer));
        }
        Assert.AreEqual("test.assetwatch", PluginArchive.Verify(androidArchive).PackageName);
    }

    [TestMethod]
    public void BundledAgentManualOmitsRepositoryLanguageLinks()
    {
        using var library = LibraryDb.ReadImage(PluginDevelopmentDocs.LibraryImage());
        library.Begin([PluginDevelopmentDocs.Table], "readonly");
        foreach (var topic in new[] { "development", "api", "preset" })
        {
            var page = library.Get(PluginDevelopmentDocs.Table, topic);
            Assert.IsFalse(string.IsNullOrWhiteSpace(page.GetString("content")));
            Assert.IsFalse(page.GetString("content").Contains("<!-- doc-languages -->", StringComparison.Ordinal));
        }
    }

    [TestMethod]
    public async Task AnInstalledPluginUsesWebCryptoThroughTheDesktopIsolate()
    {
        var root = NewRoot();
        Directory.CreateDirectory(root);
        using var signer = Certificate();
        var archive = Path.Combine(root, "web-crypto.plugin");
        PluginArchive.Pack(Path.Combine(TestWorkspace.Root, "artifacts", "libraries", "tests", "fixtures", "web-crypto"), archive, signer);
        await using var engine = new Engine(root);
        using var scripts = new PluginScripts();
        engine.Dispatch(new() { ["op"] = "plugin_install", ["path"] = archive });
        await Until(engine, "plugin", scripts);
        engine.Dispatch(new() { ["op"] = "asset_open", ["url"] = AssetUrlValue.Write("minirp://assets/test.webcrypto/probe") });
        var asset = (await Until(engine, "asset_result", scripts)).GetObject("result").GetString("handle");
        Assert.IsFalse(string.IsNullOrEmpty(asset));
        engine.Dispatch(new() { ["op"] = "asset_pull", ["handle"] = asset });
        var chunk = (await Until(engine, "asset_result", scripts)).GetObject("result");
        Assert.AreEqual("web-crypto-ok", System.Text.Encoding.UTF8.GetString(engine.Port.TakeBinary(chunk.GetString("transfer"))!));
        engine.Dispatch(new() { ["op"] = "asset_close", ["handle"] = asset });
        await Until(engine, "asset_result", scripts);
    }

    [TestMethod]
    public async Task BundledAssetWatchFixtureDeliversCanonicalHook()
    {
        var root = NewRoot(); Directory.CreateDirectory(root);
        using var signer = Certificate();
        var archive = Path.Combine(root, "asset-watch.plugin");
        PluginArchive.Pack(Path.Combine(TestWorkspace.Root, "artifacts", "libraries", "tests", "fixtures", "asset-watch"), archive, signer);
        await using var engine = new Engine(root);
        using var scripts = new PluginScripts();
        engine.Dispatch(new() { ["op"] = "plugin_install", ["path"] = archive });
        await Until(engine, "plugin", scripts);
        async Task<JsonObject> Read(string name)
        {
            engine.Dispatch(new() { ["op"] = "asset_open", ["url"] = AssetUrlValue.Write("minirp://assets/test.assetwatch/" + name) });
            var handle = (await Until(engine, "asset_result", scripts)).GetObject("result").GetString("handle");
            engine.Dispatch(new() { ["op"] = "asset_pull", ["handle"] = handle });
            var chunk = (await Until(engine, "asset_result", scripts)).GetObject("result");
            var text = System.Text.Encoding.UTF8.GetString(engine.Port.TakeBinary(chunk.GetString("transfer"))!);
            engine.Dispatch(new() { ["op"] = "asset_close", ["handle"] = handle });
            await Until(engine, "asset_result", scripts);
            return JsonValues.ParseObject(text);
        }
        var update = await Read("update");
        Assert.IsTrue(update.GetBoolean("listenable")); Assert.IsTrue(update.GetBoolean("reserved"));
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        JsonObject receipt;
        while ((receipt = (await Read("receipt")).GetObject("received")).Count == 0)
            await Task.Delay(20, timeout.Token);
        Assert.AreEqual("minirp://hooks/test.assetwatch/current-changed", SkillUrlValue.Read(receipt["source"], "hook"));
        Assert.AreEqual("after", receipt.GetString("text"));
    }

    [TestMethod]
    [DataRow("./missing.js")]
    [DataRow("../../helper.js")]
    [DataRow("helper.js")]
    [DataRow("file:///helper.js")]
    public void ModuleImportsRequireRelativePathsInsideThePackage(string specifier)
    {
        using var scripts = new PluginScripts();
        var failure = Assert.Throws<ScriptEngineException>(() => scripts.Step(new()
        {
            ["action"] = "load", ["isolate"] = "module", ["entry"] = "src/index.mjs", ["bootstrap"] = "",
            ["modules"] = new JsonObject
            {
                ["src/index.mjs"] = $"import '{specifier}';",
                ["helper.js"] = "export const value = 42;"
            }
        }, CancellationToken.None));
        StringAssert.Contains(failure.Message, specifier);
    }

    [TestMethod]
    public void LegacyPrivateChatAndPresenceMigrateWithoutChangingChatIds()
    {
        var root = NewRoot();
        var preset = WriteEnsemblePreset(root);
        var workspace = new Workspace(root, seedDefaultPreset: false);
        workspace.Select(preset, null);
        var room = new EnsembleConversation(workspace);
        var privateChat = room.List().Single(chat => chat.GetString("private_participant") == "ada").GetString("id");
        var bridge = room.List().Single(chat => chat.GetString("name") == "Bridge").GetString("id");
        var stored = workspace.Chat.GetObject("ensemble");
        var legacy = room.Chat(privateChat);
        legacy["private_participant"] = "ada";
        legacy.Remove("group");
        legacy.GetObject("members").Remove(room.PlayerId);
        legacy.GetArray("blocks").AddNode(new JsonObject { ["role"] = "user", ["content"] = "An old note." });
        stored.GetArray("chats").Remove(legacy);
        stored["private_chats"] = new JsonArray(legacy);
        stored.Remove("player");
        stored.GetArray("groups")[0]!["singleThreaded"] = true;
        stored["presence"] = new JsonObject { ["default"] = new JsonObject { [""] = bridge } };
        workspace.Save();

        room = new EnsembleConversation(workspace);
        Assert.IsFalse(stored.ContainsKey("private_chats"));
        Assert.AreEqual(room.PlayerId, room.Members(privateChat).Single(id => id != "ada"));
        Assert.AreEqual("An old note.", room.Blocks(privateChat).Single().GetString("content"));
        Assert.AreEqual(privateChat, room.OpenDirectChat("ada"));
        Assert.IsTrue(room.List().Single(chat => chat.GetString("id") == bridge).GetBoolean("player_joined"));
    }

    [TestMethod]
    [DataRow(false, "idle")]
    [DataRow(true, "idle")]
    [DataRow(false, "steer")]
    [DataRow(true, "steer")]
    [DataRow(false, "inactive")]
    [DataRow(true, "inactive")]
    [DataRow(true, "retry")]
    public async Task PluginWorkerReportsAfterTheLastWait(bool fail, string timing)
    {
        var root = NewRoot();
        var workspace = new Workspace(root);
        var preset = workspace.InitialPreset().Id;
        var other = workspace.CreatePreset("Other preset");
        await using var engine = new Engine(root);
        using var scripts = new PluginScripts();
        Configure(engine);
        engine.Dispatch(new() { ["op"] = "home", ["preset"] = preset });
        await Until(engine, "home", scripts);
        engine.Dispatch(new() { ["op"] = "message", ["agent"] = "preset", ["preset"] = preset, ["locale"] = "ja-JP", ["text"] = "Delegate." });
        var presetRequest = await NextModel(engine, scripts);
        StringAssert.Contains(Messages(presetRequest)[0].GetString("content"), "application language (ja-JP)");
        StringAssert.Contains(Messages(presetRequest)[0].GetString("content"), "Subagents: サブエージェント");
        ReplyTool(engine, presetRequest, "activateSkill", new() { ["name"] = "Subagents" });
        ReplyTool(engine, await NextModel(engine, scripts), "subagentSpawn",
            new() { ["template"] = AssetUrlValue.Write(AgentTemplate.BaseUrl("temporary")), ["name"] = "Late worker", ["message"] = "Run the delegated task." });

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        JsonObject? parent = null;
        JsonObject? worker = null;
        while (parent is null || worker is null)
        {
            foreach (var item in engine.Poll().OfType<JsonObject>())
            {
                if (item.GetString("kind") != "http_request") Process(engine, item, scripts, timeout.Token);
                else if (Messages(item)[0].GetString("content").StartsWith("Complete the delegated task", StringComparison.Ordinal)) worker = item;
                else parent = item;
            }
            if (parent is null || worker is null) await Task.Delay(8, timeout.Token);
        }
        var workerInstructions = Messages(worker)[0].GetString("content");
        StringAssert.Contains(workerInstructions, "application language (ja-JP)");
        StringAssert.Contains(workerInstructions, "Library: ライブラリ");
        StringAssert.Contains(workerInstructions, "Report language:");
        var spawn = JsonValues.ParseObject(Messages(parent).Last(message => message.GetString("role") == "tool").GetString("content"));
        Assert.AreEqual("subagent", spawn.GetString("kind"));
        Assert.AreEqual("running", spawn.GetString("status"));
        var run = spawn.GetString("id");
        AssertCanonicalUuid(run);
        if (timing != "steer")
        {
            Reply(engine, parent, "The worker is still running.");
            await Until(engine, "completed", scripts);
        }

        if (timing == "inactive")
        {
            engine.Dispatch(new() { ["op"] = "home", ["preset"] = other });
            await Until(engine, "home", scripts);
            engine.Dispatch(new() { ["op"] = "open_preset", ["preset"] = other });
            await Until(engine, "preset_opened", scripts);
        }
        var expectedStatus = fail ? "failed" : "finished";
        var expectedResult = fail ? "The worker's model failed." : "The worker finished the project.";
        if (fail) engine.Dispatch(new() { ["op"] = "io_reply", ["id"] = worker.GetString("id"), ["error"] = expectedResult });
        else Reply(engine, worker, expectedResult);

        var terminal = "";
        if (timing == "inactive")
        {
            terminal = (await Until(engine, "plugin_agent_status", scripts)).GetString("status");
            using var ownerDb = MemoryDb.ReadOnly(SessionFiles.PresetDatabase(SessionFiles.PresetDirectory(root, preset)));
            Assert.IsTrue(AgentSession.HasPendingSystemMessages(ownerDb));
            using var otherDb = MemoryDb.ReadOnly(SessionFiles.PresetDatabase(SessionFiles.PresetDirectory(root, other)));
            Assert.IsFalse(AgentSession.ReadHistory(otherDb).Any(message => message.GetString("content").Contains(expectedResult,
                StringComparison.Ordinal)));
            engine.Dispatch(new() { ["op"] = "home", ["preset"] = preset });
        }
        // The worker result must trigger a model request without another user message.
        var interrupted = false;
        var continuation = await NextModel(engine, scripts, item =>
        {
            if (item.GetString("kind") == "plugin_agent_status") terminal = item.GetString("status");
            if (timing != "steer") return;
            Assert.IsFalse(item.GetString("kind") == "generating" && !item.GetBoolean("value"),
                "The status update should reach the current turn.");
            if (item.GetString("kind") == "cancel_io" && item.GetString("id") == parent.GetString("id")) interrupted = true;
        });
        Assert.AreEqual(expectedStatus, terminal);
        if (timing == "steer") Assert.IsTrue(interrupted, "The outstanding request was never answered and must be steered.");
        AssertNotice(Messages(continuation));
        if (timing == "retry")
        {
            engine.Dispatch(new() { ["op"] = "io_reply", ["id"] = continuation.GetString("id"), ["error"] = "Preset model unavailable." });
            Assert.AreEqual("preset", (await Until(engine, "error", scripts)).GetString("agent"));
            using (var pending = MemoryDb.ReadOnly(SessionFiles.PresetDatabase(SessionFiles.PresetDirectory(root, preset))))
                Assert.IsTrue(AgentSession.HasPendingSystemMessages(pending));
            engine.Dispatch(new() { ["op"] = "open_preset", ["preset"] = preset });
            continuation = await NextModel(engine, scripts);
            AssertNotice(Messages(continuation));
        }
        Reply(engine, continuation, "I received the update.");
        await Until(engine, "completed", scripts);
        using (var db = MemoryDb.ReadOnly(SessionFiles.PresetDatabase(SessionFiles.PresetDirectory(root, preset))))
        {
            AssertNotice(AgentSession.ReadHistory(db));
            Assert.IsFalse(AgentSession.HasPendingSystemMessages(db));
            Assert.AreEqual(expectedResult, SubagentCoordinator.ReadRunReceipt(db, run)?.Result);
        }

        engine.Dispatch(new() { ["op"] = "message", ["agent"] = "preset", ["preset"] = preset, ["text"] = "Any update?" });
        var next = await NextModel(engine, scripts);
        AssertNotice(Messages(next));
        Reply(engine, next, "I received the update.");
        await Until(engine, "completed", scripts);

        static JsonArray Messages(JsonObject request) => JsonValues.ParseObject(request.GetString("body")).GetArray("messages");
        void AssertNotice(JsonArray messages)
        {
            var notices = messages.Where(message => message.GetString("content").StartsWith("Background task status changed.",
                StringComparison.Ordinal) && message.GetString("content").Contains(run, StringComparison.Ordinal)).ToArray();
            Assert.HasCount(1, notices, "Exactly one automatic terminal notice should reach the model.");
            var notice = notices[0];
            Assert.AreEqual("user", notice.GetString("role"));
            Assert.IsFalse(notice.GetString("content").Contains(expectedResult, StringComparison.Ordinal));
            var report = JsonValues.ParseObject(notice.GetString("content").Split('\n', 2)[1]);
            Assert.AreEqual(run, report.GetString("id"));
            Assert.AreEqual("subagentRun", report.GetString("source"));
            Assert.AreEqual(expectedStatus, report.GetString("status"));
            Assert.IsFalse(report.ContainsKey("result"));
            Assert.IsFalse(report.ContainsKey("name"));
        }
    }

    [TestMethod]
    public async Task HarnessSessionInfoIsBoundToTheInvocationAndUsesProviderUsage()
    {
        var root = NewRoot();
        using var signer = Certificate();
        var archive = PackSkill(root, "session-info", signer,
            "read(): Promise<{info:{model:string,provider:string,contextWindow:number,usedTokens:number,remainingTokens:number},rejectsTarget:boolean}>", "read", """
            {"id":"session-info","packageName":"test.sessioninfo","name":"Session info","apiVersion":2,"entry":"index.js",
             "permissions":["harness.read"],"actions":{"handlers":{"read":"read","check":"check"}},
             "hooks":{"plugin.command":"minirp://hooks/test.sessioninfo/check"},
             "skills":[{"name":"Measure","description":"Read the session budget.","access":{"agents":["preset"]}}]}
            """, PluginLibraryProbe.Source + """
            globalThis.handlers = {
                async read(_, api) {
                    let rejectsTarget = false;
                    try { await api.Sessions.getSessionInfo({agent: "chat"}); } catch { rejectsTarget = true; }
                    return {info: await api.Sessions.getSessionInfo(), rejectsTarget};
                },
                async check(_, api) {
                    const info = await api.Sessions.getSessionInfo();
                    await fixtureRecord(api, {scope: "preset", key: "unbound", content: JSON.stringify(info)});
                }
            };
            """);
        await using var engine = new Engine(root);
        using var scripts = new PluginScripts();
        engine.Dispatch(new() { ["op"] = "configure", ["provider"] = new JsonObject
        {
            ["id"] = "configured-provider", ["url"] = WebUrl.Parse("http://fixture.invalid/v1")!.ToJson(),
            ["model"] = "fixture", ["context_window"] = 64000, ["max_output"] = 2048
        } });
        engine.Dispatch(new() { ["op"] = "plugin_install", ["path"] = archive });
        await Until(engine, "plugin", scripts);
        var preset = engine.Workspace.PresetId;
        engine.Dispatch(new() { ["op"] = "plugin_command", ["id"] = "session-info" });
        engine.Dispatch(new() { ["op"] = "message", ["agent"] = "preset", ["text"] = "Read the session budget." });
        ReplyTool(engine, await NextModel(engine, scripts), "activateSkill", new() { ["name"] = "minirp://skills/test.sessioninfo/Measure" });
        ReplyTool(engine, await NextModel(engine, scripts), "read", new(), promptTokens: 18800);
        var last = await NextModel(engine, scripts);
        var result = JsonValues.ParseObject(JsonValues.ParseObject(last.GetString("body")).GetArray("messages")
            .Last(message => message.GetString("role") == "tool").GetString("content"));
        Assert.IsTrue(result.GetBoolean("rejectsTarget"));
        var info = result.GetObject("info");
        Assert.HasCount(5, info);
        Assert.AreEqual("fixture", info.GetString("model"));
        Assert.AreEqual("configured-provider", info.GetString("provider"));
        Assert.AreEqual(64000, info.GetInt32("contextWindow"));
        var used = info.GetInt32("usedTokens");
        Assert.IsTrue(used >= 18800 && used < 19000);
        Assert.AreEqual(64000 - used, info.GetInt32("remainingTokens"));
        Reply(engine, last, "Budget read.");
        await Until(engine, "completed", scripts);
        var db = new PluginLibraryProbe(root, "test.sessioninfo", signer, preset);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (true)
        {
            foreach (var item in engine.Poll().OfType<JsonObject>()) Process(engine, item, scripts, deadline.Token);
            if (db.Get("unbound") is { } unbound)
            {
                Assert.AreEqual("null", unbound);
                break;
            }
            await Task.Delay(8, deadline.Token);
        }
    }

    [TestMethod]
    public async Task LegacyMalformedTraceLoadsAndLeavesOriginalBackup()
    {
        var root = NewRoot();
        AtomicFile.Write(Path.Combine(root, "presets", "default.json"), """{"name":"Default"}""");
        var parent = Path.Combine(root, "conversations", "default");
        const string legacy = """
            {"name":"Old","chat":{"history":[null,{"role":"user","content":"An old message"}]},"trace":[false,null],"blocks":{}}
            """;
        AtomicFile.Write(Path.Combine(parent, "legacy.json"), legacy);
        await using var engine = new Engine(root);
        var preset = engine.Workspace.PresetId;
        var chat = engine.Workspace.Chats(preset).Single().GetString("id");
        AssertCanonicalUuid(preset);
        AssertCanonicalUuid(chat);
        engine.Dispatch(new() { ["op"] = "select_chat", ["preset"] = preset, ["id"] = chat });
        var loaded = await Until(engine, "loaded");
        Assert.AreEqual(chat, loaded.GetObject("chat").GetString("id"));
        Assert.AreEqual("An old message", loaded.GetObject("chat").GetArray("blocks")[0].GetString("content"));
        Assert.AreEqual(legacy, File.ReadAllText(Path.Combine(engine.Workspace.ChatRoot, "migration", "python-v1.json")));
    }

    [TestMethod]
    public async Task V8RunsBaseRecommendationsAndPluginUrlWithScopedStorage()
    {
        var root = NewRoot();
        await using var engine = new Engine(root);
        using var scripts = new PluginScripts();
        using var certificate = Certificate();
        Configure(engine);
        var plugin = Pack(root, "fixture", certificate, """
                {"id":"fixture","packageName":"test.fixture","name":"Fixture","apiVersion":2,"entry":"index.js",
                 "actions":{"handlers":{"store":"store","relay":"relay"}},
                 "hooks":{"message.system":"minirp://hooks/test.fixture/relay","plugin.command":"minirp://hooks/test.fixture/store"},
                 "settings":[{"key":"options","type":"page","title":"Options","items":[{"key":"flag","type":"boolean","title":"Flag","default":true}]}]}
                """, PluginLibraryProbe.Source + """
                let calls = 0;
                globalThis.handlers = {
                  async relay(_, api) { await globalThis.handlers.store({sender: "test.fixture"}, api); },
                  async store(event, api) {
                    const entry = await fixtureRecord(api, {scope:"chat",key:"test"});
                    await fixtureRecord(api, {scope:"chat",key:"test",expected_revision:entry.missing ? 0 : entry.revision,
                      content: (event.sender ?? "command") + ":" + api.environment.agent + ":" + ++calls});
                  }
                };
                """);
        engine.Dispatch(new() { ["op"] = "plugin_install", ["path"] = plugin });
        Assert.AreEqual("fixture", (await Until(engine, "plugin", scripts)).GetObject("item").GetString("id"));
        engine.Dispatch(new() { ["op"] = "system_message", ["text"] = "Trigger" });
        await Until(engine, "system", scripts);
        var db = new PluginLibraryProbe(root, "test.fixture", certificate, engine.Workspace.ChatId);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await WaitForWrite("test.fixture:chat:1");
        Assert.AreEqual("test.fixture:chat:1", db.Get("test"));
        engine.Dispatch(new() { ["op"] = "plugin_command", ["id"] = "fixture" });
        await WaitForWrite("command:null:2");
        Assert.AreEqual("command:null:2", db.Get("test"));
        Assert.IsTrue(File.ReadAllBytes(plugin).SequenceEqual(File.ReadAllBytes(Path.Combine(root, "plugins", "fixture.plugin"))));

        async Task WaitForWrite(string expected)
        {
            while (db.Get("test") != expected)
            {
                foreach (var item in engine.Poll().OfType<JsonObject>()) Process(engine, item, scripts, deadline.Token);
                await Task.Delay(8, deadline.Token);
            }
        }
    }

    [TestMethod]
    public async Task APluginWaitingOnHostIoDoesNotBlockAnotherPlugin()
    {
        var root = NewRoot();
        using var signer = Certificate();
        await using var engine = new Engine(root);
        using var scripts = new PluginScripts();
        var slow = Pack(root, "slow", signer, """
            {"id":"slow","packageName":"test.slow","name":"Slow","apiVersion":2,"entry":"index.js",
             "permissions":["http"],"network":["https://fixture.invalid"],"actions":{"handlers":{"run":"run"}},
             "hooks":{"plugin.command":"minirp://hooks/test.slow/run"}}
            """, """
            globalThis.handlers = { async run(_, api) { await api.Curl.run({args:["https://fixture.invalid/wait"]}); } };
            """);
        var fast = Pack(root, "fast", signer, """
            {"id":"fast","packageName":"test.fast","name":"Fast","apiVersion":2,"entry":"index.js",
             "actions":{"handlers":{"run":"run"}},
             "hooks":{"plugin.command":"minirp://hooks/test.fast/run"}}
            """, PluginLibraryProbe.Source + """
            globalThis.handlers = { async run(_, api) { await fixtureRecord(api, {scope:"chat",key:"ready",content:"yes"}); } };
            """);
        foreach (var path in new[] { slow, fast })
        {
            engine.Dispatch(new() { ["op"] = "plugin_install", ["path"] = path });
            await Until(engine, "plugin", scripts);
        }
        engine.Dispatch(new() { ["op"] = "system_message", ["text"] = "Fixture context" });
        await Until(engine, "system", scripts);
        engine.Dispatch(new() { ["op"] = "plugin_command", ["id"] = "slow" });
        var waiting = await Until(engine, "curl_download", scripts);
        engine.Dispatch(new() { ["op"] = "plugin_command", ["id"] = "fast" });
        var db = new PluginLibraryProbe(root, "test.fast", signer, engine.Workspace.ChatId);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (db.Get("ready") != "yes")
        {
            foreach (var item in engine.Poll().OfType<JsonObject>()) Process(engine, item, scripts, deadline.Token);
            await Task.Delay(8, deadline.Token);
        }
        File.WriteAllText(Path.Combine(root, "curl-runs", waiting.GetString("run"), "stdout"), "");
        engine.Dispatch(new() { ["op"] = "io_reply", ["id"] = waiting.GetString("id"), ["result"] = new JsonObject { ["exit_code"] = 0 } });
    }

    [TestMethod]
    public async Task BundledPluginSdkMatchesTheLocalSdkFiles()
    {
        var sdk = Path.Combine(TestWorkspace.Root, "sdk", "javascript");
        using var library = LibraryDb.ReadImage(PluginDevelopmentDocs.LibraryImage());
        library.Begin([PluginDevelopmentDocs.Table], "readonly");
        var guide = library.Get(PluginDevelopmentDocs.Table, "sdk");
        Assert.IsNull(library.Get(PluginDevelopmentDocs.Table, "sdk-types"));
        Assert.ThrowsExactly<FileNotFoundException>(() => PluginDevelopmentDocs.Open(PluginDevelopmentDocs.Prefix + "sdk-types"));
        foreach (var (topic, file, mime) in new[]
        {
            ("sdk-runtime", "index.js", "text/javascript"),
            ("sdk-package", "package.json", "application/json"),
            ("schema", "manifest.schema.json", "application/json")
        })
        {
            var url = PluginDevelopmentDocs.Prefix + topic;
            StringAssert.Contains(guide.GetString("content"), url);
            var asset = PluginDevelopmentDocs.Open(url);
            Assert.AreEqual(mime, asset.MimeType);
            Assert.AreEqual(file, asset.Name);
            Assert.IsFalse(asset.Writable);
            await using var input = new AssetStream(asset, default);
            using var actual = new MemoryStream();
            await input.CopyToAsync(actual);
            CollectionAssert.AreEqual(await File.ReadAllBytesAsync(Path.Combine(sdk, file)), actual.ToArray());
        }
    }

    [TestMethod]
    [DataRow("../outside")]
    [DataRow("res/../outside")]
    [DataRow("res\\outside")]
    [DataRow("res/%2e%2e/outside")]
    [DataRow("INDEX.JS")]
    public void RejectsUnsafeOrAliasedArchiveEntries(string addedPath)
    {
        using var certificate = Certificate();
        var plugin = Pack(NewRoot(), "paths", certificate, """
            {"id":"paths","packageName":"test.paths","name":"Paths","apiVersion":2,"entry":"index.js"}
            """, "globalThis.handlers = {};");
        using (var archive = ZipFile.Open(plugin, ZipArchiveMode.Update))
        using (var entry = archive.CreateEntry(addedPath).Open())
            entry.WriteByte(1);
        Assert.ThrowsExactly<InvalidDataException>(() => PluginArchive.Verify(plugin));
    }
}
