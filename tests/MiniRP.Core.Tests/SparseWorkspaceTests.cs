using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json.Nodes;

namespace MiniRP.Core.Tests;

[TestClass]
public sealed class SparseWorkspaceTests
{
    [TestMethod]
    public void MaintenanceKeepsLiveBranchAndTrashedChunksAndSkipsIncompleteScans()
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
            var branch = Reference('b', "versions/123456789012/env.sqlite");
            var trash = Reference('c', "trash/123456789012/agent.sqlite");
            var reused = Blob('d');
            var orphan = Blob('e');
            var other = Blob('x');
            var broken = Path.Combine(root.FullName, "conversations", "broken.sqlite");
            using (var db = new MemoryDb(broken)) db.Write(AgentContainer.StateKey, "{}", internalWrite: true);
            ConversationStorage.Maintain(root.FullName, default);
            Assert.IsTrue(File.Exists(orphan));
            File.Delete(broken);
            Assert.IsTrue(AgentContainer.ReuseBlob(reused));
            ConversationStorage.Maintain(root.FullName, default);
            Assert.IsFalse(File.Exists(orphan));
            foreach (var file in new[] { live, branch, trash, reused, other }) Assert.IsTrue(File.Exists(file));
        }
        finally { root.Delete(true); }
    }

    [TestMethod]
    public async Task LegacyWorkspaceGrowsAndOnlyNonemptyExtentsSurviveTransfer()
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
                Assert.IsGreaterThan(offset, stream.Length);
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
