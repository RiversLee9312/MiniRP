using System.IO.Compression;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json.Nodes;
using System.Threading.Channels;
using MiniRP.Desktop;
using static MiniRP.Core.Tests.ExtensionTestFixtures;

namespace MiniRP.Core.Tests;

[TestClass]
public sealed class PluginUpgradeTests
{
    public TestContext TestContext { get; set; } = null!;

    [TestMethod]
    public void NestedSettingsPreserveTypedAssetsAndLocalActionBindings()
    {
        var manifest = JsonValues.ParseObject("""
            {"packageName":"test.settings","settings":[{"type":"group","items":[
              {"type":"link","icon":{"type":"asset","href":"minirp://assets/test.settings/icon"},
                "url":{"handler":"open"}},
              {"type":"openui","assetUrl":{"type":"asset","href":"minirp://assets/test.settings/card"}}
            ]}]}
            """);
        var routing = PluginManifestEncoding.Decode(manifest);
        var rows = routing.GetArray("settings")[0].GetArray("items");
        Assert.AreEqual("minirp://hooks/test.settings/open", rows[0].GetString("url"));
        Assert.AreEqual("minirp://assets/test.settings/icon", rows[0].GetString("icon"));
        Assert.AreEqual("minirp://assets/test.settings/card", rows[1].GetString("assetUrl"));
        Assert.IsTrue(JsonNode.DeepEquals(manifest, PluginManifestEncoding.Encode(routing)));
        var package = new PluginPackage("settings", "Fixture", "", routing, Signer: "fixture");
        var settings = PluginSettingProjection.Render(package, rows[0]!.AsObject(), null, (_, _) => null);
        Assert.IsFalse(settings.ContainsKey("url"));
        Assert.AreEqual("minirp://assets/test.settings/icon", AssetUrlValue.Read(settings["icon"]));
        manifest.GetArray("settings")[0].GetArray("items")[0]!["icon"] = "minirp://assets/test.settings/icon";
        Assert.ThrowsExactly<ArgumentException>(() => PluginManifestEncoding.Decode(manifest));
        Assert.IsTrue(JsonNode.DeepEquals(routing, PluginManifestEncoding.Decode(manifest, legacyDraft: true)));
    }

    [TestMethod]
    public void CannotPublishASettingLinkWithAnUndeclaredLocalHandler()
    {
        var root = Directory.CreateTempSubdirectory("minirp-setting-link-");
        try
        {
            using var signer = Certificate();
            Assert.ThrowsExactly<InvalidDataException>(() => Pack(root.FullName, "settings", signer, """
                {"id":"settings","packageName":"test.settings","name":"Settings","apiVersion":2,"entry":"index.js",
                 "settings":[{"key":"open","type":"link","title":"Open","url":{"handler":"missing"}}]}
                """, "globalThis.handlers = {};"));
        }
        finally { root.Delete(recursive: true); }
    }

    [TestMethod]
    public async Task SettingLinkDispatchUsesItsDeclaredLocalBindingWithoutExposingAnAddress()
    {
        var root = Directory.CreateTempSubdirectory("minirp-setting-dispatch-");
        try
        {
            using var signer = Certificate();
            using var scripts = new PluginScripts();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            var dispatched = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            HostPort? port = null;
            port = new(item => Assert.IsTrue(Script(port!, scripts, item, timeout.Token)));
            await using var runtime = new PluginRuntime(root.FullName, port, item =>
            {
                if (item.GetString("kind") == "plugin_error")
                    dispatched.TrySetException(new InvalidOperationException(item.GetString("message")));
            }, (_, _, operation, input, _) =>
            {
                Assert.AreEqual("generate", operation);
                dispatched.TrySetResult(input.GetString("text"));
                return Task.FromResult<JsonNode?>(new JsonObject());
            });
            runtime.Load();
            var archive = Pack(root.FullName, "settings", signer, """
                {"id":"settings","packageName":"test.settings","name":"Settings","apiVersion":2,"entry":"index.js",
                 "permissions":["model"],"actions":{"handlers":{"show":"show"}},
                 "settings":[{"key":"open","type":"link","title":"Open","url":{"handler":"show"}}]}
                """, """
                globalThis.handlers = { async show(event, api) {
                  if (Object.hasOwn(event, 'url')) throw new Error('The setting handler address leaked.');
                  await api.Sessions.generate({text: event.setting});
                } };
                """);
            var package = runtime.Install(archive, inspect: false);
            var setting = runtime.Settings("").Single(row => row.GetString("plugin") == package.Id);
            Assert.IsFalse(setting!.AsObject().ContainsKey("url"));
            runtime.OpenSettingLink(package.Id, "open", new() { ["preset"] = WorkspaceIds.New() });
            Assert.AreEqual("open", await dispatched.Task.WaitAsync(timeout.Token));
        }
        finally { root.Delete(recursive: true); }
    }

    private static void Sign(string package, X509Certificate2 signer)
    {
        byte[] payload;
        using (var archive = ZipFile.OpenRead(package)) (payload, _) = PluginSignature.Payload(archive);
        using var update = ZipFile.Open(package, ZipArchiveMode.Update);
        using var entry = update.CreateEntry(PluginSignature.EntryName).Open();
        entry.Write(PluginSignature.Sign(payload, signer));
    }

    [TestMethod]
    [DataRow("json")]
    [DataRow("skillName")]
    [DataRow("eventList")]
    [DataRow("settingsUrl")]
    [DataRow("standardBeforeContractVersion")]
    public async Task SignedLegacyArchiveReservesIdentityWithoutLoadingItsEntry(string legacyFormat)
    {
        var directory = Directory.CreateTempSubdirectory("minirp-plugin-upgrade-");
        try
        {
            var root = directory.FullName;
            var pluginRoot = Directory.CreateDirectory(Path.Combine(root, "plugins"));
            var installed = Path.Combine(pluginRoot.FullName, "draft-fixture.plugin");
            const string manifest = """
                {"id":"draft-fixture","packageName":"local.minirp.pfixture","name":"Upgrade","apiVersion":2,"entry":"index.js"}
                """;
            using var original = Certificate();
            using var different = Certificate();
            var legacy = JsonValues.ParseObject(manifest);
            if (legacyFormat is "skillName" or "eventList" or "settingsUrl") legacy["skillContractVersion"] = PluginPackage.SkillContractVersion;
            if (legacyFormat == "skillName")
                legacy["skills"] = JsonNode.Parse("""[{"name":"old-skill","description":"Upgrade fixture."}]""");
            if (legacyFormat == "eventList")
                legacy["actions"] = JsonNode.Parse("""{"events":["old-event"]}""");
            if (legacyFormat == "settingsUrl")
                legacy["settings"] = JsonNode.Parse("""
                    [{"key":"links","type":"group","title":"Settings","items":[
                      {"key":"open","type":"link","title":"Open","url":"minirp://hooks/local.minirp.pfixture/open"}
                    ]}]
                    """);
            using (var archive = ZipFile.Open(installed, ZipArchiveMode.Create))
            {
                if (legacyFormat == "json")
                {
                    using var entry = new StreamWriter(archive.CreateEntry("manifest.json").Open());
                    entry.Write(manifest);
                }
                else
                {
                    using var entry = archive.CreateEntry(PluginPackage.ManifestFile).Open();
                    entry.Write(LibraryDb.Document("manifest", legacy));
                }
                using (var entry = new StreamWriter(archive.CreateEntry("index.js").Open())) entry.Write("throw new Error('Legacy entry ran.');");
            }
            Sign(installed, original);

            var legacyBytes = File.ReadAllBytes(installed);
            var notifications = new List<JsonObject>();
            await using var runtime = new PluginRuntime(root, new HostPort(_ => Assert.Fail("Legacy code must stay disabled.")),
                notifications.Add, (_, _, _, _, _) => throw new InvalidOperationException());
            runtime.Load();
            Assert.AreEqual(1, runtime.List().Count);
            Assert.IsTrue(runtime.HasLegacyPlugins);
            var owner = WorkspaceIds.New();
            using (var source = File.OpenRead(installed))
            {
                var identity = PluginPackage.ReadArchivedIdentity(source, null)!;
                AtomicFile.Write(Path.Combine(SessionFiles.PluginDirectory(root, owner), "fixture", "deployment.json"),
                    new JsonObject { ["signer"] = identity.Signer }.ToJsonString());
            }
            Assert.IsTrue(runtime.HasLegacyProject(owner, new(), root));
            Assert.IsFalse(runtime.HasLegacyProject(WorkspaceIds.New(), new(), root));
            Assert.IsTrue(notifications.Single().GetBoolean("upgrade_required"));
            StringAssert.Contains(notifications.Single().GetString("message"), "Legacy plugin disabled");
            var random = new Random(1499);
            var damaged = Path.Combine(root, "damaged.plugin");
            for (var i = 0; i < 20; i++)
            {
                File.WriteAllBytes(damaged, legacyBytes[..random.Next(legacyBytes.Length)]);
                try { runtime.Install(damaged, inspect: false); Assert.Fail("Truncated plugin was installed."); }
                catch (Exception error) when (error is InvalidDataException or InvalidOperationException or IOException) { }
                CollectionAssert.AreEqual(legacyBytes, File.ReadAllBytes(installed));
                Assert.HasCount(1, runtime.List());
            }
            var other = Pack(root, "other", different, manifest, "globalThis.handlers = {};");
            Assert.ThrowsExactly<InvalidOperationException>(() => runtime.Install(other, inspect: false));
            var update = Pack(root, "update", original, manifest, "globalThis.handlers = {};");
            Assert.AreEqual("draft-fixture", runtime.Install(update, inspect: false).Id);
            var backup = Directory.EnumerateFiles(Path.Combine(pluginRoot.FullName, "upgrade-backups"), "*.plugin").Single();
            CollectionAssert.AreEqual(legacyBytes, File.ReadAllBytes(backup));
            Assert.AreEqual("draft-fixture", runtime.Install(update, inspect: false).Id);
            Assert.HasCount(1, Directory.EnumerateFiles(Path.GetDirectoryName(backup)!, "*.plugin").ToArray());
            Assert.IsFalse(runtime.HasLegacyPlugins);
            Assert.IsFalse(runtime.HasLegacyProject(owner, new(), root));
            Assert.AreEqual(2, runtime.List().Count);
        }
        finally { directory.Delete(recursive: true); }
    }

    [TestMethod]
    [DataRow("skill")]
    [DataRow("action")]
    [DataRow("hook")]
    [DataRow("argument")]
    public void AnAuthenticSignatureCannotPublishAnInvalidSkillContract(string field)
    {
        var directory = Directory.CreateTempSubdirectory("minirp-signed-contract-");
        try
        {
            using var signer = Certificate();
            var package = PackService(directory.FullName, "fixture", signer,
                "echo(input: {value: string}): Promise<string>", "echo", """
                {"id":"fixture","packageName":"test.fixture","name":"Fixture","apiVersion":2,"entry":"index.js","actions":{},
                 "skills":[{"name":"Echo","description":"Return a value.","access":{"agents":["chat"]}}]}
                """, "globalThis.handlers = { echo(event) { return event.arguments.value; } };");
            using (var archive = ZipFile.Open(package, ZipArchiveMode.Update))
            {
                var original = archive.GetEntry(PluginPackage.ManifestFile)!;
                var length = original.Length;
                JsonObject manifest;
                using (var stream = original.Open())
                    manifest = PluginPackage.ReadManifest(stream, length);
                var service = manifest.GetObject("actions").GetObject("services").GetObject("fixture");
                var methods = service.GetObject("methods");
                switch (field)
                {
                    case "skill": manifest.GetArray("skills")[0]!["name"] = "Echo-Skill"; break;
                    case "action":
                        methods["Echo"] = methods["echo"]!.DeepClone();
                        methods.Remove("echo");
                        break;
                    case "hook":
                        service["hooks"] = new JsonObject { ["activate"] = new JsonObject { ["signature"] = "readonly activate: HookField<string>" } };
                        break;
                    case "argument":
                        var parameters = methods.GetObject("echo").GetObject("parameters");
                        parameters["properties"] = new JsonObject { ["Value"] = new JsonObject { ["type"] = "string" } };
                        parameters["required"] = new JsonArray("Value");
                        break;
                }
                original.Delete();
                archive.GetEntry(PluginSignature.EntryName)!.Delete();
                using var replacement = archive.CreateEntry(PluginPackage.ManifestFile).Open();
                replacement.Write(LibraryDb.Document("manifest", manifest));
            }
            Sign(package, signer);
            Assert.ThrowsExactly<InvalidDataException>(() => PluginArchive.Verify(package));
        }
        finally { directory.Delete(recursive: true); }
    }

    [TestMethod]
    public async Task TypedHostEventReadsMigratedOnlyInItsOwnScope()
    {
        var directory = Directory.CreateTempSubdirectory("minirp-plugin-data-");
        try
        {
            var root = directory.FullName;
            var preset = WorkspaceIds.New();
            var anotherPreset = WorkspaceIds.New();
            using var signer = Certificate();
            using var scripts = new PluginScripts();
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(TestContext.CancellationToken);
            deadline.CancelAfter(TimeSpan.FromSeconds(20));
            var received = Channel.CreateUnbounded<JsonObject>();
            HostPort? port = null;
            port = new(item => Script(port!, scripts, item, deadline.Token));
            await using var runtime = new PluginRuntime(root, port, item =>
            {
                if (item.GetString("kind") == "plugin_error")
                    received.Writer.TryComplete(new InvalidOperationException(item.GetString("message")));
            }, (_, environment, operation, input, _) =>
            {
                Assert.AreEqual("generate", operation);
                Assert.AreEqual(preset, environment.GetString("preset"));
                received.Writer.TryWrite(JsonValues.ParseObject(input.GetString("text")));
                return Task.FromResult<JsonNode?>(new JsonObject());
            });
            runtime.Load();
            var archive = PackService(root, "ledger", signer, "observe(input: {name: string}): Promise<void>", "observe", """
                {"id":"ledger","packageName":"test.ledger","name":"Ledger","apiVersion":2,"entry":"index.js","permissions":["model"],
                 "stateEntries":[{"key":"progress","scope":"preset","description":"Current progress.","initial":{}}],
                 "actions":{"subscriptions":{"minirp://hooks/minirp.app/chat-loaded":{
                    "service":"minirp://actions/test.ledger/fixture","method":"observe"}}},
                 "skills":[{"name":"Listener","description":"Read this preset's ledger.","access":{"plugins":["same-signer"]}}]}
                """, """
                globalThis.handlers = {
                  async observe(event, api) {
                    if ('url' in api || 'attachments' in api || api.Attachments?.read !== undefined)
                      throw new Error('A legacy plugin entry point is still exposed.');
                    const root = await api.Storage.getContainer("plugin", "preset");
                    const names = (await api.ContainerFS.entries(root)).map(file => file.name).sort();
                    const file = await api.ContainerFS.getFile(root, "data.library");
                    const asset = await api.ContainerFS.open(file, ["read","write"]);
                    try {
                      await using db = await api.Library.transform(asset);
                      const records = await db.getAll("entries");
                      await db.put("entries", {...records[0], content: "updated progress", revision: 2}, "progress");
                      await db.finish();
                      await api.Sessions.generate({text: JSON.stringify({name: event.arguments.name, sender: (await api.Harness.getCaller()).kind,
                          records, names})});
                    } finally { await api.ContainerFS.close(asset); }
                  }
                };
                """);
            var plugin = runtime.Install(archive, inspect: false, initialScope: PluginScope.Include(preset));
            var legacy = Path.Combine(root, "plugins", "data", plugin.StorageKey, "preset", preset + ".sqlite");
            using (var db = new MemoryDb(legacy))
            {
                db.Write("progress", "previous progress");
                db.Write("_context/private", "host metadata", internalWrite: true);
            }
            runtime.Publish("chat.loaded", new() { ["privateTranscript"] = "unavailable to the plugin" }, new() { ["preset"] = anotherPreset });
            runtime.Publish("chat.loaded", new() { ["privateTranscript"] = "unavailable to the plugin" }, new() { ["preset"] = preset });
            var result = await received.Reader.ReadAsync(deadline.Token);
            Assert.AreEqual("chat.loaded", result.GetString("name"));
            Assert.AreEqual("host", result.GetString("sender"));
            CollectionAssert.AreEqual(new[] { "data.library", "state.library" },
                result.GetArray("names").Select(item => JsonValues.GetText(item)).ToArray());
            var previous = result.GetArray("records").Single();
            Assert.AreEqual("previous progress", previous.GetString("content"));
            Assert.AreEqual(1, previous.GetInt32("revision"));
            using var library = new LibraryDb(legacy, writable: false);
            library.Begin(["entries"], "readonly");
            Assert.AreEqual("updated progress", library.Get("entries", "progress").GetString("content"));
            library.Commit();
            using var rollback = MemoryDb.ReadOnly(legacy + ".rollback");
            Assert.AreEqual("previous progress", rollback.Get("progress"));
        }
        finally { directory.Delete(recursive: true); }
    }

    [TestMethod]
    public async Task SkillActivationPublishesTheTypedStandardHostHook()
    {
        var directory = Directory.CreateTempSubdirectory("minirp-skill-activation-");
        try
        {
            var preset = WorkspaceIds.New();
            using var signer = Certificate();
            using var scripts = new PluginScripts();
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(TestContext.CancellationToken);
            deadline.CancelAfter(TimeSpan.FromSeconds(20));
            var received = new TaskCompletionSource<JsonObject>(TaskCreationOptions.RunContinuationsAsynchronously);
            HostPort? port = null;
            port = new(item => Script(port!, scripts, item, deadline.Token));
            await using var runtime = new PluginRuntime(directory.FullName, port, item =>
            {
                if (item.GetString("kind") == "plugin_error")
                    received.TrySetException(new InvalidOperationException(item.GetString("message")));
            }, (_, environment, operation, input, _) =>
            {
                Assert.AreEqual("generate", operation);
                Assert.AreEqual(preset, environment.GetString("preset"));
                received.TrySetResult(JsonValues.ParseObject(input.GetString("text")));
                return Task.FromResult<JsonNode?>(new JsonObject());
            });
            runtime.Load();
            var archive = PackService(directory.FullName, "observer", signer,
                "observe(input: {kind: string; agent: string; name: string; skill: SkillURL}): Promise<void>", "observe", """
                {"id":"observer","packageName":"test.observer","name":"Observer","apiVersion":2,"entry":"index.js",
                 "permissions":["model","harness.read"],
                 "actions":{"subscriptions":{"minirp://hooks/minirp.app/skill-activated":{
                    "service":"minirp://actions/test.observer/fixture","method":"observe"}}},
                 "skills":[{"name":"Listener","description":"Observe activation.","access":{"plugins":["same-signer"]}}]}
                """, """
                globalThis.handlers = {
                  async observe(event, api) {
                    await api.Sessions.generate({text: JSON.stringify(event.arguments)});
                  }
                };
                """);
            runtime.Install(archive, inspect: false, initialScope: PluginScope.Include(preset));
            var bridge = new PluginEventBridge(runtime, () => preset, role => new() { ["agent"] = role, ["preset"] = preset });
            var activation = new JsonObject
            {
                ["kind"] = "skill_activated", ["agent"] = "ChatAgent",
                ["skill"] = SkillUrl.Write("minirp://skills/minirp.base/Library")
            };
            bridge.Publish(activation, null);
            var result = await received.Task.WaitAsync(deadline.Token);
            Assert.AreEqual("skill.activated", result.GetString("name"));
            Assert.AreEqual("ChatAgent", result.GetString("agent"));
            Assert.AreEqual("minirp://skills/minirp.base/Library", SkillUrl.Read(result["skill"]));
        }
        finally { directory.Delete(recursive: true); }
    }

    [TestMethod]
    public void StaticSubscriptionRequiresAnAction()
    {
        var manifest = JsonValues.ParseObject("""
            {"packageName":"test.reader","actions":{"handlers":{"listen":"listen"},
             "subscriptions":{"minirp://hooks/minirp.app/chat-loaded":"minirp://actions/test.reader/hooks/listen"}}}
            """);
        Assert.ThrowsExactly<InvalidDataException>(() => PluginActions.Validate(manifest));
    }
}
