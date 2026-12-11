using System.Text.Json.Nodes;

namespace MiniRP.Core.Tests;

[TestClass]
public sealed class HookDeliveryTests
{
    [TestMethod]
    public async Task LegacyHookJournalKeepsItsInboxReceiptsAndResubscribingDeliversNewEvents()
    {
        const string source = "chat.changed";
        var url = PluginActions.SystemUrl(source);
        var preset = WorkspaceIds.New();
        var sessionId = WorkspaceIds.New();
        var directory = Directory.CreateTempSubdirectory("minirp-hook-delivery-");
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(12));
            using var scripts = new MiniRP.Desktop.PluginScripts();
            var deliveries = new Queue<string>(["unwatch", "", "watch", ""]);
            HostPort? port = null;
            port = new(item =>
            {
                if (ExtensionTestFixtures.Script(port!, scripts, item, timeout.Token)) return;
                if (item.GetString("kind") != "http_request") return;
                var tool = deliveries.Dequeue();
                var delta = tool.Length == 0 ? new JsonObject { ["content"] = "Done." } : new()
                {
                    ["tool_calls"] = new JsonArray(ExtensionTestFixtures.CodeCall(tool, new() { ["hook"] = url },
                        JsonValues.ParseObject(item.GetString("body")), tool))
                };
                var reply = new JsonObject { ["choices"] = new JsonArray(new JsonObject { ["delta"] = delta }) };
                port!.Reply(new() { ["id"] = item.GetString("id"), ["data"] = "data: " + reply.ToJsonString() + "\n\n", ["done"] = true });
            });
            await using var runtime = new PluginRuntime(directory.FullName, port, _ => { },
                (_, _, _, _, _) => throw new InvalidOperationException("The fixture uses only the host event journal."));
            runtime.Load();
            var model = new ModelClient(port, () => new("fixture", "Fixture", "openai", "http://fixture.invalid", "", "fixture"));
            using var session = TestAgentSession.Open("preset", ":memory:", model, _ => { });
            session.HookBus = runtime;
            session.HookPreset = () => preset;
            var subscription = AgentRun.ExternalPrefix + url;
            session.Db.WriteInternal((AgentRun.Prefix + "session", sessionId), (subscription,
                new JsonObject { ["owner"] = "base", ["preset"] = preset, ["seq"] = "0" }.ToJsonString()));
            session.DiscardSteer("event-base-1");
            using (var legacy = new MemoryDb(Path.Combine(directory.FullName, "plugins", "data", "base", "settings.sqlite")))
            {
                legacy.Execute("CREATE TABLE hook_events(seq INTEGER PRIMARY KEY, preset TEXT NOT NULL, url TEXT NOT NULL, payload TEXT NOT NULL)");
                legacy.Execute("CREATE TABLE hook_subscribers(preset TEXT, url TEXT, session TEXT, PRIMARY KEY(preset,url,session))");
                legacy.Execute("INSERT INTO hook_subscribers VALUES(?,?,?)", preset, url, sessionId);
                legacy.Execute("INSERT INTO hook_events(preset,url,payload) VALUES(?,?,?)", preset, url, """{"name":"chat.changed"}""");
            }

            void Publish() => runtime.Publish(source, new(), new() { ["preset"] = preset });
            Publish();
            session.ReadAgentHooks();
            var first = session.PendingSteers().Single();
            Assert.AreEqual(url, first.Input.GetString("hook"));
            Assert.AreNotEqual("event-base-1", first.Id);
            session.DiscardSteer(first.Id);

            await session.Run("Change the fixture subscription.", "Unsubscribe.", timeout.Token);
            Assert.IsNull(session.Db.Get(subscription));
            await session.Run("Change the fixture subscription.", "Subscribe again.", timeout.Token);
            Assert.IsNotNull(session.Db.Get(subscription));
            Publish();
            session.ReadAgentHooks();
            session.ReadAgentHooks();
            var renewed = session.PendingSteers().Single();
            Assert.AreEqual(url, renewed.Input.GetString("hook"));
            Assert.AreNotEqual(first.Id, renewed.Id);
            Assert.AreNotEqual("event-base-1", renewed.Id);
            Assert.IsEmpty(deliveries);
        }
        finally { directory.Delete(recursive: true); }
    }
}
