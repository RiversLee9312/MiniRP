using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Channels;

namespace MiniRP.Core.Tests;

[TestClass]
public sealed class WorkspaceArm64MigrationTests
{
    [TestMethod]
    public async Task OfflineRecoveryVerifiesOriginalDiskAndNeverChangesSource()
    {
        var root = Directory.CreateTempSubdirectory("minirp-arm-recovery-");
        try
        {
            var source = Path.Combine(root.FullName, "source");
            var target = Path.Combine(root.FullName, "recovered");
            var preset = WorkspaceIds.New();
            var room = WorkspaceIds.New();
            var relative = Path.Combine("conversations", preset, room, "agents", "chat.sqlite");
            var database = Path.Combine(source, relative);
            var bytes = new byte[AgentContainer.Chunk];
            bytes[0] = 17;
            var hash = AgentContainer.Hash(bytes);
            var blob = AgentContainer.Blob(source, preset, hash);
            await AgentContainer.WriteChunk(blob, bytes, CancellationToken.None);
            var legacy = new JsonObject { ["version"] = 3, ["image"] = new string('1', 64),
                ["bytes"] = 512L * 1024 * 1024, ["chunks"] = new JsonObject { ["0"] = hash } };
            var current = (JsonObject)legacy.DeepClone();
            current["version"] = 4;
            current["guest_arch"] = "aarch64";
            current["rollback"] = legacy.DeepClone();
            using (var db = new MemoryDb(database))
                db.WriteInternal((AgentContainer.StateKey, JsonValues.Serialize(current)));
            File.WriteAllText(Path.Combine(source, ".fixture"), "preserve");
            var original = File.ReadAllBytes(database);
            await ContainerRecovery.Run(source, preset, room, null, CancellationToken.None);
            await Assert.ThrowsExactlyAsync<IOException>(() => ContainerRecovery.Run(source, preset, room, source, CancellationToken.None));
            using (var cancelled = new CancellationTokenSource())
            {
                cancelled.Cancel();
                await Assert.ThrowsAsync<OperationCanceledException>(() => ContainerRecovery.Run(source, preset, room, target, cancelled.Token));
            }
            Assert.IsFalse(Directory.Exists(target));
            var originalBlob = File.ReadAllBytes(blob);
            File.WriteAllBytes(blob, [0]);
            await Assert.ThrowsExactlyAsync<InvalidDataException>(() => ContainerRecovery.Run(source, preset, room, target, CancellationToken.None));
            Assert.IsFalse(Directory.Exists(target));
            File.WriteAllBytes(blob, originalBlob);
            await ContainerRecovery.Run(source, preset, room, target, CancellationToken.None);
            using (var recovered = MemoryDb.ReadOnly(Path.Combine(target, relative)))
                Assert.IsTrue(JsonNode.DeepEquals(legacy, JsonValues.ParseObject(recovered.Get(AgentContainer.StateKey)!)));
            CollectionAssert.AreEqual(original, File.ReadAllBytes(database));
            Assert.AreEqual("preserve", File.ReadAllText(Path.Combine(target, ".fixture")));
            await Assert.ThrowsExactlyAsync<IOException>(() => ContainerRecovery.Run(source, preset, room, target, CancellationToken.None));

            // LayerFS keeps the original disk and the earlier rollback point
            // available for the offline raw-image export command.
            var migrated = AgentContainer.LayerCheckpoint(new(WorkspaceIds.New(), WorkspaceIds.New(),
                "12" + new string('2', 64), new string('3', 64)), new string('4', 64), current);
            migrated["workspace"] = room;
            using (var db = new MemoryDb(database))
                db.WriteInternal((AgentContainer.StateKey, JsonValues.Serialize(migrated)));
            var beforeExport = File.ReadAllBytes(database);
            var offline = Path.Combine(root.FullName, "original-disk-export");
            using (var cancelled = new CancellationTokenSource())
            {
                cancelled.Cancel();
                await Assert.ThrowsAsync<OperationCanceledException>(() => ContainerRecovery.ExportOriginal(source, preset, room, offline, cancelled.Token));
            }
            Assert.IsFalse(Directory.Exists(offline));
            File.WriteAllBytes(blob, [0]);
            await Assert.ThrowsExactlyAsync<InvalidDataException>(() => ContainerRecovery.ExportOriginal(source, preset, room, offline, CancellationToken.None));
            Assert.IsFalse(Directory.Exists(offline));
            File.WriteAllBytes(blob, originalBlob);
            await ContainerRecovery.ExportOriginal(source, preset, room, offline, CancellationToken.None);
            using var expectedHash = System.Security.Cryptography.IncrementalHash.CreateHash(System.Security.Cryptography.HashAlgorithmName.SHA256);
            expectedHash.AppendData(bytes);
            var zeros = new byte[AgentContainer.Chunk];
            for (long offset = bytes.Length; offset < legacy["bytes"]!.GetValue<long>(); offset += zeros.Length)
                expectedHash.AppendData(zeros);
            var expected = Convert.ToHexStringLower(expectedHash.GetHashAndReset());
            foreach (var name in new[] { "workspace.raw", "pre-arm64.raw" })
            {
                using var stream = File.OpenRead(Path.Combine(offline, name));
                Assert.AreEqual(legacy["bytes"]!.GetValue<long>(), stream.Length);
                Assert.AreEqual(expected, Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(stream)));
            }
            Assert.AreEqual(expected + "  workspace.raw\n" + expected + "  pre-arm64.raw\n",
                Encoding.UTF8.GetString(File.ReadAllBytes(Path.Combine(offline, "SHA256SUMS"))));
            Assert.IsTrue(JsonNode.DeepEquals(current, JsonValues.ParseObject(File.ReadAllText(Path.Combine(offline, "checkpoint.json")))));
            CollectionAssert.AreEqual(beforeExport, File.ReadAllBytes(database));
            CollectionAssert.AreEqual(originalBlob, File.ReadAllBytes(blob));
            await Assert.ThrowsExactlyAsync<IOException>(() => ContainerRecovery.ExportOriginal(source, preset, room, offline, CancellationToken.None));
        }
        finally { root.Delete(recursive: true); }
    }

    [TestMethod]
    [DataRow("success")]
    [DataRow("proot-success")]
    [DataRow("backend-mismatch")]
    [DataRow("missing")]
    [DataRow("corrupt")]
    [DataRow("wrong-architecture")]
    [DataRow("wrong-storage")]
    [DataRow("unverified")]
    [DataRow("cancelled")]
    [DataRow("interrupted-reopen")]
    [DataRow("changed-checkpoint")]
    public async Task OldWorkspaceIsOnlyReplacedAfterVerifiedArm64Migration(string scenario)
    {
        var root = Directory.CreateTempSubdirectory("minirp-arm-workspace-");
        try
        {
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            using var user = CancellationTokenSource.CreateLinkedTokenSource(deadline.Token);
            var database = Path.Combine(root.FullName, "session.sqlite");
            var preset = WorkspaceIds.New();
            var selection = new AgentContainer.Rooms.Selection(preset, WorkspaceIds.New(), database);
            var bytes = new byte[AgentContainer.Chunk];
            bytes[0] = 17;
            var hash = AgentContainer.Hash(bytes);
            var blob = AgentContainer.Blob(root.FullName, preset, hash);
            if (scenario != "missing") await AgentContainer.WriteChunk(blob, bytes, deadline.Token);
            if (scenario == "corrupt") File.WriteAllBytes(blob, [0]);
            var legacy = new JsonObject { ["version"] = 3, ["image"] = new string('1', 64),
                ["bytes"] = 512L * 1024 * 1024, ["chunks"] = new JsonObject { ["0"] = hash } };
            using (var db = new MemoryDb(database))
                db.WriteInternal((AgentContainer.StateKey, JsonValues.Serialize(legacy)));
            JsonObject State()
            {
                using var db = MemoryDb.OpenScratch(database);
                return JsonValues.ParseObject(db.Get(AgentContainer.StateKey)!);
            }

            var requests = Channel.CreateUnbounded<JsonObject>();
            var fixture = new LayerFsProtocolFixture(root.FullName);
            HostPort? port = null;
            port = new HostPort(request => { if (!fixture.Handle(port!, request)) requests.Writer.TryWrite(request); }, deadline.Token);
            var vm = new AgentContainer.RoomVm(port, root.FullName, selection);
            var backend = scenario is "proot-success" or "backend-mismatch" ? "proot" : "qemu";
            var starting = vm.Start(user.Token);
            var stopped = false;
            try
            {
                await AcceptRuntime(port, requests, deadline.Token, backend);
                if (scenario is "missing" or "corrupt")
                {
                    if (scenario == "missing") await Assert.ThrowsAsync<IOException>(() => starting);
                    else await Assert.ThrowsExactlyAsync<InvalidDataException>(() => starting);
                    Assert.IsTrue(JsonNode.DeepEquals(legacy, State()));
                    Assert.IsFalse(requests.Reader.TryRead(out _), "A damaged disk must not be booted.");
                    return;
                }

                var boot = await requests.Reader.ReadAsync(deadline.Token);
                Assert.AreEqual("container_run", boot.GetString("kind"));
                Assert.AreEqual(backend, boot.GetString("backend"));
                Assert.IsFalse(boot.ContainsKey("initialize"));
                if (backend == "qemu")
                {
                    var arguments = boot.GetArray("arguments").Select(node => JsonValues.GetText(node)).ToArray();
                    CollectionAssert.Contains(arguments, "virt,gic-version=3");
                    CollectionAssert.Contains(arguments, "cortex-a72");
                    Assert.IsTrue(arguments.Any(argument => argument.Contains("virtio-9p-device", StringComparison.Ordinal)));
                    Assert.IsFalse(arguments.Any(argument => argument.Contains("workspace.raw", StringComparison.Ordinal)));
                    Assert.IsFalse(arguments.Any(argument => argument.Contains("minirp.initialize=1", StringComparison.Ordinal)));
                }
                else Assert.IsFalse(boot.ContainsKey("arguments"), "PRoot never receives QEMU arguments.");
                var mailbox = Path.Combine(vm.DirectoryPath, "mailbox.raw");
                Assert.IsFalse(File.Exists(Path.Combine(vm.DirectoryPath, "workspace.raw")));
                if (scenario is "cancelled" or "interrupted-reopen") user.Cancel();
                if (scenario == "changed-checkpoint")
                {
                    var concurrent = (JsonObject)legacy.DeepClone();
                    concurrent["image"] = new string('3', 64);
                    using var db = MemoryDb.OpenScratch(database);
                    db.WriteInternal((AgentContainer.StateKey, JsonValues.Serialize(concurrent)));
                }
                WriteHeader(mailbox, new() { ["ready"] = true,
                    ["guest_arch"] = scenario == "wrong-architecture" ? "x86_64" : "aarch64",
                    ["backend"] = scenario == "backend-mismatch" ? "qemu" : backend,
                    ["workspace_storage"] = scenario == "wrong-storage" ? "ext4" : "layerfs",
                    ["workspace_verified"] = scenario != "unverified",
                    ["workspace_fs"] = true, ["unlimited_shell"] = true, ["legacy_native_files"] = 1 });
                if (scenario is "wrong-architecture" or "wrong-storage" or "unverified" or "backend-mismatch")
                {
                    await Assert.ThrowsExactlyAsync<IOException>(() => starting);
                    Assert.IsTrue(JsonNode.DeepEquals(legacy, State()));
                    return;
                }

                if (scenario is "cancelled" or "interrupted-reopen") await Assert.ThrowsAsync<OperationCanceledException>(() => starting);
                else if (scenario == "changed-checkpoint") await Assert.ThrowsExactlyAsync<IOException>(() => starting);
                else await starting;
                var state = State();
                if (scenario == "interrupted-reopen")
                {
                    Assert.IsTrue(JsonNode.DeepEquals(legacy, state));
                    await vm.Stop(save: false);
                    stopped = true;
                    var retry = new AgentContainer.RoomVm(port, root.FullName, selection);
                    var retrying = retry.Start(deadline.Token);
                    try
                    {
                        await AcceptRuntime(port, requests, deadline.Token, backend);
                        var retryBoot = await requests.Reader.ReadAsync(deadline.Token);
                        Assert.AreEqual("container_run", retryBoot.GetString("kind"));
                        Assert.AreEqual(boot.GetString("branch"), retryBoot.GetString("branch"));
                        WriteHeader(Path.Combine(retry.DirectoryPath, "mailbox.raw"), new()
                        { ["ready"] = true, ["guest_arch"] = "aarch64", ["backend"] = backend, ["workspace_storage"] = "layerfs", ["workspace_verified"] = true });
                        await retrying;
                        Assert.IsTrue(AgentContainer.IsLayerCheckpoint(State()));
                        Assert.AreEqual(1, fixture.LegacyImports);
                    }
                    finally { await retry.Stop(save: false); }
                    return;
                }
                if (scenario is "success" or "proot-success")
                {
                    Assert.AreEqual(5, state.GetInt32("version"));
                    Assert.AreEqual("aarch64", state.GetString("guest_arch"));
                    Assert.AreEqual(new string('2', 64), state.GetString("image"));
                    Assert.IsTrue(JsonNode.DeepEquals(legacy, AgentContainer.OriginalLayerDisk(state)));
                    StringAssert.Contains(vm.NativeDependencyNotice ?? "", "x86-64");
                    var rollbackDisk = Path.Combine(root.FullName, "recovered.raw");
                    await AgentContainer.Restore(root.FullName, preset, rollbackDisk, AgentContainer.OriginalLayerDisk(state), deadline.Token);
                    using var original = File.OpenRead(rollbackDisk);
                    Assert.AreEqual(17, original.ReadByte());
                    await vm.Stop(save: false);
                    stopped = true;
                    var reopened = new AgentContainer.RoomVm(port, root.FullName, selection);
                    var repeated = reopened.Start(deadline.Token);
                    try
                    {
                        // The preceding run emitted its cancellation.
                        await AcceptRuntime(port, requests, deadline.Token, backend);
                        var next = await requests.Reader.ReadAsync(deadline.Token);
                        Assert.AreEqual("container_run", next.GetString("kind"));
                        Assert.AreEqual(backend, next.GetString("backend"));
                        var nextMailbox = Path.Combine(reopened.DirectoryPath, "mailbox.raw");
                        WriteHeader(nextMailbox, new() { ["ready"] = true, ["guest_arch"] = "aarch64",
                            ["backend"] = backend,
                            ["workspace_storage"] = "layerfs", ["workspace_verified"] = true });
                        await repeated;
                        Assert.IsTrue(JsonNode.DeepEquals(state, State()));
                        Assert.AreEqual(1, fixture.LegacyImports, "Reopening the immutable LayerFS reference must not replay the old disk.");
                    }
                    finally { await reopened.Stop(save: false); }
                    return;
                }
                if (scenario == "changed-checkpoint")
                    Assert.AreEqual(new string('3', 64), state.GetString("image"));
                else Assert.IsTrue(JsonNode.DeepEquals(legacy, state));
            }
            finally
            {
                if (!stopped) await vm.Stop(save: false);
            }
        }
        finally { root.Delete(true); }
    }

    private static async Task AcceptRuntime(HostPort port, Channel<JsonObject> requests, CancellationToken ct,
        string backend = "qemu")
    {
        JsonObject request;
        do { request = await requests.Reader.ReadAsync(ct); } while (request.GetString("kind") == "cancel_io");
        Assert.AreEqual("container_runtime", request.GetString("kind"));
        var result = new JsonObject { ["room_vm"] = true, ["guest_arch"] = "aarch64", ["workspace_storage"] = "layerfs", ["image"] = new string('2', 64) };
        if (backend == "proot") result["backend"] = backend;
        port.Reply(new() { ["id"] = request.GetString("id"), ["result"] = result });
    }

    private static void WriteHeader(string mailbox, JsonObject value)
    {
        var buffer = Encoding.UTF8.GetBytes(JsonValues.Serialize(value));
        Array.Resize(ref buffer, 64 * 1024);
        using var stream = File.Open(mailbox, FileMode.Open, FileAccess.Write, FileShare.ReadWrite);
        stream.Write(buffer);
    }

}
