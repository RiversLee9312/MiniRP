using System.Text.Json.Nodes;
using MiniRP.Desktop;
using MiniRP.Protocol;
using static MiniRP.Core.Tests.ExtensionTestFixtures;

namespace MiniRP.Core.Tests;

[TestClass]
public sealed class AgentFlowValueLibraryTests
{
    private static void Reply(HostPort port, JsonObject request, JsonObject delta)
    {
        var choice = new JsonObject { ["delta"] = delta };
        port.Reply(new() { ["id"] = request.GetString("id"), ["done"] = true,
            ["data"] = "data: " + JsonValues.Serialize(new JsonObject { ["choices"] = new JsonArray(choice) }) + "\n\n" });
    }

    private static void ReplyTool(HostPort port, JsonObject request, string name, JsonObject arguments, string id)
    {
        var call = CodeCall(name, arguments, JsonValues.ParseObject(request.GetString("body")), id);
        Reply(port, request, new() { ["tool_calls"] = new JsonArray(call) });
    }

    [TestMethod]
    public async Task InboxLocatorsReadAuthorizedOriginalValuesAcrossConsumeReopenRevokeAndFork()
    {
        const string hookSource = "minirp://hooks/test.publisher/tick";
        const string markerA = "SYNTHETIC_FLOW_VALUE_A:";
        const string markerB = "SYNTHETIC_FLOW_VALUE_B:";
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(90));
        using var signer = Certificate();
        using var scripts = new PluginScripts();
        var root = Directory.CreateTempSubdirectory("minirp-flow-values-");
        try
        {
            var preset = WorkspaceIds.New();
            var path = Path.Combine(root.FullName, "session.sqlite");
            var first = markerA + new string('A', 6000) + ":END_A";
            var second = markerB + new string('B', 6000) + ":END_B";
            var phase = 0;
            var observed = new List<(string Id, string Mode, string Content)>();
            HostPort? port = null;
            port = new(request =>
            {
                if (Script(port!, scripts, request, deadline.Token)) return;
                if (request.GetString("kind") == "cancel_io") return;
                Assert.AreEqual("http_request", request.GetString("kind"));
                var body = JsonValues.ParseObject(request.GetString("body"));
                var messages = body.GetArray("messages");
                var current = phase++;
                switch (current)
                {
                    case 0:
                        ReplyTool(port, request, "activateSkill",
                            new() { ["names"] = new JsonArray("Library", "minirp://skills/test.publisher/Notices") },
                            $"flow-{current}");
                        break;
                    case 1:
                        ReplyTool(port, request, CodeMode.Name, new() { ["code"] = $$"""
                            const publisher = (await api.Skills.open(parseURL("minirp://skills/test.publisher/Notices", "skill")));
                            const inbox = await api.Skills.open("Communications");
                            const state = api.Hooks.stateFlow(publisher.tick);
                            const shared = api.Hooks.sharedFlow(publisher.tick);
                            const stateReceipt = await inbox.subscribeFlow({flow: state});
                            const sharedReceipt = await inbox.subscribeFlow({flow: shared});
                            await publisher.ping({value: "SYNTHETIC_FLOW_VALUE_A:" + "A".repeat(6000) + ":END_A"});
                            await publisher.ping({value: "SYNTHETIC_FLOW_VALUE_B:" + "B".repeat(6000) + ":END_B"});
                            return { state: stateReceipt.id, shared: sharedReceipt.id };
                            """ }, $"flow-{current}");
                        break;
                    case 2:
                    {
                        var flowMessages = messages.Where(message =>
                            message.GetString("content").StartsWith("Flow notification.", StringComparison.Ordinal)).ToArray();
                        Assert.HasCount(3, flowMessages);
                        Assert.IsFalse(body.ToJsonString().Contains(new string('A', 64), StringComparison.Ordinal));
                        Assert.IsFalse(body.ToJsonString().Contains(new string('B', 64), StringComparison.Ordinal));
                        observed.Clear();
                        foreach (var message in flowMessages)
                        {
                            var content = message.GetString("content");
                            Assert.IsFalse(content.Contains(markerA, StringComparison.Ordinal));
                            Assert.IsFalse(content.Contains(markerB, StringComparison.Ordinal));
                            var locator = JsonValues.ParseObject(content.Split('\n', 2)[1]);
                            Assert.IsFalse(locator.ContainsKey("value"));
                            Assert.IsFalse(locator.ContainsKey("data"));
                            Assert.IsFalse(locator.ContainsKey("preview"));
                            Assert.IsFalse(locator.ContainsKey("assetUrl"));
                            var id = locator.GetString("id");
                            Assert.IsTrue(id.StartsWith("flow-", StringComparison.Ordinal));
                            Assert.AreEqual("hook", locator.GetObject("source").GetString("type"));
                            Assert.AreEqual(hookSource, locator.GetObject("source").GetString("href"));
                            Assert.IsTrue(locator.GetString("revision").Length > 0);
                            observed.Add((id, locator.GetString("mode"), content));
                        }
                        Assert.HasCount(3, observed);
                        var state = observed.Where(item => item.Mode == "state").Single();
                        var shared = observed.Where(item => item.Mode == "shared").ToArray();
                        Assert.HasCount(2, shared);
                        var ids = JsonValues.Serialize(new JsonArray(observed.Select(item => (JsonNode?)JsonValue.Create(item.Id)).ToArray()));
                        ReplyTool(port, request, CodeMode.Name, new() { ["code"] = $$"""
                            const ids = {{ids}};
                            const expected = [
                                "SYNTHETIC_FLOW_VALUE_B:" + "B".repeat(6000) + ":END_B",
                                "SYNTHETIC_FLOW_VALUE_A:" + "A".repeat(6000) + ":END_A",
                                "SYNTHETIC_FLOW_VALUE_B:" + "B".repeat(6000) + ":END_B"
                            ];
                            const url = await api.Storage.getLibraryAssetURL("flows", {});
                            await using db = await api.Library.read(url);
                            const results = [];
                            for (let i = 0; i < ids.length; i++) {
                                const id = ids[i];
                                const [value] = await Selector.where(Selector.key().eq(id)).select(db.tables.values).result();
                                const [record] = await Selector.where(Selector.key().eq(id)).select(db.tables.notifications).result();
                                const [again] = await Selector.where(Selector.key().eq(id)).select(db.tables.values).result();
                                results.push({
                                    id, mode: record?.mode, href: record?.source?.href,
                                    revision: record?.revision, length: value?.length,
                                    valueOk: value === expected[i], recordOk: record?.value === value,
                                    againOk: again === value
                                });
                            }
                            return results;
                            """ }, $"flow-{current}");
                        break;
                    }
                    case 3:
                    {
                        var tool = messages.Last(message => message.GetString("role") == "tool");
                        var raw = tool.GetString("content");
                        var parsed = JsonNode.Parse(raw);
                        Assert.IsTrue(parsed is JsonArray, raw);
                        var results = parsed!.AsArray();
                        Assert.HasCount(3, results);
                        for (var index = 0; index < 3; index++)
                        {
                            var result = results[index]!.AsObject();
                            var expectedLength = index == 1 ? first.Length : second.Length;
                            Assert.AreEqual(observed[index].Id, result.GetString("id"));
                            Assert.AreEqual(observed[index].Mode, result.GetString("mode"));
                            Assert.AreEqual(hookSource, result.GetString("href"));
                            Assert.IsTrue(result.GetString("revision").Length > 0);
                            Assert.AreEqual(expectedLength, result.GetInt32("length"));
                            Assert.IsTrue(result.GetBoolean("valueOk"), $"Full value mismatch at {index}");
                            Assert.IsTrue(result.GetBoolean("recordOk"));
                            Assert.IsTrue(result.GetBoolean("againOk"));
                        }
                        Assert.AreEqual("state", observed[0].Mode, "StateFlow should deliver only the latest value.");
                        Assert.AreEqual("shared", observed[1].Mode, "SharedFlow should preserve the first event.");
                        Assert.AreEqual("shared", observed[2].Mode, "SharedFlow should preserve the second event.");
                        Reply(port, request, new() { ["content"] = "Values read." });
                        break;
                    }
                    case 4:
                    {
                        var ids = JsonValues.Serialize(new JsonArray(observed.Select(item => (JsonNode?)JsonValue.Create(item.Id)).ToArray()));
                        ReplyTool(port, request, CodeMode.Name, new() { ["code"] = $$"""
                            const ids = {{ids}};
                            const expected = [
                                "SYNTHETIC_FLOW_VALUE_B:" + "B".repeat(6000) + ":END_B",
                                "SYNTHETIC_FLOW_VALUE_A:" + "A".repeat(6000) + ":END_A",
                                "SYNTHETIC_FLOW_VALUE_B:" + "B".repeat(6000) + ":END_B"
                            ];
                            const url = await api.Storage.getLibraryAssetURL("flows", {});
                            await using db = await api.Library.read(url);
                            const results = [];
                            for (let i = 0; i < ids.length; i++) {
                                const [value] = await Selector.where(Selector.key().eq(ids[i])).select(db.tables.values).result();
                                results.push({ length: value == null ? 0 : String(value).length, ok: value === expected[i] });
                            }
                            return results;
                            """ }, $"flow-{current}");
                        break;
                    }
                    case 5:
                    {
                        var tool = messages.Last(message => message.GetString("role") == "tool");
                        var results = JsonNode.Parse(tool.GetString("content"))!.AsArray();
                        Assert.HasCount(3, results);
                        Assert.IsTrue(results.All(item => item!.GetBoolean("ok")));
                        Assert.AreEqual(observed.Count, results.Count);
                        Reply(port, request, new() { ["content"] = "Consumed values read." });
                        break;
                    }
                    case 6:
                    case 8:
                    {
                        var ids = JsonValues.Serialize(new JsonArray(observed.Select(item => (JsonNode?)JsonValue.Create(item.Id)).ToArray()));
                        ReplyTool(port, request, CodeMode.Name, new() { ["code"] = $$"""
                            const ids = {{ids}};
                            const expected = [
                                "SYNTHETIC_FLOW_VALUE_B:" + "B".repeat(6000) + ":END_B",
                                "SYNTHETIC_FLOW_VALUE_A:" + "A".repeat(6000) + ":END_A",
                                "SYNTHETIC_FLOW_VALUE_B:" + "B".repeat(6000) + ":END_B"
                            ];
                            const url = await api.Storage.getLibraryAssetURL("flows", {});
                            await using db = await api.Library.read(url);
                            const results = [];
                            for (let i = 0; i < ids.length; i++) {
                                const [value] = await Selector.where(Selector.key().eq(ids[i])).select(db.tables.values).result();
                                results.push({ length: value == null ? 0 : String(value).length, ok: value === expected[i] });
                            }
                            return results;
                            """ }, $"flow-{current}");
                        break;
                    }
                    case 7:
                    {
                        var tool = messages.Last(message => message.GetString("role") == "tool");
                        var results = JsonNode.Parse(tool.GetString("content"))!.AsArray();
                        Assert.HasCount(3, results);
                        Assert.IsTrue(results.All(item => item!.GetBoolean("ok")));
                        Assert.AreEqual(observed.Count, results.Count);
                        Reply(port, request, new() { ["content"] = "Reopened values read." });
                        break;
                    }
                    case 9:
                    {
                        var tool = messages.Last(message => message.GetString("role") == "tool");
                        var content = tool.GetString("content");
                        Assert.IsFalse(content.Contains(markerA, StringComparison.Ordinal));
                        Assert.IsFalse(content.Contains(markerB, StringComparison.Ordinal));
                        Reply(port, request, new() { ["content"] = "Revoked values unavailable." });
                        break;
                    }
                    default:
                        throw new InvalidOperationException("Unexpected model request phase " + current);
                }
            });
            PluginRuntime Runtime() => new(root.FullName, port, _ => { },
                (_, _, _, _, _) => throw new InvalidOperationException());
            await using var runtime = Runtime();
            runtime.Load();
            var publisher = runtime.Install(PackSkill(root.FullName, "publisher", signer,
                "ping(input: {value: string}): Promise<void>; readonly tick: HookField<string>", "ping", """
                {"name":"Publisher","id":"publisher","packageName":"test.publisher","apiVersion":2,"entry":"index.js",
                 "actions":{"handlers":{"send":"send"}},
                 "skills":[{"name":"Notices","description":"Publish values.","access":{"agents":["chat"],"plugins":["same-signer"]}}],
                 "assets":[{"id":"send","type":"dynamic","mimeType":"text/plain","accessibility":"public",
                    "handler":"minirp://hooks/test.publisher/send"}]}
                """, """
                const output = api => api.Hooks.source(parseURL("minirp://skills/test.publisher/Notices", "skill"));
                let number = 1;
                globalThis.handlers = {
                  async ping(event, api) { await output(api).tick.emit(event.arguments.value); },
                  async send(_, api) { await output(api).tick.emit(++number); return api.Text.encode("sent"); }
                };
                """), false);
            AgentSession Open(string database) => new AgentSession.Factory(port, runtime, null, () => "")
                .Open(AgentTemplate.BuiltIn("chat"), database,
                    () => new("fixture", "Fixture", "openai", ProviderEndpoint.Parse("https://fixture.invalid")!, "", "fixture"),
                    () => new() { ["preset"] = preset, ["agent"] = "chat" }, _ => { });

            using (var session = Open(path))
            {
                var response = await session.Run("System.", "Subscribe and check the notifications.", deadline.Token);
                Assert.AreEqual("Values read.", response.GetString("content"));
                var response2 = await session.Run("System.", "Read consumed values.", deadline.Token);
                Assert.AreEqual("Consumed values read.", response2.GetString("content"));
            }
            using (var previous = MemoryDb.ReadOnly(path))
            {
                Assert.IsFalse(SessionNotifications.HasPending(previous));
                Assert.HasCount(3, previous.Query("SELECT key FROM entries WHERE key GLOB ?",
                    AgentHookJournal.FlowDeliveryPrefix + "*"));
                var sessions = previous.Query("SELECT key FROM entries WHERE key GLOB ?", AgentHookJournal.Subscriptions + "*");
                Assert.HasCount(2, sessions);
            }
            using (var settings = MemoryDb.ReadOnly(Path.Combine(root.FullName, "plugins", "data",
                       publisher.StorageKey, "settings.sqlite")))
            {
                Assert.HasCount(2, settings.Query("SELECT seq FROM hook_events"));
                // Shared event values are reused from hook_events; only the
                // current StateFlow snapshot needs an immutable delivery row.
                Assert.HasCount(1, settings.Query("SELECT delivery FROM hook_values"));
            }
            using (var reopened = Open(path))
            {
                var response = await reopened.Run("System.", "Read after reopen.", deadline.Token);
                Assert.AreEqual("Reopened values read.", response.GetString("content"));

                var branchPath = Path.Combine(root.FullName, "branch.sqlite");
                reopened.Db.SnapshotSession(branchPath, branchHistory: true);
                using (var branch = Open(branchPath))
                {
                    Assert.IsFalse(branch.PendingSteers().Any());
                    var library = runtime.FlowValuesResource(branch);
                    using var db = library.Open();
                    db.Begin([AgentFlowLibrary.ValuesStore, AgentFlowLibrary.NotificationsStore], "readonly");
                    foreach (var item in observed)
                    {
                        Assert.IsNull(db.Get(AgentFlowLibrary.ValuesStore, item.Id));
                        Assert.IsNull(db.Get(AgentFlowLibrary.NotificationsStore, item.Id));
                    }
                    db.Commit();
                }
                var freshPath = Path.Combine(root.FullName, "fresh.sqlite");
                using (var fresh = Open(freshPath))
                {
                    var forged = "flow-" + WorkspaceIds.New() + "-" + WorkspaceIds.New();
                    var library = runtime.FlowValuesResource(fresh);
                    using var db = library.Open();
                    db.Begin([AgentFlowLibrary.ValuesStore, AgentFlowLibrary.NotificationsStore], "readonly");
                    foreach (var item in observed)
                    {
                        Assert.IsNull(db.Get(AgentFlowLibrary.ValuesStore, item.Id));
                        Assert.IsNull(db.Get(AgentFlowLibrary.NotificationsStore, item.Id));
                    }
                    Assert.IsNull(db.Get(AgentFlowLibrary.ValuesStore, forged));
                    Assert.IsNull(db.Get(AgentFlowLibrary.NotificationsStore, forged));
                    db.Commit();
                }
                runtime.SetScope("publisher", PluginScope.Include(WorkspaceIds.New()));
                var revoked = await reopened.Run("System.", "Read after revocation.", deadline.Token);
                Assert.AreEqual("Revoked values unavailable.", revoked.GetString("content"));
            }
        }
        finally { root.Delete(true); }
    }
}
