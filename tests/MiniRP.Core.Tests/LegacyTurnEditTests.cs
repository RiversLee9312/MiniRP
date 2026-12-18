using System.Text.Json.Nodes;

namespace MiniRP.Core.Tests;

[TestClass]
public sealed class LegacyTurnEditTests
{
    private const string Stage = InteractiveRun.Pending + "/stage/active";
    private const string Archive = AgentRun.Prefix + "legacy-stages/active";

    private static void Seed(string path, string stage)
    {
        using var db = new MemoryDb(path);
        db.WriteInternal((InteractiveRun.Pending, """{"id":"active","text":"resume"}"""),
            (Stage, stage), ("_inbox/accepted", "1"));
    }

    private static AgentSession Open(string path, string role = "preset") =>
        TestAgentSession.Open(role, path, new ModelClient(new HostPort(_ => throw new AssertFailedException()),
            () => new("fixture", "Fixture", "openai", ProviderEndpoint.Parse("https://fixture.invalid")!, "", "fixture")), _ => { });

    [TestMethod]
    [DataRow("{")]
    [DataRow("[]")]
    [DataRow("null")]
    [DataRow("{\"initial\":{},\"staged\":42}")]
    [DataRow("{\"initial\":{},\"staged\":{\"name\":\"x\",\"name\":\"y\"}}")]
    public async Task MalformedPendingEditIsArchivedAndDoesNotBlockReopening(string payload)
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var path = Path.Combine(root.FullName, "session.sqlite");
            Seed(path, payload);
            var world = new Workspace(root.FullName);
            world.UsePreset(world.InitialPreset().Id);
            for (var i = 0; i < 2; i++)
            {
                using var session = Open(path);
                var doc = world.Config.DeepClone().AsObject();
                using var mount = new PresetContainer(world, session, null, doc);
                await mount.OpenEditingHead(default);
                Assert.IsTrue(JsonNode.DeepEquals(world.Config, doc));
                Assert.IsNull(session.Db.Get(Stage));
                Assert.AreEqual(payload, session.Db.Get(Archive));
                Assert.AreEqual("active", InteractiveRun.Read(session)?.Id);
                Assert.AreEqual("1", session.Db.Get("_inbox/accepted"));
            }
        }
        finally { root.Delete(true); }
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task PendingPresetEditReopensAsPublishedOrRepairableWork(bool invalid)
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var path = Path.Combine(root.FullName, "session.sqlite");
            var world = new Workspace(root.FullName);
            var preset = world.InitialPreset().Id;
            world.UsePreset(preset);
            var live = world.Config.GetString("name");
            var before = world.Config.DeepClone();
            var after = before.DeepClone();
            after["subtitle"] = "Pending change";
            if (invalid) after["name"] = "";
            var payload = new JsonObject { ["initial"] = before, ["staged"] = after }.ToJsonString();
            Seed(path, payload);
            for (var i = 0; i < 2; i++)
            {
                world = new Workspace(root.FullName);
                world.UsePreset(preset);
                using var session = Open(path);
                var doc = world.Config.DeepClone().AsObject();
                using var mount = new PresetContainer(world, session, null, doc);
                await mount.OpenEditingHead(default);
                Assert.AreEqual("Pending change", doc.GetString("subtitle"));
                Assert.AreEqual(live, world.Config.GetString("name"));
                Assert.AreEqual(!invalid, world.Config.GetString("subtitle") == "Pending change");
                Assert.IsNull(session.Db.Get(Stage));
                Assert.AreEqual(payload, session.Db.Get(Archive));
            }
        }
        finally { root.Delete(true); }
    }

    [TestMethod]
    public async Task PendingWorldEditSurvivesCancellationAndArchiveCollision()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var path = Path.Combine(root.FullName, "env.sqlite");
            var world = new Workspace(root.FullName);
            world.Select(world.InitialPreset().Id, null);
            var before = world.State.DeepClone();
            var after = before.DeepClone();
            after["phase"] = "At sea";
            var payload = new JsonObject { ["initial"] = before, ["staged"] = after }.ToJsonString();
            Seed(path, payload);
            using (var session = Open(path, "env"))
            {
                session.Db.WriteInternal((Archive, "old"));
                await Assert.ThrowsAsync<OperationCanceledException>(() =>
                    new EnvAgent(world, session).Run("continue", false, new CancellationToken(true)));
            }
            var reopened = new Workspace(root.FullName);
            reopened.Select(world.PresetId, world.ChatId);
            Assert.AreEqual("At sea", reopened.State.GetString("phase"));
            using var restored = Open(path, "env");
            Assert.AreEqual("old", restored.Db.Get(Archive));
            Assert.AreEqual(payload, restored.Db.Query("SELECT content FROM entries WHERE key GLOB ?", Archive + "/*").Single()["content"]);
            Assert.IsNull(restored.Db.Get(Stage));
        }
        finally { root.Delete(true); }
    }

    [TestMethod]
    public void ForkReindexesInterleavedLegacyPresetAndConversationMessages()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var world = new Workspace(root.FullName);
            world.Select(world.InitialPreset().Id, null);
            var version = ConversationVersions.Capture(world, new Dictionary<string, AgentSession>());
            var blocks = new JsonArray();
            foreach (var role in new[] { "preset", "chat", "PresetAgent", "env", "PluginAgent", "chat", "chat" })
                blocks.AddNode(new JsonObject { ["id"] = "m" + blocks.Count, ["kind"] = "user", ["agent"] = role,
                    ["content"] = "input", ["message_index"] = blocks.Count, ["version"] = version });
            world.Chat["blocks"] = blocks;
            world.Chat["messages"] = blocks.DeepClone();
            var branch = ConversationVersions.Fork(world, "m6", [], false, true);
            world.Select(world.PresetId, branch.Id);
            CollectionAssert.AreEqual(new[] { 0, 1, 2 }, world.Chat.GetArray("blocks").Select(b => b.GetInt32("message_index")).ToArray());
            CollectionAssert.AreEqual(new[] { "m1", "m3", "m5" }, world.Chat.GetArray("messages").Select(b => b.GetString("id")).ToArray());
        }
        finally { root.Delete(true); }
    }
}
