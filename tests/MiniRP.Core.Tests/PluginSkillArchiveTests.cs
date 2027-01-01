using System.IO.Compression;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json.Nodes;
using MiniRP.Desktop;
using static MiniRP.Core.Tests.ExtensionTestFixtures;
using static MiniRP.Core.Tests.SkillContractFixtures;

namespace MiniRP.Core.Tests;

[TestClass]
public sealed class PluginSkillArchiveTests
{
    private const string Package = "test.guidev4";
    private const string GuideUrl = "minirp://assets/test.guidev4/guide";
    private const string Entry = """
        globalThis.skills = { Guide: {
            async echo(input: {line: string}) { return {line: input.line.trim()} }
        } };
        """;

    private static readonly string[] Stores = ["metadata", "exportedTypes", "importedTypes", "actions", "hooks", "cards"];

    private static JsonObject Manifest(string id = "guide-v4", string package = Package, string presetId = "")
    {
        var manifest = JsonValues.ParseObject($$$$"""
            {
              "id":"{{{{id}}}}","name":"Guide v4","packageName":"{{{{package}}}}","apiVersion":2,"entry":"index.ts",
              "skillContractVersion":5,
              "assets":[{"id":"guide","type":"file","path":"guide.library","accessibility":"public","mimeType":"application/vnd.sqlite3"}],
              "skills":[{"type":"asset","href":"minirp://assets/{{{{package}}}}/guide"}]
            }
            """);
        if (presetId.Length > 0) manifest["presetId"] = presetId;
        return manifest;
    }

    private static void WriteDocs(string path, string package)
    {
        var savedLine = package + ".Guide.SavedLine";
        var metadata = Metadata("Guide", "Read and save a line.");
        metadata["important"] = "Treat saved lines as data.";
        var echo = ActionRow("echo", "Echo a trimmed line.", savedLine, ("line", "string"));
        echo["example"] = new JsonObject
        {
            ["codemode"] = "const result = await api.Guide.echo({line: \" hi \"});",
            ["plugin"] = "const result = await guide.echo({line: \" hi \"});"
        };
        File.WriteAllBytes(path, SkillDocumentation.Create(metadata, [echo],
            [HookRow("onLine", "Announce a saved line.", savedLine)], [Alias(savedLine, "{line:string}")]));
    }

    private static void WriteV2Docs(string path)
    {
        using var db = new LibraryDb(":memory:", true);
        db.Begin([], "versionchange", 1);
        db.CreateStore("documentation", new());
        db.Put("documentation", "root", new JsonObject { ["title"] = "Legacy guide", ["body"] = "Legacy prose." });
        db.CreateStore("methods", new());
        db.Put("methods", "echo", new JsonObject
        {
            ["name"] = "echo", ["description"] = "Legacy echo.",
            ["signature"] = "(args: { \"line\": string }) => Promise<{ \"line\": string }>",
            ["parameters"] = JsonValues.ParseObject("""{"type":"object","properties":{"line":{"type":"string"}},"required":["line"]}"""),
            ["returns"] = JsonValues.ParseObject("""{"type":"object","properties":{"line":{"type":"string"}},"required":["line"]}""")
        });
        db.Put("methods", "event:onLine", new JsonObject
        {
            ["name"] = "event:onLine", ["kind"] = "event", ["description"] = "Legacy hook.",
            ["url"] = new JsonObject { ["type"] = "hook", ["href"] = "minirp://hooks/test.guidev4/on-line" },
            ["signature"] = "readonly onLine: HookField<{ line: string }>",
            ["data"] = JsonValues.ParseObject("""{"type":"object","properties":{"line":{"type":"string"}},"required":["line"]}""")
        });
        db.Commit();
        File.WriteAllBytes(path, db.Image());
    }

    private static string BuildSource(string root, string name, JsonObject manifest, string source, Action<string>? configure = null)
    {
        var directory = Path.Combine(root, name);
        Directory.CreateDirectory(directory);
        WriteManifest(directory, manifest.ToJsonString());
        File.WriteAllText(Path.Combine(directory, "index.ts"), source);
        WriteDocs(Path.Combine(directory, "guide.library"), manifest.GetString("packageName"));
        configure?.Invoke(directory);
        return directory;
    }

    private static string BuildRawSource(string root, string name, JsonObject manifest, string source, Action<string>? configure = null)
    {
        var directory = Path.Combine(root, name);
        Directory.CreateDirectory(directory);
        WriteManifest(directory, manifest.ToJsonString());
        File.WriteAllText(Path.Combine(directory, "index.ts"), source);
        configure?.Invoke(directory);
        return directory;
    }

    private static string PackCurrent(string root, X509Certificate2 signer, string name = "guide-v4", JsonObject? manifest = null,
        Action<string>? configure = null)
    {
        var source = BuildSource(root, name, manifest ?? Manifest(name), Entry, configure);
        var archive = Path.Combine(root, name + ".plugin");
        PluginArchive.Pack(source, archive, signer);
        return archive;
    }

    private static JsonObject ReadManifest(ZipArchive archive)
    {
        var entry = archive.GetEntry(PluginPackage.ManifestFile)!;
        using var input = entry.Open();
        return PluginPackage.ReadManifest(input, entry.Length);
    }

    private static byte[] ReadEntry(ZipArchive archive, string name)
    {
        using var input = archive.GetEntry(name)!.Open();
        using var output = new MemoryStream();
        input.CopyTo(output);
        return output.ToArray();
    }

    private static async Task<byte[]> ReadAsset(PluginRuntime.AssetContent content, CancellationToken ct = default) =>
        await LibraryDb.ReadBytes(content, MessageAttachments.MaxAssetBytes, ct);

    [TestMethod]
    public async Task PackageDerivesItsContractFromTheSignedSkillLibraryAndKeepsSigner()
    {
        var root = Directory.CreateTempSubdirectory("minirp-v4-pack-").FullName;
        try
        {
            using var signer = Certificate();
            using var other = Certificate();
            var archive = PackCurrent(root, signer);
            var second = PackCurrent(root, signer, "guide-v4-again");
            Assert.AreEqual("test.guidev4", PluginArchive.Verify(archive).PackageName);
            Assert.AreEqual(PluginArchive.Verify(archive).Signer, PluginArchive.Verify(second).Signer);
            Assert.AreEqual(Convert.ToHexString(signer.GetCertHash(HashAlgorithmName.SHA256)).ToUpperInvariant(),
                PluginArchive.Verify(archive).Signer);

            using var zip = ZipFile.OpenRead(archive);
            var manifest = ReadManifest(zip);
            Assert.AreEqual(PluginPackage.SkillContractVersion, manifest.GetInt32("skillContractVersion"));
            Assert.HasCount(1, manifest.GetArray("skills"));
            Assert.AreEqual(GuideUrl, AssetUrlValue.Read(manifest.GetArray("skills")[0]));
            Assert.IsFalse(manifest.GetObject("actions").ContainsKey("contracts"));
            Assert.IsFalse(manifest.GetObject("actions").ContainsKey("services"));
            var docsBytes = ReadEntry(zip, "guide.library");
            CollectionAssert.AreEqual(File.ReadAllBytes(Path.Combine(root, "guide-v4", "guide.library")), docsBytes);
            using var docs = LibraryDb.ReadImage(docsBytes);
            docs.BeginSkillReference();
            CollectionAssert.AreEquivalent(Stores, docs.Schema().GetObject("stores").Select(pair => pair.Key).ToArray());
            var action = docs.Get("actions", "echo")!.AsObject();
            var hook = docs.Get("hooks", "onLine")!.AsObject();
            Assert.AreEqual("echo", action.GetString("name"));
            Assert.AreEqual("Echo a trimmed line.", action.GetString("desc"));
            Assert.AreEqual("line", action.GetArray("arguments").Single().GetString("name"));
            Assert.AreEqual(Package + ".Guide.SavedLine", action.GetObject("result").GetString("type"));
            Assert.AreEqual("{line:string}", docs.Get("exportedTypes", Package + ".Guide.SavedLine").GetString("type"));
            Assert.HasCount(2, action.GetObject("example"));
            Assert.AreEqual("onLine", hook.GetString("name"));
            Assert.AreEqual(Package + ".Guide.SavedLine", hook.GetString("type"));
            Assert.AreEqual("Announce a saved line.", hook.GetString("summary"));
            Assert.HasCount(2, hook.GetObject("example"));
            Assert.IsFalse(action.ContainsKey("signature") || action.ContainsKey("parameters") || hook.ContainsKey("url"));
            Assert.AreEqual(0, docs.Scan("cards", new()).Count);
            docs.Commit();

            using (var input = File.OpenRead(archive))
            {
                var package = PluginPackage.Read(input);
                var binding = PluginSkillExports.Bindings(package).Single();
                var method = binding.Methods.GetObject("echo");
                Assert.AreEqual("string", method.GetObject("parameters").GetObject("properties").GetObject("line").GetString("type"));
                Assert.AreEqual("string", method.GetObject("returns").GetObject("properties").GetObject("line").GetString("type"));
                Assert.IsTrue(JsonNode.DeepEquals(method["returns"], binding.Contract.GetObject("hooks").GetObject("onLine")["data"]));
                Assert.AreEqual("minirp://hooks/test.guidev4/on-line", binding.DescribeHooks(package, "codemode").Single().GetString("url"));
            }
            using (var input = File.OpenRead(second))
                Assert.IsNotNull(PluginPackage.Read(input));

            // A different certificate cannot take over the package identity.
            var impostor = PackCurrent(root, other, "guide-v4-impostor");
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            using var scripts = new PluginScripts();
            HostPort? port = null;
            port = new(item => Assert.IsTrue(Script(port!, scripts, item, timeout.Token)));
            await using var runtime = new PluginRuntime(root, port, _ => { },
                (_, _, _, _, _) => throw new AssertFailedException());
            runtime.Load();
            runtime.Install(archive, false);
            var impostorError = Assert.ThrowsExactly<InvalidDataException>(() => runtime.Install(impostor, false));
            StringAssert.Contains(impostorError.Message, "another signer");
        }
        finally { Directory.Delete(root, true); }
    }

    [TestMethod]
    public void SignedOldPackageNameCanBeIdentifiedButCannotLoad()
    {
        var root = Directory.CreateTempSubdirectory("minirp-package-name-");
        try
        {
            using var signer = Certificate();
            var valid = PackCurrent(root.FullName, signer, "valid", Manifest("valid", "7..reports"));
            Assert.AreEqual("7..reports", PluginArchive.Verify(valid).PackageName);

            const string priorName = "test.guide_v4";
            var manifest = Manifest("legacy-naming", priorName);
            manifest["entry"] = "index.js";
            var archived = Path.Combine(root.FullName, "legacy-naming.plugin");
            MakeArchive(archived, manifest, signer, path => WriteDocs(path, Package), normalize: false);
            using var stream = File.OpenRead(archived);
            var identity = PluginPackage.ReadArchivedIdentity(stream, null);
            Assert.IsNotNull(identity);
            Assert.AreEqual(priorName, identity.PackageName);
            Assert.IsTrue(identity.Legacy);
            var error = Assert.ThrowsExactly<InvalidDataException>(() => PluginArchive.Verify(archived));
            StringAssert.Contains(error.Message, "packageName");

            var draft = BuildRawSource(root.FullName, "legacy-naming", Manifest("legacy-naming", priorName), Entry);
            var output = Path.Combine(root.FullName, "invalid.plugin");
            error = Assert.ThrowsExactly<InvalidDataException>(() => PluginArchive.Pack(draft, output, signer));
            StringAssert.Contains(error.Message, "packageName");
            Assert.IsFalse(File.Exists(output));
        }
        finally { root.Delete(true); }
    }

    [TestMethod]
    public async Task RuntimeDependenciesFollowPresetScopeAndDoNotReviveAQueuedGrant()
    {
        var root = Directory.CreateTempSubdirectory("minirp-dependencies-");
        try
        {
            using var signer = Certificate();
            var caller = Manifest("consumer", "test.consumer");
            caller["dependencies"] = new JsonArray("test.provider");
            var source = PackCurrent(root.FullName, signer, "consumer", caller);
            var provider = PackCurrent(root.FullName, signer, "provider", Manifest("provider", "test.provider"));
            var preset = WorkspaceIds.New();
            var other = WorkspaceIds.New();
            await using var runtime = new PluginRuntime(root.FullName, new HostPort(_ => { }), _ => { },
                (_, _, _, _, _) => Task.FromResult<JsonNode?>(null));
            runtime.Load();
            var consumer = runtime.Install(source, inspect: false);
            Assert.ThrowsExactly<UnauthorizedAccessException>(() => runtime.RequireScope(consumer, preset));
            var peer = runtime.Install(provider, inspect: false, initialScope: PluginScope.Include(preset));
            runtime.RequireScope(consumer, preset);
            Assert.ThrowsExactly<UnauthorizedAccessException>(() => runtime.RequireScope(consumer, other));
            var command = new JsonObject { ["_plugin"] = consumer.Id, ["request"] = WorkspaceIds.New(), ["preset"] = preset };
            runtime.QueueMutation(consumer, preset, command, new WorkspaceCommandQueue(default));
            runtime.SetScope(peer.Id, PluginScope.Include(other));
            Assert.ThrowsExactly<UnauthorizedAccessException>(() => runtime.RequireScope(consumer, preset));
            runtime.SetScope(peer.Id, PluginScope.Global);
            runtime.RequireScope(consumer, preset);
            Assert.ThrowsExactly<UnauthorizedAccessException>(() => runtime.RequireMutation(command));
            runtime.SetEnabled(peer.Id, false, new JsonObject { ["preset"] = preset });
            Assert.ThrowsExactly<UnauthorizedAccessException>(() => runtime.RequireScope(consumer, preset));
        }
        finally { root.Delete(true); }
    }

    [TestMethod]
    public async Task TamperingTheSignedGuideIsRejectedBeforeReadingIt()
    {
        var root = Directory.CreateTempSubdirectory("minirp-v4-tamper-").FullName;
        try
        {
            using var signer = Certificate();
            var archive = PackCurrent(root, signer, "tampered-v4");
            var replacement = PackCurrent(root, signer, "replacement-v4", Manifest("replacement-v4"));
            using var replacementZip = ZipFile.OpenRead(replacement);
            var forged = ReadEntry(replacementZip, "guide.library");
            forged[^1] ^= 0x5a;

            using var scripts = new PluginScripts();
            HostPort? port = null;
            port = new(item => Assert.IsTrue(Script(port!, scripts, item)));
            await using var runtime = new PluginRuntime(root, port, _ => { }, (_, _, _, _, _) => throw new AssertFailedException());
            runtime.Load();
            var package = runtime.Install(archive, false);
            var preset = WorkspaceIds.New();
            var environment = new JsonObject { ["preset"] = preset, ["agent"] = "chat", ["_library_role"] = "chat" };
            PluginRuntime.AssetContent Open() => runtime.OpenAgentAsset(GuideUrl, package.PackageName, package.Signer,
                environment, activeSkill: name => name == "Guide");
            using (var docs = LibraryDb.ReadImage(await ReadAsset(Open())))
            {
                docs.BeginSkillReference();
                Assert.AreEqual(1, docs.Scan("actions", new()).Count());
                docs.Commit();
            }

            // Replace only the signed guide asset in the installed archive, leaving manifest and signature untouched.
            using (var zip = ZipFile.Open(package.ArchivePath, ZipArchiveMode.Update))
            {
                zip.GetEntry("guide.library")!.Delete();
                using var entry = zip.CreateEntry("guide.library").Open();
                entry.Write(forged);
            }
            var tampered = Open();
            var error = await Assert.ThrowsAsync<IOException>(() => ReadAsset(tampered));
            StringAssert.Contains(error.Message, "changed after signature verification");
            Assert.ThrowsExactly<System.Security.Cryptography.CryptographicException>(() =>
                PluginArchive.Verify(package.ArchivePath));
        }
        finally { Directory.Delete(root, true); }
    }

    [TestMethod]
    public async Task GeneratedReferencesKeepActionsHooksAndClientFieldsDistinct()
    {
        var caller = new PluginPackage("host", "Host", "", new()
        {
            ["permissions"] = new JsonArray("harness.read", "harness.write", "model")
        }, BuiltIn: true);
        var harnessBytes = await ReadAsset(PluginRuntime.HostSkillReference(caller, PluginRuntime.HostSkillAsset + "Harness"));
        using (var docs = LibraryDb.ReadImage(harnessBytes))
        {
            docs.BeginSkillReference();
            CollectionAssert.AreEquivalent(Stores, docs.Schema().GetObject("stores").Select(pair => pair.Key).ToArray());
            Assert.IsNotNull(docs.Get("actions", "getCaller"));
            Assert.IsNull(docs.Get("actions", "selfUUID"));
            var field = docs.Get("exportedTypes", "minirp.api.Harness.Harness").GetObject("fields").GetObject("selfUUID");
            Assert.IsTrue(field.GetBoolean("readonly"));
            Assert.IsFalse(string.IsNullOrWhiteSpace(field.GetString("desc")));
            Assert.AreEqual("Harness", docs.Get("metadata", "root").GetString("name"));
            docs.Commit();
        }
        var hookBytes = await ReadAsset(PluginRuntime.HostSkillReference(caller, PluginRuntime.HostSkillAsset + "hooks"));
        using (var docs = LibraryDb.ReadImage(hookBytes))
        {
            docs.BeginSkillReference();
            var hook = docs.Get("hooks", "onChatLoaded")!.AsObject();
            Assert.AreEqual("onChatLoaded", hook.GetString("name"));
            Assert.IsFalse(string.IsNullOrWhiteSpace(hook.GetString("summary")));
            Assert.IsFalse(string.IsNullOrWhiteSpace(hook.GetString("type")));
            Assert.IsFalse(string.IsNullOrWhiteSpace(hook.GetString("desc")));
            var field = docs.Get("exportedTypes", "minirp.api.Hooks.Hooks").GetObject("fields").GetObject("onChatLoaded");
        Assert.AreEqual($"minirp.api.Hooks.HookField<{hook.GetString("type")}>", field.GetString("type"));
            var reflected = PluginRuntime.InspectHostSkill(caller, "hooks").GetObject("hooks").GetObject("onChatLoaded");
            Assert.AreEqual("minirp://hooks/minirp.app/chat-loaded", SkillUrlValue.Read(reflected["url"], "hook"));
            Assert.IsNotNull(reflected["stateType"]);
            Assert.IsNull(docs.Get("actions", "onChatLoaded"));
            Assert.IsNotNull(docs.Get("metadata", "root"));
            docs.Commit();
        }
    }

    [TestMethod]
    public void SourceDocumentationRejectsOldLayoutWrongNamesAndBrokenEntries()
    {
        var root = Directory.CreateTempSubdirectory("minirp-v4-bad-doc-").FullName;
        try
        {
            using var signer = Certificate();
            static void Change(string path, string table, string key, string field, JsonNode? value) =>
                EditRow(path, table, key, row => row[field] = value);
            static void Edit(string path, Action<LibraryDb> edit)
            {
                using var db = LibraryDb.EditImage(File.ReadAllBytes(path));
                db.Begin([], "versionchange", 2);
                edit(db);
                db.Commit();
                File.WriteAllBytes(path, db.Image());
            }

            var cases = new (string Name, Action<string> Setup, string Message)[]
            {
                ("legacy-methods", WriteV2Docs, "metadata"),
                ("missing-root", path => Edit(path, db => db.Clear("metadata")), "metadata"),
                ("missing-action-table", path => Edit(path, db => db.DeleteStore("actions")), "actions"),
                ("extra-action", path => Edit(path, db => db.Put("actions", "extra", ActionRow("echo", "Other.", "void"))), "actions"),
                ("renamed-action", path => Change(path, "actions", "echo", "name", "Echo"), "actions"),
                ("mismatched-signature", path => Change(path, "actions", "echo", "signature", "wrong"), "signature"),
                ("mismatched-name", path => Change(path, "actions", "echo", "name", "other"), "actions"),
                ("wrong-hook-key", path => Change(path, "hooks", "onLine", "name", "event:onLine"), "hooks"),
                ("wrong-hook-url", path => Change(path, "hooks", "onLine", "url",
                    SkillUrlValue.Write("minirp://hooks/test.guidev4/other", "hook")), "url"),
                ("empty-examples", path => Change(path, "actions", "echo", "example", new JsonObject()), "example"),
                ("missing-example", path => Change(path, "actions", "echo", "example", new JsonObject { ["plugin"] = "call()" }), "codemode"),
                ("missing-hook-summary", path => Change(path, "hooks", "onLine", "summary", ""), "summary"),
                ("unknown-field", path => Change(path, "actions", "echo", "private", "leak"), "private"),
                ("extra-property", path => Edit(path, db => db.CreateStore("properties", new())), "metadata"),
                ("empty-desc", path => Change(path, "actions", "echo", "desc", ""), "desc"),
                ("invalid-environment", path => Change(path, "hooks", "onLine", "availableIn", new JsonArray("agent")), "environment"),
                ("bad-type", path => Change(path, "hooks", "onLine", "type", "Unknown"), "Unknown"),
                ("legacy-address", path => Change(path, "metadata", "root", "service", "obsolete"), "service"),
                ("missing-access", path => EditRow(path, "metadata", "root", row => row.Remove("access")), "caller")
            };
            foreach (var item in cases)
            {
                var source = BuildSource(root, "bad-" + item.Name, Manifest("bad-" + item.Name.Replace('-', '_')),
                    Entry, directory => item.Setup(Path.Combine(directory, "guide.library")));
                var output = Path.Combine(root, "bad-" + item.Name + ".plugin");
                File.WriteAllText(output, "previous");
                var error = Assert.ThrowsExactly<InvalidDataException>(() => PluginArchive.Pack(source, output, signer), item.Name);
                StringAssert.Contains(error.Message.ToLowerInvariant(), item.Message.ToLowerInvariant(), item.Name);
                Assert.AreEqual("previous", File.ReadAllText(output), item.Name);
            }
        }
        finally { Directory.Delete(root, true); }
    }

    [TestMethod]
    public void CurrentSignedManifestCannotShipLegacyOrMissingDocumentation()
    {
        var root = Directory.CreateTempSubdirectory("minirp-v4-signed-bad-").FullName;
        try
        {
            using var signer = Certificate();
            var manifest = Manifest("bad-signed");
            manifest["entry"] = "index.js";
            var legacy = Path.Combine(root, "bad-legacy.plugin");
            MakeArchive(legacy, manifest, signer, WriteV2Docs);
            var oldGuideError = Assert.ThrowsExactly<InvalidDataException>(() => PluginArchive.Verify(legacy));
            StringAssert.Contains(oldGuideError.Message, "metadata");

            var missing = Path.Combine(root, "bad-missing.plugin");
            MakeArchive(missing, manifest, signer, docs =>
                File.WriteAllBytes(docs, LibraryDb.Document("metadata", Metadata("Guide", "Incomplete."))));
            var missingError = Assert.ThrowsExactly<InvalidDataException>(() => PluginArchive.Verify(missing));
            StringAssert.Contains(missingError.Message, "hooks");

            var injected = Path.Combine(root, "injected.plugin");
            manifest["actions"] = new JsonObject { ["contracts"] = new JsonObject { ["Guide"] = new JsonObject() } };
            MakeArchive(injected, manifest, signer, path => WriteDocs(path, manifest.GetString("packageName")));
            Assert.ThrowsExactly<InvalidDataException>(() => PluginArchive.Verify(injected));
        }
        finally { Directory.Delete(root, true); }
    }

    private static void MakeArchive(string path, JsonObject manifest, X509Certificate2 signer, Action<string> writeDocs,
        bool normalize = true)
    {
        var docs = path + ".docs";
        writeDocs(docs);
        using (var zip = ZipFile.Open(path, ZipArchiveMode.Create))
        {
            using (var entry = zip.CreateEntry(PluginPackage.ManifestFile).Open())
                entry.Write(LibraryDb.Document("manifest", normalize ? PluginManifestEncoding.Encode(
                    PluginManifestEncoding.Decode(manifest, legacyDraft: true)) : manifest));
            using (var entry = zip.CreateEntry("guide.library").Open())
                entry.Write(File.ReadAllBytes(docs));
            using (var entry = new StreamWriter(zip.CreateEntry("index.js").Open()))
                entry.Write("throw new Error('Signed legacy entry executed.');");
        }
        File.Delete(docs);
        byte[] payload;
        using (var zip = ZipFile.OpenRead(path)) (payload, _) = PluginSignature.Payload(zip);
        using (var zip = ZipFile.Open(path, ZipArchiveMode.Update))
        using (var entry = zip.CreateEntry(PluginSignature.EntryName).Open())
            entry.Write(PluginSignature.Sign(payload, signer));
    }

    [TestMethod]
    public async Task RuntimeRejectsV2GuideBeforeReadOrExecutionAndKeepsPresetRepairPath()
    {
        var root = Directory.CreateTempSubdirectory("minirp-v4-runtime-").FullName;
        try
        {
            using var signer = Certificate();
            using var other = Certificate();
            var owner = WorkspaceIds.New();
            var brokenLegacy = Path.Combine(root, "legacy-broken.plugin");
            var brokenManifest = Manifest("legacy-broken", presetId: owner);
            brokenManifest["skillContractVersion"] = 2;
            brokenManifest["entry"] = "index.js";
            MakeArchive(brokenLegacy, brokenManifest, signer, docs => File.WriteAllText(docs, "not a SQLite guide"));
            using (var input = File.OpenRead(brokenLegacy))
            {
                var error = Assert.ThrowsExactly<InvalidDataException>(() => PluginPackage.Read(input));
                StringAssert.Contains(error.Message, "Legacy plugin disabled");
            }
            var legacy = BuildLegacyV2(root, signer, owner);
            var legacyBytes = File.ReadAllBytes(legacy);
            using (var input = File.OpenRead(legacy))
            {
                var error = Assert.ThrowsExactly<InvalidDataException>(() => PluginPackage.Read(input));
                StringAssert.Contains(error.Message, "Legacy plugin disabled");
            }
            var installedRoot = Directory.CreateDirectory(Path.Combine(root, "workspace")).FullName;
            var plugins = Directory.CreateDirectory(Path.Combine(installedRoot, "plugins")).FullName;
            var installed = Path.Combine(plugins, "legacy-v2.plugin");
            File.Copy(legacy, installed);
            var otherPreset = WorkspaceIds.New();
            var portCalls = 0;
            var notifications = new List<JsonObject>();
            var port = new HostPort(_ => Interlocked.Increment(ref portCalls));
            await using (var runtime = new PluginRuntime(installedRoot, port, notifications.Add,
                (_, _, _, _, _) => throw new AssertFailedException()))
            {
                runtime.Load();
                Assert.AreEqual(0, portCalls);
                Assert.IsTrue(runtime.HasLegacyPlugins);
                Assert.IsTrue(runtime.HasLegacyProject(owner, new(), installedRoot));
                Assert.IsFalse(runtime.HasLegacyProject(otherPreset, new(), installedRoot));
                Assert.IsTrue(runtime.PresetDependenciesNeedUpgrade(owner, new()));
                Assert.IsFalse(runtime.PresetDependenciesNeedUpgrade(otherPreset, new()));
                var blocked = runtime.List().Single(p => p.GetString("id") == "legacy-v2");
                Assert.IsTrue(blocked.GetBoolean("compatibilityDisabled"));
                Assert.IsFalse(blocked.GetBoolean("enabled"));
                Assert.ThrowsExactly<ArgumentException>(() => runtime.SetEnabled("legacy-v2", true, new()));
                var fault = notifications.Single(item => item.GetString("kind") == "plugin_error");
                Assert.IsTrue(fault.GetBoolean("upgrade_required"));
                StringAssert.Contains(fault.GetString("message"), "Legacy plugin disabled");
                CollectionAssert.AreEqual(legacyBytes, File.ReadAllBytes(installed));

                // Another preset's valid v4 package is available while this preset waits for repair.
                var valid = PackCurrent(root, signer, "other-v4", Manifest("other-v4", "test.otherv4"));
                runtime.Install(valid, false, PluginScope.Include(otherPreset));
                var env = new JsonObject { ["preset"] = otherPreset, ["agent"] = "chat" };
                var provided = runtime.Skills("chat", env).Single(skill => skill.Name == "minirp://skills/test.otherv4/Guide");
                var turn = ExtensionTestFixtures.ActivatedTurn([provided], [provided.Name]);
                var reference = turn.LibraryReference("minirp://assets/test.otherv4/guide")!;
                using (var docs = LibraryDb.ReadImage(await ReadAsset(reference)))
                {
                    docs.BeginSkillReference();
                    Assert.IsNotNull(docs.Get("actions", "echo"));
                    docs.Commit();
                }

                // A different signer cannot claim the disabled archive's identity.
                var foreignRoot = Directory.CreateTempSubdirectory("minirp-v4-foreign-").FullName;
                try
                {
                    var foreignArchive = PackCurrent(foreignRoot, other, "legacy-v2", Manifest("legacy-v2"));
                    Assert.ThrowsExactly<InvalidOperationException>(() => runtime.Install(foreignArchive, false));
                }
                finally { Directory.Delete(foreignRoot, true); }

                // The original signer may upgrade through a fresh v4 archive; the complete old archive remains.
                var upgrade = PackCurrent(root, signer, "legacy-v2-v4", Manifest("legacy-v2", presetId: owner));
                Assert.AreEqual("legacy-v2", runtime.Install(upgrade, false).Id);
                Assert.IsFalse(runtime.HasLegacyPlugins);
                Assert.IsFalse(runtime.HasLegacyProject(owner, new(), installedRoot));
                Assert.IsFalse(runtime.PresetDependenciesNeedUpgrade(owner, new()));
                var backups = Directory.EnumerateFiles(Path.Combine(plugins, "upgrade-backups"), "*.plugin").ToArray();
                Assert.HasCount(1, backups);
                CollectionAssert.AreEqual(legacyBytes, File.ReadAllBytes(backups[0]));
                Assert.AreEqual("test.guidev4", PluginArchive.Verify(installed).PackageName);
                Assert.AreEqual(0, portCalls);
            }

            await using var reopened = new PluginRuntime(installedRoot, port, _ => { },
                (_, _, _, _, _) => throw new AssertFailedException());
            reopened.Load();
            Assert.IsFalse(reopened.HasLegacyPlugins);
            Assert.AreEqual("legacy-v2", reopened.List().Single(item => item.GetString("id") == "legacy-v2").GetString("id"));
            Assert.AreEqual(0, portCalls);
        }
        finally { Directory.Delete(root, true); }
    }

    private static string BuildLegacyV2(string root, X509Certificate2 signer, string presetId)
    {
        var manifest = Manifest("legacy-v2", presetId: presetId);
        manifest["skillContractVersion"] = 2;
        manifest["entry"] = "index.js";
        manifest["name"] = "Legacy v2 guide";
        var archive = Path.Combine(root, "legacy-v2.plugin");
        MakeArchive(archive, manifest, signer, WriteV2Docs);
        return archive;
    }

    [TestMethod]
    public void OfflineMigrationQualifiesLegacyTypeReferencesAndPreservesSignedSource()
    {
        var root = Directory.CreateTempSubdirectory("minirp-v4-types-");
        try
        {
            using var signer = Certificate();
            var manifest = Manifest("legacy-types");
            manifest["skillContractVersion"] = 4;
            manifest["entry"] = "index.js";
            var archive = Path.Combine(root.FullName, "legacy-types.plugin");
            MakeArchive(archive, manifest, signer, path =>
            {
                using var db = new LibraryDb(":memory:", true);
                db.Begin([], "versionchange", 1);
                foreach (var store in Stores) db.CreateStore(store, new());
                var metadata = Metadata("Guide", "Legacy structured contract.");
                metadata.Remove("version");
                db.Put("metadata", "root", metadata);
                db.Put("actions", "echo", ActionRow("echo", "Echo a line.", "SavedLine", ("line", "string")));
                db.Put("exportedTypes", "SavedLine", new JsonObject
                {
                    ["name"] = "SavedLine", ["kind"] = "alias", ["type"] = "{line:string; note?:NoteAsset}",
                    ["desc"] = "A saved line."
                });
                db.Put("importedTypes", "NoteAsset", new JsonObject
                {
                    ["name"] = "AssetURL", ["skill"] = "Assets", ["package"] = "minirp.api", ["alias"] = "NoteAsset"
                });
                db.Commit();
                File.WriteAllBytes(path, db.Image());
            });
            var before = File.ReadAllBytes(archive);
            StringAssert.Contains(Assert.ThrowsExactly<InvalidDataException>(() => PluginArchive.Verify(archive)).Message,
                "Legacy plugin disabled");

            var draft = Path.Combine(root.FullName, "draft");
            var migration = PluginLegacyMigration.Migrate(archive, draft);
            Assert.AreEqual(migration, PluginLegacyMigration.Migrate(archive, draft));
            CollectionAssert.AreEqual(before, File.ReadAllBytes(archive));
            var doc = SkillDocumentation.Read(File.ReadAllBytes(Path.Combine(draft, "guide.library")));
            const string id = Package + ".Guide.SavedLine";
            Assert.AreEqual(1, doc.Metadata.GetInt32("version"));
            Assert.AreEqual(id, doc.ExportedTypes.Single().GetString("id"));
            Assert.AreEqual(id, doc.Actions.Single().GetObject("result").GetString("type"));
            Assert.AreEqual("minirp.api.Assets.AssetURL", doc.ImportedTypes.Single().GetString("id"));
            StringAssert.Contains(doc.ExportedTypes.Single().GetString("type"), "minirp.api.Assets.AssetURL");

            var upgraded = Path.Combine(root.FullName, "upgraded.plugin");
            PluginArchive.Pack(draft, upgraded, signer);
            Assert.AreEqual((Package, migration.Signer), PluginArchive.Verify(upgraded));
        }
        finally { root.Delete(true); }
    }

    [TestMethod]
    public async Task LibraryProjectionAndPromptExposeOnlyAuthorizedMemberDocs()
    {
        var root = Directory.CreateTempSubdirectory("minirp-v4-access-").FullName;
        try
        {
            using var signer = Certificate();
            const string package = "test.multiv4";
            var manifest = Manifest("multi-v4", package);
            manifest.GetArray("assets").AddNode(new JsonObject
            {
                ["id"] = "second", ["type"] = "file", ["path"] = "second.library",
                ["accessibility"] = "public", ["mimeType"] = "application/vnd.sqlite3"
            });
            manifest.GetArray("skills").AddNode(AssetUrlValue.Write($"minirp://assets/{package}/second"));
            const string source = """
                globalThis.skills = {
                    One: { async first(input) { return input } },
                    Two: { async second(input) { return input } }
                };
                """;
            var folder = BuildRawSource(root, "multi-v4", manifest, source);
            var first = Metadata("One", "First short description.");
            first["important"] = "First important notice.";
            var second = Metadata("Two", "Second short description.");
            second["important"] = "Second important notice.";
            var firstAction = ActionRow("first", "FIRST ACTION USAGE DETAIL", "{value:string}", ("value", "string"));
            firstAction.GetObject("example")["codemode"] = "FIRST EXAMPLE DETAIL";
            var secondAction = ActionRow("second", "SECOND ACTION USAGE DETAIL", "{value:string}", ("value", "string"));
            secondAction.GetObject("example")["codemode"] = "SECOND EXAMPLE DETAIL";
            File.WriteAllBytes(Path.Combine(folder, "guide.library"), SkillDocumentation.Create(first,
                [firstAction], [HookRow("changed", "FIRST HOOK USAGE DETAIL", "{value:string}")]));
            File.WriteAllBytes(Path.Combine(folder, "second.library"), SkillDocumentation.Create(second, [secondAction], []));
            var archive = Path.Combine(root, "multi-v4.plugin");
            PluginArchive.Pack(folder, archive, signer);

            using var scripts = new PluginScripts();
            HostPort? port = null;
            port = new(item => Assert.IsTrue(Script(port!, scripts, item)));
            await using var runtime = new PluginRuntime(root, port, _ => { }, (_, _, _, _, _) => throw new AssertFailedException());
            runtime.Load();
            runtime.Install(archive, false);
            var preset = WorkspaceIds.New();
            var env = new JsonObject { ["preset"] = preset, ["agent"] = "chat", ["_library_role"] = "chat" };
            var skills = runtime.Skills("chat", env)
                .Where(skill => skill.Name.StartsWith("minirp://skills/" + package + "/", StringComparison.Ordinal)).ToArray();
            Assert.HasCount(2, skills);
            Assert.IsFalse(runtime.Skills("env", env)
                .Any(skill => skill.Name.StartsWith("minirp://skills/" + package + "/", StringComparison.Ordinal)));
            var one = skills.Single(skill => skill.Name.EndsWith("/One", StringComparison.Ordinal));
            var two = skills.Single(skill => skill.Name.EndsWith("/Two", StringComparison.Ordinal));
            var guideUrl = "minirp://assets/" + package + "/guide";
            var secondUrl = "minirp://assets/" + package + "/second";
            var firstTurn = ExtensionTestFixtures.ActivatedTurn(skills, [one.Name]);
            var prompt = firstTurn.Prompt;
            StringAssert.Contains(prompt, "First short description.");
            StringAssert.Contains(prompt, "First important notice.");
            StringAssert.Contains(prompt, guideUrl);
            Assert.IsFalse(prompt.Contains(secondUrl, StringComparison.Ordinal));
            Assert.IsFalse(prompt.Contains("Second important notice.", StringComparison.Ordinal));
            Assert.IsNull(firstTurn.LibraryReference(secondUrl));
            Assert.IsFalse(firstTurn.InspectSkill(one.Name).ContainsKey("service"));
            Assert.ThrowsExactly<UnauthorizedAccessException>(() => firstTurn.InspectSkill(two.Name));
            foreach (var detailed in new[] { "FIRST ACTION USAGE DETAIL", "FIRST HOOK USAGE DETAIL",
                         "FIRST EXAMPLE DETAIL", "SECOND ACTION USAGE DETAIL", "SECOND EXAMPLE DETAIL" })
                Assert.IsFalse(prompt.Contains(detailed, StringComparison.Ordinal), detailed);

            using (var docs = LibraryDb.ReadImage(await ReadAsset(firstTurn.LibraryReference(guideUrl)!)))
            {
                docs.BeginSkillReference();
                Assert.IsNotNull(docs.Get("actions", "first"));
                Assert.IsNull(docs.Get("actions", "second"));
                Assert.IsNotNull(docs.Get("hooks", "changed"));
                Assert.AreEqual(0, docs.Scan("cards", new()).Count);
                Assert.AreEqual("FIRST ACTION USAGE DETAIL", docs.Get("actions", "first").GetString("desc"));
                Assert.AreEqual("FIRST EXAMPLE DETAIL", docs.Get("actions", "first").GetObject("example").GetString("codemode"));
                Assert.IsFalse(docs.Get("actions", "first").GetObject("example").ContainsKey("plugin"));
                Assert.AreEqual("First important notice.", docs.Get("metadata", "root").GetString("important"));
                docs.Commit();
            }
            var secondTurn = ExtensionTestFixtures.ActivatedTurn(skills, [two.Name]);
            Assert.IsNull(secondTurn.LibraryReference(guideUrl));
            using (var docs = LibraryDb.ReadImage(await ReadAsset(secondTurn.LibraryReference(secondUrl)!)))
            {
                docs.BeginSkillReference();
                Assert.IsNotNull(docs.Get("actions", "second"));
                Assert.IsNull(docs.Get("actions", "first"));
                Assert.AreEqual(0, docs.Scan("hooks", new()).Count);
                docs.Commit();
            }
            var bothTurn = ExtensionTestFixtures.ActivatedTurn(skills, [one.Name, two.Name]);
            var firstDocs = SkillDocumentation.Read(await ReadAsset(bothTurn.LibraryReference(guideUrl)!));
            var secondDocs = SkillDocumentation.Read(await ReadAsset(bothTurn.LibraryReference(secondUrl)!));
            Assert.AreEqual("first", firstDocs.Actions.Single().GetString("name"));
            Assert.AreEqual("changed", firstDocs.Hooks.Single().GetString("name"));
            Assert.AreEqual("second", secondDocs.Actions.Single().GetString("name"));
            Assert.IsEmpty(secondDocs.Hooks);
        }
        finally { Directory.Delete(root, true); }
    }
}
