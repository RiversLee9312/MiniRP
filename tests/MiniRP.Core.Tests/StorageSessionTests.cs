using System.Text.Json.Nodes;
using MiniRP.Desktop;
using static MiniRP.Core.Tests.ExtensionTestFixtures;

namespace MiniRP.Core.Tests;

[TestClass]
public sealed class StorageSessionTests
{
    [TestMethod]
    public void FileLeasesRespectVolumeNameCase()
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var original = Path.Combine(directory.FullName, "entry.library");
            var alternate = Path.Combine(directory.FullName, "ENTRY.library");
            File.WriteAllText(original, "test");
            var aliases = OperatingSystem.IsWindows() || File.Exists(alternate);
            using var first = new FileLease(original, writable: true);
            using var second = FileLease.TryAcquire(alternate, writable: true);
            Assert.AreEqual(aliases, first.Conflicts(alternate, write: true));
            Assert.AreEqual(aliases, second is null);
        }
        finally { directory.Delete(true); }
    }

    [TestMethod]
    public async Task WorkspaceAssetsShareLocksAndRejectStaleLibraryWrites()
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            using var fs = new ContainerFS(dir.FullName);
            using var first = new StorageSession(fs, "first", _ => "second");
            using var second = new StorageSession(fs, "second", _ => "first");
            var version = 1;
            byte[] bytes = LibraryDb.Document("entry", new() { ["state"] = "original" });
            var workspace = new AgentWorkspace((_, _) => throw new AssertFailedException(), async (request, staging, token) =>
            {
                Assert.AreEqual("filesystem", request.GetString("op"));
                Assert.AreEqual("data.library", request.GetString("path"));
                switch (request.GetString("method"))
                {
                    case "file": break;
                    case "read": await File.WriteAllBytesAsync(staging!, bytes, token); break;
                    case "write":
                        if (request.GetString("version") != version.ToString()) throw new IOException("Write conflict.");
                        bytes = await File.ReadAllBytesAsync(staging!, token);
                        version++;
                        break;
                    default: Assert.Fail(); break;
                }
                return new JsonObject { ["version"] = version.ToString() };
            });
            var container = first.AttachWorkspace(workspace);
            var get = new JsonObject { ["url"] = container, ["path"] = "data.library" };
            var file = JsonValues.GetText(await first.Call("containerFS.file", get, default));
            Assert.IsTrue(file.StartsWith("minirp://files/", StringComparison.Ordinal));
            second.AttachWorkspace(workspace);
            var other = JsonValues.GetText(await second.Call("containerFS.file", get, default));
            var read = new JsonObject { ["url"] = other };
            var open = new JsonObject { ["url"] = file, ["access"] = new JsonArray("read", "write") };
            var asset = JsonValues.GetText(await first.Call("containerFS.open", open, default));
            await Assert.ThrowsExactlyAsync<IOException>(() => second.Call("containerFS.open", read, default));
            await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(() => first.Call("assets.grant",
                new() { ["url"] = asset, ["access"] = new JsonArray("read"), ["recipient"] = "other" }, default));
            var binding = first.WatchLibrary(asset);
            var notifiedVersions = new List<int>();
            using var reader = binding.Topic.Open("shared", () => notifiedVersions.Add(version), binding.Authorize);
            string? scope = null;
            Task<JsonNode?> Operation(string method, string? suppliedScope = null) => first.Call("library." + method, new()
            {
                ["url"] = asset, ["scope"] = "readwrite", ["scopeId"] = suppliedScope ?? scope,
                ["mode"] = "readwrite", ["stores"] = new JsonArray("entry"),
                ["store"] = "entry", ["key"] = "root", ["value"] = new JsonObject { ["state"] = "saved" }
            }, default);
            scope = WorkspaceIds.Require((await Operation("open")).GetString("scopeId"));
            var firstScope = scope;
            await Operation("begin");
            await Operation("put");
            await Operation("commit");
            Assert.AreEqual("saved", LibraryDb.ReadDocument("entry", bytes).GetString("state"));
            CollectionAssert.AreEqual(new[] { 2 }, notifiedVersions);
            Assert.IsTrue(reader.Read(out var revision));
            Assert.IsNotNull(revision?.Revision);
            Assert.IsFalse(reader.Read(out _));
            await Operation("close");
            scope = null;
            scope = WorkspaceIds.Require((await Operation("open")).GetString("scopeId"));
            Assert.AreNotEqual(firstScope, scope);
            await Operation("begin");
            await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(() => Operation("put", firstScope));
            await Operation("put");
            bytes = LibraryDb.Document("entry", new() { ["state"] = "shell" });
            version++;
            await Assert.ThrowsExactlyAsync<IOException>(() => Operation("commit"));
            Assert.AreEqual("shell", LibraryDb.ReadDocument("entry", bytes).GetString("state"));
            CollectionAssert.AreEqual(new[] { 2 }, notifiedVersions);
            Assert.IsFalse(reader.Read(out _));
            Assert.IsFalse(Directory.EnumerateFiles(Path.Combine(dir.FullName, "temporary")).Any());
            await second.Call("containerFS.open", read, default);
        }
        finally { dir.Delete(true); }
    }

    [TestMethod]
    public void CardStateMigrationPreservesRevisionsAndReadableRollback()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var path = Path.Combine(root.FullName, "state.sqlite");
            const string content = """{"line":"夜班"}""";
            using (var db = new MemoryDb(path))
            {
                db.Write("station", "{}");
                db.Write("station", content, 1);
            }
            PluginRuntime.EnsureStateLibrary(path);
            PluginRuntime.EnsureStateLibrary(path);
            using var rollback = MemoryDb.ReadOnly(path + ".rollback");
            Assert.AreEqual(content, rollback.Get("station"));
            using var migrated = new LibraryDb(path, false);
            migrated.Begin(["state"], "readonly");
            var record = migrated.Get("state", "station");
            Assert.AreEqual(2, record.GetInt32("revision"));
            Assert.AreEqual("夜班", record.GetObject("value").GetString("line"));
            migrated.Commit();
        }
        finally { root.Delete(true); }
    }

    [TestMethod]
    public async Task HostSettingsMigrateOnceAndAreReadThroughThePluginLibrary()
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            using var cert = Certificate();
            var archive = Pack(folder.FullName, "prefs", cert, """
                {"id":"prefs","name":"Preferences","packageName":"example.prefs","apiVersion":2,"entry":"index.js",
                 "settings":[{"key":"flag","title":"Flag","type":"boolean","default":false}]}
                """, "globalThis.handlers = {};");
            using var scripts = new PluginScripts();
            HostPort? port = null;
            port = new(item => Assert.IsTrue(Script(port!, scripts, item)));
            await using var runtime = new PluginRuntime(folder.FullName, port, _ => { }, (_, _, _, _, _) => throw new AssertFailedException());
            runtime.Load();
            var package = runtime.Install(archive, false);
            var legacy = Path.Combine(folder.FullName, "plugins", "data", package.StorageKey, "settings.sqlite");
            using (var old = new MemoryDb(legacy)) old.Write("setting/flag", "true", internalWrite: true);
            var preset = WorkspaceIds.New();
            runtime.Settings(preset);
            using var fs = new ContainerFS(Path.Combine(folder.FullName, "plugins", "storage"));
            var file = fs.Get(package.StorageKey, fs.Container(package.StorageKey), "settings.library", false, false);
            var path = fs.Open(package.StorageKey, file, ResourceAccess.Read).Path;
            bool Flag()
            {
                using var db = new LibraryDb(path, false);
                db.Begin(["settings"], "readonly");
                return db.Get("settings", "flag")!.GetValue<bool>();
            }
            Assert.IsTrue(Flag());
            runtime.SetSetting("prefs", "flag", JsonValue.Create(false), new() { ["preset"] = preset });
            Assert.IsFalse(Flag());
            using var preserved = MemoryDb.ReadOnly(legacy);
            Assert.AreEqual("true", preserved.Get("setting/flag"));
        }
        finally { folder.Delete(true); }
    }

    [TestMethod]
    public async Task SignedPluginWritesBinaryAndSearchesItsLibraryInAnotherInvocation()
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            using var cert = Certificate();
            var package = Pack(folder.FullName, "store", cert, """
                {"id":"store","name":"Storage","packageName":"example.store","apiVersion":2,"entry":"index.js",
                 "actions":{"handlers":{"test":"test"}}}
                """, """
                globalThis.handlers = { async test(event, {Storage, ContainerFS: fs, Assets: assets, Library}) {
                    const root = await Storage.getContainer("plugin");
                    const file = await fs.getFile(root, "notes.library", {create:true});
                    const url = await fs.open(file, event.write ? ["read", "write"] : ["read"]);
                    if (event.write) {
                        {
                            await using write = await Library.transform(url);
                            const schema = await write.upgrade(1);
                            await schema.createStore("notes", {keyPath:"id"});
                            await schema.createIndex("notes", "title", "title", {unique:true});
                            await write.put("notes", {id:"n", title:"星空物語", data:new Blob(["世界"]), bytes:new Uint8Array([0,255])});
                        }
                        let rolledBack = false;
                        try {
                            await using discarded = await Library.transform(url);
                            await discarded.delete("notes", "n");
                            await discarded.put("notes", {id:null, title:"invalid"});
                        } catch { rolledBack = true; }
                        if (!rolledBack) throw new Error("A failed scoped write must roll back");
                        await fs.close(url);
                        const raw = await fs.open(await fs.getFile(root, "data", {create:true}), ["read","write"]);
                        await assets.write(raw, new Uint8Array([1,2,255]));
                        return (await assets.read(raw)).bytes[2];
                    }
                    try {
                        await using read = await Library.read(url);
                        const store = read.store("notes");
                        const record = await store.index("title").get("星空物語");
                        return {text:await record.data.text(), byte:record.bytes[1], hits:(await store.search("星空物")).length};
                    } finally { await fs.close(url); }
                } };
                """);
            using var scripts = new PluginScripts();
            HostPort? port = null;
            port = new(item => Assert.IsTrue(Script(port!, scripts, item)));
            await using var runtime = new PluginRuntime(folder.FullName, port, _ => { }, (_, _, _, _, _) => throw new AssertFailedException());
            var preset = WorkspaceIds.New();
            Task<JsonNode?> Run(bool write) => runtime.Debug(package, Path.Combine(folder.FullName, "preview"), preset,
                "minirp://hooks/example.store/test", new() { ["write"] = write }, default);
            Assert.AreEqual(255, (await Run(true))!.GetValue<int>());
            var result = await Run(false);
            Assert.AreEqual("世界", result.GetString("text"));
            Assert.AreEqual(255, result.GetInt32("byte"));
            Assert.AreEqual(1, result.GetInt32("hits"));
        }
        finally { folder.Delete(true); }
    }
}
