using System.Text.Json.Nodes;
using MiniRP.Desktop;
using static MiniRP.Core.Tests.ExtensionTestFixtures;

namespace MiniRP.Core.Tests;

[TestClass]
public sealed class LibraryCursorTests
{
    [TestMethod]
    public void IndexSchemaChangesRollBackAndRebuildWithoutStaleTerms()
    {
        using var db = new LibraryDb(":memory:", true);
        db.Begin([], "versionchange", 1);
        db.CreateStore("events", new());
        Assert.ThrowsExactly<ArgumentException>(() => db.CreateIndex("events", "", new() { ["keyPath"] = "tag" }));
        foreach (var dimensions in new[] { -1, 0, 65537 })
            Assert.ThrowsExactly<ArgumentException>(() => db.CreateIndex("events", "embedding",
                new() { ["keyPath"] = "vector", ["dimensions"] = dimensions }));
        db.CreateIndex("events", "embedding", new() { ["keyPath"] = "vector", ["dimensions"] = 2 });
        db.CreateIndex("events", "label", new() { ["keyPath"] = "tag" });
        db.Commit();
        db.Begin(["events"], "readwrite");
        foreach (var id in new[] { 2, 1, 3 })
            db.Put("events", id, new JsonObject { ["tag"] = "old", ["replacement"] = id, ["vector"] = new JsonArray(1, id) });
        Assert.ThrowsExactly<ArgumentException>(() => db.Nearest("events", "embedding", new JsonArray(1, "bad"), 1, default));
        db.Commit();
        db.Begin([], "versionchange", 2);
        db.DeleteIndex("events", "label");
        db.Abort();
        db.Begin(["events"], "readonly");
        Assert.AreEqual(3, db.Scan("events", new() { ["index"] = "label", ["only"] = "old" }).Count);
        db.Commit();
        db.Begin([], "versionchange", 2);
        db.DeleteIndex("events", "label");
        db.CreateIndex("events", "label", new() { ["keyPath"] = "replacement" });
        db.Commit();
        db.Begin(["events"], "readonly");
        var page = db.Scan("events", new() { ["index"] = "label", ["offset"] = 1 });
        CollectionAssert.AreEqual(new[] { 2, 3 }, page.Select(row => row.GetInt32("key")).ToArray());
        db.Commit();
    }

    [TestMethod]
    [DataRow(1521, false)]
    [DataRow(1522, true)]
    [DataRow(1523, true)]
    [DataRow(1524, false)]
    public void MultiEntrySeeksMatchAnOrderedModelAcrossRandomEdits(int seed, bool reverse)
    {
        var random = new Random(seed);
        using var db = new LibraryDb(":memory:", true);
        db.Begin([], "versionchange", 1);
        db.CreateStore("events", new());
        db.CreateIndex("events", "tags", new() { ["keyPath"] = "tags", ["multiEntry"] = true });
        db.Commit();
        db.Begin(["events"], "readwrite");
        var records = new Dictionary<int, int[]>();
        void Write(int id)
        {
            var first = random.Next(-4, 5);
            int[] tags = [first, random.Next(-4, 5), first];
            db.Put("events", id, new JsonObject { ["tags"] = new JsonArray(tags.Select(x => (JsonNode?)x).ToArray()) });
            records[id] = tags.Distinct().ToArray();
        }

        foreach (var id in Enumerable.Range(-200, 400).OrderBy(_ => random.Next())) Write(id);
        var options = new JsonObject { ["index"] = "tags", ["direction"] = reverse ? "prev" : "next",
            ["lower"] = -3, ["lowerOpen"] = true, ["upper"] = 3 };
        (int Term, int Id)? last = null;
        var seen = 0;
        for (var page = 0; page < 500; page++)
        {
            var limit = random.Next(1, 19);
            options["limit"] = limit;
            var model = records.SelectMany(record => record.Value.Select(tag => (Term: tag, Id: record.Key)))
                .Where(row => row.Term is > -3 and <= 3 && (last is null ||
                    (reverse ? row.CompareTo(last.Value) < 0 : row.CompareTo(last.Value) > 0)));
            var expected = (reverse ? model.OrderDescending() : model.Order()).Take(limit).ToArray();
            var actual = db.Scan("events", options).Select(row =>
                (Term: row.GetInt32("key"), Id: row.GetInt32("primaryKey"))).ToArray();
            CollectionAssert.AreEqual(expected, actual, $"Seed {seed}, page {page}");
            if (actual.Length == 0)
            {
                Assert.IsGreaterThan(128, seen);
                db.Abort();
                return;
            }
            seen += actual.Length;
            last = actual[^1];
            options["afterKey"] = last.Value.Term;
            options["afterPrimaryKey"] = last.Value.Id;
            db.Delete("events", last.Value.Id);
            records.Remove(last.Value.Id);
            Write(random.Next(-260, 260));
        }
        Assert.Fail("Cursor did not terminate.");
    }

    [TestMethod]
    public void CancellationInterruptsSqlBeforeItsFirstRowAndLeavesTheConnectionReusable()
    {
        using var db = new MemoryDb(":memory:");
        using var cancellation = new CancellationTokenSource();
        db.Execute("BEGIN");
        cancellation.CancelAfter(TimeSpan.FromMilliseconds(25));
        var error = Assert.ThrowsExactly<OperationCanceledException>(() =>
            db.Query(cancellation.Token, """
                WITH RECURSIVE series(n) AS (VALUES(0) UNION ALL SELECT n+1 FROM series WHERE n<10000000)
                SELECT sum(n) FROM series
                """));
        Assert.AreEqual(cancellation.Token, error.CancellationToken);
        Assert.AreEqual("42", db.Query("SELECT 42 AS answer").Single()["answer"]);
        db.Execute("COMMIT");

        using var scan = new CancellationTokenSource();
        Assert.ThrowsExactly<OperationCanceledException>(() => db.ScanBinary(
            "SELECT 'a', X'01' UNION ALL SELECT 'b', X'02'", (_, _, _) => scan.Cancel(), scan.Token));
        db.Write("note", "after cancellation");
        Assert.AreEqual("after cancellation", db.Get("note"));
    }

    [TestMethod]
    public void SeekRejectsInvalidBoundsAndSupportsCancellationBeforeSql()
    {
        using var db = new LibraryDb(":memory:", true);
        db.Begin([], "versionchange", 1);
        db.CreateStore("events", new());
        db.CreateIndex("events", "type", new() { ["keyPath"] = "type" });
        db.Put("events", 1, new JsonObject { ["type"] = 4 });
        db.Commit();
        db.Begin(["events"], "readonly");
        foreach (var options in new JsonObject[]
        {
            new() { ["only"] = null },
            new() { ["direction"] = "random" },
            new() { ["afterKey"] = 1 },
            new() { ["afterKey"] = 1, ["afterPrimaryKey"] = 2 },
            new() { ["index"] = "type", ["only"] = 4, ["afterKey"] = 3, ["afterPrimaryKey"] = 1 }
        })
            Assert.ThrowsExactly<ArgumentException>(() => db.Scan("events", options));
        var cancelled = new CancellationToken(true);
        Assert.ThrowsExactly<OperationCanceledException>(() => db.Scan("events", new(), count: true, ct: cancelled));
        Assert.ThrowsExactly<OperationCanceledException>(() => db.Scan("events", new() { ["only"] = 55 }, ct: cancelled));
        Assert.AreEqual(1, db.Scan("events", new()).Count);
        db.Commit();
    }

    [TestMethod]
    public async Task TransactionCommitsAfterHandlerFailureAndRejectsExplicitAbort()
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            using var cert = Certificate();
            var package = Pack(folder.FullName, "lifetime", cert, """
                {"id":"lifetime","name":"Lifetime","packageName":"example.lifetime","apiVersion":2,"entry":"index.js",
                 "actions":{"handlers":{"test":"test"}}}
                """, """
                globalThis.handlers = { async test(event, {Storage, ContainerFS: fs, Library}) {
                    const root = await Storage.getContainer("plugin");
                    const file = await fs.getFile(root, "lifetime.library", {create:true});
                    const url = await fs.open(file, ["read", "write"]);
                    try {
                        if (event.write) {
                            await using edit = await Library.transform(url);
                            if (edit.version === 0) await (await edit.upgrade(1)).createStore("records");
                            await edit.put("records", "persisted", "key");
                            await edit.finish();
                            throw new Error("Fixture handler failure");
                        }
                        await using read = await Library.read(url);
                        const store = read.store("records");
                        const value = await store.get("key");
                        await fs.stat(file);
                        if (await store.get("key") !== value) throw new Error("Read scope changed while awaiting a host action.");
                        await read.finish();
                        let inactive = false;
                        try { await store.get("key"); } catch { inactive = true; }
                        let keysInactive = false;
                        try { await store.getAllKeys(); } catch { keysInactive = true; }
                        if (!inactive || !keysInactive || Library.openDB !== undefined) throw new Error("The obsolete Library connection API is available.");
                        return value;
                    } finally { await fs.close(url); }
                }};
                """);
            using var scripts = new PluginScripts();
            HostPort? port = null;
            port = new(item => Assert.IsTrue(Script(port!, scripts, item)));
            await using var runtime = new PluginRuntime(folder.FullName, port, _ => { }, (_, _, _, _, _) => throw new AssertFailedException());
            var preset = WorkspaceIds.New();
            Task<JsonNode?> Run(bool write) => runtime.Debug(package, Path.Combine(folder.FullName, "preview"), preset,
                "minirp://hooks/example.lifetime/test", new JsonObject { ["write"] = write }, default);
            await Assert.ThrowsAsync<Exception>(() => Run(true));
            Assert.AreEqual("persisted", (await Run(false))!.GetValue<string>());
        }
        finally { folder.Delete(true); }
    }

    [TestMethod]
    public async Task CursorsContinueAcrossMutationsAndDuplicateIndexKeys()
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            using var cert = Certificate();
            var package = Pack(folder.FullName, "cursor", cert, """
                {"id":"cursor","name":"Cursor","packageName":"example.cursor","apiVersion":2,"entry":"index.js",
                 "actions":{"handlers":{"test":"test"}}}
                """, """
                globalThis.handlers = { async test(event, {Storage, ContainerFS: fs, Library}) {
                    const root = await Storage.getContainer("plugin");
                    const file = await fs.getFile(root, "cursor.library", {create:true});
                    const url = await fs.open(file, ["read", "write"]);
                    const check = (condition, name) => { if (!condition) throw new Error(name); };
                    {
                        await using db = await Library.transform(url);
                        const schema = await db.upgrade(1);
                        await schema.createStore("records", {keyPath:"id"});
                        await schema.createIndex("records", "group", "group");
                        const store = db.store("records");
                        for (let i = 0; i < 300; i++) await store.put({id:i, group:Math.floor(i / 150), value:i});
                        let visited = [];
                        for await (const row of store.openCursor()) { visited.push(row.primaryKey); await store.delete(row.primaryKey); }
                        check(visited.length === 300 && await store.count() === 0, "delete all across pages");
                        check(visited.every((key, i) => key === i), "primary ordering");
                        for (let i = 0; i < 300; i++) await store.put({id:i, group:Math.floor(i / 150), value:i});
                        let reverse = [];
                        for await (const row of store.index("group").openCursor({lower:0, upper:1}, "prev")) {
                            reverse.push(row.primaryKey);
                            await store.delete(row.primaryKey);
                        }
                        check(reverse.length === 300 && reverse.every((key, i) => key === 299-i), "reverse duplicate keys");
                        check(await store.count() === 0, "reverse deletes all");
                        for (let i = 0; i < 300; i++) await store.put({id:i, group:0, value:i});
                        const seen = [];
                        for await (const row of store.index("group").openCursor({only:0})) {
                            seen.push(row.primaryKey);
                            if (row.primaryKey === 0) {
                                await store.delete(1);
                                await store.put({id:2, group:0, value:999});
                            }
                            if (row.primaryKey === 2) check(row.value.value === 999, "updated prefetched row");
                        }
                        check(seen.length === 299 && !seen.includes(1) && seen[1] === 2, "invalidated page");
                        let boundary = [];
                        for await (const row of store.openCursor({lower:125, upper:130, lowerOpen:true, upperOpen:true}, "prev")) boundary.push(row.primaryKey);
                        check(JSON.stringify(boundary) === "[129,128,127,126]", "open bounds");
                        await store.clear();
                        for (let n = 0; n < 300; n++) {
                            const i = n * 73 % 300;
                            await store.put({id:[Math.floor(i / 100), i % 100], group:[Math.floor(i / 100)], value:"same"});
                        }
                        await store.put({id:[3, 0], group:null, value:"same"});
                        for (const key of [null, undefined, NaN, Infinity]) {
                            for (const method of ["get", "getKey"]) {
                                let rejected = false;
                                try { await store[method](key); } catch { rejected = true; }
                                check(rejected, "invalid lookup must not expose the first record");
                            }
                        }
                        const compound = [];
                        for await (const row of store.openCursor(null)) compound.push(row.primaryKey);
                        check(compound.length === 301 && compound.every((key, i) => key[0] === Math.floor(i / 100) && key[1] === i % 100),
                            "compound keys sorted independently of insertion order");
                        const indexed = [];
                        for await (const row of store.index("group").openCursor(null)) {
                            indexed.push(row.primaryKey);
                            row.key[0] = 999;
                            row.primaryKey[0] = 999;
                        }
                        check(indexed.length === 300, "null index omitted and duplicate values retained");
                        const bounds = { lower: [0], upper: [2] };
                        const backwards = [];
                        for await (const row of store.index("group").iterate(bounds, "prev")) {
                            backwards.push(row.primaryKey[0] * 100 + row.primaryKey[1]);
                            bounds.lower[0] = 2;
                        }
                        check(backwards.length === 300 && backwards.every((id,i) => id === 299-i), "stable compound range");
                        const reverseCompound = [];
                        for await (const row of store.index("group").openCursor({only:[1]}, "prev")) reverseCompound.push(row.primaryKey[1]);
                        check(reverseCompound.length === 100 && reverseCompound.every((key, i) => key === 99-i), "compound reverse duplicates");
                        await db.finish();
                    }
                    let failedScope = false;
                    try {
                        await using db = await Library.transform(url);
                        let invalidKey = false;
                        try { await db.put("records", {id:null, group:0}); } catch { invalidKey = true; }
                        check(invalidKey, "null primary key rejected");
                    } catch { failedScope = true; }
                    check(failedScope, "automatic finish reports the failed operation and rolls back");
                    {
                        await using db = await Library.read(url);
                        check(await db.store("records").count() === 301, "failed edit did not change committed records");
                        const keys = await db.getAllKeys("records", {lower:[1, 98], upper:[1, 99]});
                        check(JSON.stringify(keys) === "[[1,98],[1,99]]", "key range");
                        const indexKeys = await db.store("records").index("group").getAllKeys({only:[0]}, 2);
                        check(JSON.stringify(indexKeys) === "[[0,0],[0,1]]", "index primary keys and count");
                        const limited = await db.getAllKeys("records", undefined, 3);
                        check(JSON.stringify(limited) === "[[0,0],[0,1],[0,2]]", "key count");
                        const allKeys = await db.getAllKeys("records");
                        check(allKeys.length === 301 && JSON.stringify(allKeys[0]) === "[0,0]" &&
                            JSON.stringify(allKeys[300]) === "[3,0]", "complete keys");
                        const allIndexKeys = await db.store("records").index("group").getAllKeys();
                        check(allIndexKeys.length === 300, "complete index keys");
                    }
                    await fs.close(url);
                    return true;
                }};
                """);
            using var scripts = new PluginScripts();
            HostPort? port = null;
            port = new(item => Assert.IsTrue(Script(port!, scripts, item)));
            await using var runtime = new PluginRuntime(folder.FullName, port, _ => { }, (_, _, _, _, _) => throw new AssertFailedException());
            var result = await runtime.Debug(package, Path.Combine(folder.FullName, "preview"), WorkspaceIds.New(),
                "minirp://hooks/example.cursor/test", new JsonObject(), default);
            Assert.IsTrue(result!.GetValue<bool>());
        }
        finally { folder.Delete(true); }
    }
}
