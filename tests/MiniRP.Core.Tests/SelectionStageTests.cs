using System.Text.Json.Nodes;
using MiniRP.Desktop;

namespace MiniRP.Core.Tests;

[TestClass]
public sealed class SelectionStageTests
{
    [TestMethod]
    public async Task LaterFiltersAndWritesStayWithinTheEarlierPageOnTablesAndInMemory()
    {
        using var scripts = new PluginScripts();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        HostPort? port = null;
        port = new(item => Assert.IsTrue(ExtensionTestFixtures.Script(port!, scripts, item, timeout.Token)));
        byte[] image = [];
        using var bridge = new AgentLibraryBridge((_, _) => Task.FromResult(
            LibraryProjectionFixture.Open(() => image, next => image = next)));
        var result = await CodeMode.Run(port, """
            const allow = {status:"allowed"};
            const field = (type, unique = false) =>
                ({type, optional:false, unique, access:{read:allow, insert:allow, update:allow}, constraints:null});
            const db = await api.Library.init("minirp://assets/test.fixture/stages", {
                version: 1, access:{read:allow, modify:allow, upgrade:allow, watch:allow},
                tables: {parts: {primaryKey:"id",
                    access:{read:allow, insert:allow, update:allow, remove:allow, removeAll:allow, rows:Selector.all()},
                    fields:{id:field("string", true), rank:field("number"), group:field("number")}, indexes:{}}}
            });
            const table = db.tables.parts;
            const rows = ["a","b","c","d","e"].map((id, i) => ({id, rank:i + 1, group:(i + 1) % 2}));
            const r = Selector.itemTemplate(table);
            const first = Selector.all().limit(1).select(table);
            const outside = Selector.where(Selector.key().eq("e")).select(first);
            for (const row of rows) await Transform.insert(row).apply(table);
            if ((await outside.result()).length || await Transform.delete().apply(outside))
                throw new Error("A later key lookup changed an earlier page");
            const ids = async view => (await view.result()).map(item => item.id).join("");
            for (const source of [table, rows]) {
                const one = Selector.all().limit(1).select(source);
                const empty = one.select(Selector.where(r.rank.gt(1)));
                if (await Transform.set(r.rank, 99).apply(empty) || (await empty.result()).length)
                    throw new Error("An update escaped its page");
                const page = Selector.where(r.rank.gt(0)).orderBy(r.rank, "desc").offset(1).limit(3).select(source);
                const ordered = page.select(Selector.all().orderBy(r.group));
                if (await ids(ordered) !== "dbc") throw new Error("Lost stable ordering");
                const second = Selector.all().offset(1).limit(1).select(ordered);
                if (await ids(second) !== "b" || await Transform.set(r.rank, 20).apply(second) !== 1)
                    throw new Error("A nested page must keep its original writable keys");
                if (await ids(Selector.where(r.rank.eq(20)).select(source)) !== "b")
                    throw new Error("Unexpected record updated");
                let view = Selector.all().orderBy(r.id, "desc").offset(1).limit(3).select(source);
                for (let i = 0; i < 192; i++)
                    view = view.select(Selector.where(r.rank.gt(0)).orderBy(r.group));
                if (await ids(view) !== "dbc") throw new Error("A long chain lost its stable ordering");
                const miss = view.select(Selector.where(r.id.eq("e")));
                if (await Transform.delete().apply(miss) || await ids(miss) !== "")
                    throw new Error("A long chain escaped its page");
                const target = view.select(Selector.all().limit(1));
                let change = Transform.set(r.rank, r.rank.add(1));
                for (let i = 1; i < 160; i++) change = change.set(r.rank, r.rank.add(1));
                if (await change.apply(target) !== 1 || (await target.result())[0].rank !== 164)
                    throw new Error("A long Transform failed or changed the target key");
                if (await ids(view.select(Selector.all().offset(Number.MAX_SAFE_INTEGER))) !== "" ||
                    await ids(view.select(Selector.all().limit(Number.MAX_SAFE_INTEGER))) !== "dbc")
                    throw new Error("Invalid page at the safe-integer boundary");
            }
            const dictionary = { a:1, b:2, c:3 };
            const pair = Selector.all().offset(1).select(dictionary);
            const key = Selector.where(Selector.key().eq("b")).select(pair);
            if (await Transform.delete().apply(key) !== 1 || Object.keys(dictionary).join("") !== "ac")
                throw new Error("Dictionary keys changed");
            await db.finish();
            return "done";
            """, new(), (_, name, args, _, ct) => bridge.Call(name, args, ct), timeout.Token);
        Assert.AreEqual("done", result!.GetValue<string>());
    }

    [TestMethod]
    public void RawHostOperationsValidateAllStagesBeforeWriting()
    {
        using var db = new LibraryDb(":memory:", true);
        db.Begin([], "readwrite", allowEmpty: true);
        db.EditSchema(JsonValues.ParseObject("""{"init":true,"schema":{"version":1,"tables":{"items":{}}}}"""), default);
        db.Put("items", "original", "unchanged", true);
        var request = JsonValues.ParseObject("""{"store":"items","steps":[{"op":"delete"}]}""");
        var stages = new JsonArray();
        for (var i = 0; i < 192; i++) stages.AddNode(new JsonObject());
        request["selector"] = new JsonObject { ["stages"] = stages };
        Assert.HasCount(1, db.ReadSelection(request, default));
        Assert.ThrowsExactly<ArgumentException>(() => db.ApplySelection(request, default, null));
        request["all"] = true;
        stages[0]!["limit"] = 0;
        stages.AddNode(JsonValues.ParseObject("""{"where":[{"op":"literal","value":true}]}"""));
        Assert.ThrowsExactly<ArgumentException>(() => db.ReadSelection(request, default));
        Assert.ThrowsExactly<ArgumentException>(() => db.ApplySelection(request, default, null));
        stages.RemoveAt(stages.Count - 1);
        stages.AddNode(new JsonObject { ["offset"] = "9223372036854775808" });
        Assert.ThrowsExactly<ArgumentException>(() => db.ApplySelection(request, default, null));
        Assert.AreEqual("unchanged", JsonValues.GetText(db.Get("items", "original")));
        db.Abort();
    }
}
