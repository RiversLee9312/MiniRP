using System.IO.Compression;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json.Nodes;

namespace MiniRP.Core.Tests;

public sealed partial class WorkspaceTransferTests
{
    [TestMethod]
    public async Task PresetReplayForkPersistsPendingInputBeforeThePresetIsPublished()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var workspace = new Workspace(root.FullName);
            var preset = workspace.InitialPreset().Id;
            workspace.Select(preset, null);
            var fork = WorkspaceIds.New();
            var version = Path.Combine(root.FullName, "version");
            Directory.CreateDirectory(version);
            using (var db = new MemoryDb(Path.Combine(root.FullName, "source.sqlite")))
                ConversationStorage.Capture(db, Path.Combine(version, "preset.sqlite"));
            var config = new JsonObject { ["id"] = fork, ["name"] = "Replay", ["parent_preset"] = preset };
            var attachment = WorkspaceIds.New();
            Write(workspace, $"attachments/{attachment}", "Fixture attachment");
            var retry = new JsonObject { ["text"] = "Repeat this input", ["attachments"] = new JsonArray(new JsonObject
            {
                ["id"] = attachment, ["name"] = "fixture.txt", ["mime"] = "text/plain"
            }) };
            await WorkspaceTransfer.PublishPresetFork(workspace, version, config, new(), null,
                TestContext.CancellationToken, retry: retry);
            var session = SessionFiles.PresetDirectory(workspace.Root, fork);
            Assert.IsFalse(File.Exists(Path.Combine(session, "draft.json")));
            using var restored = MemoryDb.ReadOnly(SessionFiles.PresetDatabase(session));
            var pending = JsonValues.ParseObject(restored.Get(InteractiveRun.Pending)!);
            Assert.AreEqual(retry.GetString("text"), pending.GetString("text"));
            Assert.IsTrue(pending.GetBoolean("prepare_retry_attachments"));
            Assert.IsTrue(pending.GetBoolean("retry_branch"));
            var archive = Path.Combine(root.FullName, "retry.zip");
            await using var runtime = Runtime(workspace);
            await new WorkspaceTransfer(workspace, runtime).Export("save", fork, "", "", archive, TestContext.CancellationToken);
            using var zip = ZipFile.OpenRead(archive);
            Assert.IsNotNull(zip.GetEntry($"attachments/{attachment}"));
        }
        finally { root.Delete(true); }
    }

    [TestMethod]
    public async Task SaveRestoresRetryLineageEvenWhenReplayDidNotRecordAUserMessage()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var ct = TestContext.CancellationToken;
            var source = new Workspace(Path.Combine(root.FullName, "source"));
            var preset = source.InitialPreset().Id;
            var parent = WorkspaceIds.New();
            var child = WorkspaceIds.New();
            var save = Path.Combine(root.FullName, "save.zip");
            Write(source, $"conversations/{preset}/{parent}.json", new JsonObject { ["id"] = parent }.ToJsonString());
            Write(source, $"conversations/{preset}/{child}.json", new JsonObject { ["id"] = child, ["parent_chat"] = parent }.ToJsonString());
            await using var runtime = Runtime(source);
            using var index = new WorkspaceCatalog(source);
            index.RegisterRetryBranch(preset, parent, child);
            await new WorkspaceTransfer(source, runtime, catalog: index).Export("save", preset, "", "", save, ct);

            var target = new Workspace(Path.Combine(root.FullName, "target"), false);
            await using var plugins = Runtime(target);
            using var local = new WorkspaceCatalog(target);
            var importer = new WorkspaceTransfer(target, plugins, catalog: local);
            await importer.Import("save", save, ct);
            Assert.HasCount(1, local.SidebarPage(preset, 0, 20, ""));
            Assert.AreEqual(new WorkspaceCatalog.RetryLineage(parent, child), local.ExportRetryLineage(preset).Single());
            Assert.IsEmpty(local.ExportRetries(preset));

            using (var zip = ZipFile.Open(save, ZipArchiveMode.Update))
            {
                zip.GetEntry("retry-branches.json")!.Delete();
                using var writer = new StreamWriter(zip.CreateEntry("retry-branches.json").Open());
                writer.Write(new JsonObject
                {
                    ["groups"] = new JsonArray(), ["lineage"] = new JsonArray(new JsonArray(child, parent))
                }.ToJsonString());
            }
            var rejected = new Workspace(Path.Combine(root.FullName, "rejected"), false);
            await using var rejectedPlugins = Runtime(rejected);
            using var rejectedCatalog = new WorkspaceCatalog(rejected);
            await Assert.ThrowsExactlyAsync<InvalidDataException>(() =>
                new WorkspaceTransfer(rejected, rejectedPlugins, catalog: rejectedCatalog).Import("save", save, ct));
            Assert.IsEmpty(rejectedCatalog.ExportRetryLineage(preset));
        }
        finally { root.Delete(true); }
    }

    [TestMethod]
    public async Task SaveRestoresOrderedRetryBranchesOnlyForNewlyPublishedRooms()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var ct = TestContext.CancellationToken;
            var source = new Workspace(Path.Combine(root.FullName, "source"));
            var preset = source.InitialPreset().Id;
            var scene = WorkspaceIds.New();
            var rooms = new[] { WorkspaceIds.New(), WorkspaceIds.New(), WorkspaceIds.New() };
            var save = Path.Combine(root.FullName, "save.zip");
            var single = Path.Combine(root.FullName, "room.zip");
            await using var runtime = Runtime(source);
            using var index = new WorkspaceCatalog(source);
            foreach (var room in rooms)
            {
                Write(source, $"conversations/{preset}/{room}.json", $$$"""
                    {"id":"{{{room}}}","blocks":[{"id":"input","version":"one","agent":"env","kind":"user"}],
                     "ensemble":{"chats":[{"id":"{{{scene}}}","blocks":[{"id":"turn","version":"two","role":"system"}]}]}}
                    """);
            }
            var env = new WorkspaceCatalog.RetryPoint(preset, rooms[0], "env", "", "input");
            var chat = new WorkspaceCatalog.RetryPoint(preset, rooms[1], "chat", scene, "turn");
            index.LinkRetry(env, rooms[2], "input");
            index.LinkRetry(env, rooms[1], "input");
            index.LinkRetry(chat, rooms[2], "turn");
            var transfer = new WorkspaceTransfer(source, runtime, catalog: index);
            await transfer.Export("save", preset, "", "", save, ct);
            await transfer.Export("room", preset, rooms[0], "", single, ct);
            using (var archive = ZipFile.OpenRead(single)) Assert.IsNull(archive.GetEntry("retry-branches.json"));

            foreach (var preexisting in new[] { false, true })
            {
                var target = new Workspace(Path.Combine(root.FullName, preexisting ? "existing" : "new"), false);
                await using var plugins = Runtime(target);
                using var local = new WorkspaceCatalog(target);
                var importer = new WorkspaceTransfer(target, plugins, catalog: preexisting ? local : null);
                if (preexisting) await importer.Import("room", single, ct);
                Assert.AreEqual(0, local.Variants(chat).Length);
                await importer.Import("save", save, ct);
                await importer.Import("save", save, ct);
                var expected = preexisting ? new[] { rooms[2], rooms[1] } : new[] { rooms[0], rooms[2], rooms[1] };
                CollectionAssert.AreEqual(expected, local.Variants(env with { Owner = rooms[2] }));
                CollectionAssert.AreEqual(new[] { rooms[1], rooms[2] }, local.Variants(chat));
                if (preexisting) Assert.AreEqual(0, local.Variants(env).Length);
                using var reopened = new WorkspaceCatalog(target);
                CollectionAssert.AreEqual(expected, reopened.Variants(env with { Owner = rooms[1] }));
            }

            // Stale links must not prevent exporting surviving rooms. Never
            // advertise a singleton as a navigable family.
            var reduced = Path.Combine(root.FullName, "reduced.zip");
            Write(source, $"conversations/{preset}/{rooms[2]}.json", "{}");
            await transfer.Export("save", preset, "", "", reduced, ct);
            using (var zip = ZipFile.OpenRead(reduced))
            using (var stream = zip.GetEntry("retry-branches.json")!.Open())
            {
                var group = JsonNode.Parse(stream)!.AsArray().Single()!.AsArray();
                CollectionAssert.AreEqual(new[] { rooms[0], rooms[1] }, group.Select(item => item![0]!.ToString()).ToArray());
            }
            Write(source, $"conversations/{preset}/{rooms[1]}.json", "{}");
            var isolated = Path.Combine(root.FullName, "isolated.zip");
            await transfer.Export("save", preset, "", "", isolated, ct);
            using (var zip = ZipFile.OpenRead(isolated)) Assert.IsNull(zip.GetEntry("retry-branches.json"));

            foreach (var field in new[] { 0, 1, 2, 3 })
            {
                var tampered = Path.Combine(root.FullName, $"bad-{field}.zip");
                File.Copy(save, tampered);
                using (var zip = ZipFile.Open(tampered, ZipArchiveMode.Update))
                {
                    var entry = zip.GetEntry("retry-branches.json")!;
                    JsonNode rows;
                    using (var stream = entry.Open()) rows = JsonNode.Parse(stream)!;
                    rows[0]![0]![field] = field == 1 ? "preset" : WorkspaceIds.New();
                    entry.Delete();
                    using var writer = new StreamWriter(zip.CreateEntry("retry-branches.json").Open());
                    writer.Write(rows.ToJsonString());
                }
                var target = new Workspace(Path.Combine(root.FullName, $"target-{field}"), false);
                await using var plugins = Runtime(target);
                await Assert.ThrowsExactlyAsync<InvalidDataException>(() =>
                    new WorkspaceTransfer(target, plugins).Import("save", tampered, ct));
                Assert.IsFalse(RoomLibrary.Exists(Path.Combine(target.Root, "conversations", preset, rooms[0] + ".json")));
            }
        }
        finally { root.Delete(true); }
    }
}
