using System.Text.Json.Nodes;
using MiniRP.Core;

namespace MiniRP.Core.Tests;

[TestClass]
public sealed class StorageMigrationTests
{
    [TestMethod]
    public async Task DamagedRoomsStayRecoverableWithoutBlockingOtherRoomsOrPresets()
    {
        var root = Directory.CreateTempSubdirectory();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        try
        {
            string Room(string preset) => Path.Combine(root.CreateSubdirectory(
                Path.Combine("conversations", preset)).FullName, WorkspaceIds.New() + ".json");
            var preset = WorkspaceIds.New();
            var broken = Room(preset);
            var malformed = Room(preset);
            var healthy = new[] { Room(preset), Room(WorkspaceIds.New()) };
            File.WriteAllText(broken, "{");
            File.WriteAllText(malformed, "[]");
            foreach (var path in healthy) File.WriteAllText(path, "{}");
            async Task Start(int expected)
            {
                await using var engine = new Engine(root.FullName, false);
                while (true)
                {
                    foreach (var item in engine.Poll().OfType<JsonObject>())
                    {
                        if (item.GetString("kind") == "storage_migration") Assert.AreEqual(0, item.GetInt32("failed"));
                        if (item.GetString("kind") != "ready") continue;
                        Assert.AreEqual(expected, item.GetInt32("invalid_rooms"));
                        return;
                    }
                    await Task.Delay(10, deadline.Token);
                }
            }
            await Start(2);
            foreach (var path in healthy) Assert.IsTrue(File.Exists(Path.ChangeExtension(path, ".library")));
            Assert.AreEqual("{", File.ReadAllText(broken));
            Assert.AreEqual("[]", File.ReadAllText(malformed));
            await Start(2);
            foreach (var path in new[] { broken, malformed })
            {
                Assert.IsFalse(File.Exists(Path.ChangeExtension(path, ".library")));
                File.WriteAllText(path, "{}");
            }
            await Start(0);
            foreach (var path in new[] { broken, malformed }) Assert.IsTrue(File.Exists(Path.ChangeExtension(path, ".library")));
        }
        finally { root.Delete(true); }
    }

    [TestMethod]
    public async Task FailedUpgradeCanCloseReopenAndRetryWithoutRewritingCompletedSnapshots()
    {
        var root = Directory.CreateTempSubdirectory();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        try
        {
            var versions = root.CreateSubdirectory("versions");
            var good = versions.CreateSubdirectory("000000000001");
            var bad = versions.CreateSubdirectory("000000000002");
            var source = Path.Combine(good.FullName, "world.json");
            var broken = Path.Combine(bad.FullName, "world.json.gz");
            File.WriteAllText(source, "{}");
            File.WriteAllText(broken, "invalid gzip");
            async Task WaitFor(Engine engine, bool failed)
            {
                while (true)
                {
                    foreach (var item in engine.Poll().OfType<JsonObject>())
                    {
                        if (item.GetString("kind") == "ready")
                        {
                            Assert.IsFalse(failed);
                            return;
                        }
                        if (item.GetString("kind") == "storage_migration" && item.GetInt32("failed") > 0)
                        {
                            Assert.IsTrue(failed);
                            Assert.AreEqual(1, item.GetInt32("failed"));
                            return;
                        }
                    }
                    await Task.Delay(10, deadline.Token);
                }
            }
            await using (var engine = new Engine(root.FullName, false))
                await WaitFor(engine, true);
            Assert.IsFalse(File.Exists(Path.Combine(bad.FullName, "blocks-v1")));
            Assert.AreEqual("invalid gzip", File.ReadAllText(broken));
            var manifest = source + VersionBlocks.Extension;
            Assert.IsTrue(File.Exists(manifest));
            var written = File.GetLastWriteTimeUtc(manifest);
            await using (var engine = new Engine(root.FullName, false))
            {
                await WaitFor(engine, true);
                File.Move(broken, broken[..^3]);
                File.WriteAllText(broken[..^3], "{}");
                engine.Dispatch(new() { ["op"] = "retry_storage_migration" });
                engine.Dispatch(new() { ["op"] = "retry_storage_migration" });
                await WaitFor(engine, false);
            }
            Assert.AreEqual(written, File.GetLastWriteTimeUtc(manifest));
            Assert.AreEqual("{}", File.ReadAllText(source));
            Assert.HasCount(1, Directory.GetFiles(Path.Combine(root.FullName, VersionBlocks.Area)));
            Assert.AreEqual(0, await ConversationStorage.MigrateAsync(root.FullName,
                (_, _) => Assert.Fail("No work should remain."), deadline.Token));
        }
        finally { root.Delete(true); }
    }
}
