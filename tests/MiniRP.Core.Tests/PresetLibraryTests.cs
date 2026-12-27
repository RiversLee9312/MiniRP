using System.Text.Json.Nodes;

namespace MiniRP.Core.Tests;

[TestClass]
public sealed class PresetLibraryTests
{
    [TestMethod]
    public async Task DamagedPreferredPresetAndInvalidAssignmentDoNotBlockUpgradeOrStartup()
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var root = directory.FullName;
            var world = new Workspace(root, seedDefaultPreset: false);
            var broken = WorkspaceIds.New();
            var duplicate = WorkspaceIds.New();
            var valid = WorkspaceIds.New();
            var library = PresetLibrary.Location(root, broken);
            File.WriteAllBytes(library, new byte[4096]);
            string Legacy(string id) => Path.ChangeExtension(PresetLibrary.Location(root, id), ".json");
            File.WriteAllText(Legacy(duplicate), """{"name":"x","name":"y"}""");
            var url = "minirp://assets/minirp.preset/agent-" + valid.Replace("-", "") + "-preset";
            var doc = new JsonObject
            {
                ["id"] = valid, ["name"] = "Legacy",
                ["agentTemplates"] = new JsonObject { ["preset"] = url },
                ["agentTemplateAssets"] = new JsonObject { [url] = new JsonObject { ["role"] = "preset" } }
            };
            File.WriteAllText(Legacy(valid), doc.ToJsonString());
            await using var engine = new Engine(root, false, TimeProvider.System, broken);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            JsonObject? ready;
            while ((ready = engine.Poll().OfType<JsonObject>().SingleOrDefault(item => item.GetString("kind") == "ready")) is null)
                await Task.Delay(10, timeout.Token);
            Assert.AreEqual(valid, ready.GetString("preset"));
            Assert.IsTrue(ready.GetBoolean("upgrade_required"));
            Assert.HasCount(1, world.Presets());
            world.UsePreset(valid);
            foreach (var role in AgentTemplate.Roles)
                Assert.AreEqual(AgentTemplate.BaseUrl(role),
                    (await AgentTemplate.Assigned(role, world, world.Config, null, default)).Url);
            Assert.AreEqual(url, AssetUrlValue.Read(world.Config.GetObject("agentTemplates")["preset"]));
            Assert.IsFalse(File.Exists(PresetLibrary.Location(root, duplicate)));
            Assert.AreEqual(4096L, new FileInfo(library).Length);
        }
        finally { directory.Delete(true); }
    }

    [TestMethod]
    public async Task LegacyPluginRoleAndTemplateRetireWhilePluginGenerationRemainsAvailable()
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var root = directory.FullName;
            Directory.CreateDirectory(Path.Combine(root, "presets"));
            var workspace = new Workspace(root, seedDefaultPreset: false);
            var id = WorkspaceIds.New();
            var legacy = new JsonObject
            {
                ["id"] = id, ["name"] = "Legacy plugin template", ["chat_mode"] = "character",
                ["agentTemplates"] = new JsonObject
                {
                    ["plugin"] = AgentTemplate.BaseUrl("plugin"),
                    ["preset"] = AgentTemplate.BaseUrl("preset")
                },
                ["agentTemplateAssets"] = new JsonObject
                {
                    [AgentTemplate.BaseUrl("plugin")] = new JsonObject
                    {
                        ["url"] = AgentTemplate.BaseUrl("plugin"), ["role"] = "plugin",
                        ["name"] = "Legacy", ["instructions"] = "Run old code."
                    }
                },
                ["plugin_agent"] = new JsonObject { ["system_prompt"] = "Old behavior." }
            };
            File.WriteAllText(Path.ChangeExtension(PresetLibrary.Location(root, id), ".json"), legacy.ToJsonString());
            workspace.UsePreset(id);
            Assert.IsFalse(AgentTemplate.Roles.Contains("plugin"));
            Assert.IsTrue(AgentTemplate.Roles.Contains("plugin-generation"));
            Assert.IsFalse(workspace.Config.GetObject("agentTemplates").ContainsKey("plugin"));
            Assert.IsTrue(workspace.Config.GetObject("agentTemplates").ContainsKey("preset"));
            Assert.IsFalse(workspace.Config.ContainsKey("plugin_agent"));
            Assert.IsFalse(workspace.Config.GetObject("agentTemplateAssets").Any(item =>
                AssetUrlValue.Read(item.Value) == AgentTemplate.BaseUrl("plugin") ||
                item.Value.GetString("role") == "plugin"));
            Assert.ThrowsExactly<KeyNotFoundException>(() => AgentTemplate.BuiltIn("plugin"));
            await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(() =>
                AgentTemplate.Resolve(AgentTemplate.BaseUrl("plugin"), workspace, workspace.Config, null, default));
            Assert.AreEqual("plugin-generation", (await AgentTemplate.Resolve(
                AgentTemplate.BaseUrl("plugin-generation"), workspace, workspace.Config, null, default)).Role);
        }
        finally { directory.Delete(true); }
    }

    [TestMethod]
    public void StructuredPresetUrlsMigrateOnceAndKeepTheOriginalLibrary()
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var workspace = new Workspace(directory.FullName, seedDefaultPreset: false);
            var id = WorkspaceIds.New();
            const string background = "minirp://assets/test.preset/sky";
            var legacy = new JsonObject
            {
                ["id"] = id, ["name"] = "Legacy", ["appearance"] = new JsonObject { ["background_url"] = background },
                ["agentTemplates"] = new JsonObject { ["preset"] = AgentTemplate.BaseUrl("preset") },
                ["notes"] = "Read [this](https://fixture.invalid/)."
            };
            var bytes = LibraryDb.Document("preset", legacy);
            var path = PresetLibrary.Location(directory.FullName, id);
            File.WriteAllBytes(path, bytes);
            Parallel.For(0, 8, _ =>
            {
                var current = PresetLibrary.Read(directory.FullName, id);
                Assert.AreEqual(background, AssetUrlValue.Read(current.GetObject("appearance")["background_url"]));
                Assert.AreEqual(AgentTemplate.BaseUrl("preset"), AssetUrlValue.Read(current.GetObject("agentTemplates")["preset"]));
                Assert.AreEqual(legacy.GetString("notes"), current.GetString("notes"));
            });
            CollectionAssert.AreEqual(bytes, File.ReadAllBytes(path + ".before-url-objects"));
            workspace.UsePreset(id);
            Assert.AreEqual(background, PresetLibrary.AssetReference(workspace.Config.GetObject("appearance"), "background_url"));
        }
        finally { directory.Delete(true); }
    }

    [TestMethod]
    public void PreferredPresetLoadsBeforeFallbackWithoutMigratingUnrelatedData()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var workspace = new Workspace(root.FullName, seedDefaultPreset: false);
            var first = WorkspaceIds.New();
            var saved = WorkspaceIds.New();
            foreach (var id in new[] { first, saved })
                File.WriteAllText(Path.ChangeExtension(PresetLibrary.Location(root.FullName, id), ".json"), "{}");
            Assert.AreEqual(saved, workspace.InitialPreset(saved).Id);
            Assert.IsFalse(File.Exists(PresetLibrary.Location(root.FullName, first)));
            Assert.AreEqual(workspace.InitialPreset().Id, workspace.InitialPreset(WorkspaceIds.New()).Id);
            Assert.AreEqual(workspace.InitialPreset().Id, workspace.InitialPreset("../invalid").Id);
        }
        finally { root.Delete(true); }
    }

    [TestMethod]
    public void FirstReadVerifiesOneCopyRetainsRollbackAndDoesNotResurrectTrashedPresets()
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var root = directory.FullName;
            var workspace = new Workspace(root, seedDefaultPreset: false);
            var id = WorkspaceIds.New();
            var path = PresetLibrary.Location(root, id);
            var legacy = Path.ChangeExtension(path, ".json");
            var original = new JsonObject { ["name"] = "旧设置", ["id"] = id, ["extra"] = new JsonArray(1, 2, 3) };
            AtomicFile.Write(legacy, original.ToJsonString());
            var before = File.ReadAllBytes(legacy);
            Assert.IsFalse(File.Exists(path));
            Parallel.For(0, 8, _ => Assert.IsTrue(JsonNode.DeepEquals(original, PresetLibrary.Read(root, id))));
            Assert.IsTrue(JsonNode.DeepEquals(original, LibraryDb.ReadDocument("preset", File.ReadAllBytes(path))));
            workspace.UsePreset(id);
            var revised = workspace.Config.DeepClone().AsObject();
            revised["name"] = "New name";
            workspace.CommitConfig(revised);
            CollectionAssert.AreEqual(before, File.ReadAllBytes(legacy));
            var restored = new Workspace(root);
            Assert.HasCount(1, restored.Presets());
            Assert.AreEqual("New name", restored.InitialPreset().Name);
            restored.UsePreset(id);
            Assert.IsTrue(JsonNode.DeepEquals(revised, restored.Config));
            restored.Trash(id, null);
            Assert.IsFalse(File.Exists(path));
            Assert.IsFalse(File.Exists(legacy));
            Assert.HasCount(0, restored.Presets());
        }
        finally { directory.Delete(true); }
    }

    [TestMethod]
    public void DamagedLegacyPresetsRemainRetryableAndNeverReplaceAnUpgradedLibrary()
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var root = directory.FullName;
            _ = new Workspace(root, seedDefaultPreset: false);
            var id = WorkspaceIds.New();
            var location = PresetLibrary.Location(root, id);
            var legacy = Path.ChangeExtension(location, ".json");
            var value = new JsonObject { ["id"] = id, ["name"] = "旧预设 🌍", ["unknown"] = new JsonArray(1, 2, 3) };
            var document = value.ToJsonString();
            var random = new Random(1499);
            var malformed = Enumerable.Range(0, 32).Select(_ => document[..random.Next(document.Length)])
                .Concat(["null", "[]", """{"id":"../other"}""", """{"id":42}""", new string('[', 128)]);
            foreach (var invalid in malformed)
            {
                AtomicFile.Write(legacy, invalid);
                try { PresetLibrary.Read(root, id); Assert.Fail("Invalid preset was published."); }
                catch (Exception error) when (error is System.Text.Json.JsonException or InvalidDataException) { }
                Assert.IsFalse(File.Exists(location));
                Assert.AreEqual(invalid, AtomicFile.Read(legacy));
            }
            AtomicFile.Write(legacy, document);
            Assert.IsTrue(JsonNode.DeepEquals(value, PresetLibrary.Read(root, id)));
            AtomicFile.Write(legacy, "{");
            Assert.IsTrue(JsonNode.DeepEquals(value, PresetLibrary.Read(root, id)));
        }
        finally { directory.Delete(true); }
    }

    [TestMethod]
    public void InvalidLegacyDataCannotReplaceAnExistingLibrary()
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var root = directory.FullName;
            var workspace = new Workspace(root, seedDefaultPreset: false);
            var id = WorkspaceIds.New();
            var path = PresetLibrary.Location(root, id);
            var legacy = Path.ChangeExtension(path, ".json");
            AtomicFile.Write(legacy, "{");
            Assert.HasCount(0, workspace.Presets());
            Assert.IsFalse(File.Exists(path));
            Assert.AreEqual("{", AtomicFile.Read(legacy));
            var created = workspace.CreatePreset("New");
            Assert.IsFalse(File.Exists(Path.ChangeExtension(PresetLibrary.Location(root, created), ".json")));
            PresetLibrary.Write(root, id, new() { ["id"] = id, ["name"] = "Recovered" });
            Assert.AreEqual("Recovered", PresetLibrary.Read(root, id).GetString("name"));
        }
        finally { directory.Delete(true); }
    }
}
