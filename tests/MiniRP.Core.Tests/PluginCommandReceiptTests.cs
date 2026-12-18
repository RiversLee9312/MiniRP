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
                 "skills":[{"name":"Control","description":"Queue a follow-up.","access":{"agents":["preset"]}}]}
                """, """
                globalThis.handlers = { async advance({arguments:input}, api) {
                  if (input.request) {
                    const done = await api.Sessions.waitCommand({request:input.request});
                    return {blocked:false,request:done.request,status:done.status};
                  }
                  const queued = await api.Sessions.send({agent:"preset", text:"Follow-up fixture."});
                  const current = await api.Sessions.watchCommand({request:queued.request}).current();
                  let blocked = false;
                  try {
                    await api.Sessions.waitCommand({request:queued.request});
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
                new() { ["name"] = "minirp://skills/test.callback/Control" });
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
            engine.Dispatch(new() { ["op"] = "message", ["agent"] = "preset", ["text"] = "Read the saved command receipt." });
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
                (_, _, _, _, _) => Task.FromResult<JsonNode?>(null))
            {
                WorkspaceQueueBlocked = context => context.GetBoolean("blocked")
            };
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
            PluginRuntime.Invocation Caller(PluginPackage package, string preset, bool blocked = false) =>
                new(package, "handler", new(), new() { ["preset"] = preset, ["blocked"] = blocked });
            var caller = Caller(plugin, origin);
            var blocked = runtime.WatchCommand(Caller(plugin, origin, blocked: true), request);
            Assert.ThrowsExactly<InvalidOperationException>(() => blocked.Admit!("state"));
            blocked.Admit!("current");
            Assert.ThrowsExactly<UnauthorizedAccessException>(() => runtime.WatchCommand(Caller(other, origin), request));
            Assert.ThrowsExactly<UnauthorizedAccessException>(() => runtime.WatchCommand(Caller(plugin, target), request));

            using var cancelled = CancellationTokenSource.CreateLinkedTokenSource(timeout.Token);
            var abandoned = runtime.WaitCommand(caller, request, cancelled.Token);
            var waiting = runtime.WaitCommand(caller, request, timeout.Token);
            runtime.CompleteMutation((JsonObject)command.DeepClone(), "completed");
            Assert.IsFalse(waiting.IsCompleted);
            cancelled.Cancel();
            await Assert.ThrowsAsync<OperationCanceledException>(() => abandoned);
            var processed = 0;
            queue.Close();
            await queue.Run((item, operation) =>
            {
                runtime.BeginMutation(item, operation);
                runtime.RequireMutation(item);
                runtime.CompleteMutation(item, "failed");
                processed++;
                return Task.CompletedTask;
            });
            Assert.AreEqual(1, processed);
            var result = await waiting;
            Assert.AreEqual("failed", result.GetString("status"));
            Assert.HasCount(2, result!.AsObject());
            Assert.AreEqual("failed", (await runtime.WaitCommand(caller, request, timeout.Token)).GetString("status"));
            Assert.IsFalse(runtime.CancelCommand(caller, request, timeout.Token).GetBoolean("requested"));

            var secondQueue = new WorkspaceCommandQueue(timeout.Token);
            var second = Command();
            runtime.QueueMutation(plugin, origin, second, secondQueue);
            var secondRequest = second.GetString("request");
            var revoked = runtime.WaitCommand(caller, secondRequest, timeout.Token);
            runtime.SetScope(plugin.Id, PluginScope.Include(origin));
            runtime.SetScope(plugin.Id, PluginScope.Global);
            await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(() => revoked);
            Assert.ThrowsExactly<UnauthorizedAccessException>(() => runtime.WatchCommand(caller, secondRequest));
            secondQueue.Close();
            await secondQueue.Run((item, _) =>
            {
                Assert.ThrowsExactly<UnauthorizedAccessException>(() => runtime.RequireMutation(item));
                runtime.CompleteMutation(item, "failed");
                return Task.CompletedTask;
            });
            runtime.SetEnabled(plugin.Id, false, new());
            Assert.ThrowsExactly<InvalidOperationException>(() => runtime.WatchCommand(caller, request));
        }
        finally { root.Delete(true); }
    }

    [TestMethod]
    public async Task SeededCancellationAndReopenKeepTheAuthoritativeCommandReceipt()
    {
        var root = Directory.CreateTempSubdirectory("minirp-command-fuzz-");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        try
        {
            using var signer = Certificate();
            var archive = Pack(root.FullName, "operations", signer, """
                {"id":"operations","packageName":"test.operations","name":"Operations","apiVersion":2,"entry":"index.js",
                "permissions":["harness.write"],"actions":{"handlers":{}}}
                """, "globalThis.handlers = {};");
            PluginRuntime Open() => new(root.FullName, new HostPort(_ => { }), _ => { },
                (_, _, _, _, _) => Task.FromResult<JsonNode?>(null));
            var preset = WorkspaceIds.New();
            string fingerprint;
            PluginRuntime.Invocation Caller(PluginPackage package) => new(package, "", new(), new() { ["preset"] = preset });
            var outcomes = new Dictionary<string, string>();
            var random = new Random(1729);
            await using (var runtime = Open())
            {
                runtime.Load();
                var package = runtime.Install(archive, inspect: false);
                fingerprint = package.Signer;
                var caller = Caller(package);
                for (var sample = 0; sample < 30; sample++)
                {
                    var stage = random.Next(3);
                    var request = WorkspaceIds.New();
                    var queue = new WorkspaceCommandQueue(timeout.Token);
                    var command = new JsonObject { ["_plugin"] = package.Id, ["preset"] = preset, ["request"] = request };
                    runtime.QueueMutation(package, preset, command, queue);
                    var waiting = runtime.WaitCommand(caller, request, timeout.Token);
                    if (stage == 0) Assert.IsTrue(runtime.CancelCommand(caller, request, timeout.Token).GetBoolean("requested"));
                    queue.Close();
                    await queue.Run((item, operation) =>
                    {
                        if (stage == 0)
                        {
                            Assert.ThrowsExactly<OperationCanceledException>(() => runtime.BeginMutation(item, operation));
                            runtime.CompleteMutation(item, "cancelled");
                        }
                        else
                        {
                            runtime.BeginMutation(item, operation);
                            runtime.RequireMutation(item);
                            if (stage == 1)
                            {
                                Assert.IsTrue(runtime.CancelCommand(caller, request, timeout.Token).GetBoolean("requested"));
                                Assert.IsTrue(operation.Token.IsCancellationRequested);
                                Assert.IsFalse(runtime.CancelCommand(caller, request, timeout.Token).GetBoolean("requested"));
                            }
                            runtime.CompleteMutation(item, stage == 1 ? "cancelled" : "completed");
                            runtime.CompleteMutation(item, "failed");
                        }
                        return Task.CompletedTask;
                    });
                    var status = stage == 2 ? "completed" : "cancelled";
                    outcomes.Add(request, status);
                    Assert.AreEqual(status, (await waiting).GetString("status"), $"sample {sample}");
                }
                var interrupted = WorkspaceIds.New();
                runtime.QueueMutation(package, preset, new() { ["_plugin"] = package.Id, ["preset"] = preset, ["request"] = interrupted },
                    new WorkspaceCommandQueue(timeout.Token));
                outcomes.Add(interrupted, "interrupted");
            }
            await using var reopened = Open();
            reopened.Load();
            var installed = reopened.DevelopmentDeployment("operations", fingerprint);
            foreach (var (id, result) in outcomes)
            {
                Assert.AreEqual(result, (await reopened.WaitCommand(Caller(installed), id, timeout.Token)).GetString("status"));
                var binding = reopened.WatchCommand(Caller(installed), id);
                using var reader = binding.Topic.Open("state", () => { }, binding.Authorize);
                Assert.IsTrue(reader.Read(out var terminal));
                Assert.AreEqual(result, terminal!.Value.GetString("status"));
                Assert.IsTrue(reader.Completed);
            }
        }
        finally { root.Delete(true); }
    }
}
