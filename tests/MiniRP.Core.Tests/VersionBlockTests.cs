using System.IO.Compression;
using System.Text.Json.Nodes;

namespace MiniRP.Core.Tests;

[TestClass]
public sealed partial class VersionBlockTests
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
