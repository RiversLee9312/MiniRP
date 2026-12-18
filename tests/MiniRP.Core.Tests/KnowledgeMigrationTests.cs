using System.Text.Json.Nodes;

namespace MiniRP.Core.Tests;

[TestClass]
public sealed class KnowledgeMigrationTests
{
    [TestMethod]
    public void EveryCommittedKnowledgeWritePublishesOneChangeAndFailedWritesPublishNone()
    {
        var root = Directory.CreateTempSubdirectory("minirp-knowledge-observation-");
        try
        {
            var knowledge = new PresetKnowledge(root.FullName, WorkspaceIds.New());
            knowledge.EnsureMigrated(default);
            var binding = LibraryChanges.Watch(knowledge.Library, knowledge.LibraryPath, () => { });
            using var reader = binding.Topic.Open("shared", () => { }, binding.Authorize);
            var revisions = new HashSet<string>();
            void CheckRevision()
            {
                Assert.IsTrue(reader.Read(out var update));
                Assert.IsNotNull(update);
                Assert.IsTrue(revisions.Add(WorkspaceIds.Require(update.Revision!)));
                Assert.IsFalse(reader.Read(out _));
            }

            Assert.ThrowsExactly<ArgumentException>(() => LibraryProjectionFixture.EditKnowledge(knowledge, db =>
            {
                var invalid = new JsonObject { ["title"] = "Missing body" };
                PresetKnowledge.Validate(invalid);
                db.Put("entries", WorkspaceIds.New(), invalid);
            }));
            Assert.IsFalse(reader.Read(out _));
            var saved = WorkspaceIds.New();
            LibraryProjectionFixture.EditKnowledge(knowledge, db => db.Put("entries", saved,
                new JsonObject { ["title"] = "Station", ["category"] = "Locations", ["body"] = "A field note." }));
            CheckRevision();

            var incoming = Path.Combine(root.FullName, "incoming.json");
            File.WriteAllText(incoming, """{"title":"Archive","category":"Locations","body":"An archived note."}""");
            var additions = new Dictionary<string, string> { [WorkspaceIds.New()] = incoming };
            Assert.IsTrue(knowledge.Import(additions, default));
            CheckRevision();
            Assert.IsFalse(knowledge.Import(additions, default));
            Assert.IsFalse(reader.Read(out _));

            LibraryProjectionFixture.EditKnowledge(knowledge, db => db.Delete("entries", saved));
            CheckRevision();
            LibraryProjectionFixture.EditKnowledge(knowledge, db => db.Delete("entries", saved));
            Assert.IsFalse(reader.Read(out _));
            Assert.AreEqual("Archive", knowledge.Entries(default).Single().Title);
        }
        finally { root.Delete(recursive: true); }
    }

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
            var removedId = entries[0].Url[(knowledge.Library.Length + 1)..];
            var updatedId = entries[1].Url[(knowledge.Library.Length + 1)..];
            LibraryProjectionFixture.EditKnowledge(knowledge, db =>
            {
                db.Delete("entries", removedId);
                var record = db.Get("entries", updatedId)!.AsObject();
                record["body"] = "退潮";
                db.Put("entries", updatedId, record);
            });
            var reopened = new PresetKnowledge(root.FullName, preset);
            Assert.IsFalse(reopened.CanReference(entries[0].Url));
            Assert.AreEqual(entries[1].Url, reopened.Entries(default, "退潮").Single().Url);
            Assert.AreEqual(65, reopened.Entries(default, "潮水上").Count());
            Assert.AreEqual(valid, File.ReadAllText(legacy));
        }
        finally { root.Delete(true); }
    }
}
