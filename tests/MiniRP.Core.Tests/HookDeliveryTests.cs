using System.Text.Json.Nodes;

namespace MiniRP.Core.Tests;

[TestClass]
public sealed class HookDeliveryTests
{
    [TestMethod]
    public void MigrationRetiresOldObserversAndPreservesInboxAndOutboxHistory()
    {
        var root = ExtensionTestFixtures.NewRoot();
        var database = Path.Combine(root, "session.sqlite");
        var oldHook = AgentRun.ExternalPrefix + PluginActions.SystemUrl("chat.changed");
        var oldWatches = new[] { oldHook, AgentRun.Prefix + "watches/obsolete", "_context/db-watches", "_context/asset-watches" };
        var outbox = AgentRun.Calls + WorkspaceIds.New();
        const string historicalReceipt = """{"status":"deferred","hook":"minirp://hooks/minirp.app/tool-old"}""";
        using (var db = new MemoryDb(database))
        {
            db.WriteInternal(oldWatches.Select(key => (key, (string?)"{}")).Append((outbox, historicalReceipt)).ToArray());
            AgentSession.StoreSteer(db, "legacy-queued", new() { ["role"] = "user", ["content"] = "Queued before upgrade" });
        }
        var model = new ModelClient(new HostPort(_ => { }), () =>
            new("fixture", "Fixture", "openai", ProviderEndpoint.Parse("http://fixture.invalid")!, "", "fixture"));
        for (var attempt = 0; attempt < 2; attempt++)
        {
            using var session = TestAgentSession.Open("preset", database, model, _ => { });
            Assert.IsTrue(oldWatches.All(key => session.Db.Get(key) is null));
            Assert.AreEqual("Queued before upgrade", session.PendingSteers().Single().Input.GetString("content"));
            Assert.AreEqual(historicalReceipt, session.Db.Get(outbox));
        }
    }
}
