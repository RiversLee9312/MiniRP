using System.Text.Json.Nodes;
using System.Diagnostics;
using MiniRP.Desktop;

namespace MiniRP.Core.Tests;

[TestClass]
public sealed class NativeContainerRuntimeTests
{
    public TestContext TestContext { get; set; } = null!;

    [TestMethod]
    public async Task PublishedHostBootsVerifiedAlpineAndRunsCommandsAsTheWorkspaceUser()
    {
        if (Environment.GetEnvironmentVariable("MINIRP_NATIVE_CONTAINER_TEST") != "1")
            Assert.Inconclusive("Set MINIRP_NATIVE_CONTAINER_TEST=1 with a verified QEMU and Alpine runtime.");
        var root = Directory.CreateTempSubdirectory("minirp-alpine-");
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(300));
            PlatformHost? platform = null;
            var port = new HostPort(item => platform!.Handle(item), timeout.Token);
            await using var browser = new BrowserHost(root.FullName);
            await using var host = platform = new PlatformHost(port.Reply, port.TakeBinary, port.WriteBinary, browser, root.FullName);
            var database = Path.Combine(root.FullName, "room.sqlite");
            using (var db = new MemoryDb(database)) db.Write("probe", "fixture", internalWrite: true);
            var selection = new AgentContainer.Rooms.Selection(WorkspaceIds.New(), WorkspaceIds.New(), database);
            Task<JsonObject> Shell(AgentContainer.RoomVm vm, string command, CancellationToken? cancellation = null) => vm.Command(new()
            {
                ["op"] = "shell", ["command"] = command, ["seconds"] = 10,
                ["memory_mib"] = 256, ["size"] = 0, ["asset_output"] = false
            }, null, cancellation ?? timeout.Token);
            Task<JsonObject> FileCommand(AgentContainer.RoomVm vm, string method, string path, bool create = false,
                string? version = null, PluginRuntime.AssetContent? content = null) => vm.Command(new()
            {
                ["op"] = "filesystem", ["method"] = method, ["path"] = path, ["create"] = create, ["version"] = version
            }, content, timeout.Token);
            JsonObject State(string path)
            {
                using var db = MemoryDb.OpenScratch(path);
                return JsonValues.ParseObject(db.Get(AgentContainer.StateKey)!);
            }
            var assetPath = Path.Combine(root.FullName, "asset.bin");
            var assetBytes = new byte[] { 0, 1, 2, 255, 127, 42 };
            File.WriteAllBytes(assetPath, assetBytes);
            var vm = new AgentContainer.RoomVm(port, root.FullName, selection);
            var started = false;
            try
            {
                var start = Stopwatch.GetTimestamp();
                await vm.Start(timeout.Token);
                started = true;
                Assert.IsTrue(vm.Alive);
                TestContext.WriteLine($"First open: {Stopwatch.GetElapsedTime(start).TotalMilliseconds:F0} ms; materializations={vm.Materializations}; bytes_materialized={vm.BytesMaterialized}");
                Assert.IsFalse(File.Exists(Path.Combine(vm.DirectoryPath, "workspace.raw")));
                var write = await Shell(vm, "test \"$(id -u)\" = 1000 && test \"$(id -g)\" = 1000 && " +
                    "test \"$(id -G)\" = 1000 && test \"$(uname -m)\" = aarch64 && test \"$(pwd)\" = /workspace && " +
                    "test ! -w /etc && test -b /dev/minirp-mailbox && test ! -r /dev/minirp-mailbox && " +
                    "printf fixture > minirp-probe.txt && mkdir .hidden && " +
                    "python3 -c 'import sqlite3,struct; c=sqlite3.connect(\".hidden/state.sqlite\"); " +
                    "c.execute(\"create table fixture(value text)\"); c.execute(\"insert into fixture values (?)\",(\"original\",)); c.commit(); " +
                    "b=bytearray(64); b[:7]=bytes.fromhex(\"7f454c46020101\"); struct.pack_into(\"<HHI\", b, 16, 3, 62, 1); " +
                    "open(\".hidden/legacy.node\",\"wb\").write(b)'");
                Assert.AreEqual(0, write.GetInt32("exit_code"), write.GetString("error"));
                var afterCommand = State(database);
                await vm.Save(timeout.Token);
                Assert.AreEqual(AgentContainer.LayerState(afterCommand).Revision, AgentContainer.LayerState(State(database)).Revision,
                    "An unchanged explicit checkpoint must reuse the existing commit.");
                var read = await Shell(vm, "cat minirp-probe.txt");
                Assert.AreEqual(0, read.GetInt32("exit_code"), read.GetString("error"));
                Assert.AreEqual("fixture", read.GetString("output"));
                Assert.IsTrue(vm.SupportsFileSystem);
                var created = await FileCommand(vm, "file", "transferred.bin", create: true);
                Assert.AreEqual("file", created.GetString("kind"));
                var upload = new PluginRuntime.AssetContent("application/octet-stream", assetBytes.Length,
                    token => PluginAssetStore.ReadFile(assetPath, token));
                var uploaded = await FileCommand(vm, "write", "transferred.bin", version: created.GetString("version"), content: upload);
                Assert.IsTrue(uploaded.GetBoolean("changed"), uploaded.GetString("error"));
                var download = await FileCommand(vm, "read", "transferred.bin");
                Assert.AreEqual(assetBytes.Length, download.GetInt32("size"));
                using (var source = vm.ReadOutput())
                {
                    var actual = new byte[assetBytes.Length];
                    await source.ReadExactlyAsync(actual, timeout.Token);
                    CollectionAssert.AreEqual(assetBytes, actual);
                }
                var escaped = await FileCommand(vm, "read", "../etc/passwd");
                Assert.IsFalse(string.IsNullOrEmpty(escaped.GetString("error")));
                using (var cancel = CancellationTokenSource.CreateLinkedTokenSource(timeout.Token))
                {
                    var pending = Shell(vm, "sleep 60", cancel.Token);
                    await Task.Delay(300, timeout.Token);
                    cancel.Cancel();
                    var cancelled = await pending;
                    StringAssert.Contains(cancelled.GetString("error"), "interrupted");
                }
                Assert.IsTrue(vm.Alive);
            }
            finally { await vm.Stop(save: started); }
            Assert.IsFalse(vm.Alive);
            Assert.IsFalse(Directory.Exists(vm.DirectoryPath), "The stopped VM left its run files behind.");

            var original = State(database);
            Assert.IsTrue(AgentContainer.IsLayerCheckpoint(original));
            Assert.IsFalse(original.ContainsKey("chunks"));
            var treeDirectory = Path.Combine(root.FullName, "workspace-layerfs", "working", selection.Preset, selection.Room, "guest-workspace");
            Assert.IsTrue(File.Exists(Path.Combine(treeDirectory, "minirp-probe.txt")));
            var savedTimestamp = File.GetLastWriteTimeUtc(Path.Combine(treeDirectory, "minirp-probe.txt"));
            var reopened = new AgentContainer.RoomVm(port, root.FullName, selection);
            started = false;
            try
            {
                var start = Stopwatch.GetTimestamp();
                await reopened.Start(timeout.Token);
                started = true;
                Assert.IsTrue(reopened.Alive);
                TestContext.WriteLine($"Clean reopen: {Stopwatch.GetElapsedTime(start).TotalMilliseconds:F0} ms; materializations={reopened.Materializations}; bytes_materialized={reopened.BytesMaterialized}");
                Assert.AreEqual(0, reopened.Materializations, "Clean reopen must not export or copy the workspace.");
                Assert.AreEqual(0L, reopened.BytesMaterialized);
                Assert.IsFalse(File.Exists(Path.Combine(reopened.DirectoryPath, "workspace.raw")));
                Assert.AreEqual(savedTimestamp, File.GetLastWriteTimeUtc(Path.Combine(treeDirectory, "minirp-probe.txt")));
                Assert.IsTrue(JsonNode.DeepEquals(original, State(database)));
                var migrated = State(database);
                Assert.AreEqual("aarch64", migrated.GetString("guest_arch"));
                Assert.IsTrue(AgentContainer.IsLayerCheckpoint(migrated));
                var read = await Shell(reopened, "test \"$(id -u)\" = 1000 && cat minirp-probe.txt");
                Assert.AreEqual(0, read.GetInt32("exit_code"), read.GetString("error"));
                Assert.AreEqual("fixture", read.GetString("output"), "The reopened VM did not restore the checkpoint.");
                var hidden = await Shell(reopened, "python3 -c 'import sqlite3; " +
                    "c=sqlite3.connect(\".hidden/state.sqlite\"); print(c.execute(\"select value from fixture\").fetchone()[0]); " +
                    "assert open(\".hidden/legacy.node\",\"rb\").read()[18:20] == bytes([62,0])'");
                Assert.AreEqual(0, hidden.GetInt32("exit_code"), hidden.GetString("error"));
                Assert.AreEqual("original\n", hidden.GetString("output"));
                var changed = await Shell(reopened, "printf updated > minirp-probe.txt");
                Assert.AreEqual(0, changed.GetInt32("exit_code"));
                var current = State(database);
                Assert.AreNotEqual(AgentContainer.LayerState(original).Revision, AgentContainer.LayerState(current).Revision);

                // Restore the earlier immutable commit as a separate branch while the original
                // VM remains live; shared host preparation must not block it.
                var branchDatabase = Path.Combine(root.FullName, "branch.sqlite");
                using (var db = new MemoryDb(branchDatabase))
                    db.WriteInternal((AgentContainer.StateKey, JsonValues.Serialize(original)));
                var branch = new AgentContainer.RoomVm(port, root.FullName,
                    new AgentContainer.Rooms.Selection(selection.Preset, WorkspaceIds.New(), branchDatabase));
                var branchStarted = false;
                try
                {
                    await branch.Start(timeout.Token);
                    branchStarted = true;
                    var branchRead = await Shell(branch, "cat minirp-probe.txt");
                    Assert.AreEqual(0, branchRead.GetInt32("exit_code"), branchRead.GetString("error"));
                    Assert.AreEqual("fixture", branchRead.GetString("output"));
                    Assert.AreEqual(0, (await Shell(branch, "printf branch > minirp-probe.txt")).GetInt32("exit_code"));
                }
                finally { await branch.Stop(save: branchStarted); }
                Assert.IsFalse(branch.Alive);
                Assert.IsFalse(Directory.Exists(branch.DirectoryPath));
                Assert.IsTrue(JsonNode.DeepEquals(current, State(database)));
                Assert.IsTrue(reopened.Alive);
                Assert.AreEqual("updated", (await Shell(reopened, "cat minirp-probe.txt")).GetString("output"));
            }
            finally { await reopened.Stop(save: started); }
            Assert.IsFalse(reopened.Alive);
            Assert.IsFalse(Directory.Exists(reopened.DirectoryPath), "The reopened VM left its run files behind.");
        }
        finally { root.Delete(recursive: true); }
    }

    [TestMethod]
    public async Task VerifiedLegacyDiskMigratesAndBranchesWithoutChangingOriginalBytes()
    {
        var raw = Environment.GetEnvironmentVariable("MINIRP_LEGACY_CONTAINER_RAW");
        if (Environment.GetEnvironmentVariable("MINIRP_NATIVE_CONTAINER_TEST") != "1" || string.IsNullOrWhiteSpace(raw))
            Assert.Inconclusive("Set MINIRP_LEGACY_CONTAINER_RAW to the verified synthetic historical fixture.");
        var root = Directory.CreateTempSubdirectory("minirp-layerfs-legacy-");
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(5));
            var token = timeout.Token;
            async Task<byte[]> HashSource()
            {
                await using var stream = File.OpenRead(raw!);
                return await System.Security.Cryptography.SHA256.HashDataAsync(stream, token);
            }
            var originalHash = await HashSource();
            var preset = WorkspaceIds.New();
            var room = WorkspaceIds.New();
            var database = Path.Combine(root.FullName, "session.sqlite");
            var legacy = await AgentContainer.Checkpoint(root.FullName, preset, raw!, new string('9', 64), token);
            legacy["version"] = 3;
            legacy.Remove("guest_arch");
            using (var db = new MemoryDb(database)) db.WriteInternal((AgentContainer.StateKey, JsonValues.Serialize(legacy)));

            PlatformHost? platform = null;
            var port = new HostPort(item => platform!.Handle(item), token);
            await using var browser = new BrowserHost(root.FullName);
            await using var host = platform = new PlatformHost(port.Reply, port.TakeBinary, port.WriteBinary, browser, root.FullName);
            Task<JsonObject> Shell(AgentContainer.RoomVm vm, string command) => vm.Command(new()
            {
                ["op"] = "shell", ["command"] = command, ["seconds"] = 15, ["memory_mib"] = 256,
                ["size"] = 0, ["asset_output"] = false
            }, null, token);
            var vm = new AgentContainer.RoomVm(port, root.FullName, new(preset, room, database));
            var started = false;
            JsonObject migrated;
            try
            {
                var start = Stopwatch.GetTimestamp();
                await vm.Start(token);
                started = true;
                TestContext.WriteLine($"Legacy conversion and open: {Stopwatch.GetElapsedTime(start).TotalMilliseconds:F0} ms; materializations={vm.Materializations}; bytes_materialized={vm.BytesMaterialized}");
                Assert.IsFalse(File.Exists(Path.Combine(vm.DirectoryPath, "workspace.raw")));
                using (var db = MemoryDb.ReadOnly(database)) migrated = JsonValues.ParseObject(db.Get(AgentContainer.StateKey)!);
                Assert.IsTrue(AgentContainer.IsLayerCheckpoint(migrated));
                Assert.IsTrue(JsonNode.DeepEquals(legacy, AgentContainer.OriginalLayerDisk(migrated)));
                StringAssert.Contains(vm.NativeDependencyNotice ?? "", "x86-64");
                var read = await Shell(vm, "test \"$(uname -m)\" = aarch64 && test \"$(id -u)\" = 1000 && cat retained.txt");
                Assert.AreEqual(0, read.GetInt32("exit_code"), read.GetString("error"));
                Assert.AreEqual("fixture", read.GetString("output"));
                Assert.AreEqual(0, (await Shell(vm, "printf changed > retained.txt")).GetInt32("exit_code"));
                var branchDatabase = Path.Combine(root.FullName, "branch.sqlite");
                using (var db = new MemoryDb(branchDatabase)) db.WriteInternal((AgentContainer.StateKey, JsonValues.Serialize(migrated)));
                var branch = new AgentContainer.RoomVm(port, root.FullName, new(preset, WorkspaceIds.New(), branchDatabase));
                var branchStarted = false;
                try
                {
                    await branch.Start(token);
                    branchStarted = true;
                    Assert.AreEqual("fixture", (await Shell(branch, "cat retained.txt")).GetString("output"));
                    Assert.AreEqual(0, (await Shell(branch, "printf fork > retained.txt")).GetInt32("exit_code"));
                }
                finally { await branch.Stop(save: branchStarted); }
                Assert.AreEqual("changed", (await Shell(vm, "cat retained.txt")).GetString("output"));
            }
            finally { await vm.Stop(save: started); }
            CollectionAssert.AreEqual(originalHash, await HashSource());
        }
        finally { root.Delete(recursive: true); }
    }
}
