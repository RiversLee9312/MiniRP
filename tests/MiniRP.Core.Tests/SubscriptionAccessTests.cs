using System.Text.Json.Nodes;
using System.Threading.Channels;
using MiniRP.Desktop;
using static MiniRP.Core.Tests.ExtensionTestFixtures;

namespace MiniRP.Core.Tests;

[TestClass]
public sealed class SubscriptionAccessTests
{
    [TestMethod]
    [DataRow("observer", false, false)]
    [DataRow("observer", true, false)]
    [DataRow("source", true, false)]
    [DataRow("source", true, true)]
    public async Task RestoringAccessDoesNotReleasePreviouslyRevokedQueuedSubscriptionData(string revoke, bool crossPackage, bool disable)
    {
        var directory = Directory.CreateTempSubdirectory();
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            using var signer = Certificate();
            using var scripts = new PluginScripts();
            var allowed = WorkspaceIds.New();
            var revoked = WorkspaceIds.New();
            var deliveries = Channel.CreateUnbounded<string>();
            HostPort? port = null;
            port = new(item => Script(port!, scripts, item, deadline.Token));
            await using var runtime = new PluginRuntime(directory.FullName, port, item =>
            {
                if (item.GetString("kind") == "plugin_error")
                    deliveries.Writer.TryComplete(new InvalidOperationException(item.GetString("message")));
            }, async (_, environment, _, _, token) =>
            {
                deliveries.Writer.TryWrite(environment.GetString("chat"));
                await release.Task.WaitAsync(token);
                return new JsonObject();
            });
            runtime.Load();
            var publisher = runtime.Install(PackService(directory.FullName, "source", signer,
                "ping(): Promise<void>; readonly myHook: HookField<{name: string}>", "ping", """
                {"id":"source","packageName":"test.source","groupId":"test.team","name":"Publisher","apiVersion":2,"entry":"index.js",
                 "actions":{"handlers":{"send":"send"}},
                 "skills":[{"name":"Notices","description":"Publish alerts.","access":{"visibility":"protected","plugins":["*"]}}],
                 "assets":[{"id":"send","type":"dynamic","mimeType":"text/plain","accessibility":"public",
                            "handler":"minirp://hooks/test.source/send"}]}
                """, """
                globalThis.handlers = {ping(){}, async send(_,api) {
                    await api.Hooks.source(parseURL("minirp://actions/test.source/fixture", "action")).myHook.emit({name:"alert"});
                    return api.Text.encode("sent");
                }};
                """), false);
            var archive = PackService(directory.FullName, "observer", signer,
                "observe(input: {name: string}): Promise<void>", "observe", """
                {"id":"observer","packageName":"test.observer","groupId":"test.team","name":"Observer","apiVersion":2,"entry":"index.js","permissions":["model"],
                 "actions":{"subscriptions":{"minirp://hooks/minirp.app/chat-loaded":{
                    "service":"minirp://actions/test.observer/fixture","method":"observe"},"minirp://hooks/test.source/my-hook":{
                    "service":"minirp://actions/test.observer/fixture","method":"observe"}}},
                 "skills":[{"name":"Listener","description":"Observe chat selection.","access":{"plugins":["same-signer"]}}]}
                """, """
                globalThis.handlers = {async observe(event, api) {
                    await api.Sessions.generate({text: event.arguments.name});
                }};
                """);
            runtime.Install(archive, inspect: false);
            async Task<string> Publish(string preset, bool fromPlugin)
            {
                var chat = WorkspaceIds.New();
                var env = new JsonObject { ["preset"] = preset, ["chat"] = chat };
                if (fromPlugin)
                {
                    var asset = runtime.OpenAgentAsset("minirp://assets/test.source/send", publisher.PackageName, publisher.Signer, env);
                    await using var stream = new AssetStream(asset, deadline.Token);
                    using var reader = new StreamReader(stream);
                    Assert.AreEqual("sent", await reader.ReadToEndAsync(deadline.Token));
                }
                else runtime.Publish("chat.loaded", new(), env);
                return chat;
            }
            var first = await Publish(allowed, crossPackage && !disable);
            Assert.AreEqual(first, await deliveries.Reader.ReadAsync(deadline.Token));
            // A single isolate processes events serially. Hold its first invocation
            // until the revoked event, a sibling and a fresh event are queued.
            var stale = await Publish(revoked, crossPackage);
            // Put the allowed event near the end of the bounded queue. Revoking
            // one preset must leave its sibling intact even under backpressure.
            if (!crossPackage)
                for (var i = 0; i < 124; i++) await Publish(revoked, false);
            var sibling = await Publish(allowed, crossPackage && !disable);
            if (disable)
            {
                runtime.SetEnabled(revoke, false, new());
                runtime.SetEnabled(revoke, true, new());
            }
            else
            {
                runtime.SetScope(revoke, PluginScope.Include(allowed));
                runtime.SetScope(revoke, PluginScope.Global);
            }
            var fresh = await Publish(revoked, crossPackage);
            if (!crossPackage)
            {
                var overflow = WorkspaceIds.New();
                for (var i = 0; i < 32; i++) await Publish(overflow, false);
                runtime.SetScope(revoke, PluginScope.Parse(new JsonObject
                {
                    ["mode"] = "exclude", ["presets"] = new JsonArray(overflow)
                }));
            }
            release.SetResult();
            var second = await deliveries.Reader.ReadAsync(deadline.Token);
            Assert.AreNotEqual(stale, second, "An event survived revocation while queued.");
            Assert.AreEqual(sibling, second);
            Assert.AreEqual(fresh, await deliveries.Reader.ReadAsync(deadline.Token));
            var afterDrain = await Publish(allowed, false);
            Assert.AreEqual(afterDrain, await deliveries.Reader.ReadAsync(deadline.Token));
        }
        finally
        {
            release.TrySetResult();
            directory.Delete(true);
        }
    }

    [TestMethod]
    [DataRow("state")]
    [DataRow("next")]
    [DataRow("shared")]
    public async Task BufferedValuesRecheckIndividualReadGrantsAtDelivery(string mode)
    {
        var topic = new FlowTopic();
        var allowed = true;
        using var first = new FlowSession(_ => new(topic, _ =>
        {
            if (!allowed) throw new UnauthorizedAccessException("Read grant revoked.");
        }));
        using var second = new FlowSession(_ => new(topic, _ => { }));
        var requests = new JsonArray(new JsonObject
        {
            ["mode"] = mode, ["reader"] = 1, ["id"] = 7,
            ["source"] = new JsonObject { ["type"] = "hook", ["href"] = "minirp://hooks/test.fixture/source" }
        });
        var denied = await first.Register(requests);
        var retained = await second.Register(requests);
        topic.Emit("original", null);
        allowed = false;
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await Task.WhenAll(first.Drain(denied, deadline.Token), second.Drain(retained, deadline.Token));
        Assert.AreEqual("Read grant revoked.", denied.Single().GetString("error"));
        Assert.IsFalse(denied.Single()!.AsObject().ContainsKey("value"));
        Assert.AreEqual("original", retained.Single().GetString("value"));
    }
}
