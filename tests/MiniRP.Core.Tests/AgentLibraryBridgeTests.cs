using System.Text.Json.Nodes;

namespace MiniRP.Core.Tests;

[TestClass]
public sealed class AgentLibraryBridgeTests
{
    [TestMethod]
    public async Task InitRejectsAnUnversionedLibraryWithExistingTablesAndRecords()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var path = Path.Combine(root.FullName, "existing.library");
            File.WriteAllBytes(path, LibraryDb.Document("existing", new() { ["value"] = "keep" }));
            using (var db = new LibraryDb(path, true)) db.Connection.Execute("PRAGMA user_version=0");
            using var bridge = new AgentLibraryBridge((_, _) => Task.FromResult(new AgentLibraryBridge.Resource([], ReadOnlyPath: path, DirectWrite: true)));
            var scope = new LibraryProjectionFixture.Invocation(bridge, "fixture");
            await scope.Start("readwrite", "existing");
            await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => scope.Call("schemaEdit", LibraryProjectionFixture.Initialize("newTable")));
            await scope.Call("abort", new() { ["close"] = true });
            await scope.Start("readonly", "existing");
            Assert.AreEqual("keep", (await scope.ReadOne("existing", "root")).GetString("value"));
            await scope.Finish();
            using var reopened = new LibraryDb(path, false);
            Assert.AreEqual(0, reopened.Version);
            Assert.IsFalse(reopened.Schema().GetObject("stores").ContainsKey("newTable"));
        }
        finally { root.Delete(recursive: true); }
    }

    [TestMethod]
    public async Task SeededSchemaEditsPublishOnlySuccessfulStagedRevisions()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var path = Path.Combine(root.FullName, "base.library");
            File.WriteAllBytes(path, LibraryDb.Document("original", new() { ["name"] = "initial" }));
            var published = 0;
            Task Publish(string before, string after, CancellationToken ct)
            {
                ct.ThrowIfCancellationRequested();
                Assert.AreEqual(path, before);
                path = after;
                published++;
                return Task.CompletedTask;
            }
            var lockPath = path;
            using var bridge = new AgentLibraryBridge((_, _) => Task.FromResult(new AgentLibraryBridge.Resource([], DirectWrite: true,
                File: new AgentLibraryBridge.Revision(path, Publish), LockPath: lockPath)));
            const string url = "fixture";
            Task<JsonNode?> Open(string mode) => bridge.Call("open", new() { ["url"] = url, ["scope"] = mode, ["begin"] = true }, default);
            Task<JsonNode?> Send(string scope, string method, JsonObject? request = null)
            {
                request ??= new();
                request["url"] = url;
                request["scopeId"] = scope;
                return bridge.Call(method, request, default);
            }
            var expectedVersion = 1;
            var expected = new Dictionary<string, string>();
            var random = new Random(20261217);
            for (var sample = 0; sample < 48; sample++)
            {
                var table = "edit" + random.Next(6);
                var operation = random.Next(5);
                var name = "value" + sample;
                var scope = await Open("upgrade");
                Assert.AreEqual(expectedVersion, scope.GetInt32("version"), $"sample {sample}");
                var id = scope.GetString("scopeId");
                var definition = LibraryProjectionFixture.Initialize(table).GetObject("schema").GetObject("tables").GetObject(table);
                definition.GetObject("indexes")[name] = new JsonObject
                {
                    ["kind"] = "key", ["keyPath"] = "name", ["unique"] = false, ["multiEntry"] = false
                };
                if (operation != 0)
                {
                    await Send(id, "schemaEdit", new() { ["edits"] = new JsonArray(
                        new JsonObject { ["table"] = table }, new JsonObject { ["table"] = table, ["definition"] = definition.DeepClone() }) });
                    await Send(id, "apply", new() { ["store"] = table, ["steps"] = new JsonArray(new JsonObject
                    {
                        ["op"] = "insert", ["key"] = "root", ["value"] = new JsonObject { ["name"] = name }
                    }) });
                }
                if (operation == 1)
                {
                    JsonNode invalid = random.Next(4) switch
                    {
                        0 => new JsonObject { ["table"] = table, ["definition"] = JsonValue.Create(44) },
                        1 => new JsonObject { ["table"] = "constructor" },
                        2 => new JsonObject { ["access"] = new JsonObject() },
                        _ => new JsonObject { ["table"] = table, ["unrecognized"] = true }
                    };
                    await Assert.ThrowsExactlyAsync<ArgumentException>(() => Send(id, "schemaEdit", new() { ["edits"] = new JsonArray(invalid) }));
                    await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => Send(id, "commit", new() { ["close"] = true }));
                }
                var commit = operation is 0 or 3 or 4;
                var receipt = await Send(id, commit ? "commit" : "abort", new() { ["close"] = true });
                Assert.IsTrue(receipt.GetBoolean("closed"));
                if (operation is 3 or 4)
                {
                    expectedVersion++;
                    expected[table] = name;
                }
                Assert.AreEqual(expectedVersion - 1, published, $"sample {sample}");
                Assert.AreEqual(published + 1, Directory.EnumerateFiles(root.FullName).Count(), $"sample {sample}");
                await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(() => Send(id, "abort", new() { ["close"] = true }));

                using var db = new LibraryDb(path, false);
                Assert.AreEqual(expectedVersion, db.Version, $"sample {sample}");
                var stores = db.Schema().GetObject("stores");
                CollectionAssert.AreEquivalent(expected.Keys.Append("original").ToArray(), stores.Select(pair => pair.Key).ToArray());
                db.Begin(stores.Select(pair => pair.Key), "readonly");
                foreach (var kept in expected)
                    Assert.AreEqual(kept.Value, db.Get(kept.Key, "root").GetString("name"), $"sample {sample}");
                db.Commit();
            }
            var edit = await Open("readwrite");
            var editId = edit.GetString("scopeId");
            await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(() => Send(editId, "schemaEdit", new() { ["edits"] = new JsonArray() }));
            await Send(editId, "abort", new() { ["close"] = true });
        }
        finally { root.Delete(recursive: true); }
    }

    [TestMethod]
    public void FixedEmptySchemaClonesKeepConcurrentSessionOwnersAndTransactionsIndependent()
    {
        Parallel.For(0, 16, index =>
        {
            using var owner = new MemoryDb(":memory:");
            owner.Write("note", $"fixture {index}");
            using var first = AgentSessionLibrary.Open(owner, false).Connect!();
            using var second = AgentSessionLibrary.Open(owner, false).Connect!();
            using var history = AgentSessionLibrary.Open(owner, true).Connect!();
            CollectionAssert.AreEquivalent(new[] { "notes", "jobs" }, first.Schema().GetObject("stores").Select(item => item.Key).ToArray());
            Assert.AreEqual(1, first.Version);
            CollectionAssert.AreEquivalent(new[] { "messages", "attachments" }, history.Schema().GetObject("stores").Select(item => item.Key).ToArray());
            Assert.AreEqual(1, history.Version);
            first.Begin(["notes"], "readwrite");
            second.Begin(["notes"], "readonly");
            history.Begin(["messages", "attachments"], "readonly");
            first.Put("notes", "pending", new JsonObject { ["content"] = "private pending" });
            Assert.IsNull(second.Get("notes", "pending"));
            Assert.AreEqual($"fixture {index}", second.Get("notes", "note").GetString("content"));
            Assert.IsEmpty(history.Scan("messages", new()));
            Assert.IsEmpty(history.Scan("attachments", new()));
            Assert.HasCount(1, first.Scan("notes", new() { ["query"] = "pending" }));
            Assert.IsEmpty(second.Scan("notes", new() { ["query"] = "pending" }));
            first.Abort();
            second.Commit();
            history.Commit();
            using var later = AgentSessionLibrary.Open(owner, false).Connect!();
            later.Begin(["notes"], "readonly");
            Assert.IsNull(later.Get("notes", "pending"));
            Assert.IsEmpty(later.Scan("notes", new() { ["query"] = "pending" }));
            later.Commit();
        });
    }

    [TestMethod]
    public async Task HistoryAttachmentBytesSurviveReopenAndBranchWithTheSession()
    {
        var root = Directory.CreateTempSubdirectory("minirp-history-blob-");
        try
        {
            var session = Path.Combine(root.FullName, "session.sqlite");
            var branch = Path.Combine(root.FullName, "branch.sqlite");
            var id = WorkspaceIds.New();
            var url = MessageAttachments.AssetPrefix + id;
            var upload = Path.Combine(root.FullName, id);
            var bytes = new byte[HistoryAttachments.ChunkSize + 1];
            bytes[^1] = 42;
            File.WriteAllBytes(upload, bytes);
            using (var db = new MemoryDb(session))
            {
                Assert.IsTrue(HistoryAttachments.Retain(db, url, new() { ["name"] = "input.bin" }, new(upload), default));
                File.Delete(upload);
                Assert.IsTrue(HistoryAttachments.Retain(db, url, new() { ["name"] = "different.bin" }, new(upload), default));
                Assert.AreEqual("blob", db.Query("SELECT typeof(content) AS type FROM entries WHERE key LIKE '_history/attachment-bytes/%' LIMIT 1").Single()["type"]);
                db.SnapshotSession(branch, branchHistory: true);
            }
            foreach (var path in new[] { session, branch })
            {
                using var saved = MemoryDb.ReadOnly(path);
                using var library = AgentSessionLibrary.Open(saved, true).Connect!();
                library.Begin(["attachments"], "readonly");
                Assert.AreEqual("input.bin", library.Get("attachments", url).GetString("name"));
                library.Commit();
                var restored = await LibraryDb.ReadBytes(HistoryAttachments.Open(saved, url, "", () => { })!, bytes.Length, default);
                CollectionAssert.AreEqual(bytes, restored);
            }
        }
        finally { root.Delete(recursive: true); }
    }

    [TestMethod]
    public async Task CombinedScopeRechecksAuthorizationAndReleasesOnlyItsOwnTransaction()
    {
        using var owner = new MemoryDb(":memory:");
        owner.Write("existing", "value");
        var allowed = true;
        var rejectBegin = true;
        var resource = AgentSessionLibrary.Open(owner, false) with
        {
            Authorize = writing =>
            {
                if (!allowed || rejectBegin && writing) throw new UnauthorizedAccessException();
            }
        };
        using var bridge = new AgentLibraryBridge((_, _) => Task.FromResult(resource));
        const string url = "minirp://assets/fixture/session";
        Task<JsonNode?> Open(string mode) => bridge.Call("open", new() { ["url"] = url, ["scope"] = mode, ["begin"] = true }, default);
        Task<JsonNode?> Call(string method, string scope, JsonObject? args = null)
        {
            args ??= new();
            args["url"] = url;
            args["scopeId"] = scope;
            if (method == "put") return LibraryProjectionFixture.Write(bridge, method, args, default);
            return bridge.Call(method, args, default);
        }
        await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(() => Open("readwrite"));
        rejectBegin = false;
        var first = (await Open("readwrite")).GetString("scopeId");
        await Call("put", first, new() { ["store"] = "notes", ["key"] = "committed", ["value"] = new JsonObject { ["content"] = "saved" } });
        await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(() => Call("abort", WorkspaceIds.New(), new() { ["close"] = true }));
        await Call("commit", first, new() { ["close"] = true });
        Assert.AreEqual("saved", owner.Get("committed"));
        await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(() => Call("commit", first, new() { ["close"] = true }));
        var second = (await Open("readwrite")).GetString("scopeId");
        await Call("put", second, new() { ["store"] = "notes", ["key"] = "discarded", ["value"] = new JsonObject { ["content"] = "pending" } });
        allowed = false;
        await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(() => Call("commit", second, new() { ["close"] = true }));
        Assert.IsNull(owner.Get("discarded"));
        allowed = true;
        var third = (await Open("readonly")).GetString("scopeId");
        await Call("abort", third, new() { ["close"] = true });
        var legacy = new LibraryProjectionFixture.Invocation(bridge, url);
        await legacy.Start("readonly", "notes");
        await legacy.Call("commit");
        await legacy.Call("close");
    }

    [TestMethod]
    public async Task BridgeRejectsInvalidLifetimesAndInaccessibleVersionsWithoutPublishing()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var path = Path.Combine(root.FullName, "revision");
            var file = new AgentLibraryBridge.Revision(path, (_, _, _) => throw new AssertFailedException("Unexpected publication."));
            var resource = new AgentLibraryBridge.Resource([], DirectWrite: true, File: file);
            Assert.ThrowsExactly<FileNotFoundException>(() => resource.Open());
            using (var output = File.Create(path)) output.SetLength(MessageAttachments.MaxAssetBytes + 1L);
            Assert.ThrowsExactly<IOException>(() => resource.Open());
            var oversized = new AgentLibraryBridge.Resource(GC.AllocateUninitializedArray<byte>(MessageAttachments.MaxAssetBytes + 1));
            Assert.ThrowsExactly<InvalidDataException>(() => oversized.Open());
            await File.WriteAllBytesAsync(path, LibraryDb.Document("notes", new() { ["text"] = "unchanged" }));
            await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(() =>
                (resource with { DirectWrite = false }).Ripgrep(new(), true, default));
            using var bridge = new AgentLibraryBridge((_, _) => Task.FromResult(resource));
            const string url = "minirp://assets/owner/test";
            var opened = new LibraryProjectionFixture.Invocation(bridge, url);
            await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(() => bridge.Call("open", new(), default));
            await opened.Start("readwrite", "notes");
            var competing = new LibraryProjectionFixture.Invocation(bridge, url);
            await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => competing.Open("readwrite"));
            await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => opened.Begin("notes"));
            await opened.Call("abort");
            await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => opened.Begin("notes"));
            await opened.Call("close");
            Assert.HasCount(1, root.GetFiles());
            using var created = LibraryProjectionFixture.Open(() => [], _ => { }).Open();
            Assert.IsEmpty(created.Schema().GetObject("stores"));
        }
        finally { root.Delete(true); }
    }

    [TestMethod]
    public async Task SessionNotesRejectPrivateKeysAndInvalidRecordsWithoutPartialWrites()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            using var owner = new MemoryDb(Path.Combine(root.FullName, "session.sqlite"));
            using var bridge = new AgentLibraryBridge((_, _) => Task.FromResult(AgentSessionLibrary.Open(owner, false)));
            async Task Put(JsonObject args, string method = "put")
            {
                var scope = new LibraryProjectionFixture.Invocation(bridge, AgentSessionLibrary.MemoryUrl);
                await scope.Start("readwrite", "notes");
                await Assert.ThrowsAsync<Exception>(() => scope.Call(method, args));
                await scope.Call("close");
            }
            {
                var scope = new LibraryProjectionFixture.Invocation(bridge, AgentSessionLibrary.MemoryUrl);
                await scope.Start("readwrite", "notes");
                await scope.Call("put", new() { ["store"] = "notes", ["key"] = "valid", ["value"] = new JsonObject { ["content"] = "first" } });
                await scope.Finish();
            }
            await Put(new() { ["store"] = "notes", ["key"] = "_inbox/private", ["value"] = new JsonObject { ["content"] = "forbidden" } });
            await Put(new() { ["store"] = "notes", ["key"] = "bad", ["value"] = new JsonObject { ["content"] = 1 } });
            await Put(new() { ["store"] = "notes", ["key"] = "valid", ["value"] = new JsonObject { ["content"] = "duplicate" } }, "add");
            Assert.AreEqual("first", owner.Get("valid"));
            Assert.IsNull(owner.Get("_inbox/private"));
        }
        finally { root.Delete(true); }
    }

    [TestMethod]
    public void SessionViewRejectsSchemaChangesAndSkipsCorruptJobs()
    {
        using var owner = new MemoryDb(":memory:");
        owner.Write("existing", "original");
        owner.Write(AgentContainer.JobPrefix + "bad", "{", internalWrite: true);
        owner.Write(AgentContainer.JobPrefix + "good", "{}", internalWrite: true);
        using var history = new AgentSessionLibrary(owner, true, false);
        Assert.ThrowsExactly<UnauthorizedAccessException>(() => history.Begin(true, false));
        using var db = AgentSessionLibrary.Open(owner, false).Connect!();
        using var checkpoint = AgentSessionLibrary.Open(owner, false, true).Connect!();
        Assert.ThrowsExactly<UnauthorizedAccessException>(() => checkpoint.Begin(["notes"], "readwrite"));
        db.Begin(["notes"], "readwrite");
        Assert.ThrowsExactly<UnauthorizedAccessException>(() => db.CreateStore("extra", new()));
        foreach (var invalid in new JsonNode?[] { null, JsonValue.Create(1), new JsonObject(), new JsonObject { ["content"] = 2 },
                     new JsonObject { ["content"] = "x", ["extra"] = true } })
            Assert.Throws<Exception>(() => { _ = db.Put("notes", "bad", invalid, add: true); });
        db.Put("notes", "new", new JsonObject { ["content"] = "saved" });
        db.Commit();
        Assert.AreEqual("saved", owner.Get("new"));
        using var jobs = AgentSessionLibrary.Open(owner, false).Connect!();
        jobs.Begin(["jobs"], "readonly");
        Assert.AreEqual("{}", jobs.Get("jobs", AgentContainer.JobPrefix + "good")!.ToJsonString());
        Assert.IsNull(jobs.Get("jobs", AgentContainer.JobPrefix + "bad"));
        jobs.Commit();
        using var writeJobs = AgentSessionLibrary.Open(owner, false, true).Connect!();
        Assert.ThrowsExactly<UnauthorizedAccessException>(() => writeJobs.Begin(["jobs"], "readwrite"));
        using var historyAgain = new AgentSessionLibrary(owner, true, false);
        historyAgain.Begin(false, false);
        Assert.IsNull(historyAgain.Read("messages", "none"));
    }

    [TestMethod]
    public void SessionProjectionReadsOneKeyAndCommitsOnlyItsDelta()
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            using var owner = new MemoryDb(Path.Combine(folder.FullName, "session.sqlite"));
            owner.Write("keep", "untouched");
            owner.Write("replace", "first");
            owner.Write("large", new string('z', 4 * 1024 * 1024));
            owner.Write("_context/execution/hidden", "secret", internalWrite: true);
            var view = AgentSessionLibrary.Open(owner, false);
            Assert.IsEmpty(view.Image);
            using var db = view.Connect!();
            db.Begin(["notes"], "readonly");
            Assert.AreEqual("first", db.Get("notes", "replace").GetString("content"));
            Assert.IsNull(db.Get("notes", "_context/execution/hidden"));
            owner.Write("keep", "from peer", 1);
            Assert.AreEqual("untouched", db.Get("notes", "keep").GetString("content"));
            db.Commit();
            Assert.AreEqual("from peer", owner.Get("keep"));
            db.Begin(["notes"], "readwrite");
            var before = GC.GetAllocatedBytesForCurrentThread();
            db.Put("notes", "replace", new JsonObject { ["content"] = "updated" });
            Assert.IsLessThan(1024L * 1024, GC.GetAllocatedBytesForCurrentThread() - before);
            var peer = Task.Run(() => owner.Write("replace", "peer wins", 2));
            Assert.IsFalse(peer.Wait(100));
            db.Commit();
            Assert.IsTrue(peer.Wait(TimeSpan.FromSeconds(10)));
            Assert.AreEqual("peer wins", owner.Get("replace"));
            Assert.AreEqual("from peer", owner.Get("keep"));
            Assert.AreEqual("3", owner.Query("SELECT json_extract(value,'$.revision') AS revision FROM records WHERE store='notes' AND original=?",
                JsonValues.Serialize(JsonValue.Create("replace"))).Single()["revision"]);
            db.Begin(["notes"], "readonly");
            Assert.AreEqual("peer wins", db.Get("notes", "replace").GetString("content"));
            db.Commit();
        }
        finally { folder.Delete(true); }
    }

    [TestMethod]
    public void SessionKeysetScansAndTextIndexSeeChangesWithoutExposingFrameworkKeys()
    {
        using var owner = new MemoryDb(":memory:");
        for (var i = 0; i < 320; i++) owner.Write($"row-{i:D3}", $"visible {i}");
        owner.Write("_inbox/one", "visible secret", internalWrite: true);
        owner.Write("_context/private", "visible secret", internalWrite: true);
        using var db = AgentSessionLibrary.Open(owner, false).Connect!();
        db.Begin(["notes"], "readwrite");
        db.Delete("notes", "row-001");
        db.Put("notes", "row-100", new JsonObject { ["content"] = "updated" });
        db.Put("notes", "row-400", new JsonObject { ["content"] = "visible extra" }, add: true);
        Assert.IsEmpty(db.Scan("notes", new() { ["only"] = "_context/private", ["limit"] = 1 }));
        Assert.IsEmpty(db.Scan("notes", new() { ["only"] = "row-001" }));
        Assert.AreEqual(0L, db.Scan("notes", new() { ["only"] = "_inbox/one" }, true)[0]!.GetValue<long>());
        Assert.AreEqual(1L, db.Scan("notes", new() { ["only"] = "row-400" }, true)[0]!.GetValue<long>());
        var point = db.Scan("notes", new() { ["only"] = "row-100", ["limit"] = 1 }).Single();
        Assert.AreEqual("row-100", point.GetString("primaryKey"));
        Assert.AreEqual("updated", point.GetObject("value").GetString("content"));
        Assert.AreEqual(320L, db.Scan("notes", new(), true)[0]!.GetValue<long>());
        Assert.AreEqual(319L, db.Scan("notes", new() { ["query"] = "visible" }, true)[0]!.GetValue<long>());
        Assert.IsEmpty(db.Scan("notes", new() { ["query"] = "secret" }));
        Assert.AreEqual("row-100", db.Scan("notes", new() { ["query"] = "UPDATED" }).Single().GetString("key"));
        var cursor = new JsonObject { ["limit"] = 23 };
        var seen = new HashSet<string>();
        while (db.Scan("notes", cursor) is { Count: > 0 } rows)
        {
            foreach (var row in rows)
            {
                var key = row.GetString("key");
                Assert.IsTrue(seen.Add(key));
                db.Delete("notes", key);
            }
            cursor["afterKey"] = rows[^1]!.GetString("key");
            cursor["afterPrimaryKey"] = rows[^1]!.GetString("primaryKey");
        }
        Assert.HasCount(320, seen);
        db.Abort();
        db.Begin(["notes"], "readonly");
        Assert.AreEqual(320L, db.Scan("notes", new() { ["query"] = "visible" }, true)[0]!.GetValue<long>());
        Assert.IsNull(db.Get("notes", "row-400"));
        Assert.IsNotNull(db.Get("notes", "row-001"));
        db.Commit();
    }

    [TestMethod]
    public void SessionRipgrepFollowsTransactionScopeAndReadOnlyBranches()
    {
        using var owner = new MemoryDb(":memory:");
        owner.Write("a", "hello");
        owner.Write("_context/hidden", "hello", internalWrite: true);
        var args = JsonValues.ParseObject("""
            {"stores":["notes"],"edits":[{"store":"notes","key":"a","pointer":"/content","find":"hello","replace":"next"}]}
            """);
        var view = AgentSessionLibrary.Open(owner, false);
        using var db = view.Connect!();
        var hits = StorageSession.RipgrepLibrary(db, new() { ["pattern"] = "hello" }, false, null, null, default);
        Assert.AreEqual(1, hits.GetInt32("total"));
        args["dryRun"] = true;
        StorageSession.RipgrepLibrary(db, args, true, null, null, default);
        Assert.AreEqual("hello", owner.Get("a"));
        args["dryRun"] = false;
        using var branch = AgentSessionLibrary.Open(owner, false, true).Connect!();
        Assert.ThrowsExactly<UnauthorizedAccessException>(() =>
            StorageSession.RipgrepLibrary(branch, args, true, null, null, default));
        StorageSession.RipgrepLibrary(db, args, true, null, null, default);
        Assert.AreEqual("next", owner.Get("a"));
        Assert.AreEqual("hello", owner.Get("_context/hidden"));
    }

    [TestMethod]
    public async Task FailedSchemaReadReleasesTheConnectionAndAllowsReauthorization()
    {
        const string url = "minirp://assets/fixture.schema/notes";
        var attempts = 0;
        using var bridge = new AgentLibraryBridge((_, _) => Task.FromResult(
            new AgentLibraryBridge.Resource(LibraryDb.Document("notes", new()), Diagnostic: () =>
                ++attempts == 1 ? throw new UnauthorizedAccessException("Revoked during open") : "Repairable")));
        var opened = new LibraryProjectionFixture.Invocation(bridge, url);
        await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(() => opened.Open("readonly"));
        Assert.AreEqual("Repairable", (await opened.Open("readonly")).GetString("diagnostic"));
        await opened.Call("close");
    }

    [TestMethod]
    public async Task OppositeLibraryLeaseOrderCannotDeadlockTwoExecutions()
    {
        var root = ExtensionTestFixtures.NewRoot();
        Directory.CreateDirectory(root);
        var paths = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var name in new[] { "alpha", "beta" })
        {
            var path = Path.Combine(root, name + ".library");
            File.WriteAllBytes(path, LibraryDb.Document("notes", new()));
            paths.Add("minirp://assets/fixture.locks/" + name, path);
        }
        Task<AgentLibraryBridge.Resource> Resource(string url, CancellationToken token) =>
            Task.FromResult(new AgentLibraryBridge.Resource([], ReadOnlyPath: paths[url], DirectWrite: true));
        var urls = paths.Keys.ToArray();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var random = new Random(29);
        for (var iteration = 0; iteration < 24; iteration++)
        {
            using var first = new AgentLibraryBridge(Resource);
            using var second = new AgentLibraryBridge(Resource);
            var firstUrl = urls[random.Next(2)];
            var secondUrl = urls.Single(url => url != firstUrl);
            var firstOpen = new LibraryProjectionFixture.Invocation(first, firstUrl, timeout.Token);
            var secondOpen = new LibraryProjectionFixture.Invocation(second, secondUrl, timeout.Token);
            await firstOpen.Start("readwrite", "notes");
            await secondOpen.Start("readwrite", "notes");
            var reverse = new LibraryProjectionFixture.Invocation(second, firstUrl, timeout.Token);
            var forward = new LibraryProjectionFixture.Invocation(first, secondUrl, timeout.Token);
            var rejected = await Assert.ThrowsExactlyAsync<IOException>(() => reverse.Open("readonly"));
            StringAssert.Contains(rejected.Message, "Finish the open Library scopes");
            await Assert.ThrowsExactlyAsync<IOException>(() => forward.Open("readwrite"));
            await secondOpen.Finish();
            await forward.Start("readwrite", "notes");
            await forward.Finish();
            await firstOpen.Finish();
        }
    }

    [TestMethod]
    public async Task SessionHistoryContainsVisibleMessagesOnlyAndIsReadOnly()
    {
        using var db = new MemoryDb(":memory:");
        var history = new SessionHistory(db, "chat");
        history.Import(new JsonArray(
            new JsonObject { ["role"] = "user", ["content"] = "visible" },
            new JsonObject { ["role"] = "user", ["content"] = "hidden", ["_harness_hidden"] = true }));
        using var bridge = new AgentLibraryBridge((_, _) => Task.FromResult(AgentSessionLibrary.Open(db, true)));
        var opened = new LibraryProjectionFixture.Invocation(bridge, AgentSessionLibrary.HistoryUrl);
        await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(() => opened.Open("readwrite"));
        await opened.Start("readonly", "messages");
        var rows = await opened.Select("messages");
        Assert.HasCount(1, rows);
        Assert.AreEqual("visible", rows[0]!.GetString("content"));
    }

    [TestMethod]
    public async Task SessionMemoryProjectionExcludesInternalEntriesAndChecksRevisions()
    {
        using var db = new MemoryDb(":memory:");
        db.Write("note", "before");
        db.Write("_context/private", "secret", internalWrite: true);
        using var bridge = new AgentLibraryBridge((_, _) => Task.FromResult(AgentSessionLibrary.Open(db, false)));
        var opened = new LibraryProjectionFixture.Invocation(bridge, AgentSessionLibrary.MemoryUrl);
        var Call = opened.Call;
        await opened.Start("readwrite", "notes");
        Assert.IsNull(await opened.ReadOne("notes", "_context/private"));
        await Call("put", new() { ["store"] = "notes", ["key"] = "note", ["value"] = new JsonObject { ["content"] = "after" } });
        await opened.Finish();
        Assert.AreEqual("after", db.Get("note"));
        await opened.Start("readwrite", "notes");
        await Call("put", new() { ["store"] = "notes", ["key"] = "note", ["value"] = new JsonObject { ["content"] = "stale" } });
        await Call("abort", new() { ["close"] = true });
        Assert.ThrowsExactly<InvalidOperationException>(() => db.Write("note", "stale", 1));
        Assert.AreEqual("after", db.Get("note"));
        Assert.AreEqual("secret", db.Get("_context/private"));
        Assert.IsEmpty(AgentSessionLibrary.Open(db, false).Image);
        using (var notes = SessionMemoryLibrary.OpenConfigured(db, false))
            Assert.ThrowsExactly<UnauthorizedAccessException>(() => notes.Image());
    }

    [TestMethod]
    public async Task SessionMemoryRejectsMalformedAndPrivateWritesAndAllowsFreshScopes()
    {
        using var db = new MemoryDb(":memory:");
        using var bridge = new AgentLibraryBridge((_, _) => Task.FromResult(AgentSessionLibrary.Open(db, false)));
        var opened = new LibraryProjectionFixture.Invocation(bridge, AgentSessionLibrary.MemoryUrl);
        foreach (var invalid in new JsonNode?[] { null, JsonValue.Create(1), new JsonObject(), new JsonObject { ["content"] = 2 } })
        {
            await opened.Start("readwrite", "notes");
            await Assert.ThrowsAsync<Exception>(() => opened.Call("put", new() { ["store"] = "notes", ["key"] = "note", ["value"] = invalid?.DeepClone() }));
            await opened.Call("close");
        }
        await opened.Start("readwrite", "notes");
        await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(() => opened.Call("put", new() { ["store"] = "notes", ["key"] = "_inbox/private", ["value"] = new JsonObject { ["content"] = "bad" } }));
        await opened.Call("close");
        await opened.Start("readwrite", "notes");
        await opened.Call("put", new() { ["store"] = "notes", ["key"] = "note", ["value"] = new JsonObject { ["content"] = "valid" } });
        await opened.Finish();
        Assert.AreEqual("valid", db.Get("note"));
        Assert.IsNull(db.Get("_inbox/private"));
    }

    [TestMethod]
    public async Task SessionJobsAreReadOnlyAndDamagedJobsDoNotBlockNotes()
    {
        using var db = new MemoryDb(":memory:");
        db.Write("note", "available");
        db.Write(AgentContainer.JobPrefix + "valid", "{\"status\":\"running\"}", internalWrite: true);
        db.Write(AgentContainer.JobPrefix + "damaged", "{", internalWrite: true);
        using var bridge = new AgentLibraryBridge((_, _) => Task.FromResult(AgentSessionLibrary.Open(db, false)));
        var opened = new LibraryProjectionFixture.Invocation(bridge, AgentSessionLibrary.MemoryUrl);
        await opened.Start("readonly", "jobs");
        var job = await opened.ReadOne("jobs", AgentContainer.JobPrefix + "valid");
        Assert.AreEqual("running", job.GetString("status"));
        await opened.Finish();
        await opened.Start("readwrite", "jobs");
        await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(() => opened.Call("put", new() { ["store"] = "jobs", ["key"] = AgentContainer.JobPrefix + "valid", ["value"] = new JsonObject() }));
    }

    [TestMethod]
    public async Task KnowledgeUsesCurrentPresetAndRejectsOtherPresets()
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            var root = folder.FullName;
            await using var runtime = new PluginRuntime(root, new HostPort(_ => { }), _ => { },
                (_, _, _, _, _) => throw new InvalidOperationException());
            using var db = new MemoryDb(Path.Combine(root, "session.sqlite"));
            var preset = WorkspaceIds.New();
            var assets = new AgentAssets(runtime, db, Path.Combine(root, "attachments"), () => new() { ["preset"] = preset, ["agent"] = "preset" });
            var knowledge = assets.Knowledge!;
            var url = assets.KnowledgeLibrary();
            using var bridge = new AgentLibraryBridge(assets.LibraryResource);
            var opened = new LibraryProjectionFixture.Invocation(bridge, url);
            var id = WorkspaceIds.New();
            await opened.Start("readwrite", "entries");
            await opened.Call("put", new() { ["store"] = "entries", ["key"] = id, ["value"] = new JsonObject { ["title"] = "Fixture", ["category"] = "Test", ["body"] = "Sample" } });
            await opened.Finish();
            await opened.Start("readonly", "entries");
            Assert.AreEqual("Sample", (await opened.ReadOne("entries", id)).GetString("body"));
            await opened.Finish();
            await opened.Start("readwrite", "entries");
            await opened.Call("put", new() { ["store"] = "entries", ["key"] = id, ["value"] = new JsonObject { ["title"] = "Fixture", ["category"] = "Test", ["body"] = "Updated" } });
            await opened.Finish();
            Assert.AreEqual("Updated", knowledge.Records(default).Single().Record.GetString("body"));
            await opened.Start("readwrite", "entries");
            await Assert.ThrowsExactlyAsync<ArgumentException>(() => opened.Call("put", new() { ["store"] = "entries", ["key"] = id, ["value"] = new JsonObject { ["title"] = "", ["category"] = "Test", ["body"] = "invalid" } }));
            Assert.AreEqual("Updated", knowledge.Records(default).Single().Record.GetString("body"));
            await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(() => assets.LibraryResource(PresetKnowledge.Prefix + WorkspaceIds.New(), default));
        }
        finally { folder.Delete(true); }
    }

    [TestMethod]
    public async Task AuthorizedFileUsesDirectReadonlySqliteConnection()
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            var path = Path.Combine(folder.FullName, "knowledge.library");
            File.WriteAllBytes(path, LibraryDb.Document("notes", new() { ["value"] = "before" }));
            var allowed = true;
            using var bridge = new AgentLibraryBridge((_, _) => Task.FromResult(new AgentLibraryBridge.Resource([],
                _ => { if (!allowed) throw new UnauthorizedAccessException(); }, path)));
            var opened = new LibraryProjectionFixture.Invocation(bridge, "fixture");
            await opened.Start("readonly", "notes");
            Assert.AreEqual("before", (await opened.ReadOne("notes", "root")).GetString("value"));
            await opened.Finish();
            await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(() => opened.Open("readwrite"));
            allowed = false;
            await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(() => opened.Open("readonly"));
        }
        finally { folder.Delete(true); }
    }

    [TestMethod]
    public async Task DraftLibraryHonorsClosedHandlesAndPersistsTransaction()
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            var root = folder.FullName;
            await using var runtime = new PluginRuntime(root, new HostPort(_ => { }), _ => { },
                (_, _, _, _, _) => throw new InvalidOperationException());
            runtime.Load();
            var preset = WorkspaceIds.New();
            using var db = new MemoryDb(Path.Combine(root, "drafts.sqlite"));
            var assets = new AgentAssets(runtime, db, Path.Combine(root, "attachments"), () => new() { ["preset"] = preset, ["agent"] = "preset" });
            using var draft = assets.BindProject(Path.Combine(root, WorkspaceIds.New()), WorkspaceIds.New(), preset, "Fixture");
            var container = await draft.Execute("getContainer", new(), default);
            var file = await draft.Execute("getFile", new() { ["container"] = container!.DeepClone(), ["path"] = "notes.library", ["create"] = true }, default);
            var opened = JsonValues.GetText(await draft.Execute("open", new() { ["file"] = file }, default));
            using var bridge = new AgentLibraryBridge(assets.LibraryResource);
            var scope = new LibraryProjectionFixture.Invocation(bridge, opened);
            await scope.Start("readwrite");
            await scope.Call("schemaEdit", LibraryProjectionFixture.Initialize("notes"));
            await scope.Call("put", new() { ["store"] = "notes", ["key"] = "root", ["value"] = new JsonObject { ["value"] = "saved" } });
            await scope.Finish();
            await scope.Start("readonly", "notes");
            Assert.AreEqual("saved", (await scope.ReadOne("notes", "root")).GetString("value"));
            await scope.Finish();
            await draft.Execute("close", new() { ["url"] = opened }, default);
            await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(() => scope.Open("readonly"));
        }
        finally { folder.Delete(true); }
    }

    [TestMethod]
    public async Task RevocationAbortsTransactionAndClosePreventsFurtherAccess()
    {
        var image = LibraryDb.Document("notes", new() { ["value"] = "before" });
        var allowed = true;
        using var bridge = new AgentLibraryBridge((_, _) => Task.FromResult(LibraryProjectionFixture.Open(() => image, next => image = next,
            _ => { if (!allowed) throw new UnauthorizedAccessException(); })));
        var opened = new LibraryProjectionFixture.Invocation(bridge, "fixture");
        await opened.Start("readwrite", "notes");
        await opened.Call("put", new() { ["store"] = "notes", ["key"] = "root", ["value"] = new JsonObject { ["value"] = "after" } });
        allowed = false;
        await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(opened.Finish);
        Assert.AreEqual("before", LibraryDb.ReadDocument("notes", image).GetString("value"));
        allowed = true;
        await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(() => opened.Begin("notes"));
    }

    [TestMethod]
    public async Task OwnedAssetUsesAtomicVersionAndRejectsOtherSession()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            await using var runtime = new PluginRuntime(root.FullName, new HostPort(_ => { }), _ => { },
                (_, _, _, _, _) => throw new InvalidOperationException());
            using var db = new MemoryDb(Path.Combine(root.FullName, "session.sqlite"));
            using var otherDb = new MemoryDb(Path.Combine(root.FullName, "other.sqlite"));
            var folder = Path.Combine(root.FullName, "attachments");
            var storage = new AgentAssetStorage(runtime, db, folder);
            var original = LibraryDb.Document("notes", new() { ["value"] = "before" });
            var source = new PluginRuntime.AssetContent("application/vnd.sqlite3", original.Length, token => PluginRuntime.ReadBytes(original, token));
            var created = await storage.Create(new() { ["name"] = "fixture.library" }, source, default);
            var url = created.GetString("url");
            var assets = new AgentAssets(runtime, db, folder, () => new());
            var other = new AgentAssets(runtime, otherDb, folder, () => new());
            await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(() => other.LibraryResource(url, default));
            using var bridge = new AgentLibraryBridge(assets.LibraryResource);
            var opened = new LibraryProjectionFixture.Invocation(bridge, url);
            await opened.Start("readwrite", "notes");
            await opened.Call("put", new() { ["store"] = "notes", ["key"] = "root", ["value"] = new JsonObject { ["value"] = "updated" } });
            await opened.Finish();
            var saved = await LibraryDb.ReadBytes(assets.Open(url, new()), MessageAttachments.MaxAssetBytes, default);
            Assert.AreEqual("updated", LibraryDb.ReadDocument("notes", saved).GetString("value"));
            await opened.Start("readwrite", "notes");
            await opened.Call("put", new() { ["store"] = "notes", ["key"] = "root", ["value"] = new JsonObject { ["value"] = "stale" } });
            using var replacement = new MemoryStream(original);
            await storage.Import(url, replacement, default);
            await Assert.ThrowsExactlyAsync<IOException>(opened.Finish);
            var after = await LibraryDb.ReadBytes(assets.Open(url, new()), MessageAttachments.MaxAssetBytes, default);
            Assert.AreEqual("before", LibraryDb.ReadDocument("notes", after).GetString("value"));
        }
        finally { root.Delete(true); }
    }

    [TestMethod]
    public async Task FileBackedLibraryDropsUnpublishedVersionsAfterAbortRevocationAndDisposal()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            await using var runtime = new PluginRuntime(root.FullName, new HostPort(_ => { }), _ => { },
                (_, _, _, _, _) => throw new InvalidOperationException());
            using var db = new MemoryDb(Path.Combine(root.FullName, "session.sqlite"));
            var folder = Path.Combine(root.FullName, "attachments");
            var storage = new AgentAssetStorage(runtime, db, folder);
            var original = LibraryDb.Document("notes", new() { ["value"] = "shared" });
            var created = await storage.Create(new() { ["name"] = "fixture.library" },
                new("application/vnd.sqlite3", original.Length, token => PluginRuntime.ReadBytes(original, token)), default);
            var url = created.GetString("url");
            var allowed = true;
            var resource = storage.Library(url, () =>
            {
                if (!allowed) throw new UnauthorizedAccessException("Access revoked.");
            });
            var path = resource.File!.Path;
            Assert.IsEmpty(resource.Image);
            string[] Files() => Directory.GetFiles(folder, AgentAssetStorage.FilePrefix + "*");
            using (var bridge = new AgentLibraryBridge((_, _) => Task.FromResult(resource)))
            {
                var opened = new LibraryProjectionFixture.Invocation(bridge, url);
                await opened.Start("readonly", "notes");
                await opened.Finish();
                CollectionAssert.AreEqual(new[] { path }, Files());
                foreach (var action in new[] { "abort", "revoke", "dispose" })
                {
                    await opened.Start("readwrite", "notes");
                    await opened.Call("put", new() { ["store"] = "notes", ["key"] = "root", ["value"] = new JsonObject { ["value"] = action } });
                    if (action == "dispose") break;
                    if (action == "abort") await opened.Call("abort");
                    else
                    {
                        allowed = false;
                        await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(() => opened.Call("commit"));
                        allowed = true;
                    }
                    await opened.Call("close");
                    CollectionAssert.AreEqual(new[] { path }, Files());
                }
            }
            CollectionAssert.AreEqual(new[] { path }, Files());
            CollectionAssert.AreEqual(original, await File.ReadAllBytesAsync(path));
        }
        finally { root.Delete(true); }
    }

    [TestMethod]
    public async Task CommitsAtomicallyAndRejectsStaleOrUnauthorizedWrites()
    {
        byte[] current = LibraryDb.Document("notes", new() { ["value"] = "before" });
        var commits = 0;
        Task<AgentLibraryBridge.Resource> Resolve(string url, CancellationToken _) => Task.FromResult(
            LibraryProjectionFixture.Open(() => current, url == "readonly" ? null : next => { current = next; commits++; }));
        using var bridge = new AgentLibraryBridge(Resolve);
        var opened = new LibraryProjectionFixture.Invocation(bridge, "asset");
        await opened.Start("readwrite", "notes");
        await opened.Call("put", new() { ["store"] = "notes", ["key"] = "root", ["value"] = new JsonObject { ["value"] = "after" } });
        await opened.Finish();
        Assert.AreEqual(1, commits);
        Assert.AreEqual("after", LibraryDb.ReadDocument("notes", current).GetString("value"));
        await opened.Start("readwrite", "notes");
        await opened.Call("put", new() { ["store"] = "notes", ["key"] = "root", ["value"] = new JsonObject { ["value"] = "stale" } });
        current = LibraryDb.Document("notes", new() { ["value"] = "external" });
        await Assert.ThrowsExactlyAsync<IOException>(opened.Finish);
        Assert.AreEqual("external", LibraryDb.ReadDocument("notes", current).GetString("value"));
        await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(() => opened.Begin("notes"));
        var read = new LibraryProjectionFixture.Invocation(bridge, "readonly");
        await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(() => read.Open("readwrite"));
        await read.Start("readonly", "notes");
        Assert.AreEqual("external", (await read.ReadOne("notes", "root")).GetString("value"));
        await read.Finish();
    }
}
