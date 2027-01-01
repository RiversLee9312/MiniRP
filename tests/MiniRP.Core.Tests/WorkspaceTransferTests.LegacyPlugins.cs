using System.IO.Compression;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json.Nodes;

namespace MiniRP.Core.Tests;

public sealed partial class WorkspaceTransferTests
{
    [TestMethod]
    public async Task ExportKeepsVerifiedLegacyPluginOwnershipWithoutBundlingOtherProjects()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var source = new Workspace(Path.Combine(root.FullName, "source"));
            var preset = source.InitialPreset().Id;
            await using var runtime = Runtime(source);
            var package = runtime.Install(Pack(root.FullName, preset, legacy: true), inspect: false);
            var transfer = new WorkspaceTransfer(source, runtime);
            async Task<bool> IncludesPlugin(string name)
            {
                var archive = Path.Combine(root.FullName, name + ".zip");
                await transfer.Export("preset", preset, "", "", archive, TestContext.CancellationToken);
                using var zip = ZipFile.OpenRead(archive);
                using var stream = zip.GetEntry("presets/" + preset + ".json")!.Open();
                var record = JsonNode.Parse(stream)!;
                var included = zip.GetEntry("plugins/" + package.Id + ".plugin") != null;
                Assert.AreEqual(included, record.GetObject(PluginRuntime.LegacyOwners).GetString(package.Id) == package.Signer);
                return included;
            }
            var deployment = Path.Combine(SessionFiles.PluginDirectory(source.Root, preset), "fixture", "deployment.json");
            AtomicFile.Write(deployment, """{"signer":"different"}""");
            Assert.IsFalse(await IncludesPlugin("unrelated"));
            AtomicFile.Write(deployment, new JsonObject { ["signer"] = package.Signer }.ToJsonString());
            Assert.IsTrue(await IncludesPlugin("matched"));

            var imported = new Workspace(Path.Combine(root.FullName, "imported"), false);
            var ct = TestContext.CancellationToken;
            await using (var target = Runtime(imported))
                await new WorkspaceTransfer(imported, target).Import("preset", Path.Combine(root.FullName, "matched.zip"), ct);
            await using var reopened = Runtime(new Workspace(imported.Root, false));
            var roundtrip = Path.Combine(root.FullName, "roundtrip.zip");
            await new WorkspaceTransfer(imported, reopened).Export("preset", preset, "", "", roundtrip, ct);
            using var result = ZipFile.OpenRead(roundtrip);
            Assert.IsNotNull(result.GetEntry("plugins/" + package.Id + ".plugin"));
            reopened.RequireScope(package.Id, preset);
            Assert.ThrowsExactly<UnauthorizedAccessException>(() => reopened.RequireScope(package.Id, WorkspaceIds.New()));
        }
        finally { root.Delete(true); }
    }

    [TestMethod]
    public async Task SignedLegacyArchiveImportsDormantAndRetainsCheckpointAndPluginIdentity()
    {
        var root = Directory.CreateTempSubdirectory("minirp-legacy-transfer-");
        try
        {
            var ct = TestContext.CancellationToken;
            var source = new Workspace(Path.Combine(root.FullName, "source"));
            source.Select(source.InitialPreset().Id, null);
            source.Save();
            var preset = source.PresetId;
            var save = Path.Combine(root.FullName, "save.zip");
            await using (var runtime = Runtime(source))
                await new WorkspaceTransfer(source, runtime).Export("save", preset, "", "", save, ct);
            const string plugin = "draft-legacy.plugin";
            using var key = RSA.Create(2048);
            var request = new CertificateRequest("CN=Portable legacy fixture", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            using var signer = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
            using var otherKey = RSA.Create(2048);
            using var otherSigner = new CertificateRequest("CN=Other fixture", otherKey, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1)
                .CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));

            string Archive(string name, string owner, X509Certificate2 certificate, bool damaged = false)
            {
                var package = Path.Combine(root.FullName, name + ".plugin");
                using (var zip = ZipFile.Open(package, ZipArchiveMode.Create))
                {
                    using (var entry = new StreamWriter(zip.CreateEntry("manifest.json").Open()))
                        entry.Write(JsonValues.Serialize(new JsonObject { ["id"] = "draft-legacy", ["packageName"] = "local.minirp.plegacy",
                            ["name"] = "Legacy fixture", ["presetId"] = owner, ["apiVersion"] = 2, ["entry"] = "index.js" }));
                    using var script = new StreamWriter(zip.CreateEntry("index.js").Open());
                    script.Write("throw new Error('Legacy code must stay disabled.');");
                }
                byte[] payload;
                using (var zip = ZipFile.OpenRead(package)) payload = PluginSignature.Payload(zip).Bytes;
                using (var zip = ZipFile.Open(package, ZipArchiveMode.Update))
                {
                    using (var signature = zip.CreateEntry(PluginSignature.EntryName).Open())
                        signature.Write(PluginSignature.Sign(payload, certificate));
                    if (damaged)
                    {
                        zip.GetEntry("index.js")!.Delete();
                        using var script = new StreamWriter(zip.CreateEntry("index.js").Open());
                        script.Write("altered");
                    }
                }
                var archive = Path.Combine(root.FullName, name + ".zip");
                File.Copy(save, archive);
                using (var zip = ZipFile.Open(archive, ZipArchiveMode.Update))
                    zip.CreateEntryFromFile(package, "plugins/" + plugin);
                return archive;
            }

            var invalidScope = Archive("wrong-owner", WorkspaceIds.New(), signer);
            var invalidSignature = Archive("wrong-signature", preset, signer, true);
            var target = new Workspace(Path.Combine(root.FullName, "target"), false);
            await using var imported = Runtime(target);
            var transfer = new WorkspaceTransfer(target, imported);
            await Assert.ThrowsExactlyAsync<InvalidDataException>(() => transfer.Import("save", invalidScope, ct));
            await Assert.ThrowsAsync<CryptographicException>(() => transfer.Import("save", invalidSignature, ct));
            Assert.IsEmpty(target.Presets());
            var valid = Archive("valid", preset, signer);
            await transfer.Import("save", valid, ct);
            Assert.IsTrue(imported.HasLegacyPlugins);
            Assert.IsTrue(imported.PresetDependenciesNeedUpgrade(preset, new()));
            Assert.IsFalse(imported.PresetDependenciesNeedUpgrade(WorkspaceIds.New(), new()));
            var dormant = imported.List().Single(entry => entry.GetString("id") == "draft-legacy");
            Assert.IsTrue(dormant.GetBoolean("compatibilityDisabled"));
            Assert.IsFalse(dormant.GetBoolean("enabled"));
            var installed = Path.Combine(target.Root, "plugins", plugin);
            var original = File.ReadAllBytes(Path.Combine(root.FullName, "valid.plugin"));
            CollectionAssert.AreEqual(original, File.ReadAllBytes(installed));
            await transfer.Import("save", valid, ct);
            await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => transfer.Import("save", Archive("collision", preset, otherSigner), ct));
            CollectionAssert.AreEqual(original, File.ReadAllBytes(installed));
            var roundtrip = Path.Combine(root.FullName, "roundtrip.zip");
            await transfer.Export("save", preset, "", "", roundtrip, ct);
            using (var zip = ZipFile.OpenRead(roundtrip))
            using (var entry = zip.GetEntry("plugins/" + plugin)!.Open())
            using (var bytes = new MemoryStream())
            {
                entry.CopyTo(bytes);
                CollectionAssert.AreEqual(original, bytes.ToArray());
            }
            using var package = File.OpenRead(installed);
            var identity = PluginPackage.ReadArchivedIdentity(package, null)!;
            using var settings = MemoryDb.ReadOnly(Path.Combine(target.Root, "plugins", "data", identity.StorageKey, "settings.sqlite"));
            var scope = PluginScope.Parse(JsonValues.ParseObject(settings.Get("host/scope")!));
            Assert.IsTrue(scope.Allows(preset));
            Assert.IsFalse(scope.Allows(WorkspaceIds.New()));
        }
        finally { root.Delete(recursive: true); }
    }

    [TestMethod]
    public async Task OriginalLegacyContainerArchiveRetainsEveryCheckpointChunkWithDisabledPlugin()
    {
        var archive = Environment.GetEnvironmentVariable("MINIRP_LEGACY_CONTAINER_ARCHIVE");
        if (string.IsNullOrWhiteSpace(archive)) Assert.Inconclusive("Set MINIRP_LEGACY_CONTAINER_ARCHIVE to the original synthetic x86 workspace save.");
        var root = Directory.CreateTempSubdirectory("minirp-original-legacy-transfer-");
        try
        {
            using var zip = ZipFile.OpenRead(archive!);
            using var header = new StreamReader(zip.GetEntry("archive.json")!.Open());
            var preset = JsonValues.ParseObject(header.ReadToEnd()).GetString("preset");
            var target = new Workspace(Path.Combine(root.FullName, "target"), false);
            await using var runtime = Runtime(target);
            var transfer = new WorkspaceTransfer(target, runtime);
            await transfer.Import("save", archive!, TestContext.CancellationToken);
            Assert.IsTrue(runtime.HasLegacyPlugins);
            Assert.IsTrue(runtime.PresetDependenciesNeedUpgrade(preset, new()));
            var preserved = zip.Entries.Where(entry => entry.FullName.StartsWith("containers/", StringComparison.Ordinal) ||
                entry.FullName.StartsWith("plugins/", StringComparison.Ordinal)).ToArray();
            var plugin = preserved.Single(entry => entry.FullName.EndsWith(".plugin", StringComparison.Ordinal));
            using (var input = File.OpenRead(Path.Combine(target.Root, plugin.FullName)))
            {
                var identity = PluginPackage.ReadArchivedIdentity(input, null);
                Assert.IsNotNull(identity);
                Assert.IsTrue(identity.Legacy);
                Assert.AreEqual(preset, identity.PresetId);
                var installed = runtime.List();
                Assert.HasCount(2, installed);
                Assert.AreEqual("base", installed.Single(item => item.GetBoolean("builtIn")).GetString("id"));
                var blocked = installed.Single(item => item.GetString("id") == identity.Id);
                Assert.AreEqual(identity.PackageName, blocked.GetString("packageName"));
                Assert.AreEqual(identity.Signer, blocked.GetString("signer"));
                Assert.AreEqual(preset, blocked.GetString("presetId"));
                Assert.IsTrue(blocked.GetBoolean("compatibilityDisabled"));
                Assert.IsFalse(blocked.GetBoolean("enabled", true));
            }
            Assert.IsTrue(preserved.Any(entry => entry.FullName.StartsWith("containers/", StringComparison.Ordinal)));
            foreach (var entry in preserved)
            {
                using var input = entry.Open();
                using var expected = new MemoryStream();
                await input.CopyToAsync(expected, TestContext.CancellationToken);
                CollectionAssert.AreEqual(expected.ToArray(), File.ReadAllBytes(Path.Combine(target.Root, entry.FullName)));
            }
            var roundtrip = Path.Combine(root.FullName, "roundtrip.zip");
            await transfer.Export("save", preset, "", "", roundtrip, TestContext.CancellationToken);
            using var restored = ZipFile.OpenRead(roundtrip);
            foreach (var entry in preserved)
            {
                using var original = entry.Open();
                using var current = restored.GetEntry(entry.FullName)!.Open();
                CollectionAssert.AreEqual(SHA256.HashData(original), SHA256.HashData(current));
            }
        }
        finally { root.Delete(recursive: true); }
    }

    [TestMethod]
    public async Task BundledPluginConflictsNeverCommitOrReplaceTheInstalledSigner()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var ct = TestContext.CancellationToken;
            var target = new Workspace(Path.Combine(root.FullName, "target"), false);
            await using var runtime = Runtime(target);
            var preset = WorkspaceIds.New();
            var overflow = Path.Combine(root.FullName, "overflow.zip");
            using (var bundle = ZipFile.Open(overflow, ZipArchiveMode.Create))
            {
                for (var i = 0; i <= PluginRuntime.MaxInstalledPlugins; i++)
                    bundle.CreateEntry($"plugins/fixture-{i}.plugin");
                using var header = new StreamWriter(bundle.CreateEntry("archive.json").Open());
                header.Write(new JsonObject { ["version"] = 2, ["kind"] = "preset", ["preset"] = preset }.ToJsonString());
            }
            var failure = await Assert.ThrowsExactlyAsync<InvalidDataException>(() =>
                new WorkspaceTransfer(target, runtime).Import("preset", overflow, ct));
            StringAssert.Contains(failure.Message, "too many plugin packages");
            Assert.IsEmpty(target.Presets());
            var original = Pack(root.FullName, preset);
            var owned = Path.Combine(root.FullName, "owned.plugin");
            File.Copy(original, owned);
            void Import(string owner, params string[] packages) =>
                runtime.ImportPresetPlugins(owner, new(), root.FullName, packages,
                    _ => Assert.Fail("An invalid bundle reached publication."), ct);
            Assert.ThrowsExactly<InvalidDataException>(() => Import(preset, original));
            Assert.ThrowsExactly<InvalidDataException>(() => Import(WorkspaceIds.New(), owned));
            Assert.ThrowsExactly<InvalidDataException>(() => Import(preset, owned, owned));
            var legacy = Path.Combine(root.FullName, "draft-fixture.plugin");
            File.Copy(Pack(Path.Combine(root.FullName, "legacy"), preset, legacy: true), legacy);
            Assert.ThrowsExactly<InvalidDataException>(() => Import(preset, legacy));
            var package = runtime.Install(owned, inspect: false);
            var replacement = Path.Combine(root.FullName, "replacement");
            var conflicting = Path.Combine(replacement, "owned.plugin");
            File.Copy(Pack(replacement, preset), conflicting);
            Assert.ThrowsExactly<InvalidOperationException>(() => Import(preset, conflicting));
            CollectionAssert.AreEqual(File.ReadAllBytes(owned), File.ReadAllBytes(runtime.ExportablePlugin(package.Id)));
        }
        finally { root.Delete(true); }
    }

    [TestMethod]
    public async Task LegacyArchiveCannotShadowAnExistingRevisionInEitherDirection()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var ct = TestContext.CancellationToken;
            var source = new Workspace(Path.Combine(root.FullName, "source"));
            source.Select(source.InitialPreset().Id, null);
            const string revision = "012345abcdef";
            const string relative = "versions/" + revision + "/world.json";
            const string original = """{"phase":"original"}""";
            const string conflict = """{"phase":"conflict"}""";
            source.Chat.GetArray("blocks").AddNode(new JsonObject { ["id"] = "a", ["version"] = revision });
            source.Save();
            Write(source, relative, original);
            await using var runtime = Runtime(source);
            var current = Path.Combine(root.FullName, "room.zip");
            var required = AgentAssetStorage.FilePrefix + WorkspaceIds.New();
            source.Chat["attachments"] = Attachments(required);
            source.Save();
            var exporter = new WorkspaceTransfer(source, runtime);
            await Assert.ThrowsExactlyAsync<InvalidDataException>(() =>
                exporter.Export("room", source.PresetId, source.ChatId, "", current, ct));
            Assert.IsFalse(File.Exists(current));
            Write(source, "attachments/" + required, "fixture");
            await new WorkspaceTransfer(source, runtime).Export("room", source.PresetId, source.ChatId, "", current, ct);

            string Legacy(string name, string payload)
            {
                var file = Path.Combine(root.FullName, name + ".zip");
                File.Copy(current, file);
                using var archive = ZipFile.Open(file, ZipArchiveMode.Update);
                foreach (var entry in archive.Entries.Where(entry => entry.FullName.StartsWith("version-blocks/", StringComparison.Ordinal)).ToArray())
                    entry.Delete();
                archive.GetEntry("archive.json")!.Delete();
                archive.GetEntry(relative)!.Delete();
                using (var writer = new StreamWriter(archive.CreateEntry("archive.json").Open()))
                    writer.Write(new JsonObject { ["version"] = 1, ["kind"] = "room",
                        ["preset"] = source.PresetId, ["room"] = source.ChatId }.ToJsonString());
                using (var writer = new StreamWriter(archive.CreateEntry(relative).Open())) writer.Write(payload);
                return file;
            }
            var old = Legacy("old", original);
            var bad = Legacy("bad", conflict);
            var target = new Workspace(Path.Combine(root.FullName, "target"), false);
            await using var plugins = Runtime(target);
            var transfer = new WorkspaceTransfer(target, plugins);
            await transfer.Import("room", old, ct);
            var path = Path.Combine(target.Root, relative);
            Assert.IsTrue(File.Exists(path + VersionBlocks.Extension));
            Assert.IsFalse(File.Exists(path));
            await transfer.Import("room", current, ct);
            await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => transfer.Import("room", bad, ct));
            Assert.AreEqual("original", ConversationVersions.Read(path).GetString("phase"));

            var legacy = new Workspace(Path.Combine(root.FullName, "legacy"), false);
            Write(legacy, $"conversations/{WorkspaceIds.New()}/{WorkspaceIds.New()}.json", "{}");
            Write(legacy, relative, conflict);
            await using var local = Runtime(legacy);
            var restore = new WorkspaceTransfer(legacy, local);
            await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => restore.Import("room", current, ct));
            await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => restore.Import("room", old, ct));
            Assert.IsEmpty(legacy.Presets());
            Write(legacy, relative, original);
            await restore.Import("room", current, ct);
            Assert.AreEqual("original", ConversationVersions.Read(Path.Combine(legacy.Root, relative)).GetString("phase"));
        }
        finally { root.Delete(true); }
    }

    [TestMethod]
    [DataRow("room")]
    [DataRow("save")]
    public async Task ScopedPluginDatabasesAndLiveJournalsRoundTripWithoutSiblingLeakage(string kind)
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var ct = TestContext.CancellationToken;
            var source = new Workspace(Path.Combine(root.FullName, "source"));
            source.Select(source.InitialPreset().Id, null);
            var room = source.ChatId;
            var preset = source.PresetId;
            var sibling = WorkspaceIds.New();
            var scene = WorkspaceIds.New();
            source.Chat["ensemble"] = new JsonObject
            {
                ["private_chats"] = new JsonArray(new JsonObject { ["id"] = scene })
            };
            source.Save();
            AtomicFile.Write(Path.Combine(source.ChatRoot, RunTraceJournal.FileName), "");
            var editor = SessionFiles.PresetDirectory(source.Root, preset);
            AtomicFile.Write(Path.Combine(editor, "blocks.json"), "[]");
            AtomicFile.Write(Path.Combine(editor, RunTraceJournal.FileName), "");
            var overlay = $"plugins/{PluginRuntime.WritableAssetArea}/fixture/{preset}/overlay-1_a";
            Write(source, overlay, "fixture");
            Write(source, $"plugins/data/fixture/room/invalid.name.sqlite", "unsupported");
            var files = new Dictionary<string, bool>
            {
                ["room/" + room] = true, ["chat/" + room] = true, ["chat/" + room + "/" + scene] = true,
                ["chat/" + room + "/" + sibling] = false, ["room/" + sibling] = false,
                ["preset/" + preset] = kind == "save", ["session/preset-" + preset] = kind == "save",
                ["session/chat-" + room] = true, ["session/fetch-" + room + "-job"] = true,
                ["session/chat-" + sibling] = false, ["unknown/" + room] = false
            };
            string State(string area, string key) => $"plugins/{area}/fixture/{key}.sqlite";
            foreach (var area in new[] { "data", "structured" })
            foreach (var key in files.Keys)
            {
                using var db = new MemoryDb(Path.Combine(source.Root, State(area, key)));
                db.Write("value", key);
            }
            await using var plugins = Runtime(source);
            var archive = Path.Combine(root.FullName, "archive.zip");
            await new WorkspaceTransfer(source, plugins).Export(kind, preset, room, "", archive, ct);
            var target = new Workspace(Path.Combine(root.FullName, "target"), false);
            await using var runtime = Runtime(target);
            var importer = new WorkspaceTransfer(target, runtime);
            using (var zip = ZipFile.OpenRead(archive))
                Assert.IsFalse(zip.Entries.Any(item => item.Name == "invalid.name.sqlite"));
            if (kind == "room")
            {
                foreach (var key in files.Where(item => !item.Value).Select(item => item.Key))
                {
                    var injected = Path.Combine(root.FullName, "injected.zip");
                    File.Copy(archive, injected, overwrite: true);
                    var name = State("data", key);
                    using (var zip = ZipFile.Open(injected, ZipArchiveMode.Update))
                        zip.CreateEntryFromFile(Path.Combine(source.Root, name), name);
                    await Assert.ThrowsExactlyAsync<InvalidDataException>(() => importer.Import(kind, injected, ct));
                    Assert.IsEmpty(target.Presets());
                }
            }
            await importer.Import(kind, archive, ct);
            Assert.AreEqual(kind == "save", File.Exists(Path.Combine(target.Root, overlay)));
            foreach (var area in new[] { "data", "structured" })
            foreach (var (key, expected) in files)
            {
                var path = Path.Combine(target.Root, State(area, key));
                Assert.AreEqual(expected, File.Exists(path), key);
                if (!expected) continue;
                using var db = MemoryDb.ReadOnly(path);
                Assert.AreEqual(key, db.Get("value"));
            }
        }
        finally { root.Delete(true); }
    }
}
