using System.Text.Json.Nodes;

namespace MiniRP.Core.Tests;

public sealed partial class LibraryPolicyTests
{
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
}
