using System.Text.Json.Nodes;

namespace MiniRP.Core.Tests;

[TestClass]
public sealed class ContainerPathTests
{
    [TestMethod]
    public async Task CancellingAnAwaitedProjectionCommitRollsBackOnlyTheOpenTransaction()
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            using var fs = new ContainerFS(dir.FullName);
            using var session = new StorageSession(fs, "owner", _ => "other");
            using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var url = session.MountSessionProjection(new JsonObject { ["name"] = "original" }, true,
                async (db, token) =>
                {
                    if (entered.TrySetResult()) await Task.Delay(Timeout.Infinite, token);
                    db.Commit();
                }, () => { });
            Task<JsonNode?> Call(string method, CancellationToken token = default) =>
                session.Call("library." + method, new()
                {
                    ["url"] = url, ["store"] = "records", ["stores"] = new JsonArray("records"),
                    ["mode"] = "readwrite", ["key"] = "value", ["all"] = true, ["steps"] = LibraryProjectionFixture.Replace(new JsonObject { ["name"] = "updated" })
                }, token);
            await Call("open");
            await Call("begin");
            await Call("apply");
            var pending = Call("commit", stop.Token);
            await entered.Task.WaitAsync(stop.Token);
            Assert.IsFalse(pending.IsCompleted);
            stop.Cancel();
            await Assert.ThrowsAsync<OperationCanceledException>(() => pending);
            await Call("begin");
            Assert.AreEqual("original", (await Call("get")).GetString("name"));
            await Call("apply");
            await Call("commit");
            await Call("begin");
            Assert.AreEqual("updated", (await Call("get")).GetString("name"));
            await Call("abort");
        }
        finally { dir.Delete(true); }
    }

    [TestMethod]
    public async Task RevokingAManagedMountStopsEnumerationAndAnOpenReaderWithoutRevokingAnIndependentGrant()
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            using var fs = new ContainerFS(dir.FullName);
            using var session = new StorageSession(fs, "owner", _ => "other");
            var path = Path.Combine(dir.FullName, "scope.library");
            await File.WriteAllBytesAsync(path, new byte[512 * 1024]);
            var allowed = true;
            void Authorize() { if (!allowed) throw new UnauthorizedAccessException(); }
            var first = session.MountLibrary("scope.library", path, [], _ => { }, Authorize);
            var second = session.MountLibrary("scope.library", path, [], _ => { }, () => { });
            Assert.AreNotEqual(first, second);
            Task<JsonNode?> Call(string method, string url, string relative = "") => session.Call("containerFS." + method,
                new() { ["url"] = url, ["path"] = relative, ["access"] = new JsonArray("read") }, default);
            var root = JsonValues.GetText(await Call("directory", first));
            var file = JsonValues.GetText(await Call("file", first, "scope.library"));
            var asset = JsonValues.GetText(await Call("open", file));
            await using var reader = session.Read(asset).Chunks(default).GetAsyncEnumerator();
            Assert.IsTrue(await reader.MoveNextAsync());
            allowed = false;
            await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(() => reader.MoveNextAsync().AsTask());
            foreach (var (method, url) in new[] { ("directory", first), ("list", first), ("stat", root), ("stat", file), ("open", file) })
                await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(() => Call(method, url));
            Assert.AreEqual(1, (await Call("list", second))!.AsArray().Count);
            await Call("close", asset);
        }
        finally { dir.Delete(true); }
    }

    [TestMethod]
    public async Task WorkspaceAndManagedMountExposeRootsAndRespectRenamePolicy()
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            using var fs = new ContainerFS(dir.FullName);
            using var session = new StorageSession(fs, "owner", _ => "other");
            var paths = new HashSet<string> { "folder/one", "folder/taken" };
            var guest = new AgentWorkspace((_, _) => throw new AssertFailedException(), (request, staging, _) =>
            {
                var path = request.GetString("path");
                switch (request.GetString("method"))
                {
                    case "file": Assert.IsTrue(paths.Contains(path)); break;
                    case "stat": return Task.FromResult(new JsonObject { ["kind"] = "file", ["size"] = 0 });
                    case "list": return Task.FromResult(new JsonObject { ["entries"] = new JsonArray(
                        new JsonObject { ["name"] = "folder", ["kind"] = "directory" }), ["more"] = false });
                    case "read": File.WriteAllBytes(staging!, [1, 2]); return Task.FromResult(new JsonObject { ["version"] = "1" });
                    case "move":
                        if (paths.Contains(request.GetString("destination"))) throw new IOException("Destination exists.");
                        Assert.IsTrue(paths.Remove(path)); Assert.IsTrue(paths.Add(request.GetString("destination"))); break;
                    default: throw new AssertFailedException();
                }
                return Task.FromResult(new JsonObject());
            });
            var container = session.AttachWorkspace(guest);
            Task<JsonNode?> Call(string method, JsonObject args) => session.Call("containerFS." + method, args, default);
            var root = JsonValues.GetText(await Call("directory", new() { ["url"] = container, ["path"] = "" }));
            Assert.AreEqual("directory", (await Call("stat", new() { ["url"] = root })).GetString("kind"));
            Assert.AreEqual(1, (await Call("list", new() { ["url"] = container, ["path"] = "" }))!.AsArray().Count);
            await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(() => Call("rename", new() { ["url"] = root, ["name"] = "x" }));
            var file = JsonValues.GetText(await Call("file", new() { ["url"] = container, ["path"] = "folder/one" }));
            var asset = JsonValues.GetText(await Call("open", new() { ["url"] = file, ["access"] = new JsonArray("read", "write") }));
            await Assert.ThrowsExactlyAsync<IOException>(() => Call("rename", new() { ["url"] = file, ["name"] = "two" }));
            await Call("close", new() { ["url"] = asset });
            await Assert.ThrowsExactlyAsync<IOException>(() => Call("rename", new() { ["url"] = file, ["name"] = "taken" }));
            await Call("rename", new() { ["url"] = file, ["name"] = "one" });
            await Call("rename", new() { ["url"] = file, ["name"] = "two" });
            Assert.IsTrue(paths.Contains("folder/two"));
            Assert.AreEqual("folder/two", (await Call("stat", new() { ["url"] = file })).GetString("path"));
            Assert.AreEqual(file, JsonValues.GetText(await Call("file", new() { ["url"] = container, ["path"] = "folder/two" })));

            var mountedFile = Path.Combine(dir.FullName, "managed.library");
            File.WriteAllBytes(mountedFile, LibraryDb.Document("state", new()));
            var mount = session.MountLibrary("state.library", mountedFile, [], _ => {});
            var mountRoot = JsonValues.GetText(await Call("directory", new() { ["url"] = mount, ["path"] = "" }));
            Assert.AreEqual("directory", (await Call("stat", new() { ["url"] = mountRoot })).GetString("kind"));
            Assert.AreEqual(1, (await Call("list", new() { ["url"] = mount, ["path"] = "" }))!.AsArray().Count);
            var item = JsonValues.GetText(await Call("file", new() { ["url"] = mount, ["path"] = "state.library" }));
            await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(() => Call("rename", new() { ["url"] = item, ["name"] = "changed" }));
        }
        finally { dir.Delete(true); }
    }

    [TestMethod]
    public async Task RootAndRenameKeepIdentityAndEnforceLocksAndOwnership()
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            using var fs = new ContainerFS(dir.FullName);
            using var session = new StorageSession(fs, "owner", _ => "other");
            using var other = new StorageSession(fs, "other", _ => "owner");
            var root = fs.Container("owner");
            Task<JsonNode?> Call(string method, JsonObject args) => session.Call("containerFS." + method, args, default);
            async Task<string> Get(string method, string path, bool create = false) => JsonValues.GetText(await Call(method,
                new() { ["url"] = root, ["path"] = path, ["create"] = create }));
            var rootPath = await Get("directory", "");
            Assert.IsTrue(rootPath.StartsWith("minirp://files/", StringComparison.Ordinal));
            var rootStat = await Call("stat", new() { ["url"] = rootPath });
            Assert.AreEqual("directory", rootStat.GetString("kind"));
            Assert.AreEqual("", rootStat.GetString("path"));
            await Assert.ThrowsAsync<Exception>(() => Call("rename", new() { ["url"] = rootPath, ["name"] = "renamed" }));
            var directory = await Get("directory", "folder", true);
            var file = await Get("file", "folder/one", true);
            var collision = await Get("file", "folder/taken", true);
            var asset = JsonValues.GetText(await Call("open", new() { ["url"] = file, ["access"] = new JsonArray("read", "write") }));
            await Assert.ThrowsExactlyAsync<IOException>(() => Call("rename", new() { ["url"] = file, ["name"] = "two" }));
            await Call("close", new() { ["url"] = asset });
            await Assert.ThrowsAsync<Exception>(() => Call("rename", new() { ["url"] = file, ["name"] = "taken" }));
            await Assert.ThrowsExactlyAsync<ArgumentException>(() => Call("rename", new() { ["url"] = file, ["name"] = "nested/two" }));
            await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(() => other.Call("containerFS.stat", new() { ["url"] = file }, default));
            await Call("rename", new() { ["url"] = file, ["name"] = "two" });
            Assert.AreEqual("folder/two", (await Call("stat", new() { ["url"] = file })).GetString("path"));
            Assert.AreEqual(file, await Get("file", "folder/two"));
            Assert.AreEqual(1, (await Call("list", new() { ["url"] = root, ["path"] = "" }))!.AsArray().Count);
            await Assert.ThrowsExactlyAsync<IOException>(() => Call("rename", new() { ["url"] = directory, ["name"] = "new" }));
            await Call("remove", new() { ["url"] = file });
            await Call("remove", new() { ["url"] = collision });
            await Call("rename", new() { ["url"] = directory, ["name"] = "new" });
            Assert.AreEqual("new", (await Call("stat", new() { ["url"] = directory })).GetString("path"));
        }
        finally { dir.Delete(true); }
    }
}
