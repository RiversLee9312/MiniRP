using System.Text.Json.Nodes;

namespace MiniRP.Core.Tests;

[TestClass]
public sealed partial class LibraryPolicyTests
{
    private static JsonObject RecordSchema() => new()
    {
        ["type"] = "object",
        ["additionalProperties"] = false,
        ["required"] = new JsonArray("title", "body"),
        ["properties"] = new JsonObject
        {
            ["title"] = new JsonObject { ["type"] = "string", ["minLength"] = 1, ["maxLength"] = 80 },
            ["body"] = new JsonObject { ["type"] = "string", ["minLength"] = 1 },
            ["secret"] = new JsonObject { ["type"] = "string" },
            ["tags"] = new JsonObject
            {
                ["type"] = "array",
                ["items"] = new JsonObject { ["type"] = "string" }
            },
            ["vector"] = new JsonObject
            {
                ["type"] = "array",
                ["minItems"] = 2,
                ["maxItems"] = 2,
                ["items"] = new JsonObject { ["type"] = "number" }
            },
            ["secretVector"] = new JsonObject
            {
                ["type"] = "array",
                ["minItems"] = 2,
                ["maxItems"] = 2,
                ["items"] = new JsonObject { ["type"] = "number" }
            }
        }
    };

    private static LibraryPolicy Policy(bool auxiliary = true)
    {
        var stores = new Dictionary<string, LibraryStorePolicy>
        {
            ["notes"] = new(RecordSchema(),
                new LibraryAccessRule(["chat", "env", "editor", "writer"], ["env", "editor", "writer"]),
                new Dictionary<string, LibraryFieldPolicy>
                {
                    ["secret"] = new(["env", "editor"], ["env"]),
                    ["secretVector"] = new(["env", "editor"], ["env"])
                })
        };
        if (auxiliary)
        {
            var objectSchema = new JsonObject { ["type"] = "object" };
            var env = new LibraryAccessRule(["env"], ["env"]);
            stores["private"] = new(objectSchema, env);
            stores["secret"] = new(objectSchema, env);
        }
        return new LibraryPolicy(stores);
    }

    private static void Populate(LibraryDb db, bool auxiliary)
    {
        db.Begin([], "versionchange", 1);
        db.CreateStore("notes", new());
        if (auxiliary)
        {
            db.CreateStore("private", new());
            db.CreateStore("secret", new());
            db.CreateStore("unlisted", new());
        }
        db.CreateIndex("notes", "title", new() { ["keyPath"] = "title", ["unique"] = true });
        db.CreateIndex("notes", "secretText", new() { ["keyPath"] = "secret" });
        db.CreateIndex("notes", "tags", new() { ["keyPath"] = "tags", ["multiEntry"] = true });
        db.CreateIndex("notes", "vector", new() { ["keyPath"] = "vector", ["dimensions"] = 2 });
        db.CreateIndex("notes", "secretVector", new() { ["keyPath"] = "secretVector", ["dimensions"] = 2 });
        db.Put("notes", "note", new JsonObject
        {
            ["title"] = "Visible title",
            ["body"] = "visible body",
            ["secret"] = "hidden phrase",
            ["tags"] = new JsonArray("a", "b"),
            ["vector"] = new JsonArray(1, 0),
            ["secretVector"] = new JsonArray(0, 1)
        });
        db.Put("notes", "other", new JsonObject
        {
            ["title"] = "Another title",
            ["body"] = "another visible"
        });
        if (auxiliary)
        {
            db.Put("private", "p", new JsonObject { ["value"] = "room secret" });
            db.Put("secret", "s", new JsonObject { ["value"] = "hidden store" });
            db.Put("unlisted", "u", new JsonObject { ["value"] = "undeclared store" });
        }
        db.Commit();
    }

    private static byte[] ManagedImage(bool auxiliary = false)
    {
        using var db = new LibraryDb(":memory:", true);
        Populate(db, auxiliary);
        return db.Image();
    }

    [TestMethod]
    public void DeclarativePolicyRejectsIncompleteOrUnsupportedRules()
    {
        var access = new LibraryAccessRule(["env"], ["env"]);
        Assert.ThrowsExactly<ArgumentException>(() =>
            new LibraryStorePolicy(new JsonObject(), access));
        Assert.ThrowsExactly<ArgumentException>(() => new LibraryStorePolicy(new JsonObject
        {
            ["type"] = "object",
            ["patternProperties"] = new JsonObject()
        }, access));
        Assert.ThrowsExactly<ArgumentException>(() => new LibraryStorePolicy(new JsonObject
        {
            ["type"] = "object",
            ["properties"] = new JsonObject { ["title"] = new JsonObject { ["type"] = "string" } }
        }, access, new Dictionary<string, LibraryFieldPolicy> { ["body"] = new(["env"]) }));
        Assert.ThrowsExactly<ArgumentException>(() => new LibraryAccessRule(["env"], ["chat"]));
        Assert.ThrowsExactly<ArgumentException>(() => new LibraryStorePolicy(new JsonObject
        {
            ["type"] = "object",
            ["properties"] = new JsonObject { ["secret"] = new JsonObject { ["type"] = "string" } }
        }, access, new Dictionary<string, LibraryFieldPolicy>
        {
            ["secret"] = new(["env"], ["chat"])
        }));
        foreach (var rootType in new JsonNode[]
        {
            JsonValue.Create("string"),
            new JsonArray("object", "null")
        })
            Assert.ThrowsExactly<ArgumentException>(() => new LibraryStorePolicy(new JsonObject
            {
                ["type"] = rootType.DeepClone(),
                ["properties"] = new JsonObject { ["secret"] = new JsonObject { ["type"] = "string" } }
            }, access, new Dictionary<string, LibraryFieldPolicy>
            {
                ["secret"] = new(["env"], ["env"])
            }));
        Assert.ThrowsExactly<ArgumentException>(() => new LibraryPolicy(
            new Dictionary<string, LibraryStorePolicy> { [""] = new(new JsonObject { ["type"] = "object" }, access) }));
        var parsed = JsonValues.ParseObject("""
            {"type":"object","additionalProperties":false,"required":["title"],
             "properties":{"title":{"type":"string","minLength":2,"maxLength":4}}}
            """);
        _ = new LibraryStorePolicy(parsed, access);
        Assert.ThrowsExactly<ArgumentException>(() =>
            LibraryRecordSchema.Validate(new JsonObject { ["title"] = "a" }, parsed, "notes"));
        LibraryRecordSchema.Validate(new JsonObject { ["title"] = "ok" }, parsed, "notes");
        using var db = new LibraryDb(":memory:", true);
        db.Begin([], "versionchange", 1);
        db.CreateStore("notes", new());
        db.Commit();
        Assert.ThrowsExactly<ArgumentException>(() => db.ConfigurePolicy(Policy(), "*"));
        db.ConfigurePolicy(Policy(), "env");
        db.Begin(["notes"], "readonly");
        Assert.ThrowsExactly<InvalidOperationException>(() => db.ConfigurePolicy(Policy(), "chat"));
        db.Commit();
    }

    [TestMethod]
    public void ManagedReadsMaskFieldsAndKeepSearchAndIndexPathsClosed()
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            var path = Path.Combine(folder.FullName, "managed.library");
            using (var db = new LibraryDb(path, true)) Populate(db, auxiliary: true);
            var policy = Policy();
            using (var db = new LibraryDb(path, false))
            {
                db.ConfigurePolicy(policy, "chat");
                db.Begin(["notes"], "readonly");
                var note = db.Get("notes", "note")!.AsObject();
                Assert.IsFalse(note.ContainsKey("secret"));
                Assert.IsFalse(note.ContainsKey("secretVector"));
                Assert.AreEqual("Visible title", note.GetString("title"));
                var schema = db.Schema().GetObject("stores");
                Assert.IsTrue(schema.ContainsKey("notes"));
                Assert.IsFalse(schema.ContainsKey("private"));
                Assert.IsFalse(schema.ContainsKey("secret"));
                Assert.IsFalse(schema.ContainsKey("unlisted"));
                Assert.AreEqual(1, schema.Count);
                var fields = schema.GetObject("notes").GetObject("fields");
                Assert.AreEqual("string", fields["title"].GetString("type"));
                Assert.IsFalse(fields["title"].GetBoolean("optional", true));
                Assert.IsTrue(fields["tags"].GetBoolean("optional"));
                Assert.IsFalse(fields.ContainsKey("secret"));
                Assert.IsFalse(fields.ContainsKey("secretVector"));
                var indexes = schema.GetObject("notes").GetObject("indexes");
                Assert.IsTrue(indexes.ContainsKey("title"));
                Assert.IsTrue(indexes.ContainsKey("tags"));
                Assert.IsFalse(indexes.ContainsKey("secretText"));
                Assert.IsFalse(indexes.ContainsKey("secretVector"));
                Assert.AreEqual(3, indexes.Count);
                Assert.IsEmpty(db.Scan("notes", new() { ["query"] = "hidden" }));
                Assert.AreEqual(0L, db.Scan("notes", new() { ["query"] = "hidden phrase" }, true)[0]!.GetValue<long>());
                var visible = db.Scan("notes", new() { ["query"] = "visible" });
                Assert.HasCount(2, visible);
                Assert.IsTrue(visible.All(row => !row!.GetObject("value").ContainsKey("secret")));
                var page = db.Scan("notes", new() { ["query"] = "visible", ["limit"] = 1, ["offset"] = 1 });
                Assert.HasCount(1, page);
                Assert.AreEqual("other", page[0]!.GetString("primaryKey"));
                var indexed = db.Scan("notes", new()
                {
                    ["index"] = "title",
                    ["query"] = "visible",
                    ["only"] = "Visible title"
                });
                Assert.HasCount(1, indexed);
                Assert.AreEqual("Visible title", indexed[0]!.GetString("key"));
                Assert.AreEqual("note", indexed[0]!.GetString("primaryKey"));
                Assert.IsFalse(indexed[0]!.GetObject("value").ContainsKey("secret"));
                var hiddenIndex = Assert.ThrowsExactly<UnauthorizedAccessException>(() =>
                    db.Scan("notes", new() { ["index"] = "secretText" }));
                Assert.ThrowsExactly<UnauthorizedAccessException>(() =>
                    db.Scan("notes", new() { ["index"] = "secretVector" }));
                var unknownIndex = Assert.ThrowsExactly<UnauthorizedAccessException>(() =>
                    db.Scan("notes", new() { ["index"] = "missingIndex" }));
                Assert.AreEqual(hiddenIndex.Message, unknownIndex.Message);
                var near = db.ReadSelection(LibraryProjectionFixture.VectorRanking("notes", "vector", new JsonArray(1, 0)), default);
                Assert.AreEqual("note", near.Single().GetString("key"));
                Assert.IsFalse(near.Single().GetObject("value").ContainsKey("secret"));
                Assert.AreEqual(1d, near.Single()!["score"]!.GetValue<double>());
                var hidden = db.ReadSelection(LibraryProjectionFixture.VectorRanking("notes", "secretVector", new JsonArray(0, 1), 2), default);
                var missing = db.ReadSelection(LibraryProjectionFixture.VectorRanking("notes", "missingVector", new JsonArray(0, 1), 2), default);
                Assert.HasCount(2, hidden);
                Assert.IsTrue(hidden.All(item => item!["score"] is null));
                Assert.IsTrue(JsonNode.DeepEquals(missing, hidden));
                Assert.ThrowsExactly<UnauthorizedAccessException>(() => db.Image());
                db.Commit();
            }
            using (var env = new LibraryDb(path, false))
            {
                env.ConfigurePolicy(policy, "env");
                env.Begin(["notes", "private", "secret"], "readonly");
                Assert.AreEqual("hidden phrase", env.Get("notes", "note")!.GetString("secret"));
                Assert.HasCount(1, env.Scan("notes", new() { ["query"] = "hidden phrase" }));
                Assert.IsTrue(env.Schema().GetObject("stores").GetObject("notes").GetObject("indexes")
                    .ContainsKey("secretText"));
                Assert.ThrowsExactly<UnauthorizedAccessException>(() => env.Image());
                env.Commit();
            }
            using (var denied = new LibraryDb(path, false))
            {
                denied.ConfigurePolicy(policy, "chat");
                var hiddenStore = Assert.ThrowsExactly<UnauthorizedAccessException>(() =>
                    denied.Begin(["private"], "readonly"));
                var secretStore = Assert.ThrowsExactly<UnauthorizedAccessException>(() =>
                    denied.Begin(["secret"], "readonly"));
                var undeclaredStore = Assert.ThrowsExactly<UnauthorizedAccessException>(() =>
                    denied.Begin(["unlisted"], "readonly"));
                var unknownStore = Assert.ThrowsExactly<UnauthorizedAccessException>(() =>
                    denied.Begin(["missing"], "readonly"));
                Assert.AreEqual(hiddenStore.Message, secretStore.Message);
                Assert.AreEqual(hiddenStore.Message, undeclaredStore.Message);
                Assert.AreEqual(hiddenStore.Message, unknownStore.Message);
                Assert.ThrowsExactly<UnauthorizedAccessException>(() => denied.Begin(["notes"], "versionchange"));
            }
        }
        finally { folder.Delete(true); }
    }

    [TestMethod]
    public void ManagedKeysOnlyScanReturnsPrimaryKeysWithoutReadingValuesAndEnforcesFieldRules()
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            var path = Path.Combine(folder.FullName, "managed.library");
            using (var db = new LibraryDb(path, true)) Populate(db, auxiliary: true);
            using (var db = new LibraryDb(path, false))
            {
                db.ConfigurePolicy(Policy(), "chat");
                db.Begin(["notes"], "readonly");
                var keys = db.Scan("notes", new() { ["keysOnly"] = true });
                CollectionAssert.AreEqual(new[] { "note", "other" },
                    keys.Select(row => row!["primaryKey"]!.GetValue<string>()).ToArray());
                Assert.IsTrue(keys.All(row => !row!.AsObject().ContainsKey("value")));
                var indexed = db.Scan("notes", new()
                {
                    ["index"] = "title", ["keysOnly"] = true, ["only"] = "Visible title"
                });
                Assert.HasCount(1, indexed);
                Assert.AreEqual("Visible title", indexed[0]!["key"]!.GetValue<string>());
                Assert.AreEqual("note", indexed[0]!["primaryKey"]!.GetValue<string>());
                Assert.IsFalse(indexed[0]!.AsObject().ContainsKey("value"));
                Assert.ThrowsExactly<UnauthorizedAccessException>(() =>
                    db.Scan("notes", new() { ["index"] = "secretText", ["keysOnly"] = true }));
                db.Commit();
            }
            using (var db = new LibraryDb(path, true))
            {
                db.Connection.Execute("UPDATE records SET value='not-json' WHERE store='notes'");
                db.Begin(["notes"], "readonly");
                Assert.Throws<System.Text.Json.JsonException>(() => db.Scan("notes", new() { ["only"] = "note" }));
                var keys = db.Scan("notes", new() { ["keysOnly"] = true });
                Assert.HasCount(2, keys);
                Assert.IsTrue(keys.All(row => !row!.AsObject().ContainsKey("value")));
                db.Commit();
            }
            var keyedPath = Path.Combine(folder.FullName, "keyed.library");
            using (var db = new LibraryDb(keyedPath, true))
            {
                db.Begin([], "versionchange", 1);
                db.CreateStore("keyed", new() { ["keyPath"] = "secret" });
                db.Put("keyed", null, new JsonObject { ["secret"] = "id", ["body"] = "value" });
                db.Commit();
            }
            var schema = new JsonObject
            {
                ["type"] = "object",
                ["properties"] = new JsonObject
                {
                    ["secret"] = new JsonObject { ["type"] = "string" },
                    ["body"] = new JsonObject { ["type"] = "string" }
                }
            };
            var keyedPolicy = new LibraryPolicy(new Dictionary<string, LibraryStorePolicy>
            {
                ["keyed"] = new((JsonObject)schema.DeepClone(), new(["chat"], ["chat"]),
                    new Dictionary<string, LibraryFieldPolicy> { ["secret"] = new(["env"], ["env"]) })
            });
            using (var keyed = new LibraryDb(keyedPath, false))
            {
                keyed.ConfigurePolicy(keyedPolicy, "chat");
                keyed.Begin(["keyed"], "readonly");
                Assert.ThrowsExactly<UnauthorizedAccessException>(() => keyed.Scan("keyed", new() { ["keysOnly"] = true }));
                keyed.Abort();
            }
        }
        finally { folder.Delete(true); }
    }

    [TestMethod]
    public void ManagedWritesValidateRecordsEnforceFieldRightsAndRollbackRejectedOperations()
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            var path = Path.Combine(folder.FullName, "managed.library");
            using (var db = new LibraryDb(path, true)) Populate(db, auxiliary: true);
            var policy = Policy();
            using (var db = new LibraryDb(path, true))
            {
                db.ConfigurePolicy(policy, "editor");
                db.Begin(["notes"], "readwrite");
                Assert.ThrowsExactly<ArgumentException>(() => db.Put("notes", "missing-body",
                    new JsonObject { ["title"] = "No body" }));
                Assert.IsNull(db.Get("notes", "missing-body"));
                Assert.ThrowsExactly<ArgumentException>(() => db.Put("notes", "extra",
                    new JsonObject { ["title"] = "Extra", ["body"] = "Body", ["unknown"] = true }));
                Assert.IsNull(db.Get("notes", "extra"));
                Assert.ThrowsExactly<UnauthorizedAccessException>(() => db.Put("notes", "note",
                    new JsonObject { ["title"] = "Changed", ["body"] = "Body", ["secret"] = "changed" }));
                Assert.ThrowsExactly<ArgumentException>(() =>
                    db.Put("notes", "note", JsonValue.Create("scalar")));
                Assert.AreEqual("hidden phrase", db.Get("notes", "note")!.GetString("secret"));
                db.Put("notes", "note", new JsonObject
                {
                    ["title"] = "Edited",
                    ["body"] = "Body edited",
                    ["secret"] = "hidden phrase"
                });
                var kept = db.Get("notes", "note")!.AsObject();
                Assert.AreEqual("Edited", kept.GetString("title"));
                Assert.AreEqual("hidden phrase", kept.GetString("secret"));
                Assert.IsFalse(kept.ContainsKey("tags"));
                Assert.ThrowsExactly<InvalidOperationException>(() => db.Put("notes", "other",
                    new JsonObject { ["title"] = "Edited", ["body"] = "Conflict" }));
                Assert.AreEqual("Edited", db.Get("notes", "note")!.GetString("title"));
                Assert.AreEqual("Another title", db.Get("notes", "other")!.GetString("title"));
                Assert.HasCount(1, db.Scan("notes", new() { ["index"] = "title", ["only"] = "Edited" }));
                Assert.HasCount(1, db.Scan("notes", new() { ["index"] = "title", ["only"] = "Another title" }));
                Assert.ThrowsExactly<UnauthorizedAccessException>(() => db.Put("notes", "new",
                    new JsonObject { ["title"] = "New", ["body"] = "New body", ["secret"] = "not allowed" }));
                Assert.IsNull(db.Get("notes", "new"));
                db.Put("notes", "new", new JsonObject { ["title"] = "New", ["body"] = "New body" });
                Assert.ThrowsExactly<UnauthorizedAccessException>(() => db.Delete("notes", "note"));
                Assert.ThrowsExactly<UnauthorizedAccessException>(() => db.Clear("notes"));
                Assert.IsNotNull(db.Get("notes", "note"));
                db.Delete("notes", "other");
                Assert.IsNull(db.Get("notes", "other"));
                Assert.ThrowsExactly<UnauthorizedAccessException>(() => db.Upgrade(2));
                db.Commit();
                Assert.ThrowsExactly<UnauthorizedAccessException>(() => db.Begin([], "versionchange", 2));
                Assert.IsFalse(db.IsWriting);
            }
            using (var raw = new LibraryDb(path, false))
            {
                raw.Begin(["notes"], "readonly");
                var stored = raw.Get("notes", "note")!.AsObject();
                Assert.AreEqual("Edited", stored.GetString("title"));
                Assert.AreEqual("Body edited", stored.GetString("body"));
                Assert.AreEqual("hidden phrase", stored.GetString("secret"));
                Assert.AreEqual("New body", raw.Get("notes", "new")!.GetString("body"));
                Assert.IsNull(raw.Get("notes", "other"));
                raw.Commit();
            }
            using (var schema = new LibraryDb(path, true))
            {
                schema.ConfigurePolicy(policy, "env");
                schema.Begin(["notes"], "readwrite");
                Assert.ThrowsExactly<UnauthorizedAccessException>(() => schema.Upgrade(2));
                Assert.ThrowsExactly<UnauthorizedAccessException>(() => schema.CreateStore("extra", new()));
                Assert.ThrowsExactly<UnauthorizedAccessException>(() => schema.DeleteStore("notes"));
                Assert.ThrowsExactly<UnauthorizedAccessException>(() =>
                    schema.CreateIndex("notes", "extra", new() { ["keyPath"] = "title" }));
                Assert.ThrowsExactly<UnauthorizedAccessException>(() => schema.DeleteIndex("notes", "title"));
                schema.Abort();
            }
        }
        finally { folder.Delete(true); }
    }

    [TestMethod]
    public void ManagedCommitRevisionObservationExcludeRejectedOperations()
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            var path = Path.Combine(folder.FullName, "observed.library");
            using var db = new LibraryDb(path, true);
            Populate(db, auxiliary: false);
            db.ConfigurePolicy(Policy(auxiliary: false), "editor");
            var revisions = new List<string>();
            db.ObserveCommits(revisions.Add);
            db.Begin(["notes"], "readwrite");
            Assert.ThrowsExactly<ArgumentException>(() => db.Put("notes", "bad",
                new JsonObject { ["title"] = "Only title" }));
            db.Commit();
            Assert.IsEmpty(revisions);
            db.Begin(["notes"], "readwrite");
            Assert.ThrowsExactly<InvalidOperationException>(() => db.Put("notes", "other",
                new JsonObject { ["title"] = "Visible title", ["body"] = "Conflict" }));
            db.Commit();
            Assert.IsEmpty(revisions);
            db.Begin(["notes"], "readwrite");
            db.Put("notes", "edited", new JsonObject { ["title"] = "Another valid", ["body"] = "Body" });
            db.Commit();
            Assert.HasCount(1, revisions);
            var feed = db.ReadObservation();
            Assert.IsNotNull(feed);
            Assert.AreEqual(revisions[0], feed.Events.Last().Revision);
            db.Begin(["notes"], "readwrite");
            db.Put("notes", "second", new JsonObject { ["title"] = "Second valid", ["body"] = "Body" });
            Assert.ThrowsExactly<InvalidOperationException>(() => db.Put("notes", "conflict",
                new JsonObject { ["title"] = "Second valid", ["body"] = "Conflict" }));
            db.Commit();
            Assert.HasCount(2, revisions);
            db.Begin(["notes"], "readonly");
            Assert.AreEqual("Second valid", db.Get("notes", "second")!.GetString("title"));
            Assert.IsNull(db.Get("notes", "conflict"));
            db.Commit();
            feed = db.ReadObservation();
            Assert.IsNotNull(feed);
            Assert.AreEqual(revisions[1], feed.Events.Last().Revision);
        }
        finally { folder.Delete(true); }
    }
}
