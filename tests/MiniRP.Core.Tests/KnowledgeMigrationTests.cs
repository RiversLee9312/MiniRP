using System.Text.Json.Nodes;

namespace MiniRP.Core.Tests;

[TestClass]
public sealed class KnowledgeMigrationTests
{
    [TestMethod]
    public void InvalidInputLeavesLegacyIntactAndDeletionSurvivesReopen()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var preset = WorkspaceIds.New();
            var knowledge = new PresetKnowledge(root.FullName, preset);
            var path = Directory.CreateDirectory(Path.GetDirectoryName(knowledge.LibraryPath)!);
            var legacy = Path.Combine(path.FullName, WorkspaceIds.New() + ".json");
            const string valid = """{"title":"河口","category":"区域","body":"潮水上涨"}""";
            File.WriteAllText(legacy, valid);
            var bad = Path.Combine(path.FullName, WorkspaceIds.New() + ".json");
            File.WriteAllText(bad, "{}");
            Assert.ThrowsExactly<ArgumentException>(() => knowledge.Entries(default).ToList());
            Assert.IsFalse(File.Exists(knowledge.LibraryPath));
            Assert.AreEqual(valid, File.ReadAllText(legacy));
            Assert.AreEqual("{}", File.ReadAllText(bad));
            File.WriteAllText(bad, valid);
            for (var i = 0; i < 65; i++) File.WriteAllText(Path.Combine(path.FullName, WorkspaceIds.New() + ".json"), valid);
            var entries = knowledge.Entries(default, "潮水上").ToList();
            Assert.HasCount(67, entries);
            Assert.HasCount(67, entries.Select(e => e.Url).Distinct().ToList());
            knowledge.Delete(entries[0].Url);
            knowledge.Write(new JsonObject { ["asset_url"] = entries[1].Url, ["body"] = "退潮" });
            var reopened = new PresetKnowledge(root.FullName, preset);
            Assert.IsFalse(reopened.CanReference(entries[0].Url));
            Assert.AreEqual(entries[1].Url, reopened.Entries(default, "退潮").Single().Url);
            Assert.AreEqual(65, reopened.Entries(default, "潮水上").Count());
            Assert.AreEqual(valid, File.ReadAllText(legacy));
        }
        finally { root.Delete(true); }
    }
}
