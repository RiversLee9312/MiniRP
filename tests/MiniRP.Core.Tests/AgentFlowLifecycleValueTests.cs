using System.Text.Json.Nodes;
using MiniRP.Desktop;
using MiniRP.Protocol;
using static MiniRP.Core.Tests.ExtensionTestFixtures;

namespace MiniRP.Core.Tests;

[TestClass]
public sealed class AgentFlowLifecycleValueTests
{
    [TestMethod]
    public async Task TerminalLifecycleFlowStaysReadableAfterConsumptionUntilExplicitUnsubscribe()
    {
        var root = Directory.CreateTempSubdirectory("minirp-flow-lifecycle-");
        try
        {
            var preset = WriteEnsemblePreset(root.FullName);
            await using var engine = new Engine(root.FullName, seedDefaultPreset: false);
            using var scripts = new PluginScripts();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(45));
            Configure(engine);
            var requests = new Queue<JsonObject>();
            var failures = new List<string>();

            async Task<JsonObject> NextRequest(Func<JsonObject, bool>? predicate = null)
            {
                while (true)
                {
                    var buffered = requests.FirstOrDefault(request => predicate?.Invoke(request) != false);
                    if (buffered is not null)
                    {
                        for (var remaining = requests.Count; remaining > 0; remaining--)
                        {
                            var request = requests.Dequeue();
                            if (!ReferenceEquals(request, buffered)) requests.Enqueue(request);
                        }
                        return buffered;
                    }
                    foreach (var item in engine.Poll().OfType<JsonObject>())
                    {
                        var kind = item.GetString("kind");
                        if (kind == "http_request")
                        {
                            requests.Enqueue(item);
                            continue;
                        }
                        if (kind == "error")
                            failures.Add(item.GetString("message"));
                        Process(engine, item, scripts, timeout.Token);
                    }
                    await Task.Delay(8, timeout.Token);
                }
            }

            static bool IsEnvironment(JsonObject request) =>
                request.GetString("body").Contains("You are EnvAgent", StringComparison.Ordinal);

            static string LastToolContent(JsonObject request) =>
                JsonValues.ParseObject(request.GetString("body")).GetArray("messages")
                    .Last(message => message.GetString("role") == "tool").GetString("content");

            static JsonObject[] Notices(JsonObject request) =>
                JsonValues.ParseObject(request.GetString("body")).GetArray("messages")
                    .Where(message => message.GetString("content").StartsWith("Flow notification.", StringComparison.Ordinal))
                    .Select(message => JsonValues.ParseObject(message.GetString("content").Split('\n', 2)[1]))
                    .ToArray();

            engine.Dispatch(new() { ["op"] = "select_chat", ["preset"] = preset });
            var loaded = await Until(engine, "loaded", scripts);
            var room = loaded.GetObject("chat").GetString("id");

            void Message(string text) => engine.Dispatch(new()
            {
                ["op"] = "message", ["agent"] = "env", ["chat"] = room, ["preset"] = preset, ["text"] = text
            });

            Message("Disable Bryn and subscribe to the lifecycle Flow.");
            var env1 = await NextRequest(IsEnvironment);
            ReplyTool(engine, env1, "disableChatAgent", new() { ["participant"] = "bryn" });

            JsonObject? env2 = null, chat1 = null;
            while (env2 is null || chat1 is null)
            {
                var next = await NextRequest(request =>
                    IsEnvironment(request) || Offers(request, "confirmChatAgentStopped"));
                if (IsEnvironment(next)) env2 = next;
                else chat1 = next;
            }
            var queued = JsonValues.ParseObject(LastToolContent(env2!));
            var requestId = queued.GetString("request");
            Assert.IsTrue(WorkspaceIds.IsValid(requestId));
            Assert.AreEqual("pending", queued.GetString("status"));

            ReplyTool(engine, env2!, CodeMode.Name, new() { ["code"] = $$"""
                const em = await api.Skills.open("EnsembleManagement");
                const flow = em.watchLifecycle({request: {{JsonValues.Serialize(JsonValue.Create(requestId))}}});
                return await api.Communications.subscribeFlow({flow});
                """ });
            var env3 = await NextRequest(IsEnvironment);
            var subscribed = JsonValues.ParseObject(LastToolContent(env3));
            var subscriptionId = subscribed.GetString("id");
            Assert.IsTrue(WorkspaceIds.IsValid(subscriptionId));
            Reply(engine, env3, "Subscribed to the lifecycle Flow.");

            ReplyTool(engine, chat1!, "confirmChatAgentStopped", new());
            var envNotice = await NextRequest(request => IsEnvironment(request) && Notices(request).Length != 0);
            var locator = Notices(envNotice).Single(item => item.GetString("status") == "completed");
            var notificationId = locator.GetString("id");
            Assert.IsTrue(notificationId.StartsWith("flow-", StringComparison.Ordinal));
            Assert.AreEqual("state", locator.GetString("mode"));
            Assert.AreEqual("roomLifecycle", locator.GetObject("source").GetString("type"));
            Assert.AreEqual(requestId, locator.GetObject("source").GetString("id"));
            Assert.IsFalse(locator.ContainsKey("value"));
            var noticeText = JsonValues.ParseObject(envNotice.GetString("body")).GetArray("messages")
                .Single(message => message.GetString("content").StartsWith("Flow notification.", StringComparison.Ordinal) &&
                    JsonValues.ParseObject(message.GetString("content").Split('\n', 2)[1]).GetString("status") == "completed")
                .GetString("content");
            Assert.IsFalse(noticeText.Contains("\"participant\"", StringComparison.Ordinal));
            Assert.IsFalse(noticeText.Contains("bryn", StringComparison.Ordinal));
            Reply(engine, envNotice, "Lifecycle finished.");

            var envDatabase = SessionFiles.Conversation(engine.Workspace.ChatRoot, "env");
            while (true)
            {
                using (var check = MemoryDb.ReadOnly(envDatabase))
                {
                    if (check.Get(AgentHookJournal.FlowDeliveryPrefix + notificationId) is not null) break;
                }
                foreach (var item in engine.Poll().OfType<JsonObject>())
                {
                    if (item.GetString("kind") == "http_request") requests.Enqueue(item);
                    else Process(engine, item, scripts, timeout.Token);
                }
                await Task.Delay(8, timeout.Token);
            }
            using (var check = MemoryDb.ReadOnly(envDatabase))
            {
                Assert.IsNotNull(check.Get(AgentHookJournal.FlowDeliveryPrefix + notificationId));
                Assert.IsNull(check.Get(AgentHookJournal.Subscriptions + subscriptionId),
                    "A terminal lifecycle Flow should retire its active registration normally.");
            }

            Message("Read the consumed lifecycle receipt.");
            var env4 = await NextRequest(IsEnvironment);
            ReplyTool(engine, env4, CodeMode.Name, new() { ["code"] = $$"""
                const id = {{JsonValues.Serialize(JsonValue.Create(notificationId))}};
                const url = await api.Storage.getLibraryAssetURL("flows", {});
                await using db = await api.Library.read(url);
                const [record] = await Selector.where(Selector.key().eq(id)).select(db.tables.notifications).result();
                const [value] = await Selector.where(Selector.key().eq(id)).select(db.tables.values).result();
                const inbox = await api.Communications.inboxStatus();
                return { record, value, subscriptions: inbox.subscriptions };
                """ });
            var env5 = await NextRequest(IsEnvironment);
            var archived = JsonValues.ParseObject(LastToolContent(env5));
            var original = archived.GetObject("value");
            Assert.AreEqual(requestId, original.GetString("request"));
            Assert.AreEqual("bryn", original.GetString("participant"));
            Assert.AreEqual("completed", original.GetString("status"));
            Assert.AreEqual("disabled", original.GetString("lifecycle"));
            Assert.IsTrue(original.GetBoolean("accepted"));
            var record = archived.GetObject("record");
            Assert.AreEqual(notificationId, record.GetString("id"));
            Assert.AreEqual("roomLifecycle", record.GetObject("source").GetString("type"));
            Assert.AreEqual(requestId, record.GetObject("source").GetString("id"));
            Assert.AreEqual("state", record.GetString("mode"));
            Assert.AreEqual("completed", record.GetString("status"));
            Assert.IsTrue(JsonNode.DeepEquals(original, record.GetObject("value")));
            Assert.IsFalse(archived.GetArray("subscriptions").OfType<JsonObject>()
                .Any(item => item.GetString("id") == subscriptionId));
            Reply(engine, env5, "Read the archived lifecycle receipt.");

            Message("Explicitly unsubscribe the archived Flow and try to read it.");
            var env6 = await NextRequest(IsEnvironment);
            ReplyTool(engine, env6, CodeMode.Name, new() { ["code"] = $$"""
                await api.Communications.unsubscribeFlow({id: {{JsonValues.Serialize(JsonValue.Create(subscriptionId))}}});
                const id = {{JsonValues.Serialize(JsonValue.Create(notificationId))}};
                const url = await api.Storage.getLibraryAssetURL("flows", {});
                await using db = await api.Library.read(url);
                const [record] = await Selector.where(Selector.key().eq(id)).select(db.tables.notifications).result();
                const [value] = await Selector.where(Selector.key().eq(id)).select(db.tables.values).result();
                return { value: value ?? null, record: record ?? null };
                """ });
            var env7 = await NextRequest(IsEnvironment);
            var denied = JsonValues.ParseObject(LastToolContent(env7));
            Assert.IsNull(denied["value"]);
            Assert.IsNull(denied["record"]);
            Assert.IsEmpty(failures);
            Reply(engine, env7, "Revoked the archived Flow.");
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }
}
