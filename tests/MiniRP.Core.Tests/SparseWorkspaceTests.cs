using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json.Nodes;

namespace MiniRP.Core.Tests;

[TestClass]
public sealed class SparseWorkspaceTests
{
    [TestMethod]
    public async Task PresetForkPublishesOnlyFullyVerifiedWorkspaceChunks()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var workspace = new Workspace(root.FullName);
            workspace.UsePreset(workspace.InitialPreset().Id);
            var target = WorkspaceIds.New();
            var version = ConversationVersions.VersionRoot(workspace, JsonValues.NewId());
            Directory.CreateDirectory(version);
            var database = Path.Combine(version, "preset.sqlite");
            var chunks = new JsonObject();
            var bytes = new byte[AgentContainer.Chunk];
            for (var index = 0; index < 2; index++)
            {
                bytes[0]++;
                var hash = AgentContainer.Hash(bytes);
                chunks[index.ToString()] = hash;
                if (index == 1) bytes[0]++;
                await AgentContainer.WriteChunk(AgentContainer.Blob(root.FullName, workspace.PresetId, hash), bytes, default);
            }
            var rollbackBytes = new byte[4 * 1024 * 1024];
            rollbackBytes[0] = 23;
            var rollbackHash = AgentContainer.Hash(rollbackBytes);
            await using (var compressed = new GZipStream(File.Create(AgentContainer.Blob(root.FullName, workspace.PresetId, rollbackHash)), CompressionLevel.Fastest))
                await compressed.WriteAsync(rollbackBytes);
            var rollback = new JsonObject { ["version"] = 2, ["image"] = new string('1', 64),
                ["bytes"] = 512L * 1024 * 1024, ["chunks"] = new JsonObject { ["0"] = rollbackHash } };
            var state = new JsonObject { ["version"] = 4, ["guest_arch"] = "aarch64", ["image"] = new string('0', 64),
                ["bytes"] = 512L * 1024 * 1024, ["chunks"] = chunks, ["rollback"] = rollback };
            var article = ResearchLibrary.Utf8.GetBytes(new string('a', 16383) + "🌏");
            var digest = ResearchAssets.Hash(article);
            var revision = new JsonObject { ["hash"] = digest, ["metadata"] = new JsonObject { ["title"] = "Article" } };
            var url = "minirp://assets/minirp.base/research-" + Guid.NewGuid().ToString("N");
            var research = new JsonObject { [ResearchAssets.Index] = new JsonObject { [url] = revision } };
            using (var db = new MemoryDb(database))
            {
                db.Write(AgentContainer.StateKey, JsonValues.Serialize(state), internalWrite: true);
                db.Write(PresetResearch.StateKey, JsonValues.Serialize(research), internalWrite: true);
            }
            var config = (JsonObject)workspace.Config.DeepClone();
            config["id"] = target;
            var blocks = new JsonArray(new JsonObject { ["asset_links"] = new JsonObject
            {
                [url] = new JsonObject { ["research"] = revision.DeepClone() },
                [url[..^1] + (url[^1] == '0' ? "1" : "0")] = new JsonObject(),
                [url[..^2] + (url[^2] == '0' ? "10" : "00")] = null
            }, ["version"] = JsonValues.NewId() });
            Task Fork(CancellationToken ct) => WorkspaceTransfer.PublishPresetFork(workspace, version, config,
                blocks, new JsonObject { ["text"] = "retry" }, ct);
            await Assert.ThrowsExactlyAsync<InvalidDataException>(() => Fork(default));
            await Assert.ThrowsAsync<OperationCanceledException>(() => Fork(new CancellationToken(true)));
            Assert.IsFalse(Directory.Exists(Path.Combine(root.FullName, AgentContainer.Storage, target)));
            var source = AgentContainer.Blob(root.FullName, workspace.PresetId, chunks.GetString("1"));
            using (var oversized = File.OpenWrite(source)) oversized.SetLength(AgentContainer.MaxChunkFileBytes + 1L);
            var tooLarge = await Assert.ThrowsExactlyAsync<InvalidDataException>(() => Fork(default));
            StringAssert.Contains(tooLarge.Message, "too large");
            var prior = JsonValues.NewId();
            var priorRoot = ConversationVersions.VersionRoot(workspace, prior);
            Directory.CreateDirectory(priorRoot);
            var legacy = (JsonObject)state.DeepClone();
            legacy["version"] = 2;
            legacy.Remove("rollback");
            legacy.Remove("guest_arch");
            using (var old = new MemoryDb(Path.Combine(priorRoot, "preset.sqlite")))
                old.Write(AgentContainer.StateKey, JsonValues.Serialize(legacy), internalWrite: true);
            blocks.AddNode(new JsonObject { ["version"] = prior });
            var conflict = await Assert.ThrowsExactlyAsync<InvalidDataException>(() => Fork(default));
            StringAssert.Contains(conflict.Message, "Conflicting workspace block sizes");
            blocks.RemoveAt(1);
            Assert.IsFalse(Directory.Exists(Path.Combine(root.FullName, AgentContainer.Storage, target)));
            File.Delete(source);
            bytes[0]--;
            await AgentContainer.WriteChunk(source, bytes, default);
            var session = SessionFiles.PresetDirectory(workspace.Root, target);
            Assert.IsFalse(Directory.Exists(session));
            await Assert.ThrowsAsync<IOException>(() => Fork(default));
            Assert.IsFalse(Directory.Exists(session));
            new ResearchLibrary(workspace.Root, workspace.PresetId).Store(digest, article, revision);
            var occupied = new JsonObject { ["id"] = target, ["name"] = "existing" };
            PresetLibrary.Write(workspace.Root, target, occupied);
            await Assert.ThrowsAsync<IOException>(() => Fork(default));
            Assert.IsTrue(JsonNode.DeepEquals(occupied, PresetLibrary.Read(workspace.Root, target)));
            Assert.IsFalse(Directory.EnumerateFiles(session).Any());
            Assert.IsFalse(Directory.EnumerateFiles(Path.Combine(root.FullName, AgentContainer.Storage, target)).Any());
            Assert.IsFalse(File.Exists(ResearchLibrary.Location(workspace.Root, target)));
            File.Delete(PresetLibrary.Location(workspace.Root, target));
            await Fork(default);
            var copied = new ResearchLibrary(workspace.Root, target);
            CollectionAssert.AreEqual(article, copied.Read(digest));
            Assert.AreEqual("Article", copied.Metadata(revision, default).GetString("title"));
            Assert.IsTrue(JsonNode.DeepEquals(config, PresetLibrary.Read(workspace.Root, target)));
            Assert.AreEqual("retry", JsonValues.ParseObject(AtomicFile.Read(Path.Combine(session, "draft.json"))).GetString("text"));
            foreach (var (hash, size) in AgentContainer.ChunkReferences(state))
                await AgentContainer.ValidateChunk(AgentContainer.Blob(root.FullName, target, hash), hash, default, size);
        }
        finally { root.Delete(true); }
    }

    [TestMethod]
    public async Task MaintenanceKeepsLiveBranchAndTrashedChunksAndSkipsIncompleteScans()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var preset = WorkspaceIds.New();
            var old = DateTime.UtcNow.AddDays(-32);
            string Blob(char c)
            {
                var file = AgentContainer.Blob(root.FullName, preset, new string(c, 64));
                Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                File.WriteAllText(file, "data");
                File.SetLastWriteTimeUtc(file, old);
                return file;
            }
            string Reference(char c, string path)
            {
                var file = Blob(c);
                using var db = new MemoryDb(Path.Combine(root.FullName, path));
                var state = new JsonObject { ["version"] = 3, ["image"] = new string('0', 64),
                    ["bytes"] = 512L * 1024 * 1024, ["chunks"] = new JsonObject { ["0"] = Path.GetFileName(file) } };
                db.Write(AgentContainer.StateKey, JsonValues.Serialize(state), internalWrite: true);
                return file;
            }
            var live = Reference('a', $"conversations/{preset}/agents/chat.sqlite");
            var rollbackBlob = Blob('9');
            using (var db = new MemoryDb(Path.Combine(root.FullName, $"conversations/{preset}/agents/chat.sqlite")))
            {
                var state = JsonValues.ParseObject(db.Get(AgentContainer.StateKey)!);
                var rollback = (JsonObject)state.DeepClone();
                rollback["chunks"] = new JsonObject { ["0"] = Path.GetFileName(rollbackBlob) };
                state["version"] = 4;
                state["guest_arch"] = "aarch64";
                state["rollback"] = rollback;
                db.WriteInternal((AgentContainer.StateKey, JsonValues.Serialize(state)));
            }
            var branch = Reference('b', "versions/123456789012/env.sqlite");
            var trash = Reference('c', "trash/123456789012/agent.sqlite");
            var compressed = Reference('f', "trash/123456789012/archive.sqlite");
            var archived = Path.Combine(root.FullName, "trash", "123456789012", "archive.sqlite");
            using (var input = File.OpenRead(archived))
            using (var output = File.Create(archived + ".gz"))
            using (var gzip = new GZipStream(output, CompressionLevel.Fastest)) input.CopyTo(gzip);
            File.Delete(archived);
            var reused = Blob('d');
            var orphan = Blob('e');
            // Identical bytes can be stored separately by two presets. Collect every unused copy.
            var duplicate = AgentContainer.Blob(root.FullName, WorkspaceIds.New(), Path.GetFileName(orphan));
            Directory.CreateDirectory(Path.GetDirectoryName(duplicate)!);
            File.Copy(orphan, duplicate);
            File.SetLastWriteTimeUtc(duplicate, old);
            using (var empty = new MemoryDb(Path.Combine(root.FullName, "conversations", "empty.sqlite")))
                empty.Write("note", "No container state");
            var other = Blob('x');
            var broken = Path.Combine(root.FullName, "conversations", "broken.sqlite");
            using (var db = new MemoryDb(broken)) db.Write(AgentContainer.StateKey, "{}", internalWrite: true);
            await StorageMaintenance.Run(root.FullName, default);
            Assert.IsTrue(File.Exists(orphan));
            File.Delete(broken);
            Assert.IsTrue(AgentContainer.ReuseBlob(reused));
            await StorageMaintenance.Run(root.FullName, default);
            Assert.IsFalse(File.Exists(orphan));
            Assert.IsFalse(File.Exists(duplicate));
            Assert.IsTrue(File.Exists(Path.Combine(root.FullName, "trash", "123456789012.zip")));
            foreach (var file in new[] { live, rollbackBlob, branch, trash, compressed, reused, other }) Assert.IsTrue(File.Exists(file));
        }
        finally { root.Delete(true); }
    }

    [TestMethod]
    public async Task LegacyWorkspaceSourceKeepsItsExactDeclaredSizeAndSparseExtents()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var disk = Path.Combine(root.FullName, "workspace.raw");
            var image = new string('a', 64);
            var preset = WorkspaceIds.New();
            var legacy = new JsonObject { ["version"] = 1, ["image"] = image,
                ["chunks"] = new JsonArray(Enumerable.Range(0, 128).Select(_ => (JsonNode?)JsonValue.Create("")).ToArray()) };
            await AgentContainer.Restore(root.FullName, preset, disk, legacy, default);
            const long offset = 600L * 1024 * 1024;
            using (var stream = File.OpenWrite(disk))
            {
                Assert.AreEqual(512L * 1024 * 1024, stream.Length);
                // Model an actual historical source with a larger declared volume.
                stream.SetLength(768L * 1024 * 1024);
                stream.WriteByte(17);
                stream.Position = offset;
                stream.WriteByte(123);
            }
            var snapshot = await AgentContainer.Checkpoint(root.FullName, preset, disk, image, default);
            var chunks = snapshot.GetObject("chunks");
            Assert.AreEqual(2, chunks.Count);
            Assert.IsTrue(chunks.ContainsKey((offset / AgentContainer.Chunk).ToString()));
            Assert.AreEqual(2, AgentContainer.References(snapshot).Count());
            await AgentContainer.Restore(root.FullName, preset, disk, JsonValues.ParseObject(snapshot.ToJsonString()), default);
            using (var stream = File.OpenRead(disk))
            {
                Assert.AreEqual(17, stream.ReadByte());
                stream.Position = offset;
                Assert.AreEqual(123, stream.ReadByte());
            }
            var bytes = new byte[4 * 1024 * 1024];
            bytes[0] = 17;
            var hash = Convert.ToHexStringLower(SHA256.HashData(bytes));
            await using (var gzip = new GZipStream(File.Create(AgentContainer.Blob(root.FullName, preset, hash)), CompressionLevel.Fastest))
                await gzip.WriteAsync(bytes);
            legacy["chunks"]![0] = hash;
            var v2 = new JsonObject { ["version"] = 2, ["image"] = image, ["bytes"] = 512L * 1024 * 1024,
                ["chunks"] = new JsonObject { ["0"] = hash } };
            foreach (var checkpoint in new[] { legacy, v2 })
            {
                await AgentContainer.Restore(root.FullName, preset, disk, checkpoint, default);
                using var stream = File.OpenRead(disk);
                Assert.AreEqual(17, stream.ReadByte());
                Assert.IsLessThan(512, SparseDisk.Blocks(stream, 4096, default).Take(512).Count());
            }
            chunks["-1"] = chunks["0"]!.DeepClone();
            Assert.ThrowsExactly<InvalidDataException>(() => AgentContainer.References(snapshot));
        }
        finally { root.Delete(true); }
    }
}
