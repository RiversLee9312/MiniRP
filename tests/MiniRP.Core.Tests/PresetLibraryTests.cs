using System.Text.Json.Nodes;

namespace MiniRP.Core.Tests;

[TestClass]
public sealed class PresetLibraryTests
{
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
