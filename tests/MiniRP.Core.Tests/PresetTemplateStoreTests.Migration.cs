using System.IO.Compression;
using System.Text.Json.Nodes;

namespace MiniRP.Core.Tests;

public sealed partial class PresetTemplateStoreTests
{
    [TestMethod]
    public async Task DamagedTemplateIsIsolatedBackedUpRepairedAndOtherPresetStaysUsable()
    {
        var directory = Temp();
        try
        {
            var root = directory.FullName;
            var world = new Workspace(root);
            var good = world.InitialPreset().Id;
            world.UsePreset(good);
            using (var editor = await Editor.Open(world, Path.Combine(root, "good.sqlite")))
            {
                var asset = await editor.OpenAsset("templates/chat.library");
                var document = await Editor.Get(editor, asset, "template");
                document["instructions"] = "Good preset voice.";
                Assert.AreEqual("", (await Editor.Put(editor, asset, "template", document)).GetString("diagnostic"));
            }
            var broken = world.CreatePreset("Broken");
            world.UsePreset(broken);
            using (var editor = await Editor.Open(world, Path.Combine(root, "broken.sqlite")))
            {
                var asset = await editor.OpenAsset("templates/chat.library");
                var document = await Editor.Get(editor, asset, "template");
                document["instructions"] = "Broken preset voice.";
                Assert.AreEqual("", (await Editor.Put(editor, asset, "template", document)).GetString("diagnostic"));
            }
            var brokenPath = PresetTemplateStore.Location(root, broken, "chat");
            var corrupt = "not a sqlite template"u8.ToArray();
            File.WriteAllBytes(brokenPath, corrupt);

            var damaged = new Workspace(root);
            Assert.HasCount(2, damaged.Presets());
            damaged.UsePreset(broken);
            Assert.AreNotEqual("Broken preset voice.", damaged.AgentPrompt("chat"));
            var damagedCatalog = PresetTemplateStore.EnsureCatalog(root, broken, damaged.Config, null);
            using (var catalogDb = new LibraryDb(damagedCatalog, false))
            {
                catalogDb.Begin(["catalog"], "readonly");
                Assert.IsNotNull(catalogDb.Get("catalog", "root") as JsonObject);
                catalogDb.Commit();
            }
            CollectionAssert.AreEqual(corrupt, File.ReadAllBytes(brokenPath));

            var unaffected = new Workspace(root);
            unaffected.UsePreset(good);
            Assert.AreEqual("Good preset voice.", unaffected.AgentPrompt("chat"));
            using (var editor = await Editor.Open(unaffected, Path.Combine(root, "good-update.sqlite")))
            {
                var asset = await editor.OpenAsset("templates/chat.library");
                var document = await Editor.Get(editor, asset, "template");
                document["instructions"] = "Good preset voice updated.";
                Assert.AreEqual("", (await Editor.Put(editor, asset, "template", document)).GetString("diagnostic"));
            }
            Assert.AreEqual("Good preset voice updated.", unaffected.AgentPrompt("chat"));

            var repairedWorld = new Workspace(root);
            repairedWorld.UsePreset(broken);
            using (var editor = await Editor.Open(repairedWorld, Path.Combine(root, "broken-repair.sqlite")))
            {
                var asset = await editor.OpenAsset("templates/chat.library");
                var recovered = await Editor.Get(editor, asset, "template");
                CollectionAssert.AreEqual(corrupt, File.ReadAllBytes(brokenPath + PresetTemplateStore.RepairBackupSuffix));
                Assert.AreEqual("chat", recovered.GetString("role"));
                recovered["name"] = "Recovered Chat";
                recovered["instructions"] = "Recovered preset voice.";
                Assert.AreEqual("", (await Editor.Put(editor, asset, "template", recovered)).GetString("diagnostic"));
            }
            Assert.AreEqual("Recovered preset voice.", repairedWorld.AgentPrompt("chat"));
            CollectionAssert.AreEqual(corrupt, File.ReadAllBytes(brokenPath + PresetTemplateStore.RepairBackupSuffix));
        }
        finally { directory.Delete(true); }
    }

    [TestMethod]
    public void LegacyTemplatesMigrateOnceWithFallbackPreserveExistingFilesAndDropRetiredRoles()
    {
        var directory = Temp();
        try
        {
            var root = directory.FullName;
            var workspace = new Workspace(root, seedDefaultPreset: false);
            var id = WorkspaceIds.New();
            var config = Workspace.Default();
            config["id"] = id;
            config["name"] = "Legacy Templates";
            AgentTemplate.Migrate(config);
            var url = AgentTemplate.LocalUrl(id, "chat", AgentTemplate.BaseUrl("chat"));
            config.GetObject("agentTemplates")["chat"] = AssetUrlValue.Write(url);
            config["agentTemplateAssets"] = new JsonObject
            {
                [url] = new JsonObject
                {
                    ["url"] = AssetUrlValue.Write(url), ["role"] = "chat", ["name"] = "Legacy Chat",
                    ["instructions"] = "Legacy chat voice."
                }
            };
            var presetPath = PresetLibrary.Location(root, id);
            var original = LibraryDb.Document("preset", config);
            File.WriteAllBytes(presetPath, original);

            var read = PresetLibrary.Read(root, id);
            Assert.IsFalse(read.ContainsKey("agentTemplateAssets"));
            Assert.AreEqual(url, AssetUrlValue.Read(read.GetObject("agentTemplates")["chat"]));
            CollectionAssert.AreEqual(original, File.ReadAllBytes(presetPath + PresetTemplateStore.PresetMigrationBackupSuffix));
            var templatePath = PresetTemplateStore.Location(root, id, "chat");
            Assert.IsTrue(File.Exists(templatePath));
            Assert.AreEqual("Legacy chat voice.", PresetTemplateStore.ReadWorking(templatePath).GetString("instructions"));
            Assert.AreEqual("Legacy chat voice.", PresetTemplateStore.ReadRunnable(templatePath).GetString("instructions"));
            Assert.AreEqual(url, AssetUrlValue.Read(PresetTemplateStore.ReadRunnable(templatePath)["url"]));

            var working = PresetTemplateStore.ReadWorking(templatePath);
            working["name"] = "Edited Chat";
            working["instructions"] = "Edited after migration.";
            PresetTemplateStore.SetBoth(templatePath, working, working);
            var fileBytes = File.ReadAllBytes(templatePath);
            CollectionAssert.AreEqual(original, File.ReadAllBytes(presetPath + PresetTemplateStore.PresetMigrationBackupSuffix));
            _ = PresetLibrary.Read(root, id);
            CollectionAssert.AreEqual(fileBytes, File.ReadAllBytes(templatePath));
            workspace.UsePreset(id);
            Assert.AreEqual("Edited after migration.", workspace.AgentPrompt("chat"));
            Assert.IsFalse(workspace.Config.ContainsKey("agentTemplateAssets"));
            CollectionAssert.AreEqual(fileBytes, File.ReadAllBytes(templatePath));

            // Interrupted legacy migration: an existing template file must win
            // over the embedded fallback and remain untouched on repeated read.
            var second = WorkspaceIds.New();
            var secondConfig = Workspace.Default();
            secondConfig["id"] = second;
            secondConfig["name"] = "Interrupted Legacy";
            AgentTemplate.Migrate(secondConfig);
            var secondUrl = AgentTemplate.LocalUrl(second, "chat", AgentTemplate.BaseUrl("chat"));
            secondConfig.GetObject("agentTemplates")["chat"] = AssetUrlValue.Write(secondUrl);
            secondConfig["agentTemplateAssets"] = new JsonObject
            {
                [secondUrl] = new JsonObject
                {
                    ["url"] = AssetUrlValue.Write(secondUrl), ["role"] = "chat", ["name"] = "Old Embedded",
                    ["instructions"] = "Old embedded instructions."
                }
            };
            var secondPath = PresetLibrary.Location(root, second);
            var secondOriginal = LibraryDb.Document("preset", secondConfig);
            File.WriteAllBytes(secondPath, secondOriginal);
            var existingPath = PresetTemplateStore.Location(root, second, "chat");
            var existing = new JsonObject
            {
                ["url"] = AssetUrlValue.Write(secondUrl), ["role"] = "chat", ["name"] = "Existing Working",
                ["instructions"] = "Existing working instructions."
            };
            PresetTemplateStore.WriteNew(existingPath, (JsonObject)existing.DeepClone(), (JsonObject)existing.DeepClone());
            var existingBytes = File.ReadAllBytes(existingPath);
            var secondRead = PresetLibrary.Read(root, second);
            Assert.IsFalse(secondRead.ContainsKey("agentTemplateAssets"));
            CollectionAssert.AreEqual(secondOriginal, File.ReadAllBytes(secondPath + PresetTemplateStore.PresetMigrationBackupSuffix));
            CollectionAssert.AreEqual(existingBytes, File.ReadAllBytes(existingPath));
            Assert.AreEqual("Existing working instructions.", PresetTemplateStore.ReadRunnable(existingPath).GetString("instructions"));
            _ = PresetLibrary.Read(root, second);
            CollectionAssert.AreEqual(existingBytes, File.ReadAllBytes(existingPath));
        }
        finally { directory.Delete(true); }
    }

    [TestMethod]
    public async Task RetiredRoleLegacyTemplateDoesNotRestoreRoleOrTemplateFile()
    {
        var directory = Temp();
        try
        {
            var root = directory.FullName;
            _ = new Workspace(root, seedDefaultPreset: false);
            var id = WorkspaceIds.New();
            var config = Workspace.Default();
            config["id"] = id;
            config["name"] = "Retired Legacy";
            AgentTemplate.Migrate(config);
            var searchUrl = AgentTemplate.BaseUrl("search");
            config.GetObject("agentTemplates")["search"] = AssetUrlValue.Write(searchUrl);
            config["agentTemplateAssets"] = new JsonObject
            {
                [searchUrl] = new JsonObject
                {
                    ["url"] = AssetUrlValue.Write(searchUrl), ["role"] = "search",
                    ["name"] = "Legacy Search", ["instructions"] = "Retired instructions."
                }
            };
            var path = PresetLibrary.Location(root, id);
            var original = LibraryDb.Document("preset", config);
            File.WriteAllBytes(path, original);
            var read = PresetLibrary.Read(root, id);
            Assert.IsFalse(read.ContainsKey("agentTemplateAssets"));
            Assert.IsFalse(read.GetObject("agentTemplates").ContainsKey("search"));
            Assert.IsFalse(AgentTemplate.Roles.Contains("search"));
            Assert.IsFalse(File.Exists(Path.Combine(PresetTemplateStore.Directory(root, id), "search.library")));
            Assert.ThrowsExactly<ArgumentException>(() => PresetTemplateStore.Location(root, id, "search"));
            await Assert.ThrowsExactlyAsync<ArgumentException>(() =>
                AgentTemplate.Resolve(searchUrl, new Workspace(root, false), read, null, default));
            CollectionAssert.AreEqual(original, File.ReadAllBytes(path + ".before-search-migration"));
        }
        finally { directory.Delete(true); }
    }

    [TestMethod]
    public void LegacyTemplateStructureMigratesWithExactFallbackCopy()
    {
        var directory = Temp();
        try
        {
            var root = directory.FullName;
            var id = WorkspaceIds.New();
            var path = PresetTemplateStore.Location(root, id, "chat");
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var document = new JsonObject
            {
                ["url"] = AssetUrlValue.Write(AgentTemplate.BaseUrl("chat")), ["role"] = "chat",
                ["name"] = "Legacy file", ["instructions"] = "Legacy structure."
            };
            var original = LibraryDb.Document("template", document);
            File.WriteAllBytes(path, original);
            PresetTemplateStore.EnsureStructure(path);
            var backup = path + PresetTemplateStore.EditingBackupSuffix;
            CollectionAssert.AreEqual(original, File.ReadAllBytes(backup));
            var (working, runnable, hasRunnable) = PresetTemplateStore.ReadState(path);
            Assert.IsTrue(hasRunnable);
            Assert.IsTrue(JsonNode.DeepEquals(document, working));
            Assert.IsTrue(JsonNode.DeepEquals(document, runnable));
            var migrated = File.ReadAllBytes(path);
            PresetTemplateStore.EnsureStructure(path);
            CollectionAssert.AreEqual(migrated, File.ReadAllBytes(path));
            CollectionAssert.AreEqual(original, File.ReadAllBytes(backup));
        }
        finally { directory.Delete(true); }
    }

    [TestMethod]
    public async Task TemplateArchiveAndBranchUseJsonTicketsRemapIdentityAndRejectDamage()
    {
        var directory = Temp();
        try
        {
            var parent = directory.FullName;
            var sourceRoot = Path.Combine(parent, "source");
            var targetRoot = Path.Combine(parent, "target");
            var source = new Workspace(sourceRoot);
            var preset = source.InitialPreset().Id;
            source.UsePreset(preset);
            using (var editor = await Editor.Open(source, Path.Combine(sourceRoot, "archive-source.sqlite")))
            {
                var asset = await editor.OpenAsset("templates/chat.library");
                var document = await Editor.Get(editor, asset, "template");
                document["name"] = "Archive Chat";
                document["instructions"] = "Archive voice.";
                Assert.AreEqual("", (await Editor.Put(editor, asset, "template", document)).GetString("diagnostic"));
            }
            var localSource = AssetUrlValue.Read(source.Config.GetObject("agentTemplates")["chat"]);
            var archive = Path.Combine(parent, "preset.minirp-preset");
            var target = new Workspace(targetRoot, seedDefaultPreset: false);
            await using (var runtime = Runtime(target))
            {
                await new WorkspaceTransfer(source, runtime).Export("preset", preset, "", "", archive, default);
                using (var zip = ZipFile.OpenRead(archive))
                {
                    var ticketEntry = zip.GetEntry($"preset_sessions/{preset}/templates/chat.json");
                    Assert.IsNotNull(ticketEntry);
                    Assert.IsNull(zip.GetEntry($"preset_sessions/{preset}/templates/chat.library"));
                    using var reader = new StreamReader(ticketEntry.Open());
                    var ticket = JsonValues.ParseObject(reader.ReadToEnd());
                    Assert.AreEqual("Archive Chat", ticket.GetObject("working").GetString("name"));
                    Assert.AreEqual("Archive voice.", ticket.GetObject("runnable").GetString("instructions"));
                }
                await new WorkspaceTransfer(target, runtime).Import("preset", archive, default);
            }
            target.UsePreset(preset);
            Assert.AreEqual("Archive voice.", target.AgentPrompt("chat"));
            Assert.AreEqual(localSource, AssetUrlValue.Read(target.Config.GetObject("agentTemplates")["chat"]));
            var importedPath = PresetTemplateStore.Location(targetRoot, preset, "chat");
            Assert.AreEqual("Archive voice.", PresetTemplateStore.ReadRunnable(importedPath).GetString("instructions"));
            Assert.AreEqual("Archive voice.", PresetTemplateStore.ReadWorking(importedPath).GetString("instructions"));

            var version = JsonValues.NewId();
            var versionRoot = ConversationVersions.VersionRoot(source, version);
            Directory.CreateDirectory(versionRoot);
            using (var db = new MemoryDb(Path.Combine(versionRoot, "preset.sqlite"))) db.Write("fixture", "branch");
            var snapshot = PresetTemplateStore.CaptureRunnables(sourceRoot, preset, source.Config);
            Assert.AreEqual("Archive voice.", snapshot.GetObject("chat").GetString("instructions"));
            ConversationStorage.WriteWorld(Path.Combine(versionRoot, "preset-templates.json"), JsonValues.Serialize(snapshot));
            var branch = WorkspaceIds.New();
            var fork = (JsonObject)source.Config.DeepClone();
            fork["id"] = branch;
            fork["name"] = "Template Branch";
            await WorkspaceTransfer.PublishPresetFork(source, versionRoot, fork, new JsonArray(), null, default);
            var branched = new Workspace(sourceRoot);
            branched.UsePreset(branch);
            Assert.AreEqual("Archive voice.", branched.AgentPrompt("chat"));
            var branchUrl = AssetUrlValue.Read(branched.Config.GetObject("agentTemplates")["chat"]);
            Assert.AreNotEqual(localSource, branchUrl);
            StringAssert.StartsWith(branchUrl, AgentTemplate.Preset + "agent-" + branch.Replace("-", "") + "-");
            var branchPath = PresetTemplateStore.Location(sourceRoot, branch, "chat");
            Assert.AreEqual("Archive voice.", PresetTemplateStore.ReadRunnable(branchPath).GetString("instructions"));
            Assert.AreEqual(branchUrl, AssetUrlValue.Read(PresetTemplateStore.ReadRunnable(branchPath)["url"]));
            Assert.AreEqual("Archive voice.", source.AgentPrompt("chat"));
            Assert.AreEqual(localSource, AssetUrlValue.Read(source.Config.GetObject("agentTemplates")["chat"]));

            var damaged = Path.Combine(parent, "damaged.minirp-preset");
            File.Copy(archive, damaged);
            using (var zip = ZipFile.Open(damaged, ZipArchiveMode.Update))
            {
                var path = $"preset_sessions/{preset}/templates/chat.json";
                zip.GetEntry(path)!.Delete();
                using var writer = new StreamWriter(zip.CreateEntry(path).Open());
                writer.Write(new JsonObject
                {
                    ["working"] = new JsonObject
                    {
                        ["url"] = AssetUrlValue.Write(localSource), ["role"] = "world",
                        ["name"] = "Wrong role", ["instructions"] = "Invalid ticket."
                    },
                    ["runnable"] = new JsonObject
                    {
                        ["url"] = AssetUrlValue.Write(localSource), ["role"] = "chat",
                        ["name"] = "Archive Chat", ["instructions"] = "Archive voice."
                    }
                }.ToJsonString());
            }
            var rejected = new Workspace(Path.Combine(parent, "rejected"), seedDefaultPreset: false);
            await using (var runtime = Runtime(rejected))
                await Assert.ThrowsExactlyAsync<InvalidDataException>(() =>
                    new WorkspaceTransfer(rejected, runtime).Import("preset", damaged, default));
            Assert.HasCount(0, rejected.Presets());
        }
        finally { directory.Delete(true); }
    }
}
