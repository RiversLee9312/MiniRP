using System.Text.Json.Nodes;
using System.Threading.Channels;
using MiniRP.Desktop;
using static MiniRP.Core.Tests.ExtensionTestFixtures;

namespace MiniRP.Core.Tests;

[TestClass]
public sealed class SubagentWaitTests
{
    [TestMethod]
    public async Task CancellingAWaitDoesNotCancelTheWorkerAndReceiptsRemainAuthorized()
    {
        var root = Directory.CreateTempSubdirectory("minirp-wait-receipts-");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var token = timeout.Token;
        try
        {
            var workspace = new Workspace(root.FullName);
            var preset = workspace.InitialPreset().Id;
            workspace.UsePreset(preset);
            var requests = Channel.CreateUnbounded<JsonObject>();
            var statuses = Channel.CreateUnbounded<JsonObject>();
            var port = new HostPort(item =>
            {
                if (item.GetString("kind") == "http_request") requests.Writer.TryWrite(item);
            }, token);
            await using var runtime = new PluginRuntime(root.FullName, port, _ => { },
                (_, _, _, _, _) => Task.FromResult<JsonNode?>(null));
            runtime.Load();
            var model = new ModelClient(port, () => new("fixture", "Fixture", "openai", "http://fixture.invalid", "", "fixture"));
            var factory = new AgentSession.Factory(port, runtime, Path.Combine(root.FullName, "attachments"), () => "", () => workspace);
            var pages = new PageSource(port, new BrowserAgent(port, _ => throw new AssertFailedException("Unexpected browser job.")), () => new());
            var coordinator = new SubagentCoordinator(root.FullName, factory, runtime, _ => model.SelectedProvider,
                (_, _, _) => pages, () => { }, _ => { }, token);
            var context = new JsonObject { ["agent"] = "preset", ["preset"] = preset };
            void Trace(JsonObject item)
            {
                if (item.GetString("kind") == "plugin_agent_status") statuses.Writer.TryWrite(item);
            }
            Task<JsonNode?> Execute(JsonObject args, CancellationToken ct) => coordinator.Execute(context, args, Trace, ct);
            var created = await Execute(new() { ["action"] = "subagentSpawn", ["template"] = AgentTemplate.BaseUrl("plugin"),
                ["name"] = "Worker", ["message"] = "Check the fixture." }, token);
            var id = created.GetString("id");
            var run = created.GetString("run");
            Assert.AreEqual("running", (await statuses.Reader.ReadAsync(token)).GetString("status"));
            var request = await requests.Reader.ReadAsync(token);
            using var cancelled = CancellationTokenSource.CreateLinkedTokenSource(token);
            var waiting = Execute(new() { ["action"] = "subagentWait", ["id"] = id, ["run"] = run }, cancelled.Token);
            var alsoWaiting = Execute(new() { ["action"] = "subagentWait", ["id"] = id }, token);
            Assert.IsFalse(waiting.IsCompleted);
            Assert.IsFalse(alsoWaiting.IsCompleted);
            cancelled.Cancel();
            await Assert.ThrowsAsync<OperationCanceledException>(async () => await waiting);
            Assert.IsFalse(alsoWaiting.IsCompleted);
            await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(() => coordinator.Execute(
                new() { ["agent"] = "plugin", ["preset"] = preset },
                new() { ["action"] = "subagentWait", ["id"] = id, ["run"] = run }, Trace, token));
            await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(() => coordinator.Execute(
                new() { ["agent"] = "preset", ["preset"] = preset, ["session"] = id },
                new() { ["action"] = "subagentWait", ["id"] = id, ["run"] = run }, Trace, token));
            var frame = new JsonObject { ["choices"] = new JsonArray(new JsonObject
                { ["delta"] = new JsonObject { ["content"] = "Fixture checked." } }) };
            port.Reply(new() { ["id"] = request.GetString("id"), ["done"] = true,
                ["data"] = "data: " + JsonValues.Serialize(frame) + "\n\n" });
            var result = await alsoWaiting;
            Assert.AreEqual("finished", result.GetString("status"));
            Assert.AreEqual("Fixture checked.", result.GetString("result"));
            Assert.AreEqual(run, result.GetString("run"));
            var receipt = await Execute(new() { ["action"] = "subagentWait", ["id"] = id, ["run"] = run }, token);
            Assert.AreEqual(result!.ToJsonString(), receipt!.ToJsonString());
            await Assert.ThrowsExactlyAsync<ArgumentException>(() => Execute(new()
                { ["action"] = "subagentWait", ["id"] = id, ["run"] = WorkspaceIds.New() }, token));
            await coordinator.Drain();
        }
        finally { root.Delete(true); }
    }

    [TestMethod]
    public async Task CodeModeWaitDoesNotPollTheModelWhileChildrenAreRunning()
    {
        var root = Directory.CreateTempSubdirectory("minirp-wait-");
        try
        {
            using var scripts = new PluginScripts();
            await using var engine = new Engine(root.FullName);
            Configure(engine);
            engine.Dispatch(new() { ["op"] = "message", ["agent"] = "preset", ["text"] = "Delegate two checks." });
            ReplyTool(engine, await NextModel(engine, scripts), "activateSkill", new() { ["name"] = "subagents" });
            ReplyTool(engine, await NextModel(engine, scripts), "subagentSpawn", new()
            {
                ["template"] = AgentTemplate.BaseUrl("plugin"), ["name"] = "First", ["message"] = "First check."
            });
            var first = await NextModels(engine, scripts, 2);
            var parent = first.Single(r => Offers(r, "subagentSpawn"));
            var child1 = first.Single(r => r != parent);
            string SpawnResult(JsonObject request)
            {
                var messages = JsonValues.ParseObject(request.GetString("body")).GetArray("messages");
                return messages.Last(m => m.GetString("role") == "tool").GetString("content");
            }
            var worker1 = JsonValues.ParseObject(SpawnResult(parent));
            ReplyTool(engine, parent, "subagentSpawn", new()
            {
                ["template"] = AgentTemplate.BaseUrl("plugin"), ["name"] = "Second", ["message"] = "Second check."
            });
            var second = await NextModels(engine, scripts, 2);
            parent = second.Single(r => Offers(r, "subagentSpawn"));
            var child2 = second.Single(r => r != parent);
            var worker2 = JsonValues.ParseObject(SpawnResult(parent));
            Assert.IsTrue(worker1.GetString("run").Length > 0);
            Assert.IsTrue(worker2.GetString("run").Length > 0);
            // Spawn also returns display fields. Only pass the declared wait arguments.
            string Target(JsonObject worker) => new JsonObject
            {
                ["id"] = worker["id"]?.DeepClone(), ["run"] = worker["run"]?.DeepClone()
            }.ToJsonString();
            var code = "const workers = await api.Skills.open('subagents'); return await Promise.all([workers.subagentWait(" + Target(worker1) +
                "),workers.subagentWait(" + Target(worker2) + ")]);";
            ReplyTool(engine, parent, CodeMode.Name, new() { ["code"] = code });

            // Keep both child model responses outstanding past the old five-second pending threshold.
            using var hold = new CancellationTokenSource(TimeSpan.FromSeconds(6));
            try
            {
                while (true)
                {
                    foreach (var item in engine.Poll().OfType<JsonObject>())
                    {
                        Assert.AreNotEqual("http_request", item.GetString("kind"),
                            "The waiting parent must not ask the model to poll.");
                        Process(engine, item, scripts, hold.Token);
                    }
                    await Task.Delay(20, hold.Token);
                }
            }
            catch (OperationCanceledException) when (hold.IsCancellationRequested) { }
            Reply(engine, child2, "Second result.");
            Reply(engine, child1, "First result.");
            parent = await NextModel(engine, scripts);
            var results = JsonNode.Parse(SpawnResult(parent))!.AsArray();
            Assert.AreEqual(2, results.Count);
            Assert.AreEqual(worker1.GetString("id"), results[0].GetString("id"));
            Assert.AreEqual(worker1.GetString("run"), results[0].GetString("run"));
            Assert.AreEqual("finished", results[0].GetString("status"));
            Assert.AreEqual("First result.", results[0].GetString("result"));
            Assert.AreEqual(worker2.GetString("id"), results[1].GetString("id"));
            Assert.AreEqual("Second result.", results[1].GetString("result"));
            ReplyTool(engine, parent, CodeMode.Name, new() { ["code"] =
                "return await (await api.Skills.open('subagents')).subagentWait(" + Target(worker1) + ");" });
            parent = await NextModel(engine, scripts);
            var historical = JsonValues.ParseObject(SpawnResult(parent));
            Assert.AreEqual(results[0]!.ToJsonString(), historical.ToJsonString());
            Reply(engine, parent, "Both checks finished.");
            await Until(engine, "completed", scripts);
        }
        finally { root.Delete(true); }
    }
}
