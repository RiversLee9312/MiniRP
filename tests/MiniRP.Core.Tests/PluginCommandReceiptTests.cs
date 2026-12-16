using System.Text.Json.Nodes;
using MiniRP.Desktop;
using static MiniRP.Core.Tests.ExtensionTestFixtures;

namespace MiniRP.Core.Tests;

[TestClass]
public sealed class PluginCommandReceiptTests
{
    [TestMethod]
    public async Task PluginToolCallbackRejectsWaitingOnItsOwnWorkspaceQueue()
    {
        var root = Directory.CreateTempSubdirectory("minirp-command-callback-");
        try
        {
            using var signer = Certificate();
            var archive = PackService(root.FullName, "callback", signer,
                "advance(): Promise<{blocked:boolean,request:string}>", "advance", """
                {"id":"callback","packageName":"test.callback","name":"Callback","apiVersion":2,"entry":"index.js",
                 "permissions":["harness.write"],"actions":{"handlers":{"advance":"advance"}},
                 "skills":[{"name":"control","description":"Queue a follow-up.","access":{"agents":["preset"]}}]}
                """, """
                globalThis.handlers = { async advance(_, api) {
                  const queued = await api.Sessions.send({agent:"preset", text:"Follow-up fixture."});
                  try {
                    await api.Sessions.waitForCommand({request:queued.request});
                    return {blocked:false,request:queued.request};
                  } catch (error) {
                    return {blocked:String(error).includes("separate plugin invocation"),request:queued.request};
                  }
                } };
                """);
            await using var engine = new Engine(root.FullName);
            using var scripts = new PluginScripts();
            Configure(engine);
            engine.Dispatch(new() { ["op"] = "plugin_install", ["path"] = archive });
            await Until(engine, "plugin", scripts);
            engine.Dispatch(new() { ["op"] = "select_chat", ["preset"] = engine.Workspace.PresetId });
            await Until(engine, "loaded", scripts);
            engine.Dispatch(new() { ["op"] = "message", ["agent"] = "preset", ["text"] = "Use the fixture." });
            ReplyTool(engine, await NextModel(engine, scripts), "activateSkill",
                new() { ["name"] = "minirp://skills/test.callback/control" });
            ReplyTool(engine, await NextModel(engine, scripts), "advance", new());
            var after = await NextModel(engine, scripts);
            var messages = JsonValues.ParseObject(after.GetString("body")).GetArray("messages");
            var result = JsonValues.ParseObject(messages.Last(m => m.GetString("role") == "tool").GetString("content"));
            Assert.IsTrue(result.GetBoolean("blocked"), result.ToJsonString());
            Assert.IsTrue(WorkspaceIds.IsValid(result.GetString("request")));
            Reply(engine, after, "Tool finished.");
            // The queued command can now start once the original workspace command exits.
            var followup = await NextModel(engine, scripts);
            StringAssert.Contains(followup.GetString("body"), "Follow-up fixture.");
            Reply(engine, followup, "Follow-up finished.");
            await Until(engine, "completed", scripts);
        }
        finally { root.Delete(true); }
    }

    [TestMethod]
    public async Task ReceiptsFollowQueueOutcomesAndCannotCrossScopeOrInstallation()
    {
        var root = Directory.CreateTempSubdirectory("minirp-command-receipt-");
        try
        {
            using var signer = Certificate();
            string Package(string name) => Pack(root.FullName, name, signer, JsonValues.Serialize(new JsonObject
            {
                ["id"] = name, ["packageName"] = "test." + name, ["name"] = "Fixture", ["apiVersion"] = 2,
                ["entry"] = "index.js", ["permissions"] = new JsonArray("harness.write"),
                ["actions"] = new JsonObject { ["handlers"] = new JsonObject() }
            }), "globalThis.handlers = {};");
            await using var runtime = new PluginRuntime(root.FullName, new HostPort(_ => { }), _ => { },
                (_, _, _, _, _) => Task.FromResult<JsonNode?>(null));
            runtime.Load();
            var origin = WorkspaceIds.New();
            var target = WorkspaceIds.New();
            var plugin = runtime.Install(Package("receipt"), inspect: false);
            var other = runtime.Install(Package("other"), inspect: false);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            var queue = new WorkspaceCommandQueue(timeout.Token);
            JsonObject Command() => new() { ["_plugin"] = plugin.Id, ["preset"] = target, ["request"] = WorkspaceIds.New() };
            var command = Command();
            runtime.QueueMutation(plugin, origin, command, queue);
            var args = new JsonObject { ["request"] = command.GetString("request") };
            await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => runtime.WaitForCommand(plugin, origin, args, true, timeout.Token));
            await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(() => runtime.WaitForCommand(other, origin, args, false, timeout.Token));
            await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(() => runtime.WaitForCommand(plugin, target, args, false, timeout.Token));
            using var cancelled = CancellationTokenSource.CreateLinkedTokenSource(timeout.Token);
            var abandoned = runtime.WaitForCommand(plugin, origin, args, false, cancelled.Token);
            var waiting = runtime.WaitForCommand(plugin, origin, args, false, timeout.Token);
            runtime.CompleteMutation((JsonObject)command.DeepClone(), "completed");
            Assert.IsFalse(waiting.IsCompleted);
            cancelled.Cancel();
            await Assert.ThrowsAsync<OperationCanceledException>(() => abandoned);
            var processed = 0;
            queue.Close();
            await queue.Run((item, _) =>
            {
                runtime.RequireMutation(item);
                runtime.CompleteMutation(item, "failed");
                processed++;
                return Task.CompletedTask;
            });
            Assert.AreEqual(1, processed);
            var result = await waiting;
            Assert.AreEqual("failed", result.GetString("status"));
            Assert.AreEqual(2, result!.AsObject().Count);
            Assert.AreEqual("failed", (await runtime.WaitForCommand(plugin, origin, args, true, timeout.Token)).GetString("status"));

            var secondQueue = new WorkspaceCommandQueue(timeout.Token);
            var second = Command();
            runtime.QueueMutation(plugin, origin, second, secondQueue);
            var secondArgs = new JsonObject { ["request"] = second.GetString("request") };
            var revoked = runtime.WaitForCommand(plugin, origin, secondArgs, false, timeout.Token);
            runtime.SetScope(plugin.Id, PluginScope.Include(origin));
            runtime.SetScope(plugin.Id, PluginScope.Global);
            await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(() => revoked);
            await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(() =>
                runtime.WaitForCommand(plugin, origin, secondArgs, false, timeout.Token));
            secondQueue.Close();
            await secondQueue.Run((item, _) =>
            {
                Assert.ThrowsExactly<UnauthorizedAccessException>(() => runtime.RequireMutation(item));
                runtime.CompleteMutation(item, "failed");
                return Task.CompletedTask;
            });
            runtime.SetEnabled(plugin.Id, false, new());
            await Assert.ThrowsExactlyAsync<InvalidOperationException>(() =>
                runtime.WaitForCommand(plugin, origin, args, false, timeout.Token));
        }
        finally { root.Delete(true); }
    }
}
