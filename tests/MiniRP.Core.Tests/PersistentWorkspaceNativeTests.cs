using System.Formats.Tar;
using System.Text.Json.Nodes;
using MiniRP.Desktop;

namespace MiniRP.Core.Tests;

[TestClass]
public sealed class PersistentWorkspaceNativeTests
{
    [TestMethod]
    public async Task RecoverDirtyDirectoryAndUnpublishedCommitWithoutOverwritingFiles()
    {
        if (Environment.GetEnvironmentVariable("MINIRP_NATIVE_CONTAINER_TEST") != "1")
            Assert.Inconclusive("Set MINIRP_NATIVE_CONTAINER_TEST=1 with the verified LayerFS bridge.");
        var root = Directory.CreateTempSubdirectory("minirp-layerfs-recovery-");
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(3));
            var ct = timeout.Token;
            var preset = WorkspaceIds.New();
            var room = WorkspaceIds.New();
            var project = WorkspaceIds.New();
            var branch = WorkspaceIds.New();
            var store = new LayerFsHost(root.FullName);
            await store.Invoke(preset, new() { ["op"] = "ensure" }, ct);
            var initial = AgentContainer.LayerReference.Read(await store.Invoke(preset, new()
            { ["op"] = "project-init", ["project"] = project, ["branch"] = branch }, ct));
            var tar = Path.Combine(root.FullName, "fixture.tar");
            using (var writer = new TarWriter(File.Create(tar)))
            {
                writer.WriteEntry(new PaxTarEntry(TarEntryType.Directory, ".")
                { Uid = 1000, Gid = 1000, Mode = (UnixFileMode)493, ModificationTime = DateTimeOffset.UnixEpoch });
                writer.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, "marker")
                { Uid = 1000, Gid = 1000, Mode = (UnixFileMode)420, ModificationTime = DateTimeOffset.UnixEpoch,
                    DataStream = new MemoryStream("original"u8.ToArray()) });
            }
            var saved = AgentContainer.LayerReference.Read(await store.Invoke(preset, new()
            { ["op"] = "snapshot-commit", ["project"] = project, ["branch"] = branch,
                ["expected"] = initial.Revision, ["input"] = tar }, ct));
            JsonObject Request(AgentContainer.LayerReference reference)
            {
                var request = reference.Write();
                request["preset"] = preset;
                request["workspace"] = room;
                return request;
            }
            var original = Request(saved);
            string marker;
            static void Overwrite(string path, string value)
            {
                // A guest writes the backing inode without recreating the
                // NTFS file and its mapped-xattr alternate streams.
                using var file = new FileStream(path, FileMode.Open, FileAccess.Write);
                file.Write(System.Text.Encoding.UTF8.GetBytes(value));
                file.SetLength(file.Position);
                file.Flush(flushToDisk: true);
            }
            using (var active = new PersistentWorkspace(root.FullName, store, original))
            {
                await active.Prepare(original, ct);
                active.Published(saved.Write());
                marker = Path.Combine(active.Tree, "marker");
                Assert.AreEqual("original", File.ReadAllText(marker));
                Overwrite(marker, "dirty-before-capture");
                // Dispose only releases the process-owned lease. No stop,
                // capture or clean marker simulates abrupt termination.
            }

            AgentContainer.LayerReference recovered;
            using (var active = new PersistentWorkspace(root.FullName, store, original))
            {
                // Recover the known previous reference first; a concurrent
                // historical switch must leave the dirty directory intact.
                await Assert.ThrowsAsync<IOException>(() => active.Prepare(Request(initial), ct));
                Assert.AreEqual("dirty-before-capture", File.ReadAllText(marker));
                await active.Prepare(original, ct);
                recovered = AgentContainer.LayerReference.Read(active.Reference);
                Assert.AreNotEqual(saved.Revision, recovered.Revision);
                Assert.AreEqual("dirty-before-capture", File.ReadAllText(marker));
                Assert.AreEqual(0, active.Opened.GetInt32("materializations"));
                active.Published(recovered.Write());
                Overwrite(marker, "committed-before-publication");
            }

            AgentContainer.LayerReference committed;
            var recovery = Request(recovered);
            // Independently advance the real underlying Store as if the
            // native commit finished immediately before the marker update.
            using (var active = new PersistentWorkspace(root.FullName, store, recovery))
            {
                var request = recovered.Write();
                request["op"] = "snapshot-commit";
                request["expected"] = recovered.Revision;
                request["input_tree"] = active.Tree;
                request["index"] = room;
                request["tree_format"] = "qemu-mapped-xattr";
                committed = AgentContainer.LayerReference.Read(await store.Invoke(preset, request, ct));
                Assert.AreNotEqual(recovered.Revision, committed.Revision);
            }
            AgentContainer.LayerReference pending;
            using (var active = new PersistentWorkspace(root.FullName, store, recovery))
            {
                await active.Prepare(recovery, ct);
                Assert.AreEqual(committed, AgentContainer.LayerReference.Read(active.Reference));
                Assert.AreEqual("committed-before-publication", File.ReadAllText(marker));
                active.Published(committed.Write());
                Overwrite(marker, "captured-before-core-ack");
                pending = AgentContainer.LayerReference.Read(await active.Capture(committed.Write(), ct));
                Assert.AreNotEqual(committed.Revision, pending.Revision);
            }
            var prior = Request(committed);
            using (var active = new PersistentWorkspace(root.FullName, store, prior))
            {
                await active.Prepare(prior, ct);
                Assert.AreEqual(pending, AgentContainer.LayerReference.Read(active.Reference));
                Assert.AreEqual("captured-before-core-ack", File.ReadAllText(marker));
                active.Published(pending.Write());
                active.Closed(pending.Write());
            }
            using (var active = new PersistentWorkspace(root.FullName, store, Request(pending)))
            {
                await active.Prepare(Request(pending), ct);
                Assert.AreEqual(pending, AgentContainer.LayerReference.Read(active.Reference));
                Assert.AreEqual(0, active.Opened.GetInt32("materializations"));
                Assert.AreEqual(0L, active.Opened["bytes_materialized"]!.GetValue<long>());
                Assert.AreEqual("captured-before-core-ack", File.ReadAllText(marker));
                active.Published(pending.Write());
                active.Closed(pending.Write());
            }
        }
        finally { root.Delete(true); }
    }
}
