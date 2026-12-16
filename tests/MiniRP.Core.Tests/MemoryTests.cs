using System.Text.Json.Nodes;
using MiniRP.Core;

namespace MiniRP.Core.Tests;

[TestClass]
public sealed class MemoryTests
{
    [TestMethod]
    public void HostMemoryInspectorCannotEnumerateOrRewriteExecutionData()
    {
        using var db = new MemoryDb(":memory:");
        foreach (var key in new[] { "_inbox/user", "_context/execution/active", "_history/messages/a", "_archive/result" })
        {
            db.Write(key, "private", internalWrite: true);
            foreach (var method in new[] { "db_read", "db_write", "db_delete" })
                Assert.ThrowsExactly<UnauthorizedAccessException>(() => db.InspectNote(method, new()
                    { ["key"] = key, ["content"] = "tampered", ["expected_revision"] = 1 }));
            Assert.AreEqual("private", db.Get(key));
        }
        Assert.IsEmpty(db.InspectNote("db_list", new() { ["notes_only"] = false }).GetArray("entries"));
        Assert.ThrowsExactly<InvalidOperationException>(() => db.InspectNote("db_search", new() { ["key"] = "note" }));
    }

    [TestMethod]
    public void InvalidWriteOrPatchCannotCreateOrEraseAnEntry()
    {
        using var db = new MemoryDb(":memory:");
        var malformed = new JsonObject { ["key"] = "note", ["value"] = new string('x', 623) };
        Assert.AreEqual("content", Assert.ThrowsExactly<ToolFailure>(() => db.InspectNote("db_write", malformed)).Details.GetString("field"));
        Assert.IsNull(db.Get("note"));
        Assert.AreEqual(1, db.Write("note", "keep this").GetInt32("revision"));
        malformed["expected_revision"] = 1;
        Assert.ThrowsExactly<ToolFailure>(() => db.InspectNote("db_write", malformed));
        malformed["content"] = null;
        Assert.ThrowsExactly<ToolFailure>(() => db.InspectNote("db_write", malformed));
        malformed["content"] = 42;
        Assert.ThrowsExactly<ToolFailure>(() => db.InspectNote("db_write", malformed));
        Assert.ThrowsExactly<InvalidOperationException>(() => db.InspectNote("db_patch", new()
            { ["key"] = "note", ["old_string"] = "keep", ["expected_revision"] = 1 }));
        malformed["content"] = "";
        malformed["expected_revision"] = "1";
        Assert.ThrowsExactly<ToolFailure>(() => db.InspectNote("db_write", malformed));
        malformed["expected_revision"] = 4294967296L;
        Assert.ThrowsExactly<ToolFailure>(() => db.InspectNote("db_write", malformed));
        var retained = db.InspectNote("db_read", new() { ["key"] = "note" });
        Assert.AreEqual("keep this", retained.GetString("content"));
        Assert.AreEqual(1, retained.GetInt32("revision"));
        malformed["expected_revision"] = 1;
        var updated = db.InspectNote("db_write", malformed);
        Assert.AreEqual(2, updated.GetInt32("revision"));
        Assert.AreEqual("", db.Get("note"));
        Assert.ThrowsExactly<InvalidOperationException>(() => db.InspectNote("db_write", malformed));
    }

    [TestMethod]
    public void PagingDoesNotSplitEmojiOrTruncateEmbeddedNulls()
    {
        using var db = new MemoryDb(":memory:");
        db.Write("🙂/note", "x🙂y\0end");
        Assert.AreEqual("x🙂y\0end", db.Get("🙂/note"));
        Assert.AreEqual("🙂", db.InspectNote("db_read", new() { ["key"] = "🙂/note", ["start"] = 1, ["length"] = 1 }).GetString("content"));
        Assert.AreEqual(1, db.InspectNote("db_list", new() { ["prefix"] = "🙂/" }).GetArray("entries").Count);
    }

    [TestMethod]
    public void RetainsLongUnicodeEntriesAndRejectsStaleRevisions()
    {
        using var db = new MemoryDb(":memory:");
        var body = string.Concat(Enumerable.Repeat("完整正文🙂\n", 30000)) + "END";
        db.InspectNote("db_write", new()
        {
            ["key"] = "网页/正文",
            ["content"] = body
        });
        Assert.AreEqual(body, db.Get("网页/正文"));
        Assert.ThrowsExactly<InvalidOperationException>(() => db.InspectNote("db_write", new() { ["key"] = "网页/正文", ["content"] = "stale" }));
        var patch = RipgrepEngine.Replace(body, new() { ["edits"] = new JsonArray(
            new JsonObject { ["find"] = "END", ["replace"] = "DONE" }) });
        db.Write("网页/正文", patch.Value, 1);
        Assert.EndsWith("DONE", db.Get("网页/正文")!);
        Assert.ThrowsExactly<InvalidOperationException>(() => db.InspectNote("db_delete", new() { ["key"] = "网页/正文", ["expected_revision"] = 1 }));
        Assert.AreEqual("网页/正文", db.SearchIndex(new()
        {
            ["query"] = "完整正文"
        }).GetArray("matches")[0].GetString("key"));
    }

    [TestMethod]
    public void UniquePatchesAndFrameworkArchiveProtectionAreEnforced()
    {
        using var db = new MemoryDb(":memory:");
        db.Write("note", "duplicate duplicate");
        Assert.ThrowsExactly<InvalidOperationException>(() => RipgrepEngine.Replace(db.Get("note")!,
            new() { ["edits"] = new JsonArray(new JsonObject { ["find"] = "duplicate", ["replace"] = "one" }) }));
        Assert.ThrowsExactly<InvalidOperationException>(() => db.Write("_archive/history", "forged"));
        db.Write("_archive/history", "retained", internalWrite: true);
        Assert.AreEqual("retained", db.Get("_archive/history"));
    }

    [TestMethod]
    public void BranchRestoresNotesAndHistoryWithoutCopyingTheSearchIndex()
    {
        var root = Directory.CreateTempSubdirectory("minirp-branch-memory-");
        try
        {
            using var db = new MemoryDb(Path.Combine(root.FullName, "active.sqlite"));
            db.Write("notes/answer", "preserved answer");
            db.Write("_context/history", "private checkpoint", internalWrite: true);
            db.Write("_archive/public/page/0", "public source", internalWrite: true);
            var history = new SessionHistory(db, "chat");
            history.Record("assistant", "remembered message");
            Assert.IsFalse(db.Query("SELECT key FROM entry_search").Any(row => row["key"].StartsWith("_context") || row["key"].StartsWith("_archive")));

            var branch = Path.Combine(root.FullName, "branch.sqlite");
            db.SnapshotSession(branch);
            using (var copy = MemoryDb.ReadOnly(branch))
                Assert.AreEqual(0, copy.Query("SELECT name FROM sqlite_master WHERE name GLOB 'entry_search*'").Count);

            using var restored = new MemoryDb(branch);
            Assert.AreEqual("private checkpoint", restored.Get("_context/history"));
            Assert.AreEqual("notes/answer", restored.SearchIndex(
                new() { ["query"] = "preserved", ["notes_only"] = true }).GetArray("matches")[0].GetString("key"));
            Assert.AreEqual("_archive/public/page/0", restored.SearchIndex(
                new() { ["query"] = "public source", ["prefix"] = "_archive/public/" }).GetArray("matches")[0].GetString("key"));
            Assert.AreEqual(1, restored.SearchIndex(
                new() { ["query"] = "remembered message", ["prefix"] = "_history/messages/" }).GetArray("matches").Count);
        }
        finally { root.Delete(recursive: true); }
    }
}
