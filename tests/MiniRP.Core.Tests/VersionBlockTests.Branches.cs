using System.IO.Compression;
using System.Text.Json.Nodes;

namespace MiniRP.Core.Tests;

public sealed partial class VersionBlockTests
{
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
}
