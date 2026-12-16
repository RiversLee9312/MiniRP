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
                "advance(input: {request?: string}): Promise<{blocked:boolean,request:string,status:string}>", "advance", """
                {"id":"callback","packageName":"test.callback","name":"Callback","apiVersion":2,"entry":"index.js",
                 "permissions":["harness.write"],"actions":{"handlers":{"advance":"advance"}},
                 "skills":[{"name":"control","description":"Queue a follow-up.","access":{"agents":["preset"]}}]}
                """, """
                globalThis.handlers = { async advance({arguments:input}, api) {
                  const {commandStatus} = api.Actions.stub("minirp://actions/minirp.app/sessions");
                  if (input.request) {
                    for await (const commands of api.Hooks.stateFlow(commandStatus)) {
                      const done = commands.find(item => item.request === input.request && item.status !== "queued");
                      if (done) return {blocked:false,request:done.request,status:done.status};
                    }
                  }
                  const queued = await api.Sessions.send({agent:"preset", text:"Follow-up fixture."});
                  const current = (await commandStatus.current()).find(item => item.request === queued.request);
                  let blocked = false;
                  try {
                    await commandStatus.next();
                  } catch (error) {
                    blocked = String(error).includes("separate plugin invocation");
                  }
                  return {blocked,request:queued.request,status:current.status};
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
            Assert.AreEqual("queued", result.GetString("status"));
            Reply(engine, after, "Tool finished.");
            // The queued command can now start once the original workspace command exits.
            var followup = await NextModel(engine, scripts);
            StringAssert.Contains(followup.GetString("body"), "Follow-up fixture.");
            Reply(engine, followup, "Follow-up finished.");
            await Until(engine, "completed", scripts);
            engine.Dispatch(new() { ["op"] = "message", ["agent"] = "preset", ["text"] = "Read the saved Hook status." });
            ReplyTool(engine, await NextModel(engine, scripts), "advance", new() { ["request"] = result.GetString("request") });
            var readBack = await NextModel(engine, scripts);
            var saved = JsonValues.ParseObject(JsonValues.ParseObject(readBack.GetString("body")).GetArray("messages")
                .Last(m => m.GetString("role") == "tool").GetString("content"));
            Assert.AreEqual(result.GetString("request"), saved.GetString("request"));
            Assert.AreEqual("completed", saved.GetString("status"));
            Reply(engine, readBack, "The command completed.");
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
            var request = command.GetString("request");
            var blocked = runtime.OpenCommandStatus(plugin, origin, () => true);
            Assert.ThrowsExactly<InvalidOperationException>(() => blocked.Admit!("state"));
            blocked.Admit!("current");
            foreach (var bound in new[] { runtime.OpenCommandStatus(other, origin, () => false), runtime.OpenCommandStatus(plugin, target, () => false) })
            {
                using var reader = bound.Topic.Open("current", () => { }, bound.Authorize);
                Assert.IsTrue(reader.Read(out var empty));
                Assert.IsEmpty(empty!.Value!.AsArray());
            }

            async Task<JsonObject> Read(string mode, CancellationToken token)
            {
                using var flow = new FlowSession(_ => runtime.OpenCommandStatus(plugin, origin, () => false));
                var replies = flow.Register(new(new JsonObject
                    { ["id"] = 1, ["reader"] = 1, ["mode"] = mode, ["url"] = SessionsSkill.Contract.Url("commandStatus") }));
                await flow.Drain(replies, token);
                return replies[0]!.AsObject();
            }

            using var cancelled = CancellationTokenSource.CreateLinkedTokenSource(timeout.Token);
            var abandoned = Read("next", cancelled.Token);
            var waiting = Read("next", timeout.Token);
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
            var result = (await waiting).GetArray("value").Single()!.AsObject();
            Assert.AreEqual("failed", result.GetString("status"));
            Assert.HasCount(2, result!.AsObject());
            Assert.AreEqual("failed", (await Read("current", timeout.Token)).GetArray("value").Single().GetString("status"));

            var secondQueue = new WorkspaceCommandQueue(timeout.Token);
            var second = Command();
            runtime.QueueMutation(plugin, origin, second, secondQueue);
            var secondRequest = second.GetString("request");
            var revoked = Read("next", timeout.Token);
            runtime.SetScope(plugin.Id, PluginScope.Include(origin));
            runtime.SetScope(plugin.Id, PluginScope.Global);
            Assert.IsTrue((await revoked).ContainsKey("error"));
            Assert.IsFalse((await Read("current", timeout.Token)).GetArray("value").Any(item => item.GetString("request") == secondRequest));
            secondQueue.Close();
            await secondQueue.Run((item, _) =>
            {
                Assert.ThrowsExactly<UnauthorizedAccessException>(() => runtime.RequireMutation(item));
                runtime.CompleteMutation(item, "failed");
                return Task.CompletedTask;
            });
            runtime.SetEnabled(plugin.Id, false, new());
            Assert.ThrowsExactly<InvalidOperationException>(() => runtime.OpenCommandStatus(plugin, origin, () => false));
        }
        finally { root.Delete(true); }
    }
}
