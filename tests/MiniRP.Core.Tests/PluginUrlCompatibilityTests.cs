using System.IO.Compression;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json.Nodes;
using MiniRP.Desktop;

namespace MiniRP.Core.Tests;

[TestClass]
public sealed class PluginUrlCompatibilityTests
{
    [TestMethod]
    [DataRow("{}")]
    [DataRow("{\"legacy\":\"handler\"}")]
    [DataRow("null")]
    public void ACurrentSignedPluginCannotDeclareAnObsoleteRoute(string routes)
    {
        var root = Directory.CreateTempSubdirectory("minirp-legacy-route-");
        try
        {
            using var key = RSA.Create(2048);
            var request = new CertificateRequest("CN=Route validation fixture", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            using var signer = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
            var manifest = new JsonObject
            {
                ["id"] = "fixture", ["name"] = "Fixture", ["apiVersion"] = 2,
                ["packageName"] = "example.fixture", ["entry"] = "index.js",
                ["skillContractVersion"] = PluginPackage.SkillContractVersion, ["routes"] = JsonNode.Parse(routes)
            };
            var path = Path.Combine(root.FullName, "route.plugin");
            using (var zip = ZipFile.Open(path, ZipArchiveMode.Create))
            {
                using (var entry = zip.CreateEntry(PluginPackage.ManifestFile).Open())
                    entry.Write(LibraryDb.Document("manifest", manifest));
                using var script = new StreamWriter(zip.CreateEntry("index.js").Open());
                script.Write("globalThis.handlers = {};");
            }
            byte[] payload;
            using (var zip = ZipFile.OpenRead(path)) (payload, _) = PluginSignature.Payload(zip);
            using (var zip = ZipFile.Open(path, ZipArchiveMode.Update))
            {
                using var signature = zip.CreateEntry(PluginSignature.EntryName).Open();
                signature.Write(PluginSignature.Sign(payload, signer));
            }
            var error = Assert.ThrowsExactly<InvalidDataException>(() => PluginArchive.Verify(path));
            StringAssert.Contains(error.Message, "standard Skill");
        }
        finally { root.Delete(recursive: true); }
    }

    [TestMethod]
    public async Task ObsoleteInteractionEntryPointIsRejectedByTheEngine()
    {
        var root = Directory.CreateTempSubdirectory("minirp-obsolete-interaction-");
        try
        {
            using var scripts = new PluginScripts();
            await using var engine = new Engine(root.FullName);
            engine.Dispatch(new() { ["op"] = "interaction_open", ["url"] = "minirp://plugins/fixture/legacy" });
            var error = await ExtensionTestFixtures.Until(engine, "error", scripts);
            StringAssert.Contains(error.GetString("message"), "Unknown operation");
        }
        finally { root.Delete(recursive: true); }
    }

    [TestMethod]
    public async Task LegacySubscriptionInDraftPublishesAnAuthorizedTypedAsset()
    {
        var root = Path.Combine(Path.GetTempPath(), "minirp-urls-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            using var key = RSA.Create(2048);
            var request = new CertificateRequest("CN=Plugin URL compatibility test", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            using var signer = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
            var publisher = Pack(root, signer, "publisher", """
                {"id":"publisher","name":"Publisher","apiVersion":2,"packageName":"test.rename.publisher","entry":"index.js",
                 "hooks":{"plugin.command":"minirp://actions/test.rename.publisher/hooks/send"},
                 "actions":{"handlers":{"send":"send"}},
                 "assets":[{"id":"item","mimeType":"text/plain","type":"file","path":"item.txt","accessibility":"public"}]}
                """, """
                globalThis.handlers = { send: (_, api) => api.Hooks.source(parseURL("minirp://actions/test.rename.publisher/notices", "action")).ready.emit({
                    assets: {item: api.Assets.url('item')}
                }) };
                """);
            var listener = ExtensionTestFixtures.PackService(root, "listener", signer,
                "receive(input: {assets: {item: AssetURL}}): Promise<void>", "receive", """
                {"id":"listener","name":"Listener","apiVersion":2,"packageName":"test.rename.listener","entry":"index.js",
                 "actions":{"subscriptions":{"minichat://actions/test.rename.publisher/events/ready":{
                 "service":"minirp://actions/test.rename.listener/fixture","method":"receive"}}},
                 "skills":[{"name":"Receiver","description":"Consume asset updates.","access":{"plugins":["same-signer"]}}]}
                """, PluginLibraryProbe.Source + """
                globalThis.handlers = { async receive(event, api) {
                    const { bytes } = await api.Assets.read(event.arguments.assets.item);
                    await fixtureRecord(api, { scope: 'preset', key: 'received', content: (await api.Harness.getCaller()).name + ' ' + bytes[0] });
                } };
                """);
            using var scripts = new PluginScripts();
            await using var engine = new Engine(Path.Combine(root, "workspace"));
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));

            foreach (var archive in new[] { publisher, listener })
            {
                engine.Dispatch(new() { ["op"] = "plugin_install", ["path"] = archive });
                await Until(engine, scripts, item => item.GetString("kind") == "plugin", timeout.Token);
            }
            engine.Dispatch(new() { ["op"] = "plugin_command", ["id"] = "publisher" });
            var start = await Until(engine, scripts, item => item.GetString("kind") == "plugin_script" &&
                item.GetString("action") == "start" && JsonValues.ParseObject(item.GetString("payload")).GetString("handler") == "receive", timeout.Token);
            await Until(engine, scripts, item => item.GetString("kind") == "plugin_script" &&
                item.GetString("action") == "finish" && item.GetString("run") == start.GetString("run"), timeout.Token);

            var db = new PluginLibraryProbe(engine.Workspace.Root, "test.rename.listener", signer, engine.Workspace.PresetId);
            Assert.AreEqual("test.rename.publisher 65", db.Get("received"));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [TestMethod]
    public void PreviousBuiltInAddressesResolveWithoutChangingSignedPackageNames()
    {
        Assert.AreEqual(PluginActions.Parse("minirp://actions/minirp.app/hooks/language"),
            PluginActions.Parse("minichat://actions/minichat.app/hooks/language"));
        Assert.AreEqual("example.minichat.stream", PluginActions.Parse("minirp://actions/example.minichat.stream/hooks/send").Package);
        Assert.IsTrue(PluginUrls.IsLegacyThumbnail("minirp://assets/minirp.legacy/attachment-thumbnail"));
        Assert.IsTrue(PluginUrls.IsLegacyThumbnail("minichat://assets/minichat.legacy/attachment-thumbnail"));
        Assert.IsFalse(PluginUrls.IsLegacyThumbnail("https://assets/minichat.legacy/attachment-thumbnail"));
    }

    [TestMethod]
    public async Task BaseOwnsLicenseSettingsAndThePreviousLicenseLinksStillWork()
    {
        var root = Path.Combine(Path.GetTempPath(), "minirp-notices-" + Guid.NewGuid().ToString("N"));
        try
        {
            var port = new HostPort(_ => { });
            var emitted = new List<JsonObject>();
            await using var runtime = new PluginRuntime(root, port, emitted.Add,
                (_, _, _, _, _) => throw new InvalidOperationException("The license page needs no Harness calls."));
            runtime.Load();
            var builtIn = runtime.List().Single()!.AsObject();
            Assert.AreEqual("base", builtIn.GetString("id"));
            Assert.AreEqual("base", builtIn.GetString("name"));
            Assert.IsTrue(builtIn.GetBoolean("builtIn"));
            var aboutLink = runtime.Settings("").Single(item => item.GetString("key") == "about");
            Assert.AreEqual("page", aboutLink.GetString("type"));
            Assert.AreEqual("base", aboutLink.GetString("plugin"));
            var providers = runtime.Page("base", "model-group", "").GetArray("items").Single(item => item.GetString("key") == "providers");
            Assert.AreEqual("minirp://hooks/minirp.app/providers", SkillUrlValue.Read(providers!["url"], "hook"));
            Assert.ThrowsExactly<ArgumentException>(() => PluginActions.Parse("minirp://app/providers"));
            Assert.AreEqual(EngineCommand.Lane.Workspace, new EngineCommand(new() { ["op"] = "interaction_open" }).DispatchLane(false));
            Assert.IsFalse(emitted.Any(item => item.GetString("kind") == "plugin_action"));
            runtime.OpenSettingLink("base", "providers", new());
            Assert.IsTrue(JsonNode.DeepEquals(providers["url"], emitted.Single(item => item.GetString("kind") == "plugin_action")["url"]));
            var about = runtime.Page("base", "about", "");
            var appInfo = AssetUrlValue.Read(about.GetArray("items")[0]!["assetUrl"]);
            Assert.AreEqual("minirp://assets/minirp.base/app-info", appInfo);
            var notices = about.GetArray("items").Single(item => item.GetString("key") == "notices");
            Assert.AreEqual("base", notices.GetString("plugin"));
            var page = runtime.Page("base", "notices", "");
            Assert.IsTrue(JsonNode.DeepEquals(page, runtime.Page("licenses", "notices", "")));
            Assert.IsTrue(page.GetArray("items").All(row => row.GetString("type") == "page"));
            var component = runtime.Page("base", "license-sqlite", "");
            StringAssert.Contains(component.GetArray("items")[0].GetString("markdown"), "SQLite Is Public Domain");
            var project = runtime.Page("base", "license-minirp", "");
            var link = AssetUrlValue.Read(project.GetArray("items").Single(item => item.GetString("key") == "project-license")!["assetUrl"]);
            Assert.AreEqual("minirp://assets/minirp.base/project-license", link);

            async Task<string> ReadLicense(string url)
            {
                var handle = runtime.OpenHostAsset(url, new(), null).GetString("handle");
                try
                {
                    var part = await runtime.PullHostAsset(handle, TestContext.CancellationToken);
                    var bytes = port.TakeBinary(part.GetString("transfer"))!;
                    Assert.IsTrue((await runtime.PullHostAsset(handle, TestContext.CancellationToken)).GetBoolean("done"));
                    return System.Text.Encoding.UTF8.GetString(bytes);
                }
                finally { await runtime.CloseHostAsset(handle); }
            }

            var info = await ReadLicense(appInfo);
            StringAssert.Contains(info, "Link($ffmpegSource, \"https://github.com/RiversLee9312/MiniRP/releases/tag/v\" + $appVersion)");
            var fullText = string.Concat(runtime.Page("base", "license-telephoto", "").GetArray("items")
                .Select(row => row.GetString("markdown")));
            StringAssert.Contains(fullText, "END OF TERMS AND CONDITIONS");
            var license = await ReadLicense(link);
            StringAssert.Contains(license, "MIT License");
            Assert.AreEqual(license, await ReadLicense("minichat://assets/minichat.licenses/project-license"));
            Assert.AreEqual(license, await ReadLicense("minirp://assets/minirp.licenses/project-license"));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    public TestContext TestContext { get; set; } = null!;

    private static string Pack(string root, X509Certificate2 signer, string id, string manifest, string source)
    {
        var directory = Path.Combine(root, id);
        Directory.CreateDirectory(directory);
        ExtensionTestFixtures.WriteManifest(directory, manifest);
        File.WriteAllText(Path.Combine(directory, "index.js"), source);
        if (id == "publisher") ExtensionTestFixtures.ExportHook(directory, "ready");
        if (id == "publisher") File.WriteAllText(Path.Combine(directory, "item.txt"), "A");
        var archive = directory + ".plugin";
        PluginArchive.Pack(directory, archive, signer);
        return archive;
    }

    private static async Task<JsonObject> Until(Engine engine, PluginScripts scripts, Func<JsonObject, bool> condition, CancellationToken ct)
    {
        while (true)
        {
            JsonObject? found = null;
            foreach (var item in engine.Poll().OfType<JsonObject>())
            {
                switch (item.GetString("kind"))
                {
                    case "plugin_script":
                        var result = scripts.Step(item, ct, engine.Port.TakeBinary, engine.Port.WriteBinary);
                        engine.Dispatch(new() { ["op"] = "io_reply", ["id"] = item.GetString("id"), ["result"] = result });
                        break;
                    case "plugin_isolate_close": scripts.Close(item.GetString("isolate")); break;
                    case "plugin_error":
                    case "error": Assert.Fail(item.GetString("message")); break;
                }
                if (condition(item)) found = item;
            }
            if (found is not null) return found;
            await Task.Delay(8, ct);
        }
    }
}
