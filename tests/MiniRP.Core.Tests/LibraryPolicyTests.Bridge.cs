using System.Text.Json.Nodes;

namespace MiniRP.Core.Tests;

public sealed partial class LibraryPolicyTests
{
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
            var lookup = LibraryProjectionFixture.Selection("notes", LibraryProjectionFixture.KeyEquals("note"));
            lookup["role"] = "env";
            var masked = (await chat.Call("select", lookup))!.AsArray().Single();
            Assert.IsFalse(masked!.AsObject().ContainsKey("secret"));
            var search = LibraryProjectionFixture.Selection("notes", new JsonObject
            {
                ["op"] = "matchesText", ["left"] = new JsonObject { ["op"] = "value" },
                ["right"] = new JsonObject { ["op"] = "literal", ["value"] = "hidden phrase" }
            });
            search["role"] = "env";
            var found = await chat.Call("select", search);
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
