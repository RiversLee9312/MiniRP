using System.IO.Compression;
using System.Text.Json.Nodes;

namespace MiniRP.Core.Tests;

public sealed partial class VersionBlockTests
{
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
}
