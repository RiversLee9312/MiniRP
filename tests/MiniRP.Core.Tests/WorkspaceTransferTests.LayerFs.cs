using System.IO.Compression;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json.Nodes;

namespace MiniRP.Core.Tests;

public sealed partial class WorkspaceTransferTests
{
    [TestMethod]
    public async Task NativeLayerFsRoomArchiveRestoresOnlyAuthorizedImmutableHistory()
    {
        if (Environment.GetEnvironmentVariable("MINIRP_NATIVE_CONTAINER_TEST") != "1")
            Assert.Inconclusive("Set MINIRP_NATIVE_CONTAINER_TEST=1 with the verified LayerFS bridge.");
        var root = Directory.CreateTempSubdirectory("minirp-layerfs-archive-");
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(3));
            var ct = timeout.Token;
            var source = new Workspace(Path.Combine(root.FullName, "source"));
            source.Select(source.InitialPreset().Id, null);
            var preset = source.PresetId;
            var room = source.ChatId;
            var bridge = new MiniRP.Desktop.LayerFsHost(source.Root);
            async Task<AgentContainer.LayerReference> Create(string name, AgentContainer.LayerReference? previous = null)
            {
                var project = previous?.Project ?? WorkspaceIds.New();
                var branch = previous?.Branch ?? WorkspaceIds.New();
                if (previous is null)
                {
                    var initial = await bridge.Invoke(preset, new()
                        { ["op"] = "project-init", ["project"] = project, ["branch"] = branch }, ct);
                    previous = AgentContainer.LayerReference.Read(initial);
                }
                var archive = Path.Combine(root.FullName, name + ".tar");
                using (var writer = new System.Formats.Tar.TarWriter(File.Create(archive), leaveOpen: false))
                {
                    var directory = new System.Formats.Tar.PaxTarEntry(System.Formats.Tar.TarEntryType.Directory, ".")
                    {
                        Uid = 1000, Gid = 1000, Mode = (UnixFileMode)493, ModificationTime = DateTimeOffset.UnixEpoch
                    };
                    writer.WriteEntry(directory);
                    var marker = new System.Formats.Tar.PaxTarEntry(System.Formats.Tar.TarEntryType.RegularFile, "marker")
                    {
                        Uid = 1000, Gid = 1000, Mode = (UnixFileMode)420, ModificationTime = DateTimeOffset.UnixEpoch,
                        DataStream = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(name))
                    };
                    writer.WriteEntry(marker);
                }
                var result = await bridge.Invoke(preset, new() { ["op"] = "snapshot-commit", ["project"] = project,
                    ["branch"] = branch, ["expected"] = previous.Revision, ["input"] = archive }, ct);
                return AgentContainer.LayerReference.Read(result);
            }

            await bridge.Invoke(preset, new() { ["op"] = "ensure" }, ct);
            var original = await Create("visible-room");
            var later = await Create("later-state", original);
            var unrelated = await Create("unrelated-room");
            var reference = AgentContainer.LayerCheckpoint(original, new string('1', 64), null);
            reference["workspace"] = room;
            using (var db = new MemoryDb(SessionFiles.Conversation(source.ChatRoot, "chat")))
                db.WriteInternal((AgentContainer.StateKey, JsonValues.Serialize(reference)));
            source.Save();

            MiniRP.Desktop.PlatformHost? sourceHost = null;
            var sourcePort = new HostPort(item => sourceHost!.Handle(item), ct);
            await using var sourceBrowser = new MiniRP.Desktop.BrowserHost(source.Root);
            await using var sourcePlatform = sourceHost = new(sourcePort.Reply, sourcePort.TakeBinary, sourcePort.WriteBinary,
                sourceBrowser, source.Root);
            await using var sourcePlugins = Runtime(source);
            var portable = Path.Combine(root.FullName, "room.zip");
            await new WorkspaceTransfer(source, sourcePlugins, port: sourcePort).Export("room", preset, room, "", portable, ct);

            var target = new Workspace(Path.Combine(root.FullName, "target"), false);
            var targetBridge = new MiniRP.Desktop.LayerFsHost(target.Root);
            MiniRP.Desktop.PlatformHost? targetHost = null;
            string? pendingRestore = null;
            var interrupted = false;
            var targetPort = new HostPort(item =>
            {
                if (!interrupted && item.GetString("kind") == "layerfs_store" && item.GetString("operation") == "restore")
                    pendingRestore = item.GetString("id");
                targetHost!.Handle(item);
            }, ct);
            await using var targetBrowser = new MiniRP.Desktop.BrowserHost(target.Root);
            await using var targetPlatform = targetHost = new(reply =>
            {
                // Simulate loss of the platform acknowledgement after the actual
                // Store merge succeeded, before Core publishes room/session files.
                if (!interrupted && reply.GetString("id") == pendingRestore && reply.GetString("error").Length == 0)
                {
                    interrupted = true;
                    targetPort.Reply(new() { ["id"] = pendingRestore, ["error"] = "Synthetic interrupted archive publication." });
                }
                else targetPort.Reply(reply);
            }, targetPort.TakeBinary, targetPort.WriteBinary,
                targetBrowser, target.Root);
            await using var targetPlugins = Runtime(target);
            var importer = new WorkspaceTransfer(target, targetPlugins, port: targetPort);
            // A Store can already contain independently authorized projects.
            // Retrying this import must not erase or overwrite any of them.
            await targetBridge.Invoke(preset, new() { ["op"] = "ensure" }, ct);
            var existingProject = WorkspaceIds.New();
            var existingBranch = WorkspaceIds.New();
            var existing = AgentContainer.LayerReference.Read(await targetBridge.Invoke(preset, new()
                { ["op"] = "project-init", ["project"] = existingProject, ["branch"] = existingBranch }, ct));
            await Assert.ThrowsAsync<HostPort.PlatformError>(() => importer.Import("room", portable, ct));
            Assert.IsTrue(interrupted);
            Assert.IsFalse(RoomLibrary.Exists(Path.Combine(target.Root, "conversations", preset, room + ".json")));
            var committedBeforePublication = await targetBridge.Invoke(preset, new() { ["op"] = "inspect",
                ["project"] = original.Project, ["branch"] = original.Branch }, ct);
            Assert.AreEqual(original, AgentContainer.LayerReference.Read(committedBeforePublication));
            await importer.Import("room", portable, ct);
            await importer.Import("room", portable, ct);
            var restored = await targetBridge.Invoke(preset, new() { ["op"] = "inspect",
                ["project"] = original.Project, ["branch"] = original.Branch }, ct);
            Assert.AreEqual(original, AgentContainer.LayerReference.Read(restored));
            var retained = await targetBridge.Invoke(preset, new() { ["op"] = "inspect",
                ["project"] = existingProject, ["branch"] = existingBranch }, ct);
            Assert.AreEqual(existing, AgentContainer.LayerReference.Read(retained));
            foreach (var excluded in new[] { later, unrelated })
            {
                var request = excluded.Write();
                request["op"] = "inspect";
                await Assert.ThrowsAsync<IOException>(() => targetBridge.Invoke(preset, request, ct));
            }
            var targetDb = SessionFiles.Conversation(Path.Combine(target.Root, "conversations", preset, room), "chat");
            using var reopened = MemoryDb.ReadOnly(targetDb);
            Assert.IsTrue(JsonNode.DeepEquals(reference, JsonValues.ParseObject(reopened.Get(AgentContainer.StateKey)!)));
        }
        finally { root.Delete(true); }
    }
}
