using System.Text.Json.Nodes;

namespace MiniRP.Core.Tests;

[TestClass]
public sealed class MemoryDbOptimizationTests
{
    [TestMethod]
    public void InternalUpsertKeepsRevisionAndIndexSemanticsAcrossErrors()
    {
        using var db = new MemoryDb(":memory:");
        const string state = "_context/fixture/state";
        const string other = "_context/fixture/other";
        db.WriteInternal((state, "first"), (state, "second"), (other, "stable"));
        Assert.AreEqual("second", db.Get(state));
        Assert.AreEqual("2", Revision(db, state));
        Assert.AreEqual("1", Revision(db, other));
        Assert.IsEmpty(db.Query("SELECT key FROM entry_search WHERE key=?", state));

        db.Write("visible", "previous text");
        db.WriteInternal(("visible", "replacement text"));
        Assert.AreEqual("2", Revision(db, "visible"));
        Assert.AreEqual("replacement text", db.Query("SELECT content FROM entry_search WHERE key=?", "visible").Single()["content"]);

        db.Execute("""
            CREATE TRIGGER fail_fixture BEFORE UPDATE ON entries
            WHEN OLD.key='_context/fixture/other' BEGIN SELECT RAISE(ABORT,'fixture failure'); END
            """);
        Assert.ThrowsExactly<InvalidOperationException>(() => db.WriteInternal((state, "rollback"), (other, "failure")));
        Assert.AreEqual("second", db.Get(state));
        Assert.AreEqual("2", Revision(db, state));
        Assert.AreEqual("stable", db.Get(other));
        db.Execute("DROP TRIGGER fail_fixture");
        db.WriteInternal((state, "after failure"), (other, "after failure"));
        Assert.AreEqual("3", Revision(db, state));
        Assert.AreEqual("2", Revision(db, other));

        db.Execute("UPDATE entries SET revision=? WHERE key=?", "invalid", other);
        Assert.ThrowsExactly<FormatException>(() => db.WriteInternal((state, "rollback again"), (other, "invalid")));
        Assert.AreEqual("after failure", db.Get(state));
        Assert.AreEqual("3", Revision(db, state));
        Assert.AreEqual("invalid", Revision(db, other));

        db.Execute("UPDATE entries SET revision=? WHERE key=?", int.MaxValue, state);
        db.WriteInternal((state, "last revision"));
        Assert.AreEqual(int.MinValue.ToString(), Revision(db, state));
        db.WriteInternal((state, null), (state, "new entry"));
        Assert.AreEqual("1", Revision(db, state));
        Assert.AreEqual("new entry", db.Get(state));
    }

    [TestMethod]
    public void ReusedStatementsDoNotRetainParametersOrInterruptedResults()
    {
        using var db = new MemoryDb(":memory:");
        db.WriteInternal(("_context/fixture/a", "a"), ("_context/fixture/b", "b"));
        Assert.AreEqual("a", db.Get("_context/fixture/a"));
        // Omitting the parameter on the same fixed SELECT previously treated
        // it as NULL. A cached statement must clear its last bound value.
        Assert.IsEmpty(db.Query("SELECT content FROM entries WHERE key=?"));
        Assert.AreEqual("b", db.Get("_context/fixture/b"));
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        Assert.ThrowsExactly<OperationCanceledException>(() =>
            db.Query(cancelled.Token, "SELECT content FROM entries WHERE key=?", "_context/fixture/a"));
        Assert.AreEqual("b", db.Get("_context/fixture/b"));
        db.Execute("ALTER TABLE entries RENAME TO previous_entries");
        Assert.ThrowsExactly<InvalidOperationException>(() => db.Get("_context/fixture/a"));
        db.Execute("ALTER TABLE previous_entries RENAME TO entries");
        Assert.AreEqual("a", db.Get("_context/fixture/a"));
    }

    [TestMethod]
    public async Task SessionReadersHoldIndependentSnapshotsAndReleaseWalPins()
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            using var owner = new MemoryDb(Path.Combine(folder.FullName, "session.sqlite"));
            owner.Write("note", "before");
            var readers = await Task.WhenAll(Task.Run(() => owner.BeginSessionReader(default)),
                Task.Run(() => owner.BeginSessionReader(default)));
            var first = readers[0];
            var second = readers[1];
            Assert.AreNotSame(first.Reader, second.Reader);
            owner.Write("note", "after", 1);
            Assert.AreEqual("before", first.Reader.Get("note"));
            Assert.AreEqual("before", second.Reader.Get("note"));
            owner.ReturnSessionReader(first);
            var fresh = owner.BeginSessionReader(default);
            // Windows and the standard Unix VFS support file identity
            // verification. Unknown VFS implementations use fresh opens.
            if (OperatingSystem.IsWindows()) Assert.AreSame(first.Reader, fresh.Reader);
            Assert.AreNotSame(second.Reader, fresh.Reader);
            Assert.AreEqual("after", fresh.Reader.Get("note"));
            Assert.AreEqual("before", second.Reader.Get("note"));
            owner.ReturnSessionReader(fresh);
            owner.ReturnSessionReader(second);
            var checkpoint = owner.Query("PRAGMA wal_checkpoint(TRUNCATE)").Single();
            Assert.AreEqual("0", checkpoint["busy"]);
            Assert.AreEqual("0", checkpoint["log"]);

            var active = owner.BeginSessionReader(default);
            owner.Dispose();
            Assert.ThrowsExactly<ObjectDisposedException>(() => active.Reader.Get("note"));
            owner.ReturnSessionReader(active);
            Assert.ThrowsExactly<ObjectDisposedException>(() => owner.BeginSessionReader(default));
        }
        finally { folder.Delete(true); }
    }

    [TestMethod]
    public void StaleAndDuplicateLeaseReturnsCannotReleaseAnotherScopesSnapshot()
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            using var owner = new MemoryDb(Path.Combine(folder.FullName, "session.sqlite"));
            owner.Write("note", "pinned");
            var stale = owner.BeginSessionReader(default);
            Parallel.For(0, 8, _ => owner.ReturnSessionReader(stale));
            var active = owner.BeginSessionReader(default);
            if (OperatingSystem.IsWindows()) Assert.AreSame(stale.Reader, active.Reader);
            Assert.AreNotSame(stale, active);
            owner.Write("note", "updated", 1);
            Parallel.For(0, 8, _ => owner.ReturnSessionReader(stale));
            var peer = owner.BeginSessionReader(default);
            Assert.AreNotSame(active.Reader, peer.Reader);
            Assert.AreEqual("pinned", active.Reader.Get("note"));
            Assert.AreEqual("updated", peer.Reader.Get("note"));
            owner.ReturnSessionReader(peer);
            owner.ReturnSessionReader(active);
            owner.ReturnSessionReader(active);
            var later = owner.BeginSessionReader(default);
            Assert.AreEqual("updated", later.Reader.Get("note"));
            owner.ReturnSessionReader(later);
        }
        finally { folder.Delete(true); }
    }

    [TestMethod]
    public void ReaderErrorsCancellationAndSchemaChangesRetireConnections()
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            using var owner = new MemoryDb(Path.Combine(folder.FullName, "session.sqlite"));
            owner.Write("note", "fixture");
            var failed = owner.BeginSessionReader(default);
            using var cancelled = new CancellationTokenSource();
            cancelled.Cancel();
            Assert.ThrowsExactly<OperationCanceledException>(() =>
                failed.Reader.Query(cancelled.Token, "SELECT content FROM entries WHERE key=?", "note"));
            owner.ReturnSessionReader(failed);
            Assert.ThrowsExactly<ObjectDisposedException>(() => failed.Reader.Get("note"));
            Assert.ThrowsExactly<OperationCanceledException>(() => owner.BeginSessionReader(cancelled.Token));

            var first = owner.BeginSessionReader(default);
            var second = owner.BeginSessionReader(default);
            var excess = owner.BeginSessionReader(default);
            owner.ReturnSessionReader(first);
            owner.ReturnSessionReader(second);
            owner.ReturnSessionReader(excess);
            Assert.ThrowsExactly<ObjectDisposedException>(() => excess.Reader.Get("note"));

            var beforeSchemaChange = owner.BeginSessionReader(default);
            Assert.AreEqual("fixture", beforeSchemaChange.Reader.Get("note"));
            owner.Execute("CREATE TABLE fixture_schema_change(id INTEGER PRIMARY KEY)");
            owner.ReturnSessionReader(beforeSchemaChange);
            Assert.ThrowsExactly<ObjectDisposedException>(() => beforeSchemaChange.Reader.Get("note"));

            var idle = owner.BeginSessionReader(default);
            owner.ReturnSessionReader(idle);
            owner.Execute("ALTER TABLE entries RENAME TO damaged_entries");
            Assert.ThrowsExactly<ObjectDisposedException>(() => idle.Reader.Get("note"));
            Assert.ThrowsExactly<InvalidOperationException>(() => owner.BeginSessionReader(default));
            owner.Execute("ALTER TABLE damaged_entries RENAME TO entries");
            var restored = owner.BeginSessionReader(default);
            Assert.AreEqual("fixture", restored.Reader.Get("note"));
            owner.ReturnSessionReader(restored);
        }
        finally { folder.Delete(true); }
    }

    [TestMethod]
    public async Task SessionPoolDoesNotCarryPermissionOrOwnerAcrossScopes()
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            var path = Path.Combine(folder.FullName, "session.sqlite");
            using (var owner = new MemoryDb(path))
            {
                owner.Write("note", "previous owner");
                var allowed = true;
                using var bridge = new AgentLibraryBridge((_, _) => Task.FromResult(AgentSessionLibrary.Open(owner, false) with
                {
                    Authorize = _ => { if (!allowed) throw new UnauthorizedAccessException(); }
                }));
                var scope = new LibraryProjectionFixture.Invocation(bridge, AgentSessionLibrary.MemoryUrl);
                await scope.Start("readonly", "notes");
                await scope.Finish();
                allowed = false;
                await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(() => scope.Open("readonly"));
                allowed = true;
                await scope.Start("readonly", "notes");
                allowed = false;
                await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(() =>
                    scope.Call("get", new() { ["store"] = "notes", ["key"] = "note" }));
            }

            // Disposing the owner must release every cached handle before a
            // branch replacement reuses the same on-disk name.
            File.Move(path, Path.Combine(folder.FullName, "previous.sqlite"));
            using var replacement = new MemoryDb(path);
            replacement.Write("note", "replacement owner");
            var reader = replacement.BeginSessionReader(default);
            Assert.AreEqual("replacement owner", reader.Reader.Get("note"));
            replacement.ReturnSessionReader(reader);
        }
        finally { folder.Delete(true); }
    }

    [TestMethod]
    public void PoolRejectsMovedUnixDatabaseWhenFileIdentityIsSupported()
    {
        if (OperatingSystem.IsWindows()) return; // SQLite's Win32 open handle prevents renaming.
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            var path = Path.Combine(folder.FullName, "session.sqlite");
            using var owner = new MemoryDb(path);
            owner.Write("note", "fixture");
            var reader = owner.BeginSessionReader(default);
            owner.ReturnSessionReader(reader);
            var again = owner.BeginSessionReader(default);
            owner.ReturnSessionReader(again);
            if (!ReferenceEquals(reader.Reader, again.Reader)) return; // Unknown VFS: no reusable connection.
            File.Move(path, Path.Combine(folder.FullName, "moved.sqlite"));
            Assert.ThrowsExactly<IOException>(() => owner.BeginSessionReader(default));
            Assert.ThrowsExactly<ObjectDisposedException>(() => again.Reader.Get("note"));
        }
        finally { folder.Delete(true); }
    }

    private static string Revision(MemoryDb db, string key) =>
        db.Query("SELECT revision FROM entries WHERE key=?", key).Single()["revision"];
}
