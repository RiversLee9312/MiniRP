using System.Text.Json.Nodes;
using MiniRP.Desktop;
using MiniRP.Protocol;
using static MiniRP.Core.Tests.ExtensionTestFixtures;

namespace MiniRP.Core.Tests;

[TestClass]
public sealed class AgentFlowSubscriptionTests
{
    [TestMethod]
    public void SeededInboxTransitionsKeepExactlyOneDeliveryAcrossReopen()
    {
        var root = Directory.CreateTempSubdirectory("minirp-inbox-transitions-");
        try
        {
            for (var seed = 0; seed < 16; seed++)
            {
                var random = new Random(seed);
                var path = Path.Combine(root.FullName, $"{seed}.sqlite");
                var subscription = WorkspaceIds.New();
                var key = AgentHookJournal.Subscriptions + subscription;
                const string terminal = "flow-terminated";
                var pending = new Dictionary<string, string>();
                var acknowledged = new HashSet<string>();
                var registered = true;
                using (var first = new MemoryDb(path)) first.WriteInternal((key, "{}"));
                for (var step = 0; step < 48; step++)
                {
                    // Different batches reopen the same session during delivery and after acknowledgement.
                    using var db = new MemoryDb(path);
                    for (var action = 0; action < 3; action++)
                    {
                        var id = random.Next(4) == 0 ? terminal : "flow-value-" + random.Next(8);
                        switch (random.Next(7))
                        {
                            case < 5:
                                var content = $"{step}/{action}";
                                SessionNotifications.Store(db, id, new()
                                {
                                    ["content"] = content, ["_flow_subscription"] = subscription, ["_flow_terminal"] = id == terminal
                                }, key);
                                if (registered && !acknowledged.Contains(id)) pending.TryAdd(id, content);
                                break;
                            case 5 when pending.Count > 0:
                                id = pending.Keys.ElementAt(random.Next(pending.Count));
                                SessionNotifications.Discard(db, id);
                                SessionNotifications.Discard(db, id);
                                pending.Remove(id);
                                acknowledged.Add(id);
                                if (id == terminal) registered = false;
                                break;
                            case 6 when step >= 12:
                                db.WriteInternal((key, null));
                                registered = false;
                                break;
                        }
                        var context = $"seed {seed}, step {step}, action {action}";
                        Assert.AreEqual(registered, db.Get(key) is not null, context);
                        Assert.AreEqual(pending.ContainsKey(terminal), SessionNotifications.CompletedFlows(db).Contains(subscription), context);
                        CollectionAssert.AreEquivalent(pending.Select(entry => (entry.Key, entry.Value)).ToArray(),
                            SessionNotifications.Pending(db).Select(entry => (entry.Id, entry.Input.GetString("content"))).ToArray(), context);
                    }
                }
            }
        }
        finally { root.Delete(recursive: true); }
    }

    [TestMethod]
    public async Task InboxOnlyAcceptsLiveFlowAndRechecksReopenedAndBranchedSessions()
    {
        const string skill = "minirp://skills/test.publisher/Notices";
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        using var signer = Certificate();
        using var scripts = new PluginScripts();
        var root = Directory.CreateTempSubdirectory("minirp-flow-inbox-");
        try
        {
            var preset = WorkspaceIds.New();
            var path = Path.Combine(root.FullName, "session.sqlite");
            var phase = 0;
            JsonArray? registered = null;
            HostPort? port = null;
            port = new(request =>
            {
                if (Script(port!, scripts, request, deadline.Token)) return;
                if (request.GetString("kind") == "cancel_io") return;
                Assert.AreEqual("http_request", request.GetString("kind"));
                var body = JsonValues.ParseObject(request.GetString("body"));
                var name = "exec";
                JsonObject arguments;
                switch (phase++)
                {
                    case 0:
                        name = "activateSkill";
                        arguments = new() { ["name"] = skill };
                        break;
                    case 1:
                        arguments = new() { ["code"] = """
                            const publisher = (await api.Skills.open(parseURL("minirp://skills/test.publisher/Notices", "skill")));
                            const inbox = await api.Skills.open("Communications");
                            const state = api.Hooks.stateFlow(publisher.tick);
                            const shared = api.Hooks.sharedFlow(publisher.tick);
                            let forged = 0;
                            try {
                                await inbox.subscribeFlow({flow: (async function* () { yield 5; })()});
                            } catch { forged++; }
                            try {
                                await __subscribeFlow("fake-proof", "minirp://hooks/test.publisher/tick", "state");
                            } catch { forged++; }
                            const get = WeakMap.prototype.get;
                            try {
                                WeakMap.prototype.get = () => "minirp://hooks/test.publisher/tick";
                                await inbox.subscribeFlow({flow: api.Hooks.stateFlow({})});
                            } catch { forged++; } finally { WeakMap.prototype.get = get; }
                            if (forged !== 3) throw new Error("Accepted a forged Flow");
                            await publisher.ping({value: 1});
                            const first = await inbox.subscribeFlow({flow: state});
                            const again = await inbox.subscribeFlow({flow: state});
                            const discarded = await inbox.subscribeFlow({flow: shared});
                            await inbox.unsubscribeFlow({id: discarded.id});
                            await inbox.unsubscribeFlow({id: discarded.id});
                            const second = await inbox.subscribeFlow({flow: shared});
                            if (first.id !== again.id || first.id === second.id || discarded.id === second.id)
                                throw new Error("Bad subscription identity");
                            return {state: first.id, shared: second.id};
                            """ };
                        break;
                    case 2:
                        var first = body.GetArray("messages").Last(item => item.GetString("role") == "tool").GetString("content");
                        StringAssert.Contains(first, "\"state\"", first);
                        arguments = new() { ["code"] = """
                            const restored = state;
                            let denied = false;
                            try { await api.Communications.subscribeFlow({flow: restored}); } catch { denied = true; }
                            if (!denied) throw new Error("Restored Flow authorized a subscription");
                            return (await api.Communications.inboxStatus()).subscriptions;
                            """ };
                        break;
                    case 3:
                        var tool = body.GetArray("messages").Last(item => item.GetString("role") == "tool");
                        registered = JsonNode.Parse(tool.GetString("content")) as JsonArray;
                        Assert.IsNotNull(registered, tool.GetString("content"));
                        Reply(port!, request, new() { ["content"] = "Ready." });
                        return;
                    default: throw new InvalidOperationException("Unexpected model request.");
                }
                var call = CodeCall(name, arguments, body, $"flow-{phase}");
                Reply(port!, request, new() { ["tool_calls"] = new JsonArray(call) });
            });
            PluginRuntime Runtime() => new(root.FullName, port, _ => { },
                (_, _, _, _, _) => throw new InvalidOperationException());
            await using var runtime = Runtime();
            runtime.Load();
            var publisher = runtime.Install(PackSkill(root.FullName, "publisher", signer,
                "ping(input: {value: number}): Promise<void>; readonly tick: HookField<number>", "ping", """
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
            AgentSession Open(PluginRuntime plugins, string database) => new AgentSession.Factory(port, plugins, null, () => "")
                .Open(AgentTemplate.BuiltIn("chat"), database,
                () => new("fixture", "Fixture", "openai", ProviderEndpoint.Parse("https://fixture.invalid")!, "", "fixture"),
                () => new() { ["preset"] = preset, ["agent"] = "chat" }, _ => { });
            async Task Emit()
            {
                var asset = runtime.OpenAgentAsset("minirp://assets/test.publisher/send", publisher.PackageName,
                    publisher.Signer, new() { ["preset"] = preset });
                await using var stream = new AssetStream(asset, deadline.Token);
                using var reader = new StreamReader(stream);
                Assert.AreEqual("sent", await reader.ReadToEndAsync(deadline.Token));
            }
            using (var session = Open(runtime, path))
            {
                var response = await session.Run("Observe the publisher.", "Subscribe to its Flow.", deadline.Token);
                Assert.AreEqual("Ready.", response.GetString("content"));
            }
            Assert.IsNotNull(registered);
            CollectionAssert.AreEqual(new[] { "state", "shared" }, registered.Select(item => item.GetString("mode")).ToArray());
            var ids = registered.Select(item => item.GetString("id")).ToArray();
            foreach (var id in ids) AssertCanonicalUuid(id);

            const string sourceUrl = "minirp://hooks/test.publisher/tick";
            var legacyKey = AgentHookJournal.Subscriptions + ids[0];
            var fakeKey = AgentHookJournal.Subscriptions + WorkspaceIds.New();
            using (var db = new MemoryDb(path))
            {
                var saved = JsonValues.ParseObject(db.Get(legacyKey)!);
                Assert.AreEqual(2, saved.GetInt32("version"));
                Assert.AreEqual("hook", saved.GetObject("url").GetString("type"));
                Assert.AreEqual(sourceUrl, saved.GetObject("url").GetString("href"));
                var forged = (JsonObject)saved.DeepClone();
                forged.GetObject("url")["type"] = "asset";
                saved["version"] = 1;
                saved["url"] = sourceUrl;
                db.WriteInternal((legacyKey, saved.ToJsonString()), (fakeKey, forged.ToJsonString()));
            }
            using var reopened = Open(runtime, path);
            CollectionAssert.AreEqual(ids, runtime.FlowSubscriptions(reopened, preset).Select(item => item.Id).ToArray());
            reopened.ReadAgentHooks();
            var migrated = JsonValues.ParseObject(reopened.Db.Get(legacyKey)!);
            Assert.AreEqual(2, migrated.GetInt32("version"));
            Assert.AreEqual(sourceUrl, migrated.GetObject("url").GetString("href"));
            reopened.ReadAgentHooks();
            Assert.AreEqual(migrated.ToJsonString(), reopened.Db.Get(legacyKey));
            Assert.IsFalse(reopened.PendingSteers().Any(), "Reopen duplicated a consumed StateFlow value.");
            await Emit();
            reopened.ReadAgentHooks();
            var pending = reopened.PendingSteers().ToArray();
            CollectionAssert.AreEquivalent(ids, pending.Select(item => item.Input.GetString("_flow_subscription")).ToArray());
            foreach (var item in pending)
            {
                var locator = JsonValues.ParseObject(item.Input.GetString("content").Split('\n', 2)[1]);
                Assert.AreEqual(item.Id, locator.GetString("id"));
                Assert.IsFalse(locator.ContainsKey("value"));
                StringAssert.Contains(item.Input.GetString("content"), "minirp://hooks/test.publisher/tick");
                Assert.IsFalse(item.Input.GetString("content").Split('\n', 2)[1].Contains("\"value\"", StringComparison.Ordinal));
            }
            var library = reopened.HookBus!.FlowValuesResource(reopened);
            using (var db = library.Open())
            {
                db.Begin([AgentFlowLibrary.ValuesStore, AgentFlowLibrary.NotificationsStore], "readonly");
                foreach (var item in pending)
                    Assert.AreEqual(2, db.Get(AgentFlowLibrary.ValuesStore, item.Id)?.GetValue<int>());
                var record = db.Get(AgentFlowLibrary.NotificationsStore, pending[0].Id) as JsonObject;
                Assert.IsNotNull(record);
                Assert.AreEqual(pending[0].Id, record.GetString("id"));
                Assert.AreEqual("state", record.GetString("mode"));
                Assert.AreEqual(2, record["value"]?.GetValue<int>());
                db.Commit();
            }

            var fork = Path.Combine(root.FullName, "branch.sqlite");
            reopened.Db.SnapshotSession(fork, branchHistory: true);
            using var branch = Open(runtime, fork);
            Assert.IsEmpty(runtime.FlowSubscriptions(branch, preset));
            Assert.IsFalse(branch.PendingSteers().Any());

            // Only the StateFlow can reread 3 after the publisher connection
            // changes. Both notifications already committed for 2 survive.
            await Emit();
            await using var restarted = Runtime();
            restarted.Load();
            using var restored = Open(restarted, path);
            restored.ReadAgentHooks();
            var afterRestart = restored.PendingSteers().ToArray();
            CollectionAssert.IsSubsetOf(pending.Select(item => item.Id).ToArray(), afterRestart.Select(item => item.Id).ToArray());
            var latest = afterRestart.Single(item => !pending.Any(earlier => item.Id == earlier.Id));
            Assert.AreEqual(ids[0], latest.Input.GetString("_flow_subscription"));
            var latestLocator = JsonValues.ParseObject(latest.Input.GetString("content").Split('\n', 2)[1]);
            Assert.AreEqual(latest.Id, latestLocator.GetString("id"));
            Assert.IsFalse(latestLocator.ContainsKey("value"));
            var flowLibrary = restarted.FlowValuesResource(restored);
            using (var db = flowLibrary.Open())
            {
                db.Begin([AgentFlowLibrary.ValuesStore], "readonly");
                Assert.AreEqual(3, db.Get(AgentFlowLibrary.ValuesStore, latest.Id)?.GetValue<int>());
                db.Commit();
            }

            restarted.SetScope("publisher", PluginScope.Include(WorkspaceIds.New()));
            restarted.SetScope("publisher", PluginScope.Global);
            Assert.IsTrue(restarted.FlowSubscriptions(restored, preset).All(item => item.Status == "revoked"));
            Assert.IsFalse(restored.PendingSteers().Any(), "Restoring the package scope released revoked pending values.");
            restored.ReadAgentHooks();
            Assert.IsEmpty(restarted.FlowSubscriptions(restored, preset));
        }
        finally { root.Delete(true); }
    }

    private static void Reply(HostPort port, JsonObject request, JsonObject delta)
    {
        var choice = new JsonObject { ["delta"] = delta };
        port.Reply(new() { ["id"] = request.GetString("id"), ["done"] = true,
            ["data"] = "data: " + JsonValues.Serialize(new JsonObject { ["choices"] = new JsonArray(choice) }) + "\n\n" });
    }
}
