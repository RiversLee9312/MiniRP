using System.IO.Compression;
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
    public async Task SignedLegacyArchiveReservesIdentityWithoutLoadingItsEntry()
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
            using (var archive = ZipFile.Open(installed, ZipArchiveMode.Create))
            {
                using (var entry = new StreamWriter(archive.CreateEntry("manifest.json").Open())) entry.Write(manifest);
                using (var entry = new StreamWriter(archive.CreateEntry("index.js").Open())) entry.Write("throw new Error('Legacy entry ran.');");
            }
            byte[] payload;
            using (var archive = ZipFile.OpenRead(installed)) (payload, _) = PluginSignature.Payload(archive);
            using (var archive = ZipFile.Open(installed, ZipArchiveMode.Update))
            using (var entry = archive.CreateEntry(PluginSignature.EntryName).Open())
                entry.Write(PluginSignature.Sign(payload, original));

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
            Assert.IsFalse(runtime.HasLegacyPlugins);
            Assert.IsFalse(runtime.HasLegacyProject(owner, new(), root));
            Assert.AreEqual(2, runtime.List().Count);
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
                 "skills":[{"name":"listener","description":"Read this preset's ledger.","access":{"plugins":["same-signer"]}}]}
                """, """
                globalThis.handlers = {
                  async observe(event, api) {
                    const root = await api.Storage.getContainer("plugin", "preset");
                    const names = (await api.ContainerFS.entries(root)).map(file => file.name).sort();
                    const file = await api.ContainerFS.getFile(root, "data.library");
                    const asset = await api.ContainerFS.open(file, ["read","write"]);
                    try {
                      const db = await api.Library.openDB(asset);
                      try {
                        const read = db.transaction("entries");
                        const records = await read.store.getAll(); await read.done;
                        const write = db.transaction("entries", "readwrite");
                        await write.store.put({...records[0], content: "updated progress", revision: 2}, "progress");
                        await write.done;
                        await api.Sessions.generate({text: JSON.stringify({name: event.arguments.name, sender: (await api.Harness.getCaller()).kind,
                            records, names})});
                      } finally { await db.close(); }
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
    public void StaticSubscriptionRequiresAnAction()
    {
        var manifest = JsonValues.ParseObject("""
            {"packageName":"test.reader","actions":{"handlers":{"listen":"listen"},
             "subscriptions":{"minirp://hooks/minirp.app/chat-loaded":"minirp://actions/test.reader/hooks/listen"}}}
            """);
        Assert.ThrowsExactly<InvalidDataException>(() => PluginActions.Validate(manifest));
    }
}
