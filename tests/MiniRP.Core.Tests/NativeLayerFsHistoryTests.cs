using System.Security.Cryptography;
using System.Text.Json.Nodes;
using MiniRP.Desktop;

namespace MiniRP.Core.Tests;

[TestClass]
public sealed class NativeLayerFsHistoryTests
{
    [TestMethod]
    public async Task LegacyHistoryForksFromBothCheckpointsAndExportsOnlyAuthorizedHistory()
    {
        var earlyRaw = Environment.GetEnvironmentVariable("MINIRP_LEGACY_CONTAINER_RAW");
        var lateRaw = Environment.GetEnvironmentVariable("MINIRP_LEGACY_CONTAINER_RAW_LATE");
        if (Environment.GetEnvironmentVariable("MINIRP_NATIVE_CONTAINER_TEST") != "1" ||
            string.IsNullOrWhiteSpace(earlyRaw) || string.IsNullOrWhiteSpace(lateRaw))
            Assert.Inconclusive("Provide two verified synthetic legacy disks containing retained.txt = fixture and late.");
        var root = Directory.CreateTempSubdirectory("minirp-layerfs-history-");
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(10));
            var ct = timeout.Token;
            async Task<byte[]> Hash(string path)
            {
                await using var stream = File.OpenRead(path);
                return await SHA256.HashDataAsync(stream, ct);
            }
            var earlyHash = await Hash(earlyRaw!);
            var lateHash = await Hash(lateRaw!);
            var source = new Workspace(Path.Combine(root.FullName, "source"));
            source.Select(source.InitialPreset().Id, null);
            var preset = source.PresetId;
            var room = source.ChatId;
            var database = SessionFiles.Conversation(source.ChatRoot, "chat");
            async Task<(string Version, JsonObject Checkpoint)> Historical(string path, string block)
            {
                var snapshot = await AgentContainer.Checkpoint(source.Root, preset, path, new string('9', 64), ct);
                snapshot["version"] = 3;
                snapshot.Remove("guest_arch");
                var version = JsonValues.NewId();
                var directory = ConversationVersions.VersionRoot(source, version);
                Directory.CreateDirectory(directory);
                using (var db = new MemoryDb(database))
                {
                    db.WriteInternal((AgentContainer.StateKey, JsonValues.Serialize(snapshot)));
                    ConversationStorage.Capture(db, Path.Combine(directory, "chat.sqlite"));
                }
                ConversationStorage.WriteWorld(Path.Combine(directory, "world.json"), JsonValues.Serialize(source.State));
                source.Chat.GetArray("blocks").AddNode(new JsonObject { ["id"] = block, ["kind"] = "reply_end",
                    ["agent"] = "chat", ["version"] = version, ["message_index"] = 0, ["content"] = block });
                source.Save();
                return (version, snapshot);
            }
            var early = await Historical(earlyRaw!, "early");
            var late = await Historical(lateRaw!, "late");
            var earlyKey = early.Version + "/chat.sqlite/" + AgentContainer.DiskIdentity(early.Checkpoint);
            var lateKey = late.Version + "/chat.sqlite/" + AgentContainer.DiskIdentity(late.Checkpoint);

            PlatformHost? sourceHost = null;
            var sourcePort = new HostPort(item => sourceHost!.Handle(item), ct);
            await using var sourceBrowser = new BrowserHost(source.Root);
            await using var sourcePlatform = sourceHost = new(sourcePort.Reply, sourcePort.TakeBinary, sourcePort.WriteBinary, sourceBrowser, source.Root);
            string BranchDb(Workspace workspace, string branch) => SessionFiles.Conversation(
                Path.Combine(workspace.Root, "conversations", preset, branch), "chat");
            AgentContainer.LayerReference Saved(string path)
            {
                using var db = MemoryDb.ReadOnly(path);
                return AgentContainer.LayerState(JsonValues.ParseObject(db.Get(AgentContainer.StateKey)!));
            }
            Task<JsonObject> Shell(AgentContainer.RoomVm vm, string command, CancellationToken? token = null) => vm.Command(new()
            {
                ["op"] = "shell", ["command"] = command, ["seconds"] = 15,
                ["memory_mib"] = 256, ["size"] = 0, ["asset_output"] = false
            }, null, token ?? ct);
            async Task<string> Successful(AgentContainer.RoomVm vm, string command)
            {
                var result = await Shell(vm, command);
                Assert.AreEqual(0, result.GetInt32("exit_code"), result.GetString("error"));
                return result.GetString("output");
            }

            var parent = new AgentContainer.RoomVm(sourcePort, source.Root, new(preset, room, database));
            var parentStarted = false;
            AgentContainer.LayerReference earlyRef, lateRef, current, earlyFork, lateFork;
            var archive = Path.Combine(root.FullName, "room.zip");
            try
            {
                await parent.Start(ct);
                parentStarted = true;
                Assert.IsFalse(File.Exists(Path.Combine(parent.DirectoryPath, "workspace.raw")));
                Assert.AreEqual("late", await Successful(parent, "test \"$(uname -m)\" = aarch64 && test \"$(id -u)\" = 1000 && cat retained.txt"));
                var revisions = JsonValues.ParseObject(File.ReadAllText(AgentContainer.MigrationPath(source.Root, preset, room))).GetObject("revisions");
                earlyRef = AgentContainer.LayerReference.Read(revisions.GetObject(earlyKey));
                lateRef = AgentContainer.LayerReference.Read(revisions.GetObject(lateKey));
                Assert.AreEqual(earlyRef.Project, lateRef.Project);
                Assert.AreNotEqual(earlyRef.Revision, lateRef.Revision);
                Assert.AreNotEqual(earlyRef.Tree, lateRef.Tree);
                await Successful(parent, "printf parent-live > retained.txt");
                async Task<AgentContainer.LayerReference> Fork(string marker, string expected, string replacement)
                {
                    var branch = ConversationVersions.Fork(source, marker, ["chat"], afterReply: true, seedDraft: false, ct: ct).Id;
                    var branchDb = BranchDb(source, branch);
                    var child = new AgentContainer.RoomVm(sourcePort, source.Root, new(preset, branch, branchDb));
                    var started = false;
                    try
                    {
                        await child.Start(ct);
                        started = true;
                        Assert.IsFalse(File.Exists(Path.Combine(child.DirectoryPath, "workspace.raw")));
                        Assert.AreEqual(expected, await Successful(child, "cat retained.txt"));
                        await Successful(child, "printf " + replacement + " > retained.txt");
                    }
                    finally { await child.Stop(save: started); }
                    var reference = Saved(branchDb);
                    var reopened = new AgentContainer.RoomVm(sourcePort, source.Root, new(preset, branch, branchDb));
                    var reopenStarted = false;
                    try
                    {
                        await reopened.Start(ct);
                        reopenStarted = true;
                        Assert.IsFalse(File.Exists(Path.Combine(reopened.DirectoryPath, "workspace.raw")));
                        Assert.AreEqual(0, reopened.Materializations);
                        Assert.AreEqual(0L, reopened.BytesMaterialized);
                        Assert.AreEqual(replacement, await Successful(reopened, "cat retained.txt"));
                    }
                    finally { await reopened.Stop(save: reopenStarted); }
                    return reference;
                }

                earlyFork = await Fork("early", "fixture", "early-branch");
                lateFork = await Fork("late", "late", "late-branch");
                Assert.AreNotEqual(earlyFork.Branch, lateFork.Branch);
                Assert.AreEqual("parent-live", await Successful(parent, "cat retained.txt"));
                using (var cancel = CancellationTokenSource.CreateLinkedTokenSource(ct))
                {
                    var pending = Shell(parent, "setsid sh -c 'sleep 2; printf forbidden > cancelled.txt' & sleep 60", cancel.Token);
                    await Task.Delay(800, ct);
                    cancel.Cancel();
                    StringAssert.Contains((await pending).GetString("error"), "interrupted");
                }
                // A normal background child may make later edits; the explicitly
                // cancelled detached child must not do so.
                await Task.Delay(3000, ct);
                await Successful(parent, "test ! -e cancelled.txt && printf retry > retry.txt");
                await Successful(parent, "(sleep 1; printf flushed > background.txt) >/dev/null 2>&1 &");
                await Task.Delay(2000, ct);
                await parent.Save(ct); // same pre-export checkpoint boundary used by the engine
                current = Saved(database);
                await using var sourcePlugins = Runtime(source);
                await new WorkspaceTransfer(source, sourcePlugins, port: sourcePort).Export("room", preset, room, "", archive, ct);
            }
            finally { await parent.Stop(save: parentStarted); }

            var target = new Workspace(Path.Combine(root.FullName, "target"), false);
            PlatformHost? targetHost = null;
            var targetPort = new HostPort(item => targetHost!.Handle(item), ct);
            await using var targetBrowser = new BrowserHost(target.Root);
            await using var targetPlatform = targetHost = new(targetPort.Reply, targetPort.TakeBinary, targetPort.WriteBinary, targetBrowser, target.Root);
            await using var targetPlugins = Runtime(target);
            var importer = new WorkspaceTransfer(target, targetPlugins, port: targetPort);
            await importer.Import("room", archive, ct);
            await importer.Import("room", archive, ct);
            var bridge = new LayerFsHost(target.Root);
            foreach (var included in new[] { earlyRef, lateRef, current })
            {
                var query = included.Write();
                query["op"] = "inspect";
                Assert.AreEqual(included, AgentContainer.LayerReference.Read(await bridge.Invoke(preset, query, ct)));
            }
            foreach (var excluded in new[] { earlyFork, lateFork })
            {
                var query = excluded.Write();
                query["op"] = "inspect";
                await Assert.ThrowsAsync<IOException>(() => bridge.Invoke(preset, query, ct));
            }
            var restored = new AgentContainer.RoomVm(targetPort, target.Root, new(preset, room, BranchDb(target, room)));
            var restoreStarted = false;
            try
            {
                await restored.Start(ct);
                restoreStarted = true;
                Assert.AreEqual("parent-live:retry:flushed", await Successful(restored,
                    "test ! -e cancelled.txt && printf '%s:%s:%s' \"$(cat retained.txt)\" \"$(cat retry.txt)\" \"$(cat background.txt)\""));
            }
            finally { await restored.Stop(save: restoreStarted); }
            CollectionAssert.AreEqual(earlyHash, await Hash(earlyRaw!));
            CollectionAssert.AreEqual(lateHash, await Hash(lateRaw!));
        }
        finally { root.Delete(true); }
    }

    private static PluginRuntime Runtime(Workspace workspace)
    {
        var runtime = new PluginRuntime(workspace.Root, new HostPort(_ => { }), _ => { },
            (_, _, _, _, _) => throw new InvalidOperationException("Transfer needs no Harness calls."));
        runtime.Load();
        return runtime;
    }
}
