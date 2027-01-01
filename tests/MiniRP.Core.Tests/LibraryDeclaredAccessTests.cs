using System.Text.Json.Nodes;
using MiniRP.Desktop;

namespace MiniRP.Core.Tests;

[TestClass]
public sealed partial class LibraryDeclaredAccessTests
{
    private static JsonObject Rule(string status) => new() { ["status"] = status };

    private static JsonObject Field(string name) => new() { ["op"] = "field", ["name"] = name };

    private static JsonObject Member(JsonObject source, string name) => new() { ["op"] = "member", ["source"] = source, ["name"] = name };

    private static JsonObject Equal(JsonObject expression, JsonNode? value) => new()
    {
        ["op"] = "eq", ["left"] = expression,
        ["right"] = new JsonObject { ["op"] = "literal", ["value"] = value }
    };

    private static JsonObject Selector(params JsonObject[] predicates) => new()
    {
        ["stages"] = new JsonArray(new JsonObject
        {
            ["where"] = new JsonArray(predicates), ["order"] = new JsonArray(), ["offset"] = 0
        })
    };

    private static JsonObject Conditional(params JsonObject[] predicates) => new() { ["status"] = "conditional", ["condition"] = Selector(predicates) };

    private static JsonObject Row(string id, JsonNode enabled, string title, string? secret = null)
    {
        var row = new JsonObject { ["id"] = id, ["enabled"] = enabled, ["title"] = title };
        if (secret is not null) row["secret"] = secret;
        return row;
    }

    private static JsonObject Schema(int version, string room, string actor, bool watch = true)
    {
        return new()
        {
            ["version"] = version,
            ["access"] = new JsonObject
            {
                ["read"] = Rule("allowed"), ["upgrade"] = Rule("denied"),
                ["modify"] = Conditional(Equal(Field("actorId"), JsonValue.Create(actor)),
                    Equal(Field("scopeKind"), JsonValue.Create("room")), Equal(Field("scopeId"), JsonValue.Create(room))),
                ["watch"] = watch ? Conditional(Equal(Field("scopeKind"), JsonValue.Create("room"))) : Rule("denied")
            },
            ["tables"] = new JsonObject
            {
                ["items"] = new JsonObject
                {
                    ["primaryKey"] = "id",
                    ["indexes"] = new JsonObject(),
                    ["access"] = new JsonObject
                    {
                        ["read"] = Rule("allowed"), ["insert"] = Rule("allowed"), ["update"] = Rule("allowed"),
                        ["remove"] = Rule("allowed"), ["removeAll"] = Rule("denied"),
                        ["rows"] = Selector(Equal(Field("enabled"), JsonValue.Create(true)))
                    },
                    ["fields"] = new JsonObject
                    {
                        ["id"] = Column("string", unique: true),
                        ["enabled"] = Column("json"),
                        ["secret"] = Column("string", read: Rule("denied"), insert: Rule("denied"), update: Rule("denied")),
                        ["title"] = Column("string", update: Conditional(
                            Equal(Member(Field("beforeValue"), "present"), JsonValue.Create(true)),
                            Equal(Member(Field("afterValue"), "value"), JsonValue.Create("permitted"))))
                    }
                }
            }
        };
    }

    private static JsonObject Column(string kind, JsonObject? read = null, JsonObject? insert = null, JsonObject? update = null, bool unique = false) =>
        new()
        {
            ["type"] = kind, ["optional"] = false, ["unique"] = unique, ["constraints"] = null,
            ["access"] = new JsonObject { ["read"] = read ?? Rule("allowed"), ["insert"] = insert ?? Rule("allowed"), ["update"] = update ?? Rule("allowed") }
        };

    [TestMethod]
    public void RowFenceUsesBothValuesAndNestedFieldConditionsUseAuthenticatedBinding()
    {
        using var db = new LibraryDb(":memory:", writable: true);
        var room = WorkspaceIds.New();
        var actor = HarnessExecution.Agent(WorkspaceIds.New(), "chat");
        var schema = Schema(1, room, actor.Subject);
        schema["tables"]!["items"]!["indexes"]!["bySecret"] = new JsonObject
        {
            ["kind"] = "key", ["keyPath"] = "secret", ["unique"] = false, ["multiEntry"] = false
        };
        db.Begin([], "readwrite", allowEmpty: true);
        db.EditSchema(new() { ["schema"] = schema, ["init"] = true }, default);
        db.Host(() =>
        {
            db.Put("items", null, Row("a", JsonValue.Create(true)!, "old", "hidden"), add: true);
            db.Put("items", null, Row("z", JsonValue.Create(1)!, "false boolean", "hidden"), add: true);
        });
        db.Commit();

        using var execution = actor.Enter();
        Assert.ThrowsExactly<UnauthorizedAccessException>(() => db.DescribeInvocation("readwrite", new("preset", room)));
        var scope = db.DescribeInvocation("readwrite", new("room", room));
        Assert.IsFalse(scope.GetObject("stores").GetObject("items").GetObject("fields").ContainsKey("secret"));
        db.Begin(["items"], "readwrite");
        db.StartInvocation();
        Assert.AreEqual(1, db.Scan("items", new()).Count);
        Assert.AreEqual(1L, db.Scan("items", new(), count: true).Single()!.GetValue<long>());
        Assert.IsEmpty(db.Scan("items", new() { ["index"] = "bySecret" }));
        Assert.IsNull(db.Get("items", "z"));
        Assert.IsFalse(db.Get("items", "a")!.AsObject().ContainsKey("secret"));
        Assert.ThrowsExactly<UnauthorizedAccessException>(() => db.Put("items", null, Row("a", JsonValue.Create(true)!, "forbidden")));
        Assert.ThrowsExactly<UnauthorizedAccessException>(() => db.Put("items", null, Row("a", JsonValue.Create(false)!, "permitted")));
        Assert.ThrowsExactly<UnauthorizedAccessException>(() => db.Put("items", null, Row("z", JsonValue.Create(true)!, "permitted")));
        Assert.ThrowsExactly<UnauthorizedAccessException>(() => db.Clear("items"));
        db.Put("items", null, Row("a", JsonValue.Create(true)!, "permitted"));
        Assert.AreEqual("hidden", db.Host(() => db.Get("items", "a")).GetString("secret"));
        db.Commit();
    }

    [TestMethod]
    public async Task RawFileAccessAndExistingWatchRespectUpdatedRules()
    {
        var path = Path.Combine(Path.GetTempPath(), "minirp-acl-" + WorkspaceIds.New() + ".library");
        try
        {
            var room = WorkspaceIds.New();
            var actor = HarnessExecution.Agent(WorkspaceIds.New(), "chat");
            using var execution = actor.Enter();
            var context = LibraryAccessContext.Capture(new("room", room));
            using (var db = new LibraryDb(path, writable: true))
            {
                db.Begin([], "readwrite", allowEmpty: true);
                db.EditSchema(new() { ["schema"] = Schema(1, room, actor.Subject), ["init"] = true }, default);
                db.Commit();
            }
            LibraryDb.RequireDeclaredWatch(path, context);
            Assert.ThrowsExactly<UnauthorizedAccessException>(() => LibraryDb.RequireDeclaredWatch(path, LibraryAccessContext.Capture(new("preset", room))));
            Assert.ThrowsExactly<UnauthorizedAccessException>(() => LibraryDb.RequireRawAccess(path));
            using var bridge = new AgentLibraryBridge((_, _) => Task.FromResult(new AgentLibraryBridge.Resource([], ReadOnlyPath: path,
                AccessBinding: new("room", room))));
            var watch = await bridge.Watch("minirp://assets/fixture/room", default);
            watch.Authorize(null);

            using (var db = new LibraryDb(path, writable: true))
            {
                db.Begin(["items"], "readwrite");
                db.EditSchema(new() { ["schema"] = Schema(2, room, actor.Subject, watch: false), ["init"] = false }, default);
                db.Commit();
            }
            Assert.ThrowsExactly<UnauthorizedAccessException>(() => LibraryDb.RequireDeclaredWatch(path, context));
            Assert.ThrowsExactly<UnauthorizedAccessException>(() => watch.Authorize(null));
        }
        finally { File.Delete(path); }
    }

    [TestMethod]
    public void ConstraintsPermitRawReadingAndProtectTheExistingFileFromRawReplacement()
    {
        var path = Path.Combine(Path.GetTempPath(), "minirp-constraints-" + WorkspaceIds.New() + ".library");
        try
        {
            using var db = new LibraryDb(path, writable: true);
            var schema = Schema(1, WorkspaceIds.New(), WorkspaceIds.New());
            foreach (var operation in new[] { "modify", "upgrade", "watch" }) schema["access"]![operation] = Rule("allowed");
            var table = schema["tables"]!["items"]!;
            table["access"]!["removeAll"] = Rule("allowed");
            table["access"]!["rows"] = Selector();
            foreach (var (_, field) in table["fields"]!.AsObject())
                foreach (var operation in new[] { "read", "insert", "update" }) field!["access"]![operation] = Rule("allowed");
            table["fields"]!["title"]!["constraints"] = Selector(Equal(new() { ["op"] = "value" }, JsonValue.Create("accepted")));
            db.Begin([], "readwrite", allowEmpty: true);
            db.EditSchema(new() { ["schema"] = schema, ["init"] = true }, default);
            db.Commit();

            LibraryDb.RequireRawAccess(path);
            Assert.ThrowsExactly<UnauthorizedAccessException>(() => LibraryDb.RequireRawAccess(path, write: true));
            db.Begin(["items"], "readwrite");
            Assert.ThrowsExactly<ArgumentException>(() => db.Put("items", null,
                Row("a", JsonValue.Create(true)!, "invalid", "safe"), add: true));
            db.Put("items", null, Row("a", JsonValue.Create(true)!, "accepted", "safe"), add: true);
            db.Commit();
        }
        finally { File.Delete(path); }
    }
}
