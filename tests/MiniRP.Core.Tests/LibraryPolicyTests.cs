using System.Text.Json.Nodes;

namespace MiniRP.Core.Tests;

[TestClass]
public sealed class LibraryPolicyTests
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
                var near = db.Nearest("notes", "vector", new JsonArray(1, 0), 1, default);
                Assert.AreEqual("note", near[0]!.GetString("key"));
                Assert.IsFalse(near[0]!.GetObject("value").ContainsKey("secret"));
                Assert.ThrowsExactly<UnauthorizedAccessException>(() =>
                    db.Nearest("notes", "secretVector", new JsonArray(0, 1), 1, default));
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

    [TestMethod]
    public void ManagedInlineKeyLookupsRequireKeyFieldReadAccess()
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            var path = Path.Combine(folder.FullName, "inline.library");
            using (var db = new LibraryDb(path, true))
            {
                db.Begin([], "versionchange", 1);
                db.CreateStore("notes", new() { ["keyPath"] = "id" });
                db.CreateIndex("notes", "title", new() { ["keyPath"] = "title" });
                db.Put("notes", null, new JsonObject
                {
                    ["id"] = "n1",
                    ["title"] = "Title",
                    ["body"] = "Body",
                    ["secret"] = "Hidden"
                });
                db.Commit();
            }
            var schema = new JsonObject
            {
                ["type"] = "object",
                ["additionalProperties"] = false,
                ["required"] = new JsonArray("id", "title", "body"),
                ["properties"] = new JsonObject
                {
                    ["id"] = new JsonObject { ["type"] = "string" },
                    ["title"] = new JsonObject { ["type"] = "string" },
                    ["body"] = new JsonObject { ["type"] = "string" },
                    ["secret"] = new JsonObject { ["type"] = "string" }
                }
            };
            var policy = new LibraryPolicy(new Dictionary<string, LibraryStorePolicy>
            {
                ["notes"] = new(schema, new LibraryAccessRule(["chat", "env", "writer"], ["env", "writer"]),
                    new Dictionary<string, LibraryFieldPolicy>
                    {
                        ["id"] = new(["env"], ["env"]),
                        ["secret"] = new(["env"], ["env"])
                    })
            });
            using (var writer = new LibraryDb(path, true))
            {
                writer.ConfigurePolicy(policy, "writer");
                writer.Begin(["notes"], "readwrite");
                Assert.ThrowsExactly<UnauthorizedAccessException>(() =>
                    writer.Get("notes", JsonValue.Create("n1")));
                Assert.ThrowsExactly<UnauthorizedAccessException>(() =>
                    writer.Delete("notes", JsonValue.Create("n1")));
                Assert.ThrowsExactly<UnauthorizedAccessException>(() => writer.Scan("notes", new()));
                Assert.ThrowsExactly<UnauthorizedAccessException>(() => writer.Put("notes", null,
                    new JsonObject { ["id"] = "n2", ["title"] = "Title", ["body"] = "Body" }));
                writer.Abort();
            }
            using (var chat = new LibraryDb(path, false))
            {
                chat.ConfigurePolicy(policy, "chat");
                chat.Begin(["notes"], "readonly");
                Assert.ThrowsExactly<UnauthorizedAccessException>(() =>
                    chat.Get("notes", JsonValue.Create("n1")));
                Assert.ThrowsExactly<UnauthorizedAccessException>(() => chat.Scan("notes", new()));
                chat.Abort();
            }
            using (var env = new LibraryDb(path, false))
            {
                env.ConfigurePolicy(policy, "env");
                env.Begin(["notes"], "readonly");
                Assert.AreEqual("Hidden", env.Get("notes", JsonValue.Create("n1"))!.GetString("secret"));
                Assert.HasCount(1, env.Scan("notes", new()));
                env.Commit();
            }
            using (var raw = new LibraryDb(path, false))
            {
                raw.Begin(["notes"], "readonly");
                var record = raw.Get("notes", JsonValue.Create("n1"))!.AsObject();
                Assert.AreEqual("Title", record.GetString("title"));
                Assert.AreEqual("Hidden", record.GetString("secret"));
                raw.Commit();
            }
        }
        finally { folder.Delete(true); }
    }

    [TestMethod]
    public void ManagedFieldRulesRejectExplicitHiddenValuesAndPreserveOmittedFields()
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            var path = Path.Combine(folder.FullName, "fields.library");
            using (var db = new LibraryDb(path, true)) Populate(db, auxiliary: false);
            var policy = Policy(auxiliary: false);
            using (var writer = new LibraryDb(path, true))
            {
                writer.ConfigurePolicy(policy, "writer");
                writer.Begin(["notes"], "readwrite");
                var visible = writer.Get("notes", "note")!.AsObject();
                Assert.IsFalse(visible.ContainsKey("secret"));
                Assert.IsFalse(visible.ContainsKey("secretVector"));
                Assert.ThrowsExactly<UnauthorizedAccessException>(() => writer.Put("notes", "note",
                    new JsonObject
                    {
                        ["title"] = "Writer",
                        ["body"] = "Body",
                        ["secret"] = "hidden phrase"
                    }));
                writer.Put("notes", "note", new JsonObject { ["title"] = "Writer", ["body"] = "Body" });
                Assert.AreEqual("Writer", writer.Get("notes", "note")!.GetString("title"));
                writer.Commit();
            }
            using (var raw = new LibraryDb(path, false))
            {
                raw.Begin(["notes"], "readonly");
                var stored = raw.Get("notes", "note")!.AsObject();
                Assert.AreEqual("Writer", stored.GetString("title"));
                Assert.AreEqual("hidden phrase", stored.GetString("secret"));
                Assert.AreEqual("[0,1]", stored["secretVector"]!.ToJsonString());
                raw.Commit();
            }
            using (var editor = new LibraryDb(path, true))
            {
                editor.ConfigurePolicy(policy, "editor");
                editor.Begin(["notes"], "readwrite");
                editor.Put("notes", "note", new JsonObject
                {
                    ["title"] = "Editor",
                    ["body"] = "Body",
                    ["secret"] = "hidden phrase"
                });
                Assert.AreEqual("Editor", editor.Get("notes", "note")!.GetString("title"));
                Assert.ThrowsExactly<UnauthorizedAccessException>(() => editor.Put("notes", "note",
                    new JsonObject { ["title"] = "Editor", ["body"] = "Body", ["secret"] = "changed" }));
                editor.Commit();
            }
            using (var raw = new LibraryDb(path, false))
            {
                raw.Begin(["notes"], "readonly");
                var stored = raw.Get("notes", "note")!.AsObject();
                Assert.AreEqual("Editor", stored.GetString("title"));
                Assert.AreEqual("hidden phrase", stored.GetString("secret"));
                raw.Commit();
            }
        }
        finally { folder.Delete(true); }
    }

    [TestMethod]
    public void HiddenFieldsStayProtectedForDeleteAndClearUnlessExplicitlyIgnored()
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            var path = Path.Combine(folder.FullName, "delete-fields.library");
            var schema = new JsonObject
            {
                ["type"] = "object",
                ["additionalProperties"] = false,
                ["required"] = new JsonArray("title"),
                ["properties"] = new JsonObject
                {
                    ["title"] = new JsonObject { ["type"] = "string" },
                    ["secret"] = new JsonObject { ["type"] = "string" },
                    ["meta"] = new JsonObject { ["type"] = "integer" },
                    ["derived"] = new JsonObject { ["type"] = "integer" }
                }
            };
            using (var db = new LibraryDb(path, true))
            {
                db.Begin([], "versionchange", 1);
                db.CreateStore("notes", new());
                db.CreateStore("derived", new());
                db.Put("notes", "derivedOnly", new JsonObject { ["title"] = "D", ["derived"] = 1 });
                db.Put("notes", "withMeta", new JsonObject { ["title"] = "M", ["meta"] = 7 });
                db.Put("notes", "withSecret", new JsonObject { ["title"] = "S", ["secret"] = "x" });
                db.Put("derived", "only", new JsonObject { ["title"] = "X", ["derived"] = 2 });
                db.Commit();
            }
            var access = new LibraryAccessRule(["writer", "admin"], ["writer", "admin"]);
            var notesFields = new Dictionary<string, LibraryFieldPolicy>(StringComparer.Ordinal)
            {
                ["title"] = new(["writer", "admin"], ["writer", "admin"]),
                ["secret"] = new(["admin"], ["admin"]),
                ["meta"] = new(["writer", "admin"], ["admin"], hidden: true),
                ["derived"] = new(["writer", "admin"], ["admin"], hidden: true, ignoreForDelete: true)
            };
            var policy = new LibraryPolicy(new Dictionary<string, LibraryStorePolicy>(StringComparer.Ordinal)
            {
                ["notes"] = new((JsonObject)schema.DeepClone(), access, notesFields),
                ["derived"] = new((JsonObject)schema.DeepClone(), access, new Dictionary<string, LibraryFieldPolicy>
                {
                    ["title"] = new(["writer", "admin"], ["writer", "admin"]),
                    ["derived"] = new(["writer", "admin"], ["admin"], hidden: true, ignoreForDelete: true)
                })
            });
            using (var writer = new LibraryDb(path, true))
            {
                writer.ConfigurePolicy(policy, "writer");
                writer.Begin(["notes", "derived"], "readwrite");
                Assert.IsFalse(writer.Get("notes", "derivedOnly")!.AsObject().ContainsKey("derived"));
                writer.Put("notes", "derivedOnly", new JsonObject { ["title"] = "D2" });
                Assert.ThrowsExactly<UnauthorizedAccessException>(() => writer.Put("notes", "derivedOnly",
                    new JsonObject { ["title"] = "D2", ["derived"] = 9 }));
                writer.Put("notes", "withMeta", new JsonObject { ["title"] = "M2" });
                Assert.ThrowsExactly<UnauthorizedAccessException>(() => writer.Put("notes", "new",
                    new JsonObject { ["title"] = "N", ["meta"] = 1 }));
                Assert.ThrowsExactly<UnauthorizedAccessException>(() => writer.Put("notes", "withMeta",
                    new JsonObject { ["title"] = "M3", ["meta"] = 8 }));
                Assert.ThrowsExactly<UnauthorizedAccessException>(() => writer.Delete("notes", "withMeta"));
                Assert.ThrowsExactly<UnauthorizedAccessException>(() => writer.Delete("notes", "withSecret"));
                Assert.ThrowsExactly<UnauthorizedAccessException>(() => writer.Clear("notes"));
                writer.Delete("notes", "derivedOnly");
                writer.Clear("derived");
                writer.Commit();
            }
            using (var raw = new LibraryDb(path, false))
            {
                raw.Begin(["notes", "derived"], "readonly");
                Assert.IsNull(raw.Get("notes", "derivedOnly"));
                Assert.AreEqual("M2", raw.Get("notes", "withMeta")!.GetString("title"));
                Assert.AreEqual(7, raw.Get("notes", "withMeta")!.GetInt32("meta"));
                Assert.AreEqual("x", raw.Get("notes", "withSecret")!.GetString("secret"));
                Assert.HasCount(0, raw.Scan("derived", new()));
                raw.Commit();
            }
        }
        finally { folder.Delete(true); }
    }

    [TestMethod]
    public async Task ManagedLibraryBridgeUsesHostRoleAndCommitsValidRecordsAtomically()
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            var initial = Path.Combine(folder.FullName, "initial.library");
            File.WriteAllBytes(initial, ManagedImage());
            var activePath = initial;
            var published = 0;
            var policy = Policy(auxiliary: false);
            AgentLibraryBridge.Resource Resolve(string role)
            {
                var revision = new AgentLibraryBridge.Revision(activePath, (_, next, _) =>
                {
                    activePath = next;
                    published++;
                    return Task.CompletedTask;
                });
                return new AgentLibraryBridge.Resource([], DirectWrite: true, File: revision) with
                {
                    Policy = policy,
                    Role = role
                };
            }
            using var bridge = new AgentLibraryBridge((url, _) =>
                Task.FromResult(Resolve(url[(url.LastIndexOf('/') + 1)..])));
            string Url(string role) => "minirp://assets/fixture/" + role;
            var chat = new LibraryProjectionFixture.Invocation(bridge, Url("chat"));
            await chat.Start("readonly", "notes");
            var masked = await chat.Call("get", new() { ["store"] = "notes", ["key"] = "note", ["role"] = "env" });
            Assert.IsFalse(masked!.AsObject().ContainsKey("secret"));
            var found = await chat.Call("scan", new()
            {
                ["store"] = "notes",
                ["options"] = new JsonObject { ["query"] = "hidden phrase", ["role"] = "env" }
            });
            Assert.IsEmpty(found!.AsArray());
            await chat.Finish();
            Assert.HasCount(1, folder.GetFiles());
            await chat.Start("readwrite", "notes");
            await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(() => chat.Call("put", new()
            {
                ["store"] = "notes",
                ["key"] = "note",
                ["value"] = new JsonObject { ["title"] = "Denied", ["body"] = "Body" },
                ["role"] = "env"
            }));
            await chat.Call("close");
            Assert.AreEqual(0, published);
            Assert.HasCount(1, folder.GetFiles());

            var editor = new LibraryProjectionFixture.Invocation(bridge, Url("editor"));
            await editor.Start("readwrite", "notes");
            await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(() => editor.Call("put", new()
            {
                ["store"] = "notes",
                ["key"] = "note",
                ["value"] = new JsonObject { ["title"] = "Changed", ["body"] = "Body", ["secret"] = "changed" },
                ["role"] = "env"
            }));
            await editor.Call("close");
            Assert.AreEqual(0, published);
            Assert.HasCount(1, folder.GetFiles());

            var invalid = new LibraryProjectionFixture.Invocation(bridge, Url("editor"));
            await invalid.Start("readwrite", "notes");
            await Assert.ThrowsExactlyAsync<ArgumentException>(() => invalid.Call("put", new()
            {
                ["store"] = "notes",
                ["key"] = "note",
                ["value"] = new JsonObject { ["title"] = "Missing body" }
            }));
            await invalid.Call("close");
            Assert.AreEqual(0, published);
            Assert.HasCount(1, folder.GetFiles());

            var valid = new LibraryProjectionFixture.Invocation(bridge, Url("editor"));
            await valid.Start("readwrite", "notes");
            await valid.Call("put", new()
            {
                ["store"] = "notes",
                ["key"] = "note",
                ["value"] = new JsonObject { ["title"] = "Edited", ["body"] = "Body edited" }
            });
            await valid.Finish();
            Assert.AreEqual(1, published);
            Assert.AreNotEqual(initial, activePath);
            using var verify = new LibraryDb(activePath, false);
            verify.Begin(["notes"], "readonly");
            var record = verify.Get("notes", "note")!.AsObject();
            Assert.AreEqual("Edited", record.GetString("title"));
            Assert.AreEqual("Body edited", record.GetString("body"));
            Assert.AreEqual("hidden phrase", record.GetString("secret"));
            verify.Commit();
        }
        finally { folder.Delete(true); }
    }

    [TestMethod]
    public async Task ManagedBridgeRejectsLegacyValidationProjectionAndDisposesFailedOpen()
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            var initial = ManagedImage();
            var policy = Policy(auxiliary: false);
            async Task Reject(string name, Func<string, AgentLibraryBridge.Resource> create)
            {
                var path = Path.Combine(folder.FullName, name + ".library");
                File.WriteAllBytes(path, initial);
                using var bridge = new AgentLibraryBridge((_, _) => Task.FromResult(create(path)));
                await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => bridge.Call("open", new()
                {
                    ["url"] = "minirp://assets/fixture/" + name,
                    ["scope"] = "readonly"
                }, default));
                File.Delete(path);
            }
            await Reject("validate", path => new AgentLibraryBridge.Resource([], ReadOnlyPath: path,
                Validate: (_, _) => { }) with { Policy = policy, Role = "editor" });
            await Reject("projection", path => new AgentLibraryBridge.Resource([], ReadOnlyPath: path,
                PublishProjection: (_, _, _) => Task.CompletedTask) with { Policy = policy, Role = "editor" });
            await Reject("role", path => new AgentLibraryBridge.Resource([], ReadOnlyPath: path) with { Policy = policy });
            using var documentBridge = new AgentLibraryBridge((_, _) => Task.FromResult(
                AgentLibraryBridge.Document("notes", new JsonObject { ["title"] = "A", ["body"] = "B" },
                    (value, _, _) => Task.FromResult(value)) with { Policy = policy, Role = "editor" }));
            await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => documentBridge.Call("open", new()
            {
                ["url"] = "minirp://assets/fixture/document",
                ["scope"] = "readonly"
            }, default));
        }
        finally { folder.Delete(true); }
    }

    [TestMethod]
    public async Task ManagedBridgeCandidateFailuresReleaseFilesAndKeepOldConnection()
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            var initial = Path.Combine(folder.FullName, "initial.library");
            File.WriteAllBytes(initial, ManagedImage());
            var activePath = initial;
            var failPublish = false;
            var published = 0;
            var policy = Policy(auxiliary: false);
            async Task Publish(string oldPath, string next, CancellationToken token)
            {
                _ = oldPath;
                _ = token;
                if (failPublish) throw new IOException("publish failed");
                activePath = next;
                published++;
                await Task.CompletedTask;
            }
            AgentLibraryBridge.Resource Resolve()
            {
                var revision = new AgentLibraryBridge.Revision(activePath, Publish);
                return new AgentLibraryBridge.Resource([], DirectWrite: true, File: revision) with
                {
                    Policy = policy,
                    Role = "editor"
                };
            }
            using var bridge = new AgentLibraryBridge((_, _) => Task.FromResult(Resolve()));
            const string url = "minirp://assets/fixture/candidate";
            var scope = new LibraryProjectionFixture.Invocation(bridge, url);
            await scope.Open("readwrite");
            Assert.HasCount(1, folder.GetFiles());
            await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(() => scope.Begin("missing"));
            Assert.HasCount(1, folder.GetFiles());
            await scope.Call("close");

            var writing = new LibraryProjectionFixture.Invocation(bridge, url);
            await writing.Start("readwrite", "notes");
            await writing.Call("put", new()
            {
                ["store"] = "notes",
                ["key"] = "note",
                ["value"] = new JsonObject { ["title"] = "Pending", ["body"] = "Body" }
            });
            failPublish = true;
            await Assert.ThrowsExactlyAsync<IOException>(() => writing.Finish());
            Assert.AreEqual(0, published);
            Assert.AreEqual(initial, activePath);
            Assert.HasCount(1, folder.GetFiles());

            var retry = new LibraryProjectionFixture.Invocation(bridge, url);
            failPublish = false;
            await retry.Start("readwrite", "notes");
            await retry.Call("put", new()
            {
                ["store"] = "notes",
                ["key"] = "note",
                ["value"] = new JsonObject { ["title"] = "Published", ["body"] = "Body" }
            });
            await retry.Finish();
            Assert.AreEqual(1, published);
            Assert.AreNotEqual(initial, activePath);
            Assert.HasCount(2, folder.GetFiles());
            using var verify = new LibraryDb(activePath, false);
            verify.Begin(["notes"], "readonly");
            Assert.AreEqual("Published", verify.Get("notes", "note")!.GetString("title"));
            verify.Commit();
        }
        finally { folder.Delete(true); }
    }

    [TestMethod]
    public void DeclarativeFieldRulesNormalizeProtectAndGenerateInsideTransactions()
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            var path = Path.Combine(folder.FullName, "rules.library");
            using (var db = new LibraryDb(path, true))
            {
                db.Begin([], "versionchange", 1);
                db.CreateStore("notes", new());
                db.Commit();
            }
            var schema = new JsonObject
            {
                ["type"] = "object",
                ["additionalProperties"] = false,
                ["required"] = new JsonArray("title", "title_state", "replace_manual", "day", "stamp", "mode"),
                ["properties"] = new JsonObject
                {
                    ["title"] = new JsonObject { ["type"] = "string" },
                    ["title_state"] = new JsonObject { ["type"] = "string" },
                    ["replace_manual"] = new JsonObject { ["type"] = "boolean" },
                    ["day"] = new JsonObject { ["type"] = "string", ["format"] = "date" },
                    ["stamp"] = new JsonObject { ["type"] = "string", ["format"] = "date" },
                    ["mode"] = new JsonObject { ["type"] = "string", ["enum"] = new JsonArray("real", "plugin") }
                }
            };
            var policy = new LibraryPolicy(new Dictionary<string, LibraryStorePolicy>
            {
                ["notes"] = new(schema,
                    new LibraryAccessRule(["env", "bg", "host"], ["env", "bg", "host"]),
                    new Dictionary<string, LibraryFieldPolicy>
                    {
                        ["title"] = new(["env", "bg", "host"], ["env", "bg", "host"],
                            new LibraryStringNormalization(roles: ["env", "bg"], firstNonEmptyLine: true,
                                trimCharacters: "* ", maxTextElements: 4),
                            new LibraryFieldChangePolicy(roles: ["env", "bg"], allowIfExistingEmpty: true,
                                stateField: "title_state", editableStates: ["generated"], confirmField: "replace_manual",
                                confirmRoles: ["env"], preserveExisting: true, requireNonEmptyWhenChanged: true,
                                companionField: "title_state", companionValue: JsonValue.Create("generated"))),
                        ["title_state"] = new(["env", "bg", "host"], ["host"]),
                        ["replace_manual"] = new(["env", "bg", "host"], ["env", "bg", "host"])
                    },
                    new[]
                    {
                        new LibraryFieldGeneration("stamp", onChangeOf: "day", hostLocalDate: true,
                            roles: ["env", "bg"], onlyWhenField: "mode", onlyWhenValues: ["real"]),
                        new LibraryFieldGeneration("replace_manual", constant: JsonValue.Create(false))
                    })
            });
            using (var seed = new LibraryDb(path, true))
            {
                seed.ConfigurePolicy(policy, "host");
                seed.Begin(["notes"], "readwrite");
                seed.Put("notes", "root", new JsonObject
                {
                    ["title"] = "Locked title", ["title_state"] = "manual", ["replace_manual"] = false,
                    ["day"] = "2030-01-01", ["stamp"] = "2030-01-01", ["mode"] = "real"
                });
                seed.Commit();
            }
            using (var env = new LibraryDb(path, true))
            {
                env.ConfigurePolicy(policy, "env");
                env.Begin(["notes"], "readwrite");
                env.Put("notes", "root", new JsonObject
                {
                    ["title"] = "*Replacement*\nIgnored line", ["title_state"] = "manual", ["replace_manual"] = false,
                    ["day"] = "2030-01-02", ["stamp"] = "2030-01-01", ["mode"] = "real"
                });
                var kept = env.Get("notes", "root")!.AsObject();
                Assert.AreEqual("Locked title", kept.GetString("title"));
                Assert.AreEqual("manual", kept.GetString("title_state"));
                Assert.IsFalse(kept.GetBoolean("replace_manual"));
                Assert.AreEqual("2030-01-02", kept.GetString("day"));
                Assert.AreEqual(WorldCalendar.Render(WorldCalendar.Today), kept.GetString("stamp"));
                env.Commit();
            }
            using (var bg = new LibraryDb(path, true))
            {
                bg.ConfigurePolicy(policy, "bg");
                bg.Begin(["notes"], "readwrite");
                bg.Put("notes", "root", new JsonObject
                {
                    ["title"] = "Background replacement", ["title_state"] = "manual", ["replace_manual"] = true,
                    ["day"] = "2030-01-03", ["stamp"] = "2030-01-02", ["mode"] = "plugin"
                });
                var kept = bg.Get("notes", "root")!.AsObject();
                Assert.AreEqual("Locked title", kept.GetString("title"));
                Assert.AreEqual("2030-01-02", kept.GetString("stamp"), "Plugin mode must not stamp the real-day override.");
                Assert.IsFalse(kept.GetBoolean("replace_manual"));
                bg.Commit();
            }
            using (var env = new LibraryDb(path, true))
            {
                env.ConfigurePolicy(policy, "env");
                env.Begin(["notes"], "readwrite");
                env.Put("notes", "root", new JsonObject
                {
                    ["title"] = "**Longer title**\nIgnored line", ["title_state"] = "manual", ["replace_manual"] = true,
                    ["day"] = "2030-01-04", ["stamp"] = "2030-01-03", ["mode"] = "real"
                });
                var edited = env.Get("notes", "root")!.AsObject();
                Assert.AreEqual("Long", edited.GetString("title"));
                Assert.AreEqual("generated", edited.GetString("title_state"));
                Assert.IsFalse(edited.GetBoolean("replace_manual"));
                Assert.AreEqual("2030-01-04", edited.GetString("day"));
                Assert.AreEqual(WorldCalendar.Render(WorldCalendar.Today), edited.GetString("stamp"));
                env.Commit();
            }
            using (var raw = new LibraryDb(path, false))
            {
                raw.Begin(["notes"], "readonly");
                var stored = raw.Get("notes", "root")!.AsObject();
                Assert.AreEqual("Long", stored.GetString("title"));
                Assert.AreEqual("generated", stored.GetString("title_state"));
                raw.Commit();
            }
        }
        finally { folder.Delete(true); }
    }

    [TestMethod]
    public void ManagedRipgrepSearchAndReplaceRespectFieldRightsWithoutRawLeak()
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            var path = Path.Combine(folder.FullName, "ripgrep.library");
            using (var db = new LibraryDb(path, true)) Populate(db, auxiliary: true);
            var policy = Policy();
            using (var read = new LibraryDb(path, false))
            {
                read.ConfigurePolicy(policy, "chat");
                var hidden = StorageSession.RipgrepLibrary(read,
                    new JsonObject { ["pattern"] = "hidden phrase" }, false, null, null, default);
                Assert.AreEqual(0, hidden.GetInt32("total"));
                var visible = StorageSession.RipgrepLibrary(read,
                    new JsonObject { ["pattern"] = "visible body" }, false, null, null, default);
                Assert.AreEqual(1, visible.GetInt32("total"));
                Assert.AreEqual("note", visible.GetArray("matches")[0]!.GetString("key"));
            }
            using (var denied = new LibraryDb(path, true))
            {
                denied.ConfigurePolicy(policy, "editor");
                Assert.ThrowsExactly<UnauthorizedAccessException>(() => StorageSession.RipgrepLibrary(denied, new JsonObject
                {
                    ["pattern"] = "visible body",
                    ["edits"] = new JsonArray(new JsonObject
                    {
                        ["store"] = "notes",
                        ["key"] = "note",
                        ["pointer"] = "/secret",
                        ["find"] = "hidden phrase",
                        ["replace"] = "leaked"
                    })
                }, true, null, null, default));
            }
            using (var raw = new LibraryDb(path, false))
            {
                raw.Begin(["notes"], "readonly");
                Assert.AreEqual("hidden phrase", raw.Get("notes", "note")!.GetString("secret"));
                raw.Commit();
            }
            using (var edit = new LibraryDb(path, true))
            {
                edit.ConfigurePolicy(policy, "editor");
                var result = StorageSession.RipgrepLibrary(edit, new JsonObject
                {
                    ["pattern"] = "visible body",
                    ["edits"] = new JsonArray(new JsonObject
                    {
                        ["store"] = "notes",
                        ["key"] = "note",
                        ["pointer"] = "/body",
                        ["find"] = "visible body",
                        ["replace"] = "changed body"
                    })
                }, true, null, null, default);
                Assert.AreEqual(1, result.GetInt32("changes"));
            }
            using (var verify = new LibraryDb(path, false))
            {
                verify.Begin(["notes"], "readonly");
                var record = verify.Get("notes", "note")!.AsObject();
                Assert.AreEqual("changed body", record.GetString("body"));
                Assert.AreEqual("hidden phrase", record.GetString("secret"));
                verify.Commit();
            }
        }
        finally { folder.Delete(true); }
    }
}
