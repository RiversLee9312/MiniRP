using System.Text.Json.Nodes;
using MiniRP.Desktop;

namespace MiniRP.Core.Tests;

[TestClass]
public sealed class LibraryExpressionsTests
{
    [TestMethod]
    public void DeclarativeVectorIndexSurvivesSchemaRoundTripAndRollback()
    {
        using var db = new LibraryDb(":memory:", true);
        db.Begin([], "readwrite", allowEmpty: true);
        var structure = JsonValues.ParseObject("""
            {"init":true, "schema":{"version":1, "tables":{"papers":{
                "primaryKey":"id", "fields":{"id":{"type":"string"},"body":{"type":"string"},"vector":{"type":"array"}},
                "indexes":{"semantic":{"keyPath":"vector","dimensions":3}}
            }}}}
            """);
        var tables = db.EditSchema(structure, default).GetObject("stores");
        db.Put("papers", null, JsonValues.ParseObject("""{"id":"b","body":"Blue","vector":[0,1,0]}"""), true);
        db.Put("papers", null, JsonValues.ParseObject("""{"id":"r","body":"Red","vector":[1,0,0]}"""), true);
        db.Commit();

        var table = tables.GetObject("papers");
        var indexes = table.GetObject("indexes").DeepClone().AsObject();
        var schema = structure.GetObject("schema");
        schema.GetObject("tables").GetObject("papers")["indexes"] = indexes;
        structure["init"] = false;
        schema["version"] = 2;
        db.Begin(["papers"], "readwrite");
        db.EditSchema(structure, default);
        var red = db.ReadSelection(LibraryProjectionFixture.VectorRanking("papers", "vector", new JsonArray(1, 0, 0)), default);
        Assert.AreEqual("r", red.Single().GetString("key"));
        Assert.ThrowsExactly<ArgumentException>(() =>
            db.ReadSelection(LibraryProjectionFixture.VectorRanking("papers", "vector", new JsonArray(1, 0)), default));
        db.Commit();

        schema["version"] = 3;
        indexes.GetObject("semantic")["dimensions"] = 2;
        db.Begin(["papers"], "readwrite");
        Assert.ThrowsExactly<ArgumentException>(() => db.EditSchema(structure, default));
        db.Abort();
        Assert.AreEqual(2, db.Version);
        db.Begin(["papers"], "readonly");
        var blue = db.ReadSelection(LibraryProjectionFixture.VectorRanking("papers", "vector", new JsonArray(0, 1, 0)), default);
        Assert.AreEqual("b", blue.Single().GetString("key"));
        db.Commit();
    }

    [TestMethod]
    public async Task TemplatesLazySelectionAndImmediateTransformsRunInCodeMode()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            await using var engine = new Engine(root.FullName);
            using var scripts = new PluginScripts();
            ExtensionTestFixtures.Configure(engine);
            engine.Dispatch(new() { ["op"] = "message", ["agent"] = "preset", ["text"] = "Exercise expression contracts" });
            var request = await ExtensionTestFixtures.NextModel(engine, scripts);
            ExtensionTestFixtures.ReplyTool(engine, request, CodeMode.Name, new() { ["code"] = """
                const parts = [{model:'a',ohms:10},{model:'b',ohms:220},{model:'c',ohms:100}];
                const r = Selector.itemTemplate(parts);
                const rule = Selector.where(r.ohms.gt(10)).where(r.ohms.lt(1000)).orderBy(r.ohms,'desc').limit(1);
                const selected = rule.select(parts);
                if (selected.toArray || selected.toObject || selected[Symbol.iterator] || selected[Symbol.asyncIterator])
                    throw new Error("Unexpected eager or iteration interface");
                parts[0].ohms = 330;
                if (!await rule.eligible(parts[0])) throw new Error("eligible failed");
                await Transform.set(r.ohms, r.ohms.add(10)).set(r.ohms, r.ohms.mul(2)).apply(selected);
                const [first] = await selected.result();
                let reads = 0;
                const collection = {
                    itemTemplate() { return r; },
                    select(selector) {
                        return { async result() { ++reads; return selector.select(parts).result(); } };
                    },
                    async apply(transform, selector, options) {
                        return transform.apply(selector.select(parts), options);
                    }
                };
                const view = Selector.where(Selector.itemTemplate(collection).model.eq('c')).select(collection);
                if (reads || view.source || view.resolve) throw new Error('Eager or exposed selection');
                await Transform.set(r.ohms, 120).apply(view);
                if (reads || (await view.result())[0].ohms !== 120 || reads !== 1)
                    throw new Error('Custom write failed');
                let refused = false;
                try { Selector.where(r.ohms.eq(1).or(true)); } catch { refused = true; }
                if (!refused) throw new Error("Constant write filter");
                return first.model + ":" + first.ohms;
                """ });
            var next = await ExtensionTestFixtures.NextModel(engine, scripts);
            var history = JsonValues.ParseObject(next.GetString("body")).GetArray("messages");
            Assert.AreEqual("a:680", history.Last(item => item.GetString("role") == "tool").GetString("content"));
            ExtensionTestFixtures.Reply(engine, next, "Done");
            await ExtensionTestFixtures.Until(engine, "completed", scripts);
        }
        finally { root.Delete(true); }
    }

    [TestMethod]
    public async Task ResistorLibraryCanBeInitializedQueriedAndUpgradedAcrossRealGuestScopes()
    {
        using var scripts = new PluginScripts();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        HostPort? port = null;
        port = new(item => Assert.IsTrue(ExtensionTestFixtures.Script(port!, scripts, item, timeout.Token)));
        byte[] image = [];
        using var bridge = new AgentLibraryBridge((_, _) => Task.FromResult(
            LibraryProjectionFixture.Open(() => image, next => image = next)));
        var result = await CodeMode.Run(port, """
            const url = "minirp://assets/test.fixture/resistors";
            const allowed = {status:"allowed"};
            const access = {read:allowed, modify:allowed, upgrade:allowed, watch:allowed};
            const tableAccess = {read:allowed, insert:allowed, update:allowed, remove:allowed, removeAll:allowed, rows:Selector.all()};
            const field = (type, unique = false) => ({type, optional:false, unique, constraints:null,
                access:{read:allowed, insert:allowed, update:allowed}});
            const fields = {model:field("string", true), ohms:field("number")};
            const v1 = {version:1, access, tables:{resistors:{primaryKey:"model", access:tableAccess, fields, indexes:{}}}};
            const created = await api.Library.init(url, v1);
            if (created.put || created.add || created.upgrade || created.store || created.get) throw new Error("Legacy writer");
            const parts = created.tables.resistors;
            const r = Selector.itemTemplate(parts);
            const expensive = Selector.where(r.ohms.gt(99)).orderBy(r.ohms, "desc").limit(1).select(parts);
            await Transform.insert({model:"a",ohms:100}).apply(parts);
            await Transform.insert({model:"b",ohms:220}).apply(parts);
            let total = r.ohms;
            for (let i = 0; i < 40; i++) total = total.add(1);
            let query = Selector.where(total.eq(260)).where(r.model.endsWith(r.model)).where(r.model.endsWith(""));
            for (let i = 0; i < 600; i++) query = query.where(r.ohms.gt(i % 220));
            const many = await query.select(parts).result();
            if (many.length !== 1 || many[0].model !== "b") throw new Error("A compound expression lost its result");
            await Transform.set(r.ohms,r.ohms.add(10)).set(r.ohms,r.ohms.mul(2)).apply(expensive);
            await created.finish();
            const denied = async action => { try { await action(); return false; } catch { return true; } };
            if (!await denied(() => expensive.result())) throw new Error("Selection escaped transaction");
            if (!await denied(() => api.Library.init(url, v1))) throw new Error("Repeated init");
            const migration = await api.Library.upgrade(url);
            migration.mutableSchema().tables.resistors.fields.watts = field("number");
            const migrated = migration.tables.resistors;
            const next = Selector.itemTemplate(migrated);
            await Transform.set(next.watts,0.25).apply(migrated,{all:true});
            await migration.finish();
            const read = await api.Library.read(url);
            const table = read.tables.resistors;
            if (table.apply || !await denied(() => Transform.delete().apply(table,{all:true}))) throw new Error("Read scope wrote");
            const schema = read.schema();
            if (schema.version !== 2 || !schema.tables.resistors.fields.model.unique ||
                schema.tables.resistors.fields.ohms.unique) throw new Error("Invalid schema");
            const found = await Selector.where(r.model.eq("b")).select(table).result();
            await read.finish();
            return found[0].ohms + ":" + found[0].watts;
            """, new(), (_, name, args, _, ct) => bridge.Call(name, args, ct), timeout.Token);
        Assert.AreEqual("460:0.25", result!.GetValue<string>());
    }

    [TestMethod]
    public void StructuredPlansUseBoundPathsAndValuesAndPreserveConstraints()
    {
        using var db = new LibraryDb(":memory:", true);
        db.Begin([], "readwrite", allowEmpty: true);
        var init = JsonValues.ParseObject("""
            {"init":true,"schema":{"version":1,"tables":{"parts":{"primaryKey":"model","fields":{
              "model":{"type":"string"},"ohms":{"type":"number"},"serial":{"type":"string","unique":true}}}}}}
            """);
        var tables = db.EditSchema(init, default).GetObject("stores");
        var fields = tables.GetObject("parts").GetObject("fields");
        Assert.IsTrue(fields["model"].GetBoolean("unique"));
        Assert.IsFalse(fields["ohms"].GetBoolean("unique"));
        db.Put("parts", null, JsonValues.ParseObject("""{"model":"a","ohms":10,"serial":"A"}"""), true);
        db.Put("parts", null, JsonValues.ParseObject("""{"model":"b","ohms":10,"serial":"B"}"""), true);
        Assert.ThrowsExactly<InvalidOperationException>(() =>
            db.Put("parts", null, JsonValues.ParseObject("""{"model":"c","ohms":20,"serial":"B"}"""), true));
        db.Commit();
        db.Begin(["parts"], "readwrite");
        Assert.ThrowsExactly<InvalidOperationException>(() => db.EditSchema(init, default));
        var plan = JsonValues.ParseObject("""
            {"store":"parts","selector":{"where":[{"op":"eq","left":{"op":"field","name":"model"},
               "right":{"op":"literal","value":"a' OR 1=1 --"}}]},
             "steps":[{"op":"set","field":{"op":"field","name":"ohms"},"value":{"op":"add","left":{"op":"field","name":"ohms"},"right":{"op":"literal","value":5}}},
                      {"op":"set","field":{"op":"field","name":"ohms"},"value":{"op":"mul","left":{"op":"field","name":"ohms"},"right":{"op":"literal","value":2}}}]}
            """);
        Assert.AreEqual(0, db.ApplySelection(plan, default, null));
        plan["selector"]!["where"]![0]!["right"]!["value"] = "a";
        Assert.AreEqual(1, db.ApplySelection(plan, default, null));
        Assert.AreEqual(30, db.ReadSelection(plan, default)[0].GetInt32("ohms"));
        plan["selector"] = new JsonObject();
        Assert.ThrowsExactly<ArgumentException>(() => db.ApplySelection(plan, default, null));
        plan["all"] = "true";
        Assert.ThrowsExactly<InvalidDataException>(() => db.ApplySelection(plan, default, null));
        plan.Remove("all");
        plan["steps"] = new JsonArray(new JsonObject { ["op"] = "delete" });
        Assert.ThrowsExactly<ArgumentException>(() => db.ApplySelection(plan, default, null));
        plan["selector"] = JsonNode.Parse("""{"where":[{"op":"literal","value":true}]}""");
        Assert.ThrowsExactly<ArgumentException>(() => db.ApplySelection(plan, default, null));
        plan["selector"] = JsonNode.Parse("""{"where":[{"op":"or","left":{"op":"field","name":"a"},"right":{"op":"literal","value":true}}]}""");
        Assert.ThrowsExactly<ArgumentException>(() => db.ApplySelection(plan, default, null));
        plan["selector"] = JsonNode.Parse("""{"order":[{"field":{"op":"field","name":"ohms"},"direction":"desc"}],"offset":1,"limit":1}""");
        Assert.AreEqual("b", db.ReadSelection(plan, default)[0].GetString("model"));
        db.Commit();
        db.Begin(["parts"], "readwrite");
        init["init"] = false;
        init["schema"]!["version"] = 2;
        init["schema"]!["tables"]!["parts"]!["fields"]!["watts"] = new JsonObject { ["type"] = "number" };
        db.EditSchema(init, default);
        Assert.ThrowsExactly<ArgumentException>(() => db.Commit());
        db.Abort();
        Assert.AreEqual(1, db.Version);
        db.Begin(["parts"], "readwrite");
        db.EditSchema(init, default);
        Assert.AreEqual(2, db.ApplySelection(JsonValues.ParseObject("""
            {"store":"parts","all":true,"steps":[{"op":"set","field":{"op":"field","name":"watts"},"value":{"op":"literal","value":5}}]}
            """), default, null));
        db.Commit();
        Assert.AreEqual(2, db.Version);
    }
}
