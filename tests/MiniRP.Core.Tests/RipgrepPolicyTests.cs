using System.Text.Json.Nodes;

namespace MiniRP.Core.Tests;

[TestClass]
public sealed class RipgrepPolicyTests
{
    [TestMethod]
    public async Task InvalidBridgeMethodsCannotTouchAnOpenDatabaseOrAffectItsTransaction()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var path = Path.Combine(root.FullName, "notes.library");
            File.WriteAllBytes(path, LibraryDb.Document("notes", new() { ["label"] = "saved" }));
            var opens = 0;
            using var bridge = new AgentLibraryBridge((_, _) =>
            {
                opens++;
                return Task.FromResult(new AgentLibraryBridge.Resource([], ReadOnlyPath: path));
            });
            var args = new JsonObject { ["url"] = "minirp://assets/local/notes", ["stores"] = new JsonArray("notes"),
                ["mode"] = "readonly", ["store"] = "notes", ["key"] = "root" };
            await bridge.Call("open", args, default);
            await bridge.Call("begin", args, default);
            foreach (var method in new[] { "embed", "openDB", "transaction", "getLibrary" })
                await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(() => bridge.Call(method, args, default));
            Assert.AreEqual("saved", (await bridge.Call("get", args, default)).GetString("label"));
            await bridge.Call("commit", args, default);
            await bridge.Call("close", args, default);
            Assert.AreEqual(1, opens);
        }
        finally { root.Delete(true); }
    }

    [TestMethod]
    public async Task ManagedWritesRollbackOnUnlistedKeysOrRejectedCommitAndAllowRetry()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            using var fs = new ContainerFS(root.FullName);
            using var session = new StorageSession(fs, "owner", _ => "peer");
            var path = Path.Combine(root.FullName, "state.library");
            using (var db = new LibraryDb(path, true))
            {
                db.Begin([], "versionchange", 1);
                db.CreateStore("state", new());
                db.Put("state", "allowed", "old");
                // The protected key must fail on a later scan page, after an actual SQLite put.
                for (var i = 0; i < 65; i++) db.Put("state", "between-" + i, "untouched");
                db.Put("state", "locked", "old");
                db.Commit();
            }
            var allowCommit = false;
            var commits = 0;
            var container = session.MountLibrary("state.library", path, ["allowed"], db =>
            {
                commits++;
                if (!allowCommit) throw new UnauthorizedAccessException("Revoked before commit.");
                db.Commit();
            });
            var file = await session.Call("containerFS.file", new() { ["url"] = container, ["path"] = "state.library" }, default);
            var handle = JsonValues.GetText(await session.Call("containerFS.open", new() { ["url"] = file,
                ["access"] = new JsonArray("read", "write") }, default));
            var args = new JsonObject { ["url"] = handle };
            await session.Call("library.open", args, default);
            static JsonObject Edit(string key) => new() { ["store"] = "state", ["key"] = key,
                ["pointer"] = "", ["find"] = "old", ["replace"] = "updated" };
            var edits = new JsonArray(Edit("allowed"), Edit("locked"));
            Task<JsonObject> Replace() => session.Ripgrep(new() { ["asset"] = handle,
                ["edits"] = edits.DeepClone() }, true, session.Read, default);
            Task<JsonObject> Read() => session.Ripgrep(new() { ["asset"] = handle, ["pattern"] = "old" },
                false, session.Read, default);
            await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(Replace);
            Assert.AreEqual(0, commits);
            Assert.AreEqual(2, (await Read()).GetInt32("total"));
            edits.RemoveAt(1);
            await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(Replace);
            Assert.AreEqual(1, commits);
            Assert.AreEqual(2, (await Read()).GetInt32("total"));
            allowCommit = true;
            Assert.AreEqual(1, (await Replace()).GetInt32("changes"));
            await session.Call("library.close", args, default);
            using var persisted = new LibraryDb(path, false);
            persisted.Begin(["state"], "readonly");
            Assert.AreEqual("updated", JsonValues.GetText(persisted.Get("state", "allowed")));
            Assert.AreEqual("old", JsonValues.GetText(persisted.Get("state", "locked")));
        }
        finally { root.Delete(true); }
    }

    [TestMethod]
    public async Task FilteredDirectoryPreservesDisguisedLibrariesAndRejectsMismatchedEdits()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            using var fs = new ContainerFS(root.FullName);
            using var session = new StorageSession(fs, "owner", _ => "peer");
            var container = fs.Container("owner");
            var directory = fs.Get("owner", container, "docs", true, true);
            var library = fs.Get("owner", container, "docs/state.bin", false, true);
            var plain = fs.Get("owner", container, "docs/skip.txt", false, true);
            string Disk(string id) => fs.Open("owner", id, ResourceAccess.Read).Path;
            File.WriteAllBytes(Disk(library), LibraryDb.Document("state", new() { ["label"] = "old" }));
            File.WriteAllText(Disk(plain), "old");
            Task<JsonObject> Run(JsonObject args, bool write = false) => session.Ripgrep(args, write, session.Read, default);
            var request = new JsonObject { ["path"] = directory, ["pattern"] = "old",
                ["include"] = new JsonArray("docs/*"), ["exclude"] = new JsonArray("*.txt") };
            var hit = (await Run(request)).GetArray("matches").Single();
            Assert.AreEqual("/label", hit.GetString("pointer"));
            Assert.AreEqual("state", hit.GetString("store"));
            var edit = new JsonObject { ["path"] = plain, ["store"] = "state", ["key"] = "root",
                ["pointer"] = "/label", ["find"] = "old", ["replace"] = "changed" };
            request["edits"] = new JsonArray(edit);
            await Assert.ThrowsExactlyAsync<ArgumentException>(() => Run(request, true));
            var invalid = await Assert.ThrowsExactlyAsync<IOException>(() => Run(new()
                { ["path"] = plain, ["edits"] = request["edits"]!.DeepClone() }, true));
            Assert.IsInstanceOfType<ArgumentException>(invalid.InnerException);
            Assert.AreEqual("old", File.ReadAllText(Disk(plain)));
            edit["path"] = library;
            Assert.AreEqual(1, (await Run(request, true)).GetInt32("changes"));
            Assert.AreEqual("changed", LibraryDb.ReadDocument("state", File.ReadAllBytes(Disk(library))).GetString("label"));
            var handle = JsonValues.GetText(await session.Call("containerFS.open", new()
                { ["url"] = plain, ["access"] = new JsonArray("read", "write") }, default));
            foreach (var asset in new string?[] { handle, "", null })
                await Assert.ThrowsExactlyAsync<ArgumentException>(() => Run(new()
                    { ["path"] = directory, ["asset"] = asset, ["pattern"] = "old" }));
            foreach (var path in new string?[] { plain, "", null })
                await Assert.ThrowsExactlyAsync<ArgumentException>(() => Run(new()
                    { ["path"] = path, ["asset"] = handle, ["edits"] = new JsonArray(new JsonObject
                        { ["find"] = "old", ["replace"] = "invalid" }) }, true));
            await session.Call("containerFS.close", new() { ["url"] = handle }, default);
            Assert.AreEqual("old", File.ReadAllText(Disk(plain)));
        }
        finally { root.Delete(true); }
    }
}
