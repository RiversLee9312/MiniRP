using System.Text.Json.Nodes;

namespace MiniRP.Core.Tests;

[TestClass]
public sealed class AgentLibraryBridgeTests
{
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
            var args = new JsonObject { ["url"] = "minirp://assets/owner/test", ["mode"] = "readwrite", ["stores"] = new JsonArray("notes") };
            await Assert.ThrowsExactlyAsync<ArgumentException>(() => bridge.Call("open", new(), default));
            await bridge.Call("open", args, default);
            await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => bridge.Call("open", args, default));
            await bridge.Call("begin", args, default);
            await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => bridge.Call("begin", args, default));
            await bridge.Call("begin", args, default);
            await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => bridge.Call("close", args, default));
            await bridge.Call("close", args, default);
            Assert.HasCount(1, root.GetFiles());
            using var created = LibraryProjectionFixture.Open(() => [], _ => { }).Open();
            Assert.IsEmpty(created.Schema().GetObject("stores"));
        }
        finally { root.Delete(true); }
    }

    [TestMethod]
    public void DamagedSessionReleasesSnapshotAndPrivateKeysAbortTheEntireWrite()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            using var owner = new MemoryDb(Path.Combine(root.FullName, "session.sqlite"));
            var changes = new Dictionary<string, AgentSessionLibrary.NoteChange>
            {
                ["valid"] = new(null, 0, "first"),
                ["_inbox/private"] = new(null, 0, "forbidden")
            };
            Assert.ThrowsExactly<UnauthorizedAccessException>(() => owner.ApplyAgentNotes(changes));
            Assert.IsNull(owner.Get("valid"));
            owner.Execute("ALTER TABLE entries RENAME TO damaged");
            using var view = new AgentSessionLibrary(owner, false, false);
            Assert.ThrowsExactly<InvalidOperationException>(() => view.Begin(false, false));
            owner.Execute("ALTER TABLE damaged RENAME TO entries");
            owner.Write("visible", "restored");
            view.Begin(false, false);
            Assert.AreEqual("restored", view.Read("notes", "visible").GetString("content"));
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
        using var memory = new AgentSessionLibrary(owner, false, false);
        using var history = new AgentSessionLibrary(owner, true, false);
        using var checkpoint = new AgentSessionLibrary(owner, false, true);
        Assert.ThrowsExactly<UnauthorizedAccessException>(() => history.Begin(true, false));
        Assert.ThrowsExactly<UnauthorizedAccessException>(() => checkpoint.Begin(true, false));
        Assert.ThrowsExactly<UnauthorizedAccessException>(() => memory.Begin(false, true));
        var resource = AgentSessionLibrary.Open(owner, false);
        foreach (var method in new[] { "begin", "createStore", "deleteStore", "createIndex", "deleteIndex", "clear" })
            Assert.ThrowsExactly<UnauthorizedAccessException>(() => resource.Validate!(method, new() { ["mode"] = "versionchange" }));
        memory.Begin(true, false);
        foreach (var key in new JsonNode[] { new JsonArray(), 1, "existing\0hidden" })
            Assert.IsNull(memory.Read("notes", key));
        var jobs = new List<string>();
        memory.PrepareScan("jobs", true, jobs.Add, (_, value) => Assert.IsNotNull(value), default);
        CollectionAssert.AreEqual(new[] { AgentContainer.JobPrefix + "good" }, jobs);
        foreach (var store in new[] { "jobs", "notes", "_context" })
            Assert.ThrowsExactly<UnauthorizedAccessException>(() => history.PrepareScan(store, false, jobs.Add, (_, _) => { }, default));
        Assert.ThrowsExactly<UnauthorizedAccessException>(() => memory.PrepareScan("messages", false, jobs.Add, (_, _) => { }, default));
        var value = new JsonObject { ["content"] = "original" };
        Assert.ThrowsExactly<InvalidOperationException>(() => memory.Track("notes", "existing", value, true, false));
        memory.Track("notes", "new", value, true, false);
        memory.Track("notes", "existing", value, false, false);
        memory.Commit();
        Assert.AreEqual("original", owner.Get("new"));
        Assert.AreEqual("1", owner.Query("SELECT revision FROM entries WHERE key=?", "existing").Single()["revision"]);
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
            db.Begin(["notes"], "readwrite");
            var before = GC.GetAllocatedBytesForCurrentThread();
            Assert.AreEqual("first", db.Get("notes", "replace").GetString("content"));
            Assert.IsNull(db.Get("notes", "_context/execution/hidden"));
            owner.Write("keep", "from peer", 1);
            Assert.AreEqual("untouched", db.Get("notes", "keep").GetString("content"));
            db.Put("notes", "replace", new JsonObject { ["content"] = "updated" });
            db.Commit();
            Assert.IsLessThan(1024L * 1024, GC.GetAllocatedBytesForCurrentThread() - before);
            Assert.AreEqual("updated", owner.Get("replace"));
            Assert.AreEqual("from peer", owner.Get("keep"));
            db.Begin(["notes"], "readwrite");
            db.Delete("notes", "keep");
            db.Put("notes", "replace", new JsonObject { ["content"] = "stale" });
            owner.Write("replace", "peer wins", 2);
            Assert.ThrowsExactly<IOException>(db.Commit);
            Assert.AreEqual("peer wins", owner.Get("replace"));
            Assert.AreEqual("from peer", owner.Get("keep"));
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
        var hits = StorageSession.RipgrepLibrary(db, new() { ["pattern"] = "hello" }, false, null, view.Validate, default);
        Assert.AreEqual(1, hits.GetInt32("total"));
        args["dryRun"] = true;
        StorageSession.RipgrepLibrary(db, args, true, null, view.Validate, default);
        Assert.AreEqual("hello", owner.Get("a"));
        args["dryRun"] = false;
        using var branch = AgentSessionLibrary.Open(owner, false, true).Connect!();
        Assert.ThrowsExactly<UnauthorizedAccessException>(() =>
            StorageSession.RipgrepLibrary(branch, args, true, null, view.Validate, default));
        StorageSession.RipgrepLibrary(db, args, true, null, view.Validate, default);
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
        Task<JsonNode?> Open() => bridge.Call("open", new() { ["url"] = url }, default);
        await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(Open);
        Assert.AreEqual("Repairable", (await Open()).GetString("diagnostic"));
        await bridge.Call("close", new() { ["url"] = url }, default);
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
        await bridge.Call("open", new() { ["url"] = AgentSessionLibrary.HistoryUrl }, default);
        await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(() => bridge.Call("begin", new() { ["url"] = AgentSessionLibrary.HistoryUrl, ["stores"] = new JsonArray("messages"), ["mode"] = "readwrite" }, default));
        await bridge.Call("begin", new() { ["url"] = AgentSessionLibrary.HistoryUrl, ["stores"] = new JsonArray("messages"), ["mode"] = "readonly" }, default);
        var rows = (await bridge.Call("scan", new() { ["url"] = AgentSessionLibrary.HistoryUrl, ["store"] = "messages", ["options"] = new JsonObject() }, default))!.AsArray();
        Assert.HasCount(1, rows);
        Assert.AreEqual("visible", rows[0]!.GetObject("value").GetString("content"));
    }

    [TestMethod]
    public async Task SessionMemoryProjectionExcludesInternalEntriesAndChecksRevisions()
    {
        using var db = new MemoryDb(":memory:");
        db.Write("note", "before");
        db.Write("_context/private", "secret", internalWrite: true);
        using var bridge = new AgentLibraryBridge((_, _) => Task.FromResult(AgentSessionLibrary.Open(db, false)));
        Task<JsonNode?> Call(string method, JsonObject? args = null)
        {
            args ??= new(); args["url"] = AgentSessionLibrary.MemoryUrl; return bridge.Call(method, args, default);
        }
        await Call("open");
        await Call("begin", new() { ["stores"] = new JsonArray("notes"), ["mode"] = "readwrite" });
        Assert.IsNull(await Call("get", new() { ["store"] = "notes", ["key"] = "_context/private" }));
        await Call("put", new() { ["store"] = "notes", ["key"] = "note", ["value"] = new JsonObject { ["content"] = "after" } });
        await Call("commit");
        Assert.AreEqual("after", db.Get("note"));
        await Call("begin", new() { ["stores"] = new JsonArray("notes"), ["mode"] = "readwrite" });
        await Call("put", new() { ["store"] = "notes", ["key"] = "note", ["value"] = new JsonObject { ["content"] = "stale" } });
        db.Write("note", "external", 2);
        await Assert.ThrowsExactlyAsync<IOException>(() => Call("commit"));
        Assert.AreEqual("external", db.Get("note"));
        Assert.AreEqual("secret", db.Get("_context/private"));
    }

    [TestMethod]
    public async Task SessionMemoryRejectsMalformedAndPrivateWritesWithoutClosingConnection()
    {
        using var db = new MemoryDb(":memory:");
        using var bridge = new AgentLibraryBridge((_, _) => Task.FromResult(AgentSessionLibrary.Open(db, false)));
        Task<JsonNode?> Call(string method, JsonObject? args = null)
        {
            args ??= new(); args["url"] = AgentSessionLibrary.MemoryUrl; return bridge.Call(method, args, default);
        }
        await Call("open");
        foreach (var invalid in new JsonNode?[] { null, JsonValue.Create(1), new JsonObject(), new JsonObject { ["content"] = 2 } })
        {
            await Call("begin", new() { ["stores"] = new JsonArray("notes"), ["mode"] = "readwrite" });
            await Assert.ThrowsAsync<Exception>(() => Call("put", new() { ["store"] = "notes", ["key"] = "note", ["value"] = invalid?.DeepClone() }));
        }
        await Call("begin", new() { ["stores"] = new JsonArray("notes"), ["mode"] = "readwrite" });
        await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(() => Call("put", new() { ["store"] = "notes", ["key"] = "_inbox/private", ["value"] = new JsonObject { ["content"] = "bad" } }));
        await Call("begin", new() { ["stores"] = new JsonArray("notes"), ["mode"] = "readwrite" });
        await Call("put", new() { ["store"] = "notes", ["key"] = "note", ["value"] = new JsonObject { ["content"] = "valid" } });
        await Call("commit");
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
        var url = AgentSessionLibrary.MemoryUrl;
        await bridge.Call("open", new() { ["url"] = url }, default);
        await bridge.Call("begin", new() { ["url"] = url, ["stores"] = new JsonArray("jobs"), ["mode"] = "readonly" }, default);
        var job = await bridge.Call("get", new() { ["url"] = url, ["store"] = "jobs", ["key"] = AgentContainer.JobPrefix + "valid" }, default);
        Assert.AreEqual("running", job.GetString("status"));
        await bridge.Call("commit", new() { ["url"] = url }, default);
        await bridge.Call("begin", new() { ["url"] = url, ["stores"] = new JsonArray("jobs"), ["mode"] = "readwrite" }, default);
        await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(() => bridge.Call("put", new() { ["url"] = url, ["store"] = "jobs", ["key"] = AgentContainer.JobPrefix + "valid", ["value"] = new JsonObject() }, default));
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
            var entry = knowledge.Write(new() { ["title"] = "Fixture", ["category"] = "Test", ["body"] = "Sample" });
            var url = assets.KnowledgeLibrary();
            using var bridge = new AgentLibraryBridge(assets.LibraryResource);
            Task<JsonNode?> Call(string method, JsonObject? args = null)
            {
                args ??= new(); args["url"] = url;
                return bridge.Call(method, args, default);
            }
            await Call("open");
            await Call("begin", new() { ["stores"] = new JsonArray("entries"), ["mode"] = "readonly" });
            var id = entry.GetString("asset_url")[(url.Length + 1)..];
            Assert.AreEqual("Sample", (await Call("get", new() { ["store"] = "entries", ["key"] = id })).GetString("body"));
            await Call("commit");
            await Call("begin", new() { ["stores"] = new JsonArray("entries"), ["mode"] = "readwrite" });
            await Call("put", new() { ["store"] = "entries", ["key"] = id, ["value"] = new JsonObject { ["title"] = "Fixture", ["category"] = "Test", ["body"] = "Updated" } });
            await Call("commit");
            Assert.AreEqual("Updated", knowledge.Read(new() { ["asset_url"] = entry.GetString("asset_url") }).GetString("text"));
            await Call("begin", new() { ["stores"] = new JsonArray("entries"), ["mode"] = "readwrite" });
            await Assert.ThrowsExactlyAsync<ArgumentException>(() => Call("put", new() { ["store"] = "entries", ["key"] = id, ["value"] = new JsonObject { ["title"] = "", ["category"] = "Test", ["body"] = "invalid" } }));
            Assert.AreEqual("Updated", knowledge.Read(new() { ["asset_url"] = entry.GetString("asset_url") }).GetString("text"));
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
            Task<JsonNode?> Call(string method, JsonObject? args = null)
            {
                args ??= new(); args["url"] = "fixture";
                return bridge.Call(method, args, default);
            }
            await Call("open");
            await Call("begin", new() { ["stores"] = new JsonArray("notes"), ["mode"] = "readonly" });
            Assert.AreEqual("before", (await Call("get", new() { ["store"] = "notes", ["key"] = "root" })).GetString("value"));
            await Call("commit");
            await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(() => Call("begin", new() { ["stores"] = new JsonArray("notes"), ["mode"] = "readwrite" }));
            allowed = false;
            await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(() => Call("begin", new() { ["stores"] = new JsonArray("notes"), ["mode"] = "readonly" }));
            await Call("close");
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
            var assets = new AgentAssets(runtime, db, Path.Combine(root, "attachments"), () => new() { ["preset"] = preset, ["agent"] = "plugin" });
            using var draft = assets.BindProject(Path.Combine(root, WorkspaceIds.New()), WorkspaceIds.New(), preset, "Fixture");
            var container = await draft.Execute("getContainer", new(), default);
            var file = await draft.Execute("getFile", new() { ["container"] = container!.DeepClone(), ["path"] = "notes.library", ["create"] = true }, default);
            var opened = JsonValues.GetText(await draft.Execute("open", new() { ["file"] = file }, default));
            using var bridge = new AgentLibraryBridge(assets.LibraryResource);
            Task<JsonNode?> Call(string method, JsonObject? args = null)
            {
                args ??= new(); args["url"] = opened;
                return bridge.Call(method, args, default);
            }
            await Call("open");
            await Call("begin", new() { ["stores"] = new JsonArray(), ["mode"] = "versionchange", ["version"] = 1 });
            await Call("createStore", new() { ["store"] = "notes", ["options"] = new JsonObject() });
            await Call("put", new() { ["store"] = "notes", ["key"] = "root", ["value"] = new JsonObject { ["value"] = "saved" } });
            await Call("commit");
            await Call("begin", new() { ["stores"] = new JsonArray("notes"), ["mode"] = "readonly" });
            Assert.AreEqual("saved", (await Call("get", new() { ["store"] = "notes", ["key"] = "root" })).GetString("value"));
            await Call("commit");
            await draft.Execute("close", new() { ["url"] = opened }, default);
            await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(() => Call("begin", new() { ["stores"] = new JsonArray("notes"), ["mode"] = "readonly" }));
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
        Task<JsonNode?> Call(string method, JsonObject? args = null)
        {
            args ??= new(); args["url"] = "fixture";
            return bridge.Call(method, args, default);
        }
        await Call("open");
        await Call("begin", new() { ["stores"] = new JsonArray("notes"), ["mode"] = "readwrite" });
        await Call("put", new() { ["store"] = "notes", ["key"] = "root", ["value"] = new JsonObject { ["value"] = "after" } });
        allowed = false;
        await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(() => Call("commit"));
        Assert.AreEqual("before", LibraryDb.ReadDocument("notes", image).GetString("value"));
        await Call("close");
        allowed = true;
        await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(() => Call("begin", new() { ["stores"] = new JsonArray("notes"), ["mode"] = "readonly" }));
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
            Task<JsonNode?> Call(string method, JsonObject? args = null)
            {
                args ??= new(); args["url"] = url;
                return bridge.Call(method, args, default);
            }
            await Call("open");
            await Call("begin", new() { ["stores"] = new JsonArray("notes"), ["mode"] = "readwrite" });
            await Call("put", new() { ["store"] = "notes", ["key"] = "root", ["value"] = new JsonObject { ["value"] = "updated" } });
            await Call("commit");
            var saved = await LibraryDb.ReadBytes(assets.Open(url, new()), MessageAttachments.MaxAssetBytes, default);
            Assert.AreEqual("updated", LibraryDb.ReadDocument("notes", saved).GetString("value"));
            await Call("begin", new() { ["stores"] = new JsonArray("notes"), ["mode"] = "readwrite" });
            await Call("put", new() { ["store"] = "notes", ["key"] = "root", ["value"] = new JsonObject { ["value"] = "stale" } });
            using var replacement = new MemoryStream(original);
            await storage.Import(url, replacement, default);
            await Assert.ThrowsExactlyAsync<IOException>(() => Call("commit"));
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
                Task<JsonNode?> Call(string method, JsonObject? args = null)
                {
                    args ??= new();
                    args["url"] = url;
                    return bridge.Call(method, args, default);
                }
                await Call("open");
                await Call("begin", new() { ["stores"] = new JsonArray("notes"), ["mode"] = "readonly" });
                await Call("commit");
                CollectionAssert.AreEqual(new[] { path }, Files());
                foreach (var action in new[] { "abort", "revoke", "dispose" })
                {
                    await Call("begin", new() { ["stores"] = new JsonArray("notes"), ["mode"] = "readwrite" });
                    await Call("put", new() { ["store"] = "notes", ["key"] = "root", ["value"] = new JsonObject { ["value"] = action } });
                    if (action == "dispose") break;
                    if (action == "abort") await Call("abort");
                    else
                    {
                        allowed = false;
                        await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(() => Call("commit"));
                        allowed = true;
                    }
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
        Task<JsonNode?> Call(string op, string url, JsonObject? extra = null)
        {
            var args = extra ?? new JsonObject(); args["url"] = url;
            return bridge.Call(op, args, default);
        }
        await Call("open", "asset");
        await Call("begin", "asset", new() { ["stores"] = new JsonArray("notes"), ["mode"] = "readwrite" });
        await Call("put", "asset", new() { ["store"] = "notes", ["key"] = "root", ["value"] = new JsonObject { ["value"] = "after" } });
        await Call("commit", "asset");
        Assert.AreEqual(1, commits);
        Assert.AreEqual("after", LibraryDb.ReadDocument("notes", current).GetString("value"));
        await Call("begin", "asset", new() { ["stores"] = new JsonArray("notes"), ["mode"] = "readwrite" });
        await Call("put", "asset", new() { ["store"] = "notes", ["key"] = "root", ["value"] = new JsonObject { ["value"] = "stale" } });
        current = LibraryDb.Document("notes", new() { ["value"] = "external" });
        await Assert.ThrowsExactlyAsync<IOException>(() => Call("commit", "asset"));
        Assert.AreEqual("external", LibraryDb.ReadDocument("notes", current).GetString("value"));
        await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(() => Call("begin", "asset", new() { ["stores"] = new JsonArray("notes"), ["mode"] = "readonly" }));
        await Call("open", "readonly");
        await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(() => Call("begin", "readonly", new() { ["stores"] = new JsonArray("notes"), ["mode"] = "readwrite" }));
        await Call("begin", "readonly", new() { ["stores"] = new JsonArray("notes"), ["mode"] = "readonly" });
        Assert.AreEqual("external", (await Call("get", "readonly", new() { ["store"] = "notes", ["key"] = "root" })).GetString("value"));
        await Call("commit", "readonly");
    }
}
