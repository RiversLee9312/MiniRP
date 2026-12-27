using System.Text.Json.Nodes;

namespace MiniRP.Core.Tests;

[TestClass]
public sealed class SessionMemoryLibraryTests
{
    [TestMethod]
    public void LegacySessionNotesMigrateWithRevisionBackupAndReadOnlyJobs()
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            var path = Path.Combine(folder.FullName, "session.sqlite");
            using (var legacy = new MemoryDb(path))
            {
                legacy.Write("note", "before");
                legacy.Write("note", "after", 1);
                legacy.Write("keep", "value");
                legacy.Write("_context/private", "secret", internalWrite: true);
                legacy.Write(AgentContainer.JobPrefix + "good", "{\"status\":\"running\"}", internalWrite: true);
                legacy.Write(AgentContainer.JobPrefix + "bad", "{", internalWrite: true);
            }
            using var owner = new MemoryDb(path);
            SessionMemoryLibrary.Ensure(owner);
            Assert.IsTrue(File.Exists(path + ".before-notes"));
            var backup = JsonValues.ParseObject(File.ReadAllText(path + ".before-notes"));
            Assert.HasCount(2, backup.GetArray("notes"));
            Assert.AreEqual("after", owner.Get("note"));
            Assert.AreEqual("value", owner.Get("keep"));
            Assert.AreEqual("secret", owner.Get("_context/private"));
            var read = owner.InspectNote("db_read", new() { ["key"] = "note" });
            Assert.AreEqual("after", read.GetString("content"));
            Assert.AreEqual(2, read.GetInt32("revision"));
            var updated = owner.InspectNote("db_write", new()
            {
                ["key"] = "note", ["content"] = "third", ["expected_revision"] = 2
            });
            Assert.AreEqual(3, updated.GetInt32("revision"));
            Assert.ThrowsExactly<InvalidOperationException>(() => owner.InspectNote("db_write", new()
            {
                ["key"] = "note", ["content"] = "stale", ["expected_revision"] = 2
            }));
            Assert.AreEqual("after", owner.Query("SELECT content FROM entries WHERE key='note'").Single()["content"]);
            Assert.AreEqual("2", owner.Query("SELECT revision FROM entries WHERE key='note'").Single()["revision"]);
            using (var library = new LibraryDb(path, false))
            {
                library.ConfigurePolicy(SessionMemoryLibrary.Policy, SessionMemoryLibrary.ReaderRole);
                library.Begin(["notes", "jobs"], "readonly");
                var record = library.Get("notes", "note")!.AsObject();
                Assert.AreEqual("third", record.GetString("content"));
                Assert.IsFalse(record.ContainsKey("revision"));
                Assert.AreEqual("running", library.Get("jobs", AgentContainer.JobPrefix + "good")!.GetString("status"));
                Assert.IsNull(library.Get("jobs", AgentContainer.JobPrefix + "bad"));
                library.Commit();
            }
            owner.Dispose();
            using var reopened = new MemoryDb(path);
            SessionMemoryLibrary.Ensure(reopened);
            Assert.AreEqual("third", reopened.Get("note"));
            var originalBackup = File.ReadAllText(path + ".before-notes");
            Assert.AreEqual(backup.ToJsonString(), JsonValues.ParseObject(originalBackup).ToJsonString());
            reopened.InspectNote("db_delete", new() { ["key"] = "keep", ["expected_revision"] = 1 });
            Assert.IsNull(reopened.Get("keep"));
            Assert.AreEqual("value", reopened.Query("SELECT content FROM entries WHERE key='keep'").Single()["content"]);
            reopened.Write(AgentContainer.JobPrefix + "late", "{\"status\":\"done\"}", internalWrite: true);
            SessionMemoryLibrary.Ensure(reopened);
            using var refreshed = new LibraryDb(path, false);
            refreshed.ConfigurePolicy(SessionMemoryLibrary.Policy, SessionMemoryLibrary.ReaderRole);
            refreshed.Begin(["jobs"], "readonly");
            Assert.AreEqual("done", refreshed.Get("jobs", AgentContainer.JobPrefix + "late")!.GetString("status"));
            refreshed.Commit();
        }
        finally { folder.Delete(true); }
    }

    [TestMethod]
    public void LibraryNotesValidatePublicKeysRecordsPermissionsAndRawBytes()
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            var path = Path.Combine(folder.FullName, "session.sqlite");
            using var owner = new MemoryDb(path);
            owner.Write("existing", "original");
            using var library = SessionMemoryLibrary.OpenConfigured(owner, false);
            Assert.ThrowsExactly<UnauthorizedAccessException>(() => library.Image());
            library.Begin(["notes"], "readwrite");
            Assert.ThrowsExactly<UnauthorizedAccessException>(() => library.Put("notes", "_inbox/private",
                new JsonObject { ["content"] = "bad" }));
            Assert.ThrowsExactly<ArgumentException>(() => library.Put("notes", "bad",
                new JsonObject { ["content"] = 1 }));
            Assert.ThrowsExactly<ArgumentException>(() => library.Put("notes", new string('k', 501),
                new JsonObject { ["content"] = "long" }));
            Assert.ThrowsExactly<UnauthorizedAccessException>(() => library.Put("notes", "existing",
                new JsonObject { ["content"] = "bad", ["revision"] = 2 }));
            library.Put("notes", "existing", new JsonObject { ["content"] = "updated" });
            library.Put("notes", "added", new JsonObject { ["content"] = "new" }, add: true);
            Assert.ThrowsExactly<InvalidOperationException>(() => library.Put("notes", "added",
                new JsonObject { ["content"] = "duplicate" }, add: true));
            library.Commit();
            using (var writer = SessionMemoryLibrary.OpenConfigured(owner, false))
            {
                writer.Begin(["notes"], "readwrite");
                writer.Delete("notes", "added");
                Assert.ThrowsExactly<UnauthorizedAccessException>(() => writer.Clear("notes"));
                writer.Commit();
            }
            Assert.IsNull(owner.Get("added"));
            Assert.AreEqual("updated", owner.Get("existing"));
            using var reader = new LibraryDb(path, false);
            reader.ConfigurePolicy(SessionMemoryLibrary.Policy, SessionMemoryLibrary.ReaderRole);
            reader.Begin(["notes"], "readonly");
            var publicRecord = reader.Get("notes", "existing")!.AsObject();
            Assert.HasCount(1, publicRecord.ToArray());
            Assert.AreEqual("updated", publicRecord.GetString("content"));
            reader.Commit();
            using var jobs = SessionMemoryLibrary.OpenConfigured(owner, false);
            jobs.Begin(["jobs"], "readwrite");
            Assert.ThrowsExactly<UnauthorizedAccessException>(() => jobs.Put("jobs",
                AgentContainer.JobPrefix + "bad", new JsonObject()));
            jobs.Abort();
            using var malformed = new MemoryDb(path);
            SessionMemoryLibrary.Ensure(malformed);
            Assert.AreEqual("updated", malformed.Get("existing"));
        }
        finally { folder.Delete(true); }
    }

    [TestMethod]
    public void InterruptedMigrationRollsBackAndKeepsOtherSessionsUsable()
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            var first = Path.Combine(folder.FullName, "first.sqlite");
            var second = Path.Combine(folder.FullName, "second.sqlite");
            using (var db = new MemoryDb(first)) db.Write("note", "first value");
            using (var db = new MemoryDb(second)) db.Write("note", "second value");
            Directory.CreateDirectory(first + ".before-notes");
            using (var owner = new MemoryDb(first))
            {
                Assert.Throws<Exception>(() => SessionMemoryLibrary.Ensure(owner));
                Assert.IsFalse(LibraryDb.HasEmbeddedLibrary(owner));
            }
            using (var legacy = MemoryDb.ReadOnly(first))
                Assert.AreEqual("first value", legacy.Get("note"));
            using (var other = new MemoryDb(second))
            {
                SessionMemoryLibrary.Ensure(other);
                Assert.AreEqual("second value", other.Get("note"));
            }
            Directory.Delete(first + ".before-notes");
            using (var repaired = new MemoryDb(first))
            {
                SessionMemoryLibrary.Ensure(repaired);
                Assert.AreEqual("first value", repaired.Get("note"));
            }
            using (var damaged = new MemoryDb(second))
                damaged.Execute("DROP TABLE records");
            using (var broken = new MemoryDb(second))
                Assert.ThrowsExactly<InvalidDataException>(() => SessionMemoryLibrary.Ensure(broken));
            using (var stillGood = new MemoryDb(first))
            {
                SessionMemoryLibrary.Ensure(stillGood);
                Assert.AreEqual("first value", stillGood.Get("note"));
            }
        }
        finally { folder.Delete(true); }
    }

    [TestMethod]
    public void BranchSnapshotCarriesNotesAndResetsObservationWithoutChangingSource()
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            var path = Path.Combine(folder.FullName, "session.sqlite");
            using var owner = new MemoryDb(path);
            owner.Write("note", "before");
            SessionMemoryLibrary.Ensure(owner);
            using (var library = SessionMemoryLibrary.OpenConfigured(owner, false))
            {
                library.Begin(["notes"], "readwrite");
                library.Put("notes", "note", new JsonObject { ["content"] = "after" });
                library.Commit();
            }
            var branch = Path.Combine(folder.FullName, "branch.sqlite");
            owner.SnapshotSession(branch);
            using (var branchCheck = new LibraryDb(branch, false))
            {
                branchCheck.ConfigurePolicy(SessionMemoryLibrary.Policy, SessionMemoryLibrary.ReaderRole);
                branchCheck.Begin(["notes"], "readonly");
                Assert.AreEqual("after", branchCheck.Get("notes", "note")!.GetString("content"));
                Assert.AreEqual(1, branchCheck.Scan("notes", new() { ["query"] = "after" }).Count);
                var branchFeed = branchCheck.ReadObservation();
                Assert.IsNotNull(branchFeed);
                Assert.IsEmpty(branchFeed.Events);
                branchCheck.Commit();
            }
            using (var copy = new MemoryDb(branch))
            {
                Assert.AreEqual("after", copy.Get("note"));
                var library = SessionMemoryLibrary.OpenConfigured(copy, false);
                library.Begin(["notes"], "readwrite");
                library.Put("notes", "note", new JsonObject { ["content"] = "branch only" });
                library.Commit();
                library.Dispose();
            }
            Assert.AreEqual("after", owner.Get("note"));
            using (var branchLibrary = new LibraryDb(branch, false))
            {
                branchLibrary.ConfigurePolicy(SessionMemoryLibrary.Policy, SessionMemoryLibrary.ReaderRole);
                branchLibrary.Begin(["notes"], "readonly");
                Assert.AreEqual("branch only", branchLibrary.Get("notes", "note")!.GetString("content"));
                branchLibrary.Commit();
            }
            using var sourceLibrary = new LibraryDb(path, false);
            sourceLibrary.ConfigurePolicy(SessionMemoryLibrary.Policy, SessionMemoryLibrary.ReaderRole);
            sourceLibrary.Begin(["notes"], "readonly");
            Assert.AreEqual("after", sourceLibrary.Get("notes", "note")!.GetString("content"));
            sourceLibrary.Commit();
            var vacuum = Path.Combine(folder.FullName, "vacuum-file.sqlite");
            owner.Snapshot(vacuum);
            using var copied = new MemoryDb(vacuum);
            Assert.AreEqual("after", copied.Get("note"));
            using var copiedLibrary = SessionMemoryLibrary.OpenConfigured(copied, true);
            copiedLibrary.Begin(["notes"], "readonly");
            Assert.AreEqual("after", copiedLibrary.Get("notes", "note")!.GetString("content"));
            copiedLibrary.Commit();
        }
        finally { folder.Delete(true); }
    }

    [TestMethod]
    public void MemorySessionSnapshotCarriesCompanionNotes()
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            using var owner = new MemoryDb(":memory:");
            owner.Write("note", "in memory");
            using (var library = SessionMemoryLibrary.OpenConfigured(owner, false))
            {
                library.Begin(["notes"], "readwrite");
                library.Put("notes", "note", new JsonObject { ["content"] = "after companion" });
                library.Commit();
            }
            var branch = Path.Combine(folder.FullName, "branch.sqlite");
            owner.SnapshotSession(branch);
            using (var copy = new MemoryDb(branch))
            {
                Assert.AreEqual("after companion", copy.Get("note"));
                var library = SessionMemoryLibrary.OpenConfigured(copy, false);
                library.Begin(["notes"], "readwrite");
                library.Put("notes", "second", new JsonObject { ["content"] = "branch searchable" });
                library.Commit();
                library.Dispose();
            }
            var vacuum = Path.Combine(folder.FullName, "vacuum.sqlite");
            owner.Snapshot(vacuum);
            using (var copy = new MemoryDb(vacuum))
            {
                Assert.AreEqual("after companion", copy.Get("note"));
                SessionMemoryLibrary.Ensure(copy);
                using var library = SessionMemoryLibrary.OpenConfigured(copy, true);
                library.Begin(["notes"], "readonly");
                Assert.AreEqual("after companion", library.Get("notes", "note")!.GetString("content"));
                library.Commit();
            }
        }
        finally { folder.Delete(true); }
    }

    [TestMethod]
    public void HistoryViewReadsTranscriptWithoutRewritingLegacyRuntimeDatabase()
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            var path = Path.Combine(folder.FullName, "history.sqlite");
            using (var db = new MemoryDb(path))
            {
                db.Write("_history/messages/one", "visible", internalWrite: true);
                db.Write("note", "legacy note");
            }
            using (var checkpoint = MemoryDb.OpenScratch(path)) checkpoint.Query("PRAGMA wal_checkpoint(TRUNCATE)");
            var before = File.ReadAllBytes(path);
            using (var owner = MemoryDb.ReadOnly(path))
            using (var view = AgentSessionLibrary.Open(owner, true).Connect!())
            {
                view.Begin(["messages"], "readonly");
                var message = view.Get("messages", "one")!.AsObject();
                Assert.AreEqual("visible", message.GetString("content"));
                Assert.AreEqual("one", message.GetString("role"));
                view.Commit();
                Assert.IsFalse(File.Exists(path + ".before-notes"));
                Assert.IsFalse(LibraryDb.HasEmbeddedLibrary(owner));
            }
            CollectionAssert.AreEqual(before, File.ReadAllBytes(path));
        }
        finally { folder.Delete(true); }
    }
}
