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
        Assert.ThrowsExactly<ArgumentException>(() =>
            db.ReadSelection(LibraryProjectionFixture.VectorRanking("events", "vector", new JsonArray(1, "bad")), default));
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
                    const available = await Storage.listContainers();
                    const local = available.find(item => item.kind === "plugin" && !Object.keys(item.scope).length);
                    if (!local || available.some(item => item.kind === "workspace"))
                        throw new Error("Incorrect isolated preview containers.");
                    let rejectedWorkspace = false;
                    try { await Storage.getContainerAssetURL("workspace", {}); }
                    catch { rejectedWorkspace = true; }
                    if (!rejectedWorkspace) throw new Error("Preview accessed the Linux workspace.");
                    const root = await Storage.getContainerAssetURL(local.kind, local.scope);
                    const file = await fs.getFile(root, "lifetime.library", {create:true});
                    const url = await fs.open(file, ["read", "write"]);
                    try {
                        if (event.write) {
                            const allow = {status:"allowed"};
                            await using edit = await Library.init(url, {
                                version:1, access:{read:allow, modify:allow, upgrade:allow, watch:allow},
                                tables:{records:{access:{read:allow, insert:allow, update:allow, remove:allow,
                                    removeAll:allow, rows:Selector.all()}, fields:{}, indexes:{}}}
                            });
                            await Transform.insert("persisted", "key").apply(edit.tables.records);
                            await edit.finish();
                            throw new Error("Fixture handler failure");
                        }
                        await using read = await Library.read(url);
                        const records = read.tables.records;
                        const selection = Selector.where(Selector.key().eq("key")).select(records);
                        const [value] = await selection.result();
                        await fs.stat(file);
                        const [same] = await selection.result();
                        if (same !== value) throw new Error("Read scope changed while awaiting a host action.");
                        await read.finish();
                        let inactive = false;
                        try { await selection.result(); } catch { inactive = true; }
                        let keysInactive = false;
                        try { await Selector.all().select(records).result({key: Selector.key()}); } catch { keysInactive = true; }
                        if (!inactive || !keysInactive || Library.openDB !== undefined) throw new Error("A released Library scope accepted a query.");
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
    public async Task SelectionsPageAcrossMutationsAndDuplicateFieldValues()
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
                    const root = await Storage.getContainerAssetURL("plugin", {});
                    const file = await fs.getFile(root, "cursor.library", {create:true});
                    const url = await fs.open(file, ["read", "write"]);
                    const check = (condition, name) => { if (!condition) throw new Error(name); };
                    {
                        const allow = {status:"allowed"};
                        const field = unique => ({type:"json", optional:false, unique,
                            access:{read:allow, insert:allow, update:allow}, constraints:null});
                        await using db = await Library.init(url, {
                            version:1, access:{read:allow, modify:allow, upgrade:allow, watch:allow},
                            tables:{records:{primaryKey:"id",
                                access:{read:allow, insert:allow, update:allow, remove:allow, removeAll:allow,
                                    rows:Selector.all()}, fields:{id:field(true), group:field(false), value:field(false)},
                                indexes:{group:{kind:"key", keyPath:"group", unique:false, multiEntry:false}}}}
                        });
                        const records = db.tables.records;
                        const key = Selector.key();
                        const group = Selector.field("group");
                        const record = id => Selector.where(key.eq(id)).select(records);
                        const insert = item => Transform.insert(item).apply(records);
                        const keys = async query => (await query.select(records).result({key})).map(row => row.key);
                        const groups = Selector.where(group.gte(0)).where(group.lte(1));
                        async function deletePages(reverse) {
                            const ids = [];
                            const order = reverse ? groups.orderBy(group, "desc").orderBy(key, "desc") : groups.orderBy(key);
                            let after;
                            for (;;) {
                                const query = after === undefined ? order : order.where(reverse ? key.lt(after) : key.gt(after));
                                const page = query.limit(47);
                                const batch = await keys(page);
                                if (!batch.length) break;
                                ids.push(...batch);
                                after = batch.at(-1);
                                check(await Transform.delete().apply(page.select(records)) === batch.length, "page delete count");
                            }
                            return ids;
                        }
                        for (let i = 0; i < 300; i++) await insert({id:i, group:Math.floor(i / 150), value:i});
                        const visited = await deletePages(false);
                        check(visited.length === 300 && visited.every((id, i) => id === i), "primary ordering across deletes");
                        check((await keys(Selector.all())).length === 0, "first pass deletes all");
                        for (let i = 0; i < 300; i++) await insert({id:i, group:Math.floor(i / 150), value:i});
                        const backwards = await deletePages(true);
                        check(backwards.length === 300 && backwards.every((id, i) => id === 299-i), "reverse duplicate groups across deletes");
                        check((await keys(Selector.all())).length === 0, "reverse pass deletes all");
                        for (let i = 0; i < 300; i++) await insert({id:i, group:0, value:i});
                        const first = Selector.where(group.eq(0)).orderBy(key).limit(1).select(records);
                        const [{key: after}] = await first.result({key});
                        const next = Selector.where(group.eq(0)).where(key.gt(after)).orderBy(key).limit(1).select(records);
                        const [before] = await next.result();
                        await Transform.delete().apply(record(1));
                        await Transform.set(Selector.field("value"), 999).apply(record(2));
                        const [updated] = await next.result();
                        check(after === 0 && before.id === 1 && updated.id === 2 && updated.value === 999,
                            "a materialized page stays detached and the next query sees writes");
                        const boundary = await keys(Selector.where(key.gt(125)).where(key.lt(130)).orderBy(key, "desc"));
                        check(JSON.stringify(boundary) === "[129,128,127,126]", "open bounds");
                        await Transform.delete().apply(records, {all:true});
                        for (let n = 0; n < 300; n++) {
                            const i = n * 73 % 300;
                            await insert({id:[Math.floor(i / 100), i % 100], group:[Math.floor(i / 100)], value:"same"});
                        }
                        await insert({id:[3, 0], group:null, value:"same"});
                        const compound = await keys(Selector.all().orderBy(key));
                        check(compound.length === 301 && compound.every((id, i) => id[0] === Math.floor(i / 100) && id[1] === i % 100),
                            "compound keys sorted independently of insertion order");
                        const compoundGroups = Selector.where(group.gte([0])).where(group.lte([2]))
                            .orderBy(group, "desc").orderBy(key, "desc").select(records);
                        const projected = await compoundGroups.result({key, group});
                        check(projected.length === 300 && projected.every(({key: id}, i) => id[0] * 100 + id[1] === 299-i),
                            "compound range retains duplicate groups and excludes null");
                        projected[0].key[0] = 999;
                        projected[0].group[0] = 999;
                        const [fresh] = await record([2,99]).result({key, group});
                        check(fresh.key[0] === 2 && fresh.group[0] === 2, "projection values are detached");
                        const reverseCompound = await keys(Selector.where(group.eq([1])).orderBy(key, "desc"));
                        check(reverseCompound.length === 100 && reverseCompound.every((id, i) => id[1] === 99-i), "compound reverse duplicates");
                        await db.finish();
                    }
                    for (const invalid of [null, undefined, NaN, Infinity]) {
                        let found = [];
                        try {
                            await using read = await Library.read(url);
                            found = await Selector.where(Selector.key().eq(invalid)).select(read.tables.records).result();
                        } catch {}
                        check(found.length === 0, "invalid lookup must not expose a record");
                    }
                    let failedScope = false;
                    try {
                        await using db = await Library.modify(url);
                        let invalidKey = false;
                        try { await Transform.insert({id:null, group:0, value:0}).apply(db.tables.records); } catch { invalidKey = true; }
                        check(invalidKey, "null primary key rejected");
                    } catch { failedScope = true; }
                    check(failedScope, "automatic finish reports the failed operation and rolls back");
                    {
                        await using db = await Library.read(url);
                        const records = db.tables.records;
                        const key = Selector.key();
                        const group = Selector.field("group");
                        const byKey = Selector.all().orderBy(key);
                        const keys = async query => (await query.select(records).result({key})).map(row => row.key);
                        const allKeys = await keys(byKey);
                        check(allKeys.length === 301 && JSON.stringify(allKeys[0]) === "[0,0]" &&
                            JSON.stringify(allKeys[300]) === "[3,0]", "failed edit did not change committed records");
                        const range = await keys(byKey.where(key.gte([1, 98])).where(key.lte([1, 99])));
                        check(JSON.stringify(range) === "[[1,98],[1,99]]", "key range");
                        const groupKeys = await keys(byKey.where(group.eq([0])).limit(2));
                        check(JSON.stringify(groupKeys) === "[[0,0],[0,1]]", "group key limit");
                        const limited = await keys(byKey.offset(1).limit(3));
                        check(JSON.stringify(limited) === "[[0,1],[0,2],[0,3]]", "key offset and limit");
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
