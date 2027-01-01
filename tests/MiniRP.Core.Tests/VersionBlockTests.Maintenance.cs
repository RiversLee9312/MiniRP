using System.IO.Compression;
using System.Text.Json.Nodes;

namespace MiniRP.Core.Tests;

public sealed partial class VersionBlockTests
{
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
}
