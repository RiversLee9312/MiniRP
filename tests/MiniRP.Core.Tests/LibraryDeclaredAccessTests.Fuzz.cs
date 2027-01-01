using System.Text.Json.Nodes;
using MiniRP.Desktop;

namespace MiniRP.Core.Tests;

public sealed partial class LibraryDeclaredAccessTests
{
    private static JsonObject Binary(string op, JsonObject left, JsonObject right) =>
        new() { ["op"] = op, ["left"] = left, ["right"] = right };

    private static JsonObject Not(JsonObject operand) => new() { ["op"] = "not", ["left"] = operand };

    [TestMethod]
    public void SeededRowsMatchAccessAcrossSelectionSearchAndMutations()
    {
        using var db = new LibraryDb(":memory:", writable: true);
        var room = WorkspaceIds.New();
        var actor = HarnessExecution.Agent(WorkspaceIds.New(), "chat");
        var differentActor = HarnessExecution.Agent(WorkspaceIds.New(), "chat");
        var schema = Schema(1, room, actor.Subject);
        var table = schema["tables"]!["items"]!;
        var rules = table["access"]!;
        table["fields"]!["owner"] = Column("string");
        table["fields"]!["marker"] = Column("json");
        table["fields"]!["marker"]!["optional"] = true;
        rules["read"] = Conditional(Binary("eq", Member(Field("beforeRow"), "owner"), Field("actorId")));
        rules["insert"] = Conditional(Binary("eq", Member(Field("afterRow"), "owner"), Field("actorId")));
        rules["update"] = Conditional(Binary("eq", Member(Field("beforeRow"), "owner"), Field("actorId")),
            Binary("eq", Member(Field("afterRow"), "owner"), Field("actorId")));
        rules["remove"] = Conditional(Binary("eq", Member(Field("beforeRow"), "owner"), Field("actorId")));
        rules["rows"] = Selector(Binary("and", Field("enabled"), Binary("or", Equal(Field("marker"), null),
            Not(Binary("startsWith", Field("marker"), new() { ["op"] = "literal", ["value"] = "deny" })))));
        table["fields"]!["secret"]!["access"]!["read"] = Conditional(Equal(Field("scopeKind"), JsonValue.Create("preset")));
        db.Begin([], "readwrite", allowEmpty: true);
        db.EditSchema(new() { ["schema"] = schema, ["init"] = true }, default);

        var generator = new Random(53129);
        var allowed = new List<string>();
        var hidden = new List<string>();
        for (var index = 0; index < 60; index++)
        {
            var key = index.ToString("D2", System.Globalization.CultureInfo.InvariantCulture);
            var owner = generator.Next(2) == 0 ? actor.Subject : differentActor.Subject;
            var enabled = generator.Next(4) switch
            {
                0 => JsonValue.Create(true)!, 1 => JsonValue.Create(false)!, 2 => JsonValue.Create(1)!, _ => JsonValue.Create("true")!
            };
            var marker = generator.Next(5);
            var row = Row(key, enabled, "old", "private fragment");
            row["owner"] = owner;
            if (marker != 0) row["marker"] = marker switch
            {
                1 => null, 2 => JsonValue.Create("deny-this"), 3 => JsonValue.Create("other"), _ => JsonValue.Create(7)
            };
            db.Host(() => { db.Put("items", null, row, add: true); });
            (owner == actor.Subject && JsonNode.DeepEquals(enabled, JsonValue.Create(true)) && marker != 2 ? allowed : hidden).Add(key);
        }
        db.Commit();
        Assert.IsNotEmpty(allowed);
        Assert.IsNotEmpty(hidden);

        using (differentActor.Enter())
            Assert.ThrowsExactly<UnauthorizedAccessException>(() => db.DescribeInvocation("readwrite", new("room", room)));
        using var execution = actor.Enter();
        db.DescribeInvocation("readonly", new("preset", room));
        db.Begin(["items"], "readonly");
        db.StartInvocation();
        var visible = db.ReadSelection(LibraryProjectionFixture.Selection("items"), default);
        CollectionAssert.AreEqual(allowed.ToArray(), visible.Select(row => row.GetString("id")).ToArray());
        Assert.IsTrue(visible.All(row => row.GetString("secret") == "private fragment"));
        db.Commit();

        db.DescribeInvocation("readwrite", new("room", room));
        db.Begin(["items"], "readwrite");
        db.StartInvocation();
        var selected = db.ReadSelection(LibraryProjectionFixture.Selection("items"), default);
        CollectionAssert.AreEqual(allowed.ToArray(), selected.Select(row => row.GetString("id")).ToArray());
        Assert.IsTrue(selected.All(row => !row!.AsObject().ContainsKey("secret")));
        var search = LibraryProjectionFixture.Selection("items", Binary("matchesText", new() { ["op"] = "value" },
            new() { ["op"] = "literal", ["value"] = "private fragment" }));
        Assert.IsEmpty(db.ReadSelection(search, default));
        foreach (var key in hidden)
        {
            Assert.IsNull(db.Get("items", key));
            Assert.ThrowsExactly<UnauthorizedAccessException>(() => db.Delete("items", key));
        }
        foreach (var row in selected)
        {
            var edit = row!.DeepClone();
            edit["title"] = "permitted";
            db.Put("items", null, edit);
            var moved = edit.DeepClone();
            moved["owner"] = differentActor.Subject;
            Assert.ThrowsExactly<UnauthorizedAccessException>(() => db.Put("items", null, moved));
        }
        var insert = Row("new", JsonValue.Create(true)!, "new", "hidden");
        insert["owner"] = differentActor.Subject;
        Assert.ThrowsExactly<UnauthorizedAccessException>(() => db.Put("items", null, insert, add: true));
        db.Commit();
    }

    [TestMethod]
    public void OptionalNullAndMissingFieldStatesAreDistinctOnUpdate()
    {
        using var db = new LibraryDb(":memory:", writable: true);
        var schema = Schema(1, WorkspaceIds.New(), WorkspaceIds.New());
        var field = Column("json", update: Conditional(Not(Member(Field("beforeValue"), "present")),
            Member(Field("afterValue"), "present"), Equal(Member(Field("afterValue"), "value"), null)));
        field["optional"] = true;
        schema["tables"]!["items"]!["fields"]!["note"] = field;
        db.Begin([], "readwrite", allowEmpty: true);
        db.EditSchema(new() { ["schema"] = schema, ["init"] = true }, default);
        db.Host(() => { db.Put("items", null, Row("a", JsonValue.Create(true)!, "old", "hidden"), add: true); });
        var setNull = Row("a", JsonValue.Create(true)!, "old");
        setNull["note"] = null;
        db.Put("items", null, setNull);
        Assert.IsTrue(db.Get("items", "a")!.AsObject().ContainsKey("note"));
        Assert.ThrowsExactly<UnauthorizedAccessException>(() => db.Put("items", null, Row("a", JsonValue.Create(true)!, "old")));
        setNull["note"] = "data";
        Assert.ThrowsExactly<UnauthorizedAccessException>(() => db.Put("items", null, setNull));
        db.Commit();
    }

    [TestMethod]
    public void InvalidAccessDeclarationsRollBackAndCanBeRetried()
    {
        Action<JsonObject>[] invalid =
        [
            schema => schema["access"]!["read"] = "allowed",
            schema => schema.GetObject("access").Remove("watch"),
            schema => schema["access"]!["modify"] = new JsonObject { ["status"] = "allowed", ["condition"] = Selector() },
            schema => schema["access"]!["watch"] = new JsonObject { ["status"] = "denied", ["reason"] = 5 },
            schema => schema["access"]!["watch"] = new JsonObject { ["status"] = "conditional", ["condition"] = null },
            schema => schema["access"]!["watch"] = Conditional(new JsonObject { ["op"] = "field", ["name"] = "constructor" }),
            schema => schema["access"]!["watch"] = Conditional(new JsonObject { ["op"] = "field", ["name"] = "actorKind", ["extra"] = true }),
            schema => schema["access"]!["watch"] = Conditional(Equal(new() { ["op"] = "inventory" }, null)),
            schema => schema["access"]!["watch"] = Conditional(Equal(new() { ["op"] = "member", ["name"] = "id", ["source"] = null }, null)),
            schema => schema["access"]!["watch"] = Conditional(Equal(new() { ["op"] = "literal", ["value"] = "host" }, JsonValue.Create("host"))),
            schema => schema["tables"]!["items"]!["access"]!["rows"] = new JsonObject { ["stages"] = new JsonArray() },
            schema => schema["tables"]!["items"]!["access"]!["rows"]!["stages"]![0]!["limit"] = 1,
            schema => schema["tables"]!["items"]!["fields"]!["title"]!["constraints"] = new JsonObject { ["where"] = new JsonArray() }
        ];
        using var db = new LibraryDb(":memory:", writable: true);
        foreach (var change in invalid)
        {
            var schema = Schema(1, WorkspaceIds.New(), WorkspaceIds.New());
            change(schema);
            db.Begin([], "readwrite", allowEmpty: true);
            Assert.ThrowsExactly<ArgumentException>(() => db.EditSchema(new() { ["schema"] = schema, ["init"] = true }, default));
            db.Abort();
            Assert.AreEqual(0, db.Version);
            Assert.IsEmpty(db.Schema().GetObject("stores"));
        }
        db.Begin([], "readwrite", allowEmpty: true);
        db.EditSchema(new() { ["schema"] = Schema(1, WorkspaceIds.New(), WorkspaceIds.New()), ["init"] = true }, default);
        db.Commit();
        Assert.AreEqual(1, db.Version);
    }

    [TestMethod]
    public void MalformedSchemaChangesLeaveAnEmptyLibraryReusable()
    {
        Action<JsonObject, JsonObject>[] invalid =
        [
            (schema, _) => schema["version"] = -1,
            (schema, _) => schema["tables"] = new JsonArray(),
            (schema, _) => schema.Remove("access"),
            (_, table) => table["primaryKey"] = "",
            (_, table) => table["primaryKey"] = "absent",
            (_, table) => table["fields"]!["id"]!["optional"] = true,
            (_, table) => table["fields"]!["id"]!["unique"] = false,
            (_, table) => table["fields"]!["title"]!["type"] = "text",
            (_, table) => table["fields"]!["title"]!.AsObject().Remove("optional"),
            (_, table) => table["fields"]!["title"]!.AsObject().Remove("unique"),
            (_, table) => table["fields"]!["title"]!.AsObject().Remove("constraints"),
            (_, table) => table["fields"]!["a.b"] = Column("string"),
            (_, table) => table["indexes"]![" "] = Index("key", "title"),
            (_, table) => table["indexes"]!["broken"] = new JsonObject { ["kind"] = "key", ["keyPath"] = "title" },
            (_, table) => table["indexes"]!["broken"] = Index("key", "missing"),
            (_, table) =>
            {
                table["fields"]!["title"]!["unique"] = true;
                table["indexes"]!["unique:title"] = Index("key", "secret");
            },
            (_, table) => table["indexes"]!["broken"] = Index("vector", "title"),
            (_, table) => table["indexes"]!["broken"] = Vector(0),
            (_, table) => table["indexes"]!["broken"] = Vector(1.5),
            (_, table) => table["indexes"]!["broken"] = Vector(65537),
            (_, table) => table["indexes"]!["broken"] = Vector(null)
        ];
        using var db = new LibraryDb(":memory:", writable: true);
        var binding = new LibraryAccessBinding("room", WorkspaceIds.New());
        var actor = HarnessExecution.Agent(WorkspaceIds.New(), "chat");
        using var execution = actor.Enter();
        foreach (var change in invalid)
        {
            var schema = Schema(1, binding.Id, actor.Subject);
            change(schema, schema.GetObject("tables").GetObject("items"));
            db.DescribeInvocation("readwrite", binding);
            db.Begin([], "readwrite", allowEmpty: true);
            db.StartInvocation();
            var error = Assert.Throws<Exception>(() =>
                db.EditSchema(new() { ["schema"] = schema, ["init"] = true }, default));
            Assert.IsTrue(error is ArgumentException or InvalidDataException, error.ToString());
            db.Abort();
            Assert.AreEqual(0, db.Version);
            Assert.IsEmpty(db.Schema().GetObject("stores"));
        }
        db.DescribeInvocation("readwrite", binding);
        db.Begin([], "readwrite", allowEmpty: true);
        db.StartInvocation();
        db.EditSchema(new() { ["schema"] = Schema(1, binding.Id, actor.Subject), ["init"] = true }, default);
        db.Commit();
        Assert.AreEqual(1, db.Version);

        static JsonObject Index(string kind, string field) => new()
        {
            ["kind"] = kind, ["keyPath"] = field, ["unique"] = false, ["multiEntry"] = false
        };
        static JsonObject Vector(double? size) => new()
        {
            ["kind"] = "vector", ["keyPath"] = "enabled", ["dimensions"] = size
        };
    }

    [TestMethod]
    public void SchemaLifecycleRejectsOutOfScopeCallsAndKeepsTheLastCommittedRevision()
    {
        using var db = new LibraryDb(":memory:", writable: true);
        var binding = new LibraryAccessBinding("room", WorkspaceIds.New());
        var actor = HarnessExecution.Agent(WorkspaceIds.New(), "chat");
        using var execution = actor.Enter();
        var schema = Schema(1, binding.Id, actor.Subject);
        var table = schema["tables"]!["items"]!.AsObject();
        schema["access"]!["upgrade"] = Rule("allowed");

        Assert.ThrowsExactly<ArgumentException>(() => db.DescribeInvocation("write"));
        Assert.ThrowsExactly<ArgumentException>(() => db.Begin([], "write"));
        Assert.ThrowsExactly<InvalidOperationException>(() => db.InvocationBeginArguments(new(), ""));
        db.Begin([], "readwrite", allowEmpty: true);
        Assert.ThrowsExactly<InvalidOperationException>(() => db.OnCommitting((_, _) => { }));
        db.EditSchema(new() { ["schema"] = schema, ["init"] = true }, default);
        db.Commit();

        db.DescribeInvocation("readwrite", binding);
        db.Begin(["items"], "readwrite");
        db.StartInvocation();
        Assert.ThrowsExactly<UnauthorizedAccessException>(() =>
            db.EditSchema(new() { ["schema"] = schema.DeepClone(), ["init"] = false }, default));
        var invalidRow = Row("a", JsonValue.Create(true)!, "title");
        invalidRow["unknown"] = "value";
        Assert.ThrowsExactly<ArgumentException>(() => db.Put("items", null, invalidRow, add: true));
        db.Abort();

        db.DescribeInvocation("upgrade", binding);
        db.Begin(["items"], "readonly");
        Assert.ThrowsExactly<UnauthorizedAccessException>(db.StartInvocation);
        db.Abort();

        db.DescribeInvocation("upgrade", binding);
        db.Begin(["items"], "readwrite");
        db.StartInvocation();
        var changedKey = table.DeepClone().AsObject();
        changedKey["primaryKey"] = "title";
        changedKey["fields"]!["title"]!["unique"] = true;
        Assert.ThrowsExactly<ArgumentException>(() => db.EditSchema(Edit(new()
        {
            ["table"] = "items", ["definition"] = changedKey
        }), default));
        db.Abort();
        Assert.AreEqual(1, db.Version);

        db.DescribeInvocation("upgrade", binding);
        db.Begin(["items"], "readwrite");
        db.StartInvocation();
        var access = schema.GetObject("access").DeepClone().AsObject();
        access["watch"] = Rule("denied");
        db.EditSchema(Edit(new() { ["access"] = access }), default);
        db.Commit();
        Assert.AreEqual(2, db.Version);
        Assert.ThrowsExactly<UnauthorizedAccessException>(() => db.RequireDeclaredLibraryAction("watch"));

        db.Connection.Execute("INSERT INTO indexes(store,name,options) VALUES(?,?,?)", "missing", "corrupt", "{}");
        db.DescribeInvocation("upgrade", binding);
        db.Begin(["items"], "readwrite");
        Assert.ThrowsExactly<InvalidDataException>(db.StartInvocation);
        db.Abort();
        Assert.AreEqual(2, db.Version);

        using var owner = new MemoryDb(":memory:");
        using var history = LibraryDb.Session(new(owner, history: true, readOnly: true), history: true);
        Assert.ThrowsExactly<UnauthorizedAccessException>(() => history.Begin(["messages"], "readwrite"));
        history.Begin(["messages"], "readonly");
        history.Commit();

        static JsonObject Edit(JsonObject change) => new() { ["edits"] = new JsonArray(change) };
    }

    [TestMethod]
    public async Task StorageByteOperationsRespectAccessAndTypedReadUsesProjectedRows()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            using var fs = new ContainerFS(root.FullName);
            using var storage = new StorageSession(fs, "owner", name => name);
            var pathUrl = fs.Get("owner", fs.Container("owner"), "tables.bin", directory: false, create: true);
            var file = fs.Open("owner", pathUrl, ResourceAccess.Read | ResourceAccess.Write);
            using (var db = new LibraryDb(file.Path, writable: true))
            {
                db.Begin([], "readwrite", allowEmpty: true);
                db.EditSchema(new() { ["schema"] = Schema(1, WorkspaceIds.New(), WorkspaceIds.New()), ["init"] = true }, default);
                db.Host(() => { db.Put("items", null, Row("a", JsonValue.Create(true)!, "old", "hidden recording"), add: true); });
                db.Commit();
            }
            var url = JsonValues.GetText(await storage.Call("containerFS.open", new()
            {
                ["url"] = pathUrl, ["access"] = new JsonArray("read", "write")
            }, default));
            Assert.ThrowsExactly<UnauthorizedAccessException>(() => storage.Read(url));
            Assert.ThrowsExactly<UnauthorizedAccessException>(() => storage.WatchLibrary(url));
            await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(() => storage.Call("library.open", new()
            {
                ["url"] = url, ["scope"] = "readwrite", ["begin"] = true,
                ["actorKind"] = "agent", ["actorId"] = WorkspaceIds.New(), ["scopeKind"] = "room", ["scopeId"] = WorkspaceIds.New()
            }, default));
            await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(() => storage.Call("assets.writeStart", new() { ["url"] = url }, default));
            await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(() => storage.Ripgrep(new()
            {
                ["asset"] = url, ["pattern"] = "hidden recording"
            }, false, storage.Read, default));
            var snapshot = await storage.Call("library.open", new() { ["url"] = url, ["scope"] = "readonly", ["begin"] = true }, default);
            var scope = snapshot.GetString("scopeId");
            var query = LibraryProjectionFixture.Selection("items");
            query["url"] = url;
            query["scopeId"] = scope;
            var result = await storage.Call("library.select", query, default);
            var row = result!.AsArray().Single()!.AsObject();
            Assert.AreEqual("old", row.GetString("title"));
            Assert.IsFalse(row.ContainsKey("secret"));
            await storage.Call("library.commit", new() { ["url"] = url, ["scopeId"] = scope, ["close"] = true }, default);

            var bytes = File.ReadAllBytes(file.Path);
            var raw = LibraryAssetAccess.Protect(new("application/octet-stream", bytes.Length, ct => PluginAssetStore.ReadBytes(bytes, ct)));
            await using var reader = raw.Chunks(default).GetAsyncEnumerator();
            await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(() => reader.MoveNextAsync().AsTask());
        }
        finally { root.Delete(true); }
    }

    [TestMethod]
    public void PermissiveSchemaCannotOverrideAHostRestrictedStoreOrField()
    {
        using var db = new LibraryDb(":memory:", writable: true);
        var room = WorkspaceIds.New();
        var actor = HarnessExecution.Agent(WorkspaceIds.New(), "chat");
        using var execution = actor.Enter();
        var schema = Schema(1, room, actor.Subject);
        var items = schema["tables"]!["items"]!;
        items["fields"]!["secret"]!["access"]!["read"] = Rule("allowed");
        items["fields"]!["secret"]!["access"]!["update"] = Rule("allowed");
        db.Begin([], "readwrite", allowEmpty: true);
        db.EditSchema(new() { ["schema"] = schema, ["init"] = true }, default);
        db.Host(() => { db.Put("items", null, Row("a", JsonValue.Create(true)!, "old", "host hidden"), add: true); });
        db.Commit();

        var managedShape = JsonValues.ParseObject("""
            {"type":"object","properties":{"secret":{"type":"string"}}}
            """);
        var store = new LibraryStorePolicy(managedShape, new LibraryAccessRule(["chat", "env"], ["env"]),
            new Dictionary<string, LibraryFieldPolicy> { ["secret"] = new(["env"], ["env"]) });
        db.ConfigurePolicy(new LibraryPolicy(new Dictionary<string, LibraryStorePolicy> { ["items"] = store }), "chat");
        db.DescribeInvocation("readwrite", new("room", room));
        db.Begin(["items"], "readwrite");
        db.StartInvocation();
        Assert.IsFalse(db.Get("items", "a")!.AsObject().ContainsKey("secret"));
        Assert.ThrowsExactly<UnauthorizedAccessException>(() => db.Put("items", null, Row("a", JsonValue.Create(true)!, "permitted")));
        db.Abort();
    }
}
