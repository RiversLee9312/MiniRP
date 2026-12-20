using System.IO.Compression;
using System.Text.Json.Nodes;

namespace MiniRP.Core.Tests;

[TestClass]
public sealed class VersionBlockTests
{
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void InterruptedNonSeekableWritesKeepPreviousVersionAndCanBeRetried(bool cancel)
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var path = Path.Combine(root.FullName, "versions", "0123456789ab", "chat.sqlite");
            var original = new byte[VersionBlocks.Size + 9];
            var replacement = new byte[VersionBlocks.Size * 2 + 17];
            new Random(104).NextBytes(original);
            new Random(105).NextBytes(replacement);
            VersionBlocks.Save(path, new MemoryStream(original));
            var manifest = AtomicFile.Read(path + VersionBlocks.Extension);
            using var cancellation = new CancellationTokenSource();
            using var interrupted = new InterruptedInput(replacement, VersionBlocks.Size + 7, cancel ? cancellation : null);
            if (cancel)
                Assert.ThrowsExactly<OperationCanceledException>(() => VersionBlocks.Save(path, interrupted, cancellation.Token));
            else
                Assert.ThrowsExactly<IOException>(() => VersionBlocks.Save(path, interrupted));
            Assert.AreEqual(manifest, AtomicFile.Read(path + VersionBlocks.Extension));
            using (var restored = VersionBlocks.Open(path))
            using (var bytes = new MemoryStream())
            {
                restored.CopyTo(bytes);
                CollectionAssert.AreEqual(original, bytes.ToArray());
            }
            using (var retry = new InterruptedInput(replacement, int.MaxValue, null)) VersionBlocks.Save(path, retry);
            using var result = VersionBlocks.Open(path);
            using var final = new MemoryStream();
            result.CopyTo(final);
            CollectionAssert.AreEqual(replacement, final.ToArray());
        }
        finally { root.Delete(true); }
    }

    private sealed class InterruptedInput(byte[] contents, int stopAt, CancellationTokenSource? cancellation) : Stream
    {
        private int position;
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => position; set => throw new NotSupportedException(); }
        public override int Read(byte[] buffer, int offset, int count)
        {
            if (position >= stopAt)
            {
                if (cancellation is null) throw new IOException("Interrupted fixture input.");
                cancellation.Cancel();
                return 0;
            }
            var length = Math.Min(Math.Min(count, 4093), Math.Min(contents.Length - position, stopAt - position));
            Array.Copy(contents, position, buffer, offset, length);
            position += length;
            return length;
        }
        public override void Flush() => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    [TestMethod]
    public void CorruptExecutionReceiptDoesNotReplaceSnapshotAndRepairAllowsCapture()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            using var db = new MemoryDb(Path.Combine(root.FullName, "live.sqlite"));
            var path = Path.Combine(root.FullName, "versions", "0123456789ab", "chat.sqlite");
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var call = AgentRun.Calls + "fixture";
            db.WriteInternal((call, """{"status":"completed","result":"first"}"""));
            ConversationStorage.Capture(db, path, paused: true);
            var manifest = AtomicFile.Read(path + VersionBlocks.Extension);
            db.WriteInternal((call, "{broken"));
            Assert.ThrowsExactly<InvalidOperationException>(() => ConversationStorage.Capture(db, path, paused: true));
            Assert.AreEqual(manifest, AtomicFile.Read(path + VersionBlocks.Extension));
            Assert.IsFalse(File.Exists(path + ".tmp"));
            var restored = Path.Combine(root.FullName, "previous.sqlite");
            ConversationVersions.Restore(path, restored);
            using (var previous = MemoryDb.ReadOnly(restored))
                Assert.AreEqual("first", JsonValues.ParseObject(previous.Get(call)!).GetString("result"));
            db.WriteInternal((call, """{"status":"completed","result":"repaired"}"""));
            ConversationStorage.Capture(db, path, paused: true);
            var retry = Path.Combine(root.FullName, "retry.sqlite");
            ConversationVersions.Restore(path, retry);
            using var snapshot = MemoryDb.ReadOnly(retry);
            Assert.AreEqual("repaired", JsonValues.ParseObject(snapshot.Get(call)!).GetString("result"));
        }
        finally { root.Delete(true); }
    }

    [TestMethod]
    public async Task SnapshotAloneRetainsItsAssetAndWorkspaceChunkUntilTheBranchIsRemoved()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var preset = WorkspaceIds.New();
            var folder = root.CreateSubdirectory("versions/0123456789ab");
            var snapshot = Path.Combine(folder.FullName, "chat.sqlite");
            var database = Path.Combine(root.FullName, "conversations", preset, "chat.sqlite");
            var attachments = root.CreateSubdirectory("attachments");
            var old = DateTime.UtcNow.AddDays(-60);
            string Chunk(char value)
            {
                var path = AgentContainer.Blob(root.FullName, preset, new string(value, 64));
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllText(path, "fixture");
                File.SetLastWriteTimeUtc(path, old);
                return path;
            }
            string Asset()
            {
                var path = Path.Combine(attachments.FullName, AgentAssetStorage.FilePrefix + WorkspaceIds.New());
                File.WriteAllText(path, "fixture");
                File.SetLastWriteTimeUtc(path, old);
                return path;
            }
            var originalChunk = Chunk('a'); var currentChunk = Chunk('b');
            var fresh = Chunk('c');
            File.SetLastWriteTimeUtc(fresh, DateTime.UtcNow);
            var unrelated = Path.Combine(Path.GetDirectoryName(fresh)!, "not-a-hash");
            File.WriteAllText(unrelated, "keep");
            File.SetLastWriteTimeUtc(unrelated, old);
            var originalAsset = Asset(); var currentAsset = Asset();
            string State(string chunk) => new JsonObject { ["version"] = 3, ["image"] = new string('0', 64),
                ["bytes"] = 512L * 1024 * 1024, ["chunks"] = new JsonObject { ["0"] = Path.GetFileName(chunk) } }.ToJsonString();
            string Metadata(string asset) => new JsonObject { ["id"] = Path.GetFileName(asset) }.ToJsonString();
            using (var db = new MemoryDb(database))
            {
                db.WriteInternal((AgentContainer.StateKey, State(originalChunk)),
                    ("_context/owned-asset/fixture", Metadata(originalAsset)));
                ConversationStorage.Capture(db, snapshot, paused: true);
                db.WriteInternal((AgentContainer.StateKey, State(currentChunk)),
                    ("_context/owned-asset/fixture", Metadata(currentAsset)));
            }
            await StorageMaintenance.Run(root.FullName, default);
            foreach (var file in new[] { originalChunk, currentChunk, originalAsset, currentAsset }) Assert.IsTrue(File.Exists(file));
            File.Delete(snapshot + VersionBlocks.Extension);
            await StorageMaintenance.Run(root.FullName, default);
            Assert.IsFalse(File.Exists(originalChunk));
            Assert.IsFalse(File.Exists(originalAsset));
            Assert.IsTrue(File.Exists(currentChunk));
            Assert.IsTrue(File.Exists(currentAsset));
            Assert.IsTrue(File.Exists(fresh));
            Assert.IsTrue(File.Exists(unrelated));
        }
        finally { root.Delete(true); }
    }

    [TestMethod]
    public void FailedProjectionDoesNotAlterLiveSessionOrPublishedSnapshot()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            using var live = new MemoryDb(Path.Combine(root.FullName, "live.sqlite"));
            live.Write("note", "live");
            var folder = root.CreateSubdirectory("versions/123456789abc");
            var path = Path.Combine(folder.FullName, "chat.sqlite");
            ConversationStorage.Capture(live, path, copy => copy.Write("note", "published", revision: 1));
            var manifest = AtomicFile.Read(path + VersionBlocks.Extension);
            Assert.ThrowsExactly<IOException>(() => ConversationStorage.Capture(live, path, copy =>
            {
                copy.Write("note", "unfinished", revision: 1);
                throw new IOException("fixture interrupted projection");
            }, paused: true));
            Assert.IsFalse(File.Exists(path + ".tmp"));
            Assert.AreEqual(manifest, AtomicFile.Read(path + VersionBlocks.Extension));
            Assert.AreEqual("live", live.Get("note"));
            var restored = Path.Combine(root.FullName, "restored.sqlite");
            ConversationVersions.Restore(path, restored);
            using var branch = MemoryDb.ReadOnly(restored);
            Assert.AreEqual("published", branch.Get("note"));
        }
        finally { root.Delete(true); }
    }

    [TestMethod]
    public async Task MaintenanceNeverDeletesAnActiveRunWhileTheRoomIsStarting()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var database = Path.Combine(root.FullName, "session.sqlite");
            using (var db = new MemoryDb(database)) db.Write("note", "synthetic");
            var requests = System.Threading.Channels.Channel.CreateUnbounded<JsonObject>();
            var fixture = new LayerFsProtocolFixture(root.FullName);
            HostPort? port = null;
            port = new HostPort(request => { if (!fixture.Handle(port!, request)) requests.Writer.TryWrite(request); });
            var vm = new AgentContainer.RoomVm(port, root.FullName,
                new AgentContainer.Rooms.Selection(WorkspaceIds.New(), WorkspaceIds.New(), database));
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            var starting = vm.Start(timeout.Token);
            try
            {
                var runtime = await requests.Reader.ReadAsync(timeout.Token);
                Assert.AreEqual("container_runtime", runtime.GetString("kind"));
                port.Reply(new() { ["id"] = runtime.GetString("id"), ["result"] = new JsonObject
                {
                    ["room_vm"] = true, ["image"] = new string('1', 64), ["guest_arch"] = "aarch64", ["workspace_storage"] = "layerfs"
                } });
                var boot = await requests.Reader.ReadAsync(timeout.Token);
                Assert.AreEqual("container_run", boot.GetString("kind"));
                var stale = root.CreateSubdirectory("container-runs/000000000001");
                var old = DateTime.UtcNow.AddDays(-3);
                Directory.SetLastWriteTimeUtc(stale.FullName, old);
                Directory.SetLastWriteTimeUtc(vm.DirectoryPath, old);
                await StorageMaintenance.Run(root.FullName, timeout.Token);
                Assert.IsFalse(Directory.Exists(stale.FullName));
                Assert.IsTrue(File.Exists(Path.Combine(vm.DirectoryPath, "mailbox.raw")));
                Assert.IsFalse(File.Exists(Path.Combine(vm.DirectoryPath, "workspace.raw")));
            }
            finally
            {
                timeout.Cancel();
                try { await starting; }
                catch (OperationCanceledException) { }
                finally { await vm.Stop(save: false); }
            }
            Assert.IsFalse(AgentContainer.ActiveRun(vm.DirectoryPath));
            Assert.IsFalse(Directory.Exists(vm.DirectoryPath));
        }
        finally { root.Delete(true); }
    }

    [TestMethod]
    public async Task ExportReusesOnlyVerifiedBlocksAndBoundsMemoryAcrossRevisions()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var path = Path.Combine(root.FullName, "versions", "0123456789ab", "chat.sqlite");
            var data = new byte[VersionBlocks.Size * 134 + 17];
            for (var i = 0; i < data.Length; i += VersionBlocks.Size) data[i] = (byte)(i / VersionBlocks.Size);
            var verified = new Dictionary<string, byte[]>();
            for (var round = 0; round < 2; round++)
            {
                data[^1]++;
                VersionBlocks.Save(path, new MemoryStream(data));
                var manifest = VersionBlocks.Read(path + VersionBlocks.Extension);
                using var output = new MemoryStream();
                await VersionBlocks.RestoreAsync(root.FullName, manifest, output, default, verified);
                Assert.IsTrue(output.GetBuffer().AsSpan(0, (int)output.Length).SequenceEqual(data));
                Assert.AreEqual(4 * 1024 * 1024, verified.Values.Sum(chunk => chunk.Length));
                await Assert.ThrowsAsync<OperationCanceledException>(() =>
                    VersionBlocks.RestoreAsync(root.FullName, manifest, Stream.Null, new(true), verified));
            }
            var last = VersionBlocks.Read(path + VersionBlocks.Extension);
            verified.Clear();
            File.WriteAllBytes(VersionBlocks.Blob(root.FullName, last.Hashes[0]), [0]);
            await Assert.ThrowsAsync<InvalidDataException>(() =>
                VersionBlocks.RestoreAsync(root.FullName, last, Stream.Null, default, verified));
            Assert.IsEmpty(verified);
        }
        finally { root.Delete(true); }
    }

    [TestMethod]
    public async Task ConcurrentBranchWritersShareChunksWithActiveReaders()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            const int writers = 8;
            const int rounds = 12;
            var shared = new byte[VersionBlocks.Size * rounds];
            new Random(631).NextBytes(shared);
            var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var tasks = Enumerable.Range(0, writers).Select(async index =>
            {
                var random = new Random(index);
                var path = Path.Combine(root.FullName, "versions", index.ToString("x12"), "chat.sqlite");
                await start.Task;
                for (var round = 0; round < rounds; round++)
                {
                    var bytes = new byte[VersionBlocks.Size + random.Next(1, 1024)];
                    shared.AsSpan(round * VersionBlocks.Size, VersionBlocks.Size).CopyTo(bytes);
                    random.NextBytes(bytes.AsSpan(VersionBlocks.Size));
                    VersionBlocks.Save(path, new MemoryStream(bytes));
                    using var restored = VersionBlocks.Open(path);
                    var actual = new byte[bytes.Length];
                    restored.ReadExactly(actual);
                    Assert.AreEqual(-1, restored.ReadByte());
                    CollectionAssert.AreEqual(bytes, actual);
                }
            }).ToArray();
            start.SetResult();
            await Task.WhenAll(tasks);
            var files = Directory.GetFiles(Path.Combine(root.FullName, VersionBlocks.Area));
            Assert.AreEqual(rounds * (writers + 1), files.Length);
            Assert.IsTrue(files.All(file => AgentContainer.IsHash(Path.GetFileName(file))));
        }
        finally { root.Delete(true); }
    }

    [TestMethod]
    public void MigrationComparesEveryByteAndHonorsCancellation()
    {
        var bytes = new byte[131073];
        new Random(1500).NextBytes(bytes);
        foreach (var offset in new[] { 0, 1, 65535, 65536, bytes.Length - 1 })
        {
            var modified = (byte[])bytes.Clone();
            modified[offset] ^= 1;
            Assert.ThrowsExactly<InvalidDataException>(() =>
                ConversationStorage.VerifyMigration(new MemoryStream(bytes), new MemoryStream(modified), default));
            Assert.ThrowsExactly<InvalidDataException>(() =>
                ConversationStorage.VerifyMigration(new MemoryStream(bytes, 0, offset), new MemoryStream(bytes), default));
            Assert.ThrowsExactly<InvalidDataException>(() =>
                ConversationStorage.VerifyMigration(new MemoryStream(bytes), new MemoryStream(bytes, 0, offset), default));
        }
        Assert.ThrowsExactly<OperationCanceledException>(() =>
            ConversationStorage.VerifyMigration(new MemoryStream(bytes), new MemoryStream(bytes), new CancellationToken(true)));
    }

    [TestMethod]
    public async Task AssetCollectionRequiresAllSnapshotRepresentationsToBeReadable()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var folder = root.CreateSubdirectory("versions/0123456789ab");
            var file = Path.Combine(folder.FullName, "chat.sqlite");
            var assets = root.CreateSubdirectory("attachments");
            string Asset()
            {
                var path = Path.Combine(assets.FullName, AgentAssetStorage.FilePrefix + WorkspaceIds.New());
                File.WriteAllText(path, "fixture");
                File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddDays(-60));
                return path;
            }
            var active = Asset();
            var expired = Asset();
            using (var db = new MemoryDb(file))
            {
                db.Write("_context/owned-asset/test", new JsonObject { ["id"] = Path.GetFileName(active) }.ToJsonString(), internalWrite: true);
                ConversationStorage.Capture(db, file);
                db.Write("_context/owned-asset/test", "", internalWrite: true);
            }
            ConversationStorage.MarkCompact(folder.FullName);
            await StorageMaintenance.Run(root.FullName, default);
            Assert.IsTrue(File.Exists(active));
            Assert.IsFalse(File.Exists(expired));
            var manifest = file + VersionBlocks.Extension;
            var backup = AtomicFile.Read(manifest);
            AtomicFile.Write(manifest, "{");
            await StorageMaintenance.Run(root.FullName, default);
            Assert.IsTrue(File.Exists(active));
            Assert.IsEmpty(Directory.GetFiles(root.FullName, "asset-scan-*"));
            AtomicFile.Write(manifest, backup);
            await StorageMaintenance.Run(root.FullName, default);
            Assert.IsTrue(File.Exists(active));
            File.Delete(manifest);
            await StorageMaintenance.Run(root.FullName, default);
            Assert.IsFalse(File.Exists(active));
        }
        finally { root.Delete(true); }
    }

    [TestMethod]
    public async Task MaintenanceKeepsAssetsReferencedOnlyByHistoricalWorldAndStopsOnInvalidHistory()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var assets = root.CreateSubdirectory("attachments");
            var id = AgentAssetStorage.FilePrefix + WorkspaceIds.New();
            var file = Path.Combine(assets.FullName, id);
            File.WriteAllText(file, "historical");
            File.SetLastWriteTimeUtc(file, DateTime.UtcNow.AddDays(-60));
            var folder = root.CreateSubdirectory("versions/123456789abc");
            var world = Path.Combine(folder.FullName, "world.json");
            ConversationStorage.WriteWorld(world, new JsonObject
            {
                ["asset_links"] = new JsonObject { ["old"] = new JsonObject
                {
                    ["attachment"] = new JsonObject { ["id"] = id }
                } }
            }.ToJsonString());
            await StorageMaintenance.Run(root.FullName, default);
            Assert.IsTrue(File.Exists(file));
            var manifest = world + VersionBlocks.Extension;
            AtomicFile.Write(manifest, "{");
            await StorageMaintenance.Run(root.FullName, default);
            Assert.IsTrue(File.Exists(file));
            File.Delete(manifest);
            await StorageMaintenance.Run(root.FullName, default);
            Assert.IsFalse(File.Exists(file));
        }
        finally { root.Delete(true); }
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task LegacyRollbackKeepsItsOwnAttachmentsEvenWhenMigrationWasInterrupted(bool compressed)
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            await Assert.ThrowsExactlyAsync<OperationCanceledException>(() => StorageMaintenance.Run(root.FullName, new(true)));
            var folder = root.CreateSubdirectory("versions/123456789abc");
            var world = Path.Combine(folder.FullName, "world.json");
            ConversationStorage.MarkCompact(folder.FullName);
            var id = AgentAssetStorage.FilePrefix + WorkspaceIds.New();
            var file = Path.Combine(root.CreateSubdirectory("attachments").FullName, id);
            File.WriteAllText(file, "asset");
            File.SetLastWriteTimeUtc(file, DateTime.UtcNow.AddDays(-60));
            var legacy = world + (compressed ? ".gz" : "");
            using (var raw = File.Create(legacy))
            using (Stream output = compressed ? new GZipStream(raw, CompressionLevel.Fastest) : raw)
                output.Write(System.Text.Encoding.UTF8.GetBytes(
                    """{"asset_links":{"old":{"attachment":{"id":"ID"}}}}""".Replace("ID", id)));
            await StorageMaintenance.Run(root.FullName, default);
            Assert.IsTrue(File.Exists(file));
            ConversationStorage.WriteWorld(world, "{}");
            await StorageMaintenance.Run(root.FullName, default);
            Assert.IsTrue(File.Exists(file));
            File.Delete(legacy);
            await StorageMaintenance.Run(root.FullName, default);
            Assert.IsFalse(File.Exists(file));
        }
        finally { root.Delete(true); }
    }

    [TestMethod]
    public async Task UnpackedTrashRetainsEveryReferencedVersionAndRejectsLinkedExports()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var trash = root.CreateSubdirectory("trash/000000000001");
            var target = root.CreateSubdirectory("outside");
            var link = Path.Combine(trash.FullName, "versions");
            if (OperatingSystem.IsWindows())
            {
                // Junctions work without developer mode or a symlink privilege.
                var start = new System.Diagnostics.ProcessStartInfo("powershell.exe")
                {
                    UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = root.FullName,
                    ArgumentList = { "-NoProfile", "-NonInteractive", "-Command",
                        "New-Item -ItemType Junction -Path $env:TEST_LINK -Target $env:TEST_TARGET -ErrorAction Stop | Out-Null" }
                };
                start.Environment["TEST_LINK"] = link;
                start.Environment["TEST_TARGET"] = target.FullName;
                using var process = System.Diagnostics.Process.Start(start)!;
                await process.WaitForExitAsync();
                Assert.AreEqual(0, process.ExitCode);
            }
            else Directory.CreateSymbolicLink(link, target.FullName);
            try
            {
                var sentinel = Path.Combine(target.FullName, "sentinel");
                File.WriteAllText(sentinel, "keep");
                await Assert.ThrowsExactlyAsync<IOException>(() =>
                    ConversationStorage.MigrateAsync(trash.FullName, (_, _) => Assert.Fail(), default));
                Assert.ThrowsExactly<InvalidDataException>(() =>
                    WorkspaceTransfer.EnsureUnlinked(Path.Combine(link, "sentinel"), root.FullName));
                var references = new[] { "chat.json", "conversations/room.json", "preset-session/blocks.json" };
                for (var i = 0; i < references.Length; i++)
                {
                    var id = (i + 1).ToString("x12");
                    var folder = root.CreateSubdirectory("versions/" + id);
                    ConversationStorage.MarkCompact(folder.FullName);
                    Directory.SetLastWriteTimeUtc(folder.FullName, DateTime.UtcNow.AddDays(-50));
                    AtomicFile.Write(Path.Combine(trash.FullName, references[i]),
                        new JsonObject { ["version"] = id }.ToJsonString());
                }
                await StorageMaintenance.Run(root.FullName, default);
                Assert.IsTrue(Directory.Exists(trash.FullName));
                Assert.IsFalse(File.Exists(trash.FullName + ".zip"));
                Assert.HasCount(3, Directory.GetDirectories(Path.Combine(root.FullName, "versions")));
                Assert.AreEqual("keep", File.ReadAllText(sentinel));
                var outsideAsset = Path.Combine(target.FullName, AgentAssetStorage.FilePrefix + WorkspaceIds.New());
                File.WriteAllText(outsideAsset, "outside");
                File.SetLastWriteTimeUtc(outsideAsset, DateTime.UtcNow.AddDays(-60));
                var linkedArea = Path.Combine(root.FullName, "attachments");
                Directory.Move(link, linkedArea);
                link = linkedArea;
                await StorageMaintenance.Run(root.FullName, default);
                Assert.AreEqual("outside", File.ReadAllText(outsideAsset));
            }
            finally { Directory.Delete(link); }
        }
        finally { root.Delete(true); }
    }

    [TestMethod]
    public void InterruptedRoomForkLeavesNoPartialSessionsAndCanRetry()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var world = new Workspace(root.FullName);
            world.Select(world.InitialPreset().Id, null);
            var parent = Path.GetDirectoryName(world.ChatRoot)!;
            var before = Directory.GetFileSystemEntries(parent);
            var version = ConversationVersions.Capture(world, new Dictionary<string, AgentSession>());
            world.Chat["blocks"] = new JsonArray(new JsonObject
            {
                ["id"] = "input", ["role"] = "user", ["content"] = "try again", ["version"] = version
            });
            var file = Path.Combine(ConversationVersions.VersionRoot(world, version), "chat.sqlite");
            using (var db = new MemoryDb(file)) db.Write("key", "original");
            using var stop = new CancellationTokenSource();
            IEnumerable<string> CancelAfterFirst()
            {
                yield return "chat";
                stop.Cancel();
            }
            Assert.ThrowsExactly<OperationCanceledException>(() =>
                ConversationVersions.Fork(world, "input", CancelAfterFirst(), false, true, ct: stop.Token));
            Assert.Throws<IOException>(() => ConversationVersions.Fork(world, "input", ["chat", "missing"], false, true));
            CollectionAssert.AreEquivalent(before, Directory.GetFileSystemEntries(parent));
            var result = ConversationVersions.Fork(world, "input", ["chat"], false, true);
            world.Select(world.PresetId, result.Id);
            using var restored = MemoryDb.ReadOnly(SessionFiles.Conversation(world.ChatRoot, "chat"));
            Assert.AreEqual("original", restored.Get("key"));
        }
        finally { root.Delete(true); }
    }

    [TestMethod]
    public void SceneForkKeepsActorAndCopilotReceiptsAndBackfillsLegacyReplyOnlyOnce()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var world = new Workspace(root.FullName);
            world.Select(world.InitialPreset().Id, null);
            var scene = WorkspaceIds.New();
            var marker = new JsonObject { ["id"] = "reply", ["role"] = "assistant", ["agent"] = "chat",
                ["participant"] = "actor", ["content"] = "Already delivered" };
            var blocks = new JsonArray(marker);
            world.Chat["mode"] = "ensemble";
            world.Chat["_copilot"] = new JsonObject { ["position"] = 17 };
            world.Chat["ensemble"] = new JsonObject
            {
                ["agents"] = new JsonArray(new JsonObject { ["id"] = "actor" }),
                ["chats"] = new JsonArray(new JsonObject { ["id"] = scene, ["blocks"] = blocks })
            };
            string[] FilesFor(string room) => [SessionFiles.Ensemble(room, "actor", "chat"),
                SessionFiles.Ensemble(room, "actor", "direct-chat"), SessionFiles.Conversation(room, "copilot")];
            const string receipt = AgentRun.Calls + "prior";
            var original = FilesFor(world.ChatRoot);
            foreach (var file in original)
            {
                using var db = new MemoryDb(file);
                db.Write(receipt, """{"status":"completed"}""", internalWrite: true);
            }
            marker["version"] = ConversationVersions.Capture(world, new Dictionary<string, AgentSession>());
            foreach (var file in original)
            {
                using var db = new MemoryDb(file);
                db.Write(AgentRun.Calls + "future", "{}", internalWrite: true);
            }
            var result = ConversationVersions.Fork(world, "reply", [], true, false, sceneBlocks: blocks, scene: scene);
            world.Select(world.PresetId, result.Id);
            Assert.AreEqual(17, world.Chat.GetObject("_copilot").GetInt32("position"));
            var restored = FilesFor(world.ChatRoot);
            foreach (var file in restored)
            {
                using var db = MemoryDb.OpenScratch(file);
                Assert.IsNotNull(db.Get(receipt));
                Assert.IsNull(db.Get(AgentRun.Calls + "future"));
                if (file == restored[0]) AgentSession.RestoreLegacyRoomReply(db, scene, marker);
                Assert.HasCount(file == restored[0] ? 1 : 0, AgentSession.ReadHistory(db));
            }
        }
        finally { root.Delete(true); }
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task PackedLegacySessionProtectsItsOnlyAssetUntilTrashIsRemoved(bool compressed)
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var id = AgentAssetStorage.FilePrefix + WorkspaceIds.New();
            var asset = Path.Combine(root.CreateSubdirectory("attachments").FullName, id);
            File.WriteAllText(asset, "archived");
            File.SetLastWriteTimeUtc(asset, DateTime.UtcNow.AddDays(-60));
            var raw = Path.Combine(root.FullName, "session.sqlite");
            using (var db = new MemoryDb(raw))
                db.Write("_context/owned-asset/test", new JsonObject { ["id"] = id }.ToJsonString(), internalWrite: true);
            var zip = Path.Combine(root.CreateSubdirectory("trash").FullName, "000000000001.zip");
            using (var archive = ZipFile.Open(zip, ZipArchiveMode.Create))
            using (var entry = archive.CreateEntry("nested/session.sqlite" + (compressed ? ".gz" : "")).Open())
            using (var gzip = compressed ? new GZipStream(entry, CompressionLevel.Fastest) : null)
            using (var input = File.OpenRead(raw))
                input.CopyTo(gzip ?? entry);
            File.Delete(raw);
            await StorageMaintenance.Run(root.FullName, default);
            Assert.IsTrue(File.Exists(asset));
            File.Delete(zip);
            await StorageMaintenance.Run(root.FullName, default);
            Assert.IsFalse(File.Exists(asset));
        }
        finally { root.Delete(true); }
    }

    [TestMethod]
    public void MaintenanceOnlySkipsKnownStorageFailuresAndPropagatesCancellation()
    {
        foreach (var failure in new Exception[] { new IOException(), new InvalidDataException(),
            new UnauthorizedAccessException(), new System.Text.Json.JsonException(), new InvalidOperationException() })
            Assert.IsTrue(ConversationStorage.CanSkip(failure), failure.GetType().Name);
        foreach (var failure in new Exception[] { new OperationCanceledException(), new TaskCanceledException(),
            new NullReferenceException(), new OutOfMemoryException() })
            Assert.IsFalse(ConversationStorage.CanSkip(failure), failure.GetType().Name);
    }

    [TestMethod]
    public async Task LockedExpiredArchiveDoesNotPreventMaintenanceAndIsRetriedAfterClose()
    {
        if (!OperatingSystem.IsWindows()) return; // Unix can unlink an open file.
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var archive = Path.Combine(root.CreateSubdirectory("trash").FullName, "123456789abc.zip");
            using (ZipFile.Open(archive, ZipArchiveMode.Create)) { }
            File.SetLastWriteTimeUtc(archive, DateTime.UtcNow.AddDays(-60));
            var expired = root.CreateSubdirectory("container-runs/123456789abc");
            Directory.SetLastWriteTimeUtc(expired.FullName, DateTime.UtcNow.AddDays(-3));
            using (File.Open(archive, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                await ConversationStorage.MaintainAsync(root.FullName, default);
                Assert.IsTrue(File.Exists(archive));
                Assert.IsFalse(Directory.Exists(expired.FullName));
            }
            await ConversationStorage.MaintainAsync(root.FullName, default);
            Assert.IsFalse(File.Exists(archive));
        }
        finally { root.Delete(true); }
    }

    [TestMethod]
    public async Task FailedReferenceScansRetainExpiredVersionsUntilRepair()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var version = root.CreateSubdirectory("versions/0123456789ab");
            ConversationStorage.MarkCompact(version.FullName);
            Directory.SetLastWriteTimeUtc(version.FullName, DateTime.UtcNow.AddDays(-60));
            var preset = root.CreateSubdirectory("conversations/" + WorkspaceIds.New());
            var room = Path.Combine(preset.FullName, WorkspaceIds.New() + ".json");
            File.WriteAllText(room, "{");
            await ConversationStorage.MaintainAsync(root.FullName, default);
            Assert.IsTrue(Directory.Exists(version.FullName));
            using (File.Open(room, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                await ConversationStorage.MaintainAsync(root.FullName, default);
                Assert.IsTrue(Directory.Exists(version.FullName));
            }
            File.WriteAllText(room, "{}");
            await ConversationStorage.MaintainAsync(root.FullName, default);
            Assert.IsFalse(Directory.Exists(version.FullName));
        }
        finally { root.Delete(true); }
    }

    [TestMethod]
    public async Task MigrationRechecksPublishedVersionsAndIgnoresInvalidPresetFolders()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var version = root.CreateSubdirectory("versions/0123456789ab");
            var invalid = root.CreateSubdirectory("conversations/unknown");
            File.WriteAllText(Path.Combine(invalid.FullName, WorkspaceIds.New() + ".json"), "{");
            var path = Path.Combine(version.FullName, "world.json");
            File.WriteAllText(path, "{}");
            var reports = 0;
            Assert.AreEqual(0, await ConversationStorage.MigrateAsync(root.FullName, (done, total) =>
            {
                Assert.AreEqual((0, 1), (done, total));
                reports++;
                ConversationStorage.MarkCompact(version.FullName);
            }, default));
            Assert.AreEqual(1, reports);
            Assert.IsFalse(File.Exists(path + VersionBlocks.Extension));
            Assert.AreEqual("{}", File.ReadAllText(path));
        }
        finally { root.Delete(true); }
    }

    [TestMethod]
    public async Task MaintenancePreservesTrashAndJournalReferencesAndPrunesOnlyExpiredFiles()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var old = DateTime.UtcNow.AddDays(-45);
            var assets = root.CreateSubdirectory("attachments");
            string Asset()
            {
                var file = Path.Combine(assets.FullName, AgentAssetStorage.FilePrefix + WorkspaceIds.New());
                File.WriteAllText(file, "fixture");
                File.SetLastWriteTimeUtc(file, old);
                return file;
            }
            var live = Asset();
            var archived = Asset();
            var unused = Asset();
            string Reference(string file) => new JsonObject
            {
                ["asset_links"] = new JsonObject { ["link"] = new JsonObject
                {
                    ["attachment"] = new JsonObject { ["id"] = Path.GetFileName(file) }
                } }
            }.ToJsonString();
            foreach (var area in new[] { "container-runs", "curl-runs", "ffmpeg-runs", "checkpoint-runs" })
            {
                var run = root.CreateSubdirectory(area + "/000000000001");
                Directory.SetLastWriteTimeUtc(run.FullName, old);
                root.CreateSubdirectory(area + "/000000000002");
            }
            var unowned = new[] { "!00000000000", "A00000000000", "z00000000000", "123", "abcdef1234567" };
            foreach (var id in unowned)
            {
                var directory = root.CreateSubdirectory("container-runs/" + id);
                Directory.SetLastWriteTimeUtc(directory.FullName, old);
            }
            var session = root.CreateSubdirectory("preset_sessions/" + WorkspaceIds.New());
            var trash = root.CreateSubdirectory("trash/000000000003");
            foreach (var (dir, id, file) in new[] { (session, "aaaaaaaaaaaa", live), (trash, "bbbbbbbbbbbb", archived) })
            {
                var version = root.CreateSubdirectory("versions/" + id);
                ConversationStorage.WriteWorld(Path.Combine(version.FullName, "world.json"), "{}");
                ConversationStorage.MarkCompact(version.FullName);
                Directory.SetLastWriteTimeUtc(version.FullName, old);
                AtomicFile.Write(Path.Combine(dir.FullName, "blocks.json"), "[{\"version\":\"" + id + "\"}]");
                AtomicFile.Write(Path.Combine(dir.FullName, RunTraceJournal.FileName),
                    "\n{\n{\"event\":" + Reference(file) + "}\n");
            }
            var raw = Path.Combine(session.FullName, "agent.sqlite");
            using (var db = new MemoryDb(raw)) db.Write("fixture", "text");
            using (var input = File.OpenRead(raw))
            using (var gzip = new GZipStream(File.Create(raw + ".gz"), CompressionLevel.Fastest)) input.CopyTo(gzip);
            await StorageMaintenance.Run(root.FullName, default);
            Assert.IsTrue(File.Exists(live));
            Assert.IsTrue(File.Exists(archived));
            Assert.IsFalse(File.Exists(unused));
            Assert.IsTrue(File.Exists(trash.FullName + ".zip"));
            Assert.HasCount(2, Directory.GetDirectories(Path.Combine(root.FullName, "versions")));
            foreach (var area in new[] { "container-runs", "curl-runs", "ffmpeg-runs", "checkpoint-runs" })
                Assert.HasCount(area == "container-runs" ? unowned.Length + 1 : 1,
                    Directory.GetDirectories(Path.Combine(root.FullName, area)));
            foreach (var id in unowned)
                Assert.IsTrue(Directory.Exists(Path.Combine(root.FullName, "container-runs", id)));
            Assert.ThrowsExactly<InvalidOperationException>(() => ConversationVersions.Find(new(), "bad", false, "chat"));
        }
        finally { root.Delete(true); }
    }

    [TestMethod]
    [DataRow(1500)]
    [DataRow(73193)]
    public void RandomBranchEditsRestoreExactBytesAfterSiblingDeletion(int seed)
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var random = new Random(seed);
            var size = VersionBlocks.Size;
            var data = new byte[size * 8];
            random.NextBytes(data);
            var files = new Dictionary<string, byte[]>();
            for (var i = 0; i < 64; i++)
            {
                var path = Path.Combine(root.FullName, "versions", i.ToString("x12"), "chat.sqlite");
                var bytes = (byte[])data.Clone();
                if (i < 8) Array.Resize(ref bytes, new[] { 0, 1, size - 1, size, size + 1, size * 2, size * 2 + 1, size * 3 - 1 }[i]);
                if (bytes.Length > 0) bytes[random.Next(bytes.Length)] ^= (byte)random.Next(1, 256);
                VersionBlocks.Save(path, new MemoryStream(bytes));
                files.Add(path, bytes);
            }
            Assert.IsLessThan(90, Directory.GetFiles(Path.Combine(root.FullName, VersionBlocks.Area)).Length);
            foreach (var (file, bytes) in files.OrderBy(_ => random.Next()))
            {
                using (var input = ConversationStorage.Open(file))
                using (var copy = new MemoryStream())
                {
                    input.CopyTo(copy);
                    CollectionAssert.AreEqual(bytes, copy.ToArray(), $"seed {seed}, {Path.GetFileName(Path.GetDirectoryName(file))}");
                }
                File.Delete(file + VersionBlocks.Extension);
            }
        }
        finally { root.Delete(true); }
    }

    [TestMethod]
    [DataRow(1501)]
    [DataRow(91029)]
    public void RandomForkTreesSurviveParentDeletionAndRepeatedRestores(int seed)
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            const int size = VersionBlocks.Size;
            var random = new Random(seed);
            var versions = new List<(string Path, byte[] Data)>();
            byte[] Read(string file)
            {
                using var stream = ConversationStorage.Open(file);
                using var bytes = new MemoryStream();
                stream.CopyTo(bytes);
                return bytes.ToArray();
            }
            for (var step = 0; step < 80; step++)
            {
                var parent = versions.Count == 0 ? -1 : step % 3 == 0 ? random.Next(versions.Count) : versions.Count - 1;
                var source = parent < 0 ? new byte[size * 4] : versions[parent].Data;
                var next = source.ToArray();
                switch (random.Next(5))
                {
                    case 0: Array.Resize(ref next, random.Next(6 * size)); break;
                    case 1: Array.Resize(ref next, random.Next(1, 5) * size + random.Next(-1, 2)); break;
                    case 2: Array.Clear(next); break;
                    case 3:
                        var offset = random.Next(next.Length + 1);
                        random.NextBytes(next.AsSpan(offset, Math.Min(next.Length - offset, 8192)));
                        break;
                    // Identical revisions must share every block.
                }
                var file = Path.Combine(root.FullName, "versions", step.ToString("x12"), "chat.sqlite");
                VersionBlocks.Save(file, new MemoryStream(next));
                if (parent >= 0)
                {
                    var ancestor = versions[parent].Path;
                    CollectionAssert.AreEqual(source, Read(ancestor), $"parent seed {seed}, step {step}");
                    if (next.AsSpan().SequenceEqual(source))
                        CollectionAssert.AreEqual(VersionBlocks.Read(ancestor + VersionBlocks.Extension).Hashes,
                            VersionBlocks.Read(file + VersionBlocks.Extension).Hashes);
                    if (random.Next(2) == 0)
                    {
                        File.Delete(ancestor + VersionBlocks.Extension);
                        versions.RemoveAt(parent);
                    }
                }
                versions.Add((file, next));
                CollectionAssert.AreEqual(next, Read(file), $"child seed {seed}, step {step}");
            }
            foreach (var (file, data) in versions)
                CollectionAssert.AreEqual(data, Read(file), $"survivor seed {seed}");
        }
        finally { root.Delete(true); }
    }

    [TestMethod]
    public void BranchTargetsRespectConversationAgentAndBoundary()
    {
        JsonArray blocks = [null, 42, new JsonObject(), new JsonObject { ["id"] = "target" }];
        var marker = blocks[3]!.AsObject();
        Assert.Throws<ArgumentException>(() => ConversationVersions.Find(blocks, "", false, "chat"));
        Assert.Throws<InvalidOperationException>(() => ConversationVersions.Find(blocks, "missing", false, "chat"));
        foreach (var scene in new[] { false, true })
        foreach (var reply in new[] { false, true })
        foreach (var role in new[] { "assistant", "reply_end", "user", "system", "tool" })
        foreach (var agent in new[] { "chat", "preset", "env" })
        foreach (var version in new[] { "", "0123456789ab" })
        {
            marker["role"] = role;
            marker["version"] = version;
            var valid = (scene, reply, role) switch
            {
                (_, false, "user") or (true, false, "system") => true,
                (true, true, "assistant") or (false, true, "reply_end") => true,
                _ => false
            };
            if (valid && agent == "chat" && version.Length > 0)
                Assert.AreEqual((3, version), ConversationVersions.Find(blocks, "target", reply, agent, scene));
            else
                Assert.Throws<InvalidOperationException>(() => ConversationVersions.Find(blocks, "target", reply, agent, scene));
        }
        Assert.AreEqual(0, ConversationVersions.Draft(null, "chat").GetArray("attachments").Count);
    }

    [TestMethod]
    public void OversizedInputsAreRejectedBeforeReadingAndDoNotDisplaceValidVersions()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var folder = root.CreateSubdirectory("versions/0123456789ab");
            var path = Path.Combine(folder.FullName, "world.json");
            ConversationStorage.WriteWorld(path, "{}");
            using var oversized = new OversizedInput();
            Assert.Throws<InvalidDataException>(() => VersionBlocks.Save(path, oversized));
            Assert.AreEqual(0L, oversized.Position);
            Assert.AreEqual(0, ConversationVersions.Read(path).Count);
            var malformed = path + ".invalid";
            using (var output = File.Create(malformed)) output.SetLength((20 << 20) + 1);
            Assert.Throws<InvalidDataException>(() => VersionBlocks.Read(malformed));
            foreach (var length in new[] { long.MinValue, -1L, VersionBlocks.Limit + 1, long.MaxValue })
            {
                var node = new JsonObject { ["version"] = 1, ["blocks"] = new JsonArray(), ["length"] = length };
                AtomicFile.Write(malformed, node.ToJsonString());
                Assert.Throws<InvalidDataException>(() => VersionBlocks.Read(malformed));
            }
            ConversationStorage.WriteWorld(path, "[]");
            Assert.Throws<InvalidDataException>(() => ConversationVersions.Read(path));
        }
        finally { root.Delete(true); }
    }

    private sealed class OversizedInput : MemoryStream
    {
        public override long Length => VersionBlocks.Limit + 1;
    }

    [TestMethod]
    public async Task EmptyVersionsHonorCancellationAndRejectCoercedFormatNumbers()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var path = Path.Combine(root.FullName, "versions", "000000000001", "empty");
            await VersionBlocks.SaveAsync(path, Stream.Null, default);
            var file = path + VersionBlocks.Extension;
            var manifest = VersionBlocks.Read(file);
            Assert.IsEmpty(manifest.Hashes);
            var cancelled = new CancellationToken(true);
            await Assert.ThrowsAsync<OperationCanceledException>(() =>
                VersionBlocks.RestoreAsync(root.FullName, manifest, Stream.Null, cancelled));
            await Assert.ThrowsAsync<OperationCanceledException>(() =>
                VersionBlocks.OpenAsync(path, cancelled));
            using (var opened = await VersionBlocks.OpenAsync(path, default))
                Assert.AreEqual(0L, opened.Length);
            var data = JsonValues.ParseObject(AtomicFile.Read(file));
            foreach (var invalid in new[] { "null", "[]", "true", "2", "\"1\"", "\"+01\"", "\" 1 \"" })
            {
                data["version"] = JsonNode.Parse(invalid);
                AtomicFile.Write(file, data.ToJsonString());
                Assert.Throws<InvalidDataException>(() => VersionBlocks.Read(file));
            }
        }
        finally { root.Delete(true); }
    }

    [TestMethod]
    public void CorruptionCancellationAndMalformedManifestsDoNotReplaceSnapshots()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var path = Path.Combine(root.FullName, "versions", "000000000001", "world.json");
            ConversationStorage.WriteWorld(path, "original");
            var manifest = path + VersionBlocks.Extension;
            var saved = AtomicFile.Read(manifest);
            Assert.Throws<OperationCanceledException>(() => VersionBlocks.Save(path, new MemoryStream([42]), new(true)));
            Assert.AreEqual(saved, AtomicFile.Read(manifest));
            foreach (var json in new[] { "{", "{}", "[]", "null", """{"length":-1,"blocks":[]}""",
                """{"blocks":[],"blocks":[]}""", """{"length":1,"blocks":[null]}""", """{"length":8589934593,"blocks":[]}""" })
            {
                AtomicFile.Write(manifest, json);
                Assert.Throws<InvalidDataException>(() => VersionBlocks.Read(manifest));
            }
            var random = new Random(129);
            for (var i = 0; i < 128; i++)
            {
                var node = JsonValues.ParseObject(saved);
                var hash = node.GetArray("blocks")[0]!.GetValue<string>().ToCharArray();
                hash[random.Next(hash.Length)] = i % 2 == 0 ? '/' : 'Z';
                node.GetArray("blocks")[0] = new string(hash);
                AtomicFile.Write(manifest, node.ToJsonString());
                Assert.Throws<InvalidDataException>(() => VersionBlocks.Read(manifest));
            }
            AtomicFile.Write(manifest, saved);
            var blob = VersionBlocks.Blob(root.FullName, VersionBlocks.Read(manifest).Hashes.Single());
            File.WriteAllBytes(blob, [0, 1, 2]);
            Assert.Throws<InvalidDataException>(() => ConversationStorage.Open(path));
            File.Delete(blob);
            Assert.Throws<FileNotFoundException>(() => ConversationStorage.Open(path));
        }
        finally { root.Delete(true); }
    }

    [TestMethod]
    public async Task MaintenanceHonorsPackedAndUnpackedTrashAndIgnoresUnrelatedEntries()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var old = DateTime.UtcNow.AddDays(-45);
            string Version(int i) => i.ToString("x12", System.Globalization.CultureInfo.InvariantCulture);
            string Reference(int i) => new JsonObject { ["version"] = Version(i) }.ToJsonString();
            var trash = root.CreateSubdirectory("trash");
            var folder = trash.CreateSubdirectory(Version(10));
            File.WriteAllText(Path.Combine(folder.CreateSubdirectory("conversations").FullName, "room.json"), Reference(1));
            File.WriteAllText(Path.Combine(folder.CreateSubdirectory("preset-session").FullName, "blocks.json"), Reference(2));
            using (var archive = ZipFile.Open(folder.FullName + ".zip", ZipArchiveMode.Create))
            {
                foreach (var (name, i) in new[] { ("conversations/room.json", 3), ("preset-session/blocks.json", 4),
                    ("preset.json", 5), ("unrelated/settings.json", 6), ("other.txt", 7) })
                {
                    using var writer = new StreamWriter(archive.CreateEntry(name).Open());
                    writer.Write(Reference(i));
                }
            }
            var expired = Path.Combine(trash.FullName, Version(11) + ".zip");
            using (ZipFile.Open(expired, ZipArchiveMode.Create)) { }
            File.SetLastWriteTimeUtc(expired, old);
            var unrelated = Path.Combine(trash.FullName, "unrelated.zip");
            File.WriteAllText(unrelated, "ignored");
            File.SetLastWriteTimeUtc(unrelated, old);
            for (var i = 1; i <= 7; i++)
            {
                var dir = root.CreateSubdirectory("versions/" + Version(i));
                ConversationStorage.WriteWorld(Path.Combine(dir.FullName, "world.json"), Reference(i));
                ConversationStorage.MarkCompact(dir.FullName);
                Directory.SetLastWriteTimeUtc(dir.FullName, old);
            }
            await StorageMaintenance.Run(root.FullName, default);
            Assert.IsFalse(File.Exists(expired));
            Assert.IsTrue(File.Exists(unrelated));
            for (var i = 1; i <= 7; i++)
                Assert.AreEqual(i <= 4, Directory.Exists(Path.Combine(root.FullName, "versions", Version(i))), Version(i));
        }
        finally { root.Delete(true); }
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task MaintenanceProtectsRoomLibrariesAndLegacyRollbacksEvenInCompressedTrash(bool removePreset)
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var world = new Workspace(root.FullName);
            var preset = world.InitialPreset().Id;
            world.Select(preset, null);
            var room = world.ChatId;
            var old = DateTime.UtcNow.AddDays(-60);
            var attachments = root.CreateSubdirectory("attachments");
            var versions = new List<string>();
            var files = new List<string>();
            JsonObject Reference()
            {
                var version = root.CreateSubdirectory("versions/" + JsonValues.NewId());
                ConversationStorage.WriteWorld(Path.Combine(version.FullName, "world.json"), "{}");
                ConversationStorage.MarkCompact(version.FullName);
                Directory.SetLastWriteTimeUtc(version.FullName, old);
                versions.Add(version.FullName);
                var asset = AgentAssetStorage.FilePrefix + WorkspaceIds.New();
                var file = Path.Combine(attachments.FullName, asset);
                File.WriteAllText(file, "fixture");
                File.SetLastWriteTimeUtc(file, old);
                files.Add(file);
                return new()
                {
                    ["version"] = version.Name, ["kind"] = "user", ["id"] = JsonValues.NewId(),
                    ["asset_links"] = new JsonObject { ["link"] = new JsonObject
                        { ["attachment"] = new JsonObject { ["id"] = asset } } }
                };
            }
            async Task Check()
            {
                await StorageMaintenance.Run(root.FullName, default);
                foreach (var version in versions)
                {
                    Assert.IsTrue(Directory.Exists(version));
                    Assert.IsTrue(Directory.GetLastWriteTimeUtc(version) < DateTime.UtcNow.AddDays(-30));
                }
                foreach (var file in files) Assert.IsTrue(File.Exists(file));
            }
            world.Chat.GetArray("blocks").AddNode(Reference());
            world.Save();
            var json = Path.Combine(root.FullName, "conversations", preset, room + ".json");
            Assert.IsTrue(File.Exists(Path.ChangeExtension(json, ".library")));
            AtomicFile.Write(json, new JsonObject { ["id"] = room, ["blocks"] = new JsonArray(Reference()) }.ToJsonString());
            await Check();
            world.Trash(preset, removePreset ? null : room);
            Assert.IsFalse(RoomLibrary.Exists(json));
            await Check();
            var archive = Directory.EnumerateFiles(Path.Combine(root.FullName, "trash"), "*.zip").Single();
            File.Delete(archive);
            await StorageMaintenance.Run(root.FullName, default);
            foreach (var version in versions) Assert.IsFalse(Directory.Exists(version));
            foreach (var file in files) Assert.IsFalse(File.Exists(file));
        }
        finally { root.Delete(true); }
    }

    [TestMethod]
    public async Task MaintenanceRetainsNestedSceneSnapshotsAndCollectsOrphanRevisions()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var folder = root.CreateSubdirectory("versions/aaaaaaaaaaaa");
            var unused = root.CreateSubdirectory("versions/bbbbbbbbbbbb");
            foreach (var version in new[] { folder, unused })
            {
                ConversationStorage.WriteWorld(Path.Combine(version.FullName, "world.json"), "{}");
                ConversationStorage.MarkCompact(version.FullName);
                Directory.SetLastWriteTimeUtc(version.FullName, DateTime.UtcNow.AddDays(-60));
            }
            var room = root.CreateSubdirectory("conversations/" + WorkspaceIds.New());
            AtomicFile.Write(Path.Combine(room.FullName, WorkspaceIds.New() + ".json"),
                """{"ensemble":{"chats":[{"blocks":[{"version":"aaaaaaaaaaaa"}]}]}}""");
            await StorageMaintenance.Run(root.FullName, default);
            Assert.IsTrue(Directory.Exists(folder.FullName));
            Assert.IsFalse(Directory.Exists(unused.FullName));
            Assert.IsNotNull(ConversationVersions.Read(Path.Combine(folder.FullName, "world.json")));
        }
        finally { root.Delete(true); }
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task LegacySnapshotsMigrateOnceWithRollbackAndOnlyUnreferencedBlocksExpire(bool compressed)
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var folder = root.CreateSubdirectory("versions/000000000001");
            var path = Path.Combine(folder.FullName, "world.json");
            var legacy = compressed ? path + ".gz" : path;
            using (Stream output = compressed ? new GZipStream(File.Create(legacy), CompressionLevel.Fastest) : File.Create(legacy))
                output.Write("{}"u8);
            var backup = File.ReadAllBytes(legacy);
            await StorageMaintenance.Run(root.FullName, default);
            var manifest = VersionBlocks.Read(path + VersionBlocks.Extension);
            var published = AtomicFile.Read(path + VersionBlocks.Extension);
            File.Delete(Path.Combine(folder.FullName, "blocks-v1"));
            await StorageMaintenance.Run(root.FullName, default);
            Assert.AreEqual(published, AtomicFile.Read(path + VersionBlocks.Extension));
            Assert.IsTrue(File.Exists(Path.Combine(folder.FullName, "blocks-v1")));
            AtomicFile.Write(path + VersionBlocks.Extension, "{");
            using (var fallback = new StreamReader(ConversationStorage.Open(path)))
                Assert.AreEqual("{}", fallback.ReadToEnd());
            AtomicFile.Write(path + VersionBlocks.Extension, published);
            var blob = VersionBlocks.Blob(root.FullName, manifest.Hashes.Single());
            var orphan = VersionBlocks.Blob(root.FullName, new string('a', 64));
            File.Copy(blob, orphan);
            var unrelated = VersionBlocks.Blob(root.FullName, "unrelated.txt");
            File.WriteAllText(unrelated, "preserve");
            foreach (var file in new[] { blob, orphan, unrelated }) File.SetLastWriteTimeUtc(file, DateTime.UtcNow.AddDays(-60));
            await StorageMaintenance.Run(root.FullName, default);
            Assert.IsTrue(File.Exists(blob));
            Assert.IsFalse(File.Exists(orphan));
            Assert.AreEqual("preserve", File.ReadAllText(unrelated));
            CollectionAssert.AreEqual(backup, File.ReadAllBytes(legacy));
            File.Delete(blob);
            using var reader = new StreamReader(ConversationStorage.Open(path));
            Assert.AreEqual("{}", reader.ReadToEnd());
        }
        finally { root.Delete(true); }
    }
}
