using System.Text.Json.Nodes;
using System.Threading.Channels;
using MiniRP.Desktop;
using static MiniRP.Core.Tests.ExtensionTestFixtures;

namespace MiniRP.Core.Tests;

[TestClass]
public sealed class SubagentRunHookTests
{
    [TestMethod]
    public async Task CodeModeRunHookReturnsMessagesBeforeTheWorkerFinishes()
    {
        var root = Directory.CreateTempSubdirectory("minirp-wait-messages-");
        try
        {
            using var scripts = new PluginScripts();
            await using var engine = new Engine(root.FullName);
            Configure(engine);
            engine.Dispatch(new() { ["op"] = "message", ["agent"] = "preset", ["text"] = "Delegate a check." });
            ReplyTool(engine, await NextModel(engine, scripts), "activateSkill", new() { ["name"] = "subagents" });
            ReplyTool(engine, await NextModel(engine, scripts), "subagentSpawn", new()
            {
                ["template"] = AgentTemplate.BaseUrl("plugin"), ["name"] = "Worker", ["message"] = "Check the fixture."
            });
            var running = await NextModels(engine, scripts, 2);
            bool IsParent(JsonObject request) => Offers(request, "subagentSpawn");
            static JsonObject ReadResult(JsonObject request) => JsonValues.ParseObject(JsonValues.ParseObject(request.GetString("body"))
                .GetArray("messages").Last(m => m.GetString("role") == "tool").GetString("content"));
            var parent = running.Single(IsParent);
            var child = running.Single(request => !IsParent(request));
            var worker = ReadResult(parent);
            var runId = JsonValues.Serialize(worker["run"]);
            var seen = new JsonArray();
            void Wait() => ReplyTool(engine, parent, CodeMode.Name, new() { ["code"] = $$"""
                const seen = new Set({{JsonValues.Serialize(seen)}});
                const {runUpdates} = await api.Skills.open('subagents');
                for await (const updates of api.Hooks.stateFlow(runUpdates)) {
                    const matching = updates.filter(update => update.run === {{runId}});
                    const message = matching.find(update => update.status === 'message' && !seen.has(update.messageId));
                    const result = message ?? matching.find(update => update.status !== 'running' && update.status !== 'message');
                    if (result) return result;
                }
                """ });
            void AssertReceipt(string status, string result)
            {
                var receipt = ReadResult(parent);
                Assert.AreEqual(worker.GetString("id"), receipt.GetString("id"));
                Assert.AreEqual(worker.GetString("run"), receipt.GetString("run"));
                Assert.AreEqual(status, receipt.GetString("status"));
                Assert.AreEqual(result, receipt.GetString("result"));
            }

            foreach (var text in new[] { "Fixture loaded.", "Check in progress." })
            {
                Wait();
                ReplyTool(engine, child, "sendMessage", new() { ["to"] = "PresetAgent", ["text"] = text });
                var continued = await NextModels(engine, scripts, 2);
                parent = continued.Single(IsParent);
                child = continued.Single(request => !IsParent(request));
                AssertReceipt("message", text);
                var id = ReadResult(parent).GetString("messageId");
                Assert.StartsWith("agent-", id);
                Assert.IsFalse(seen.Any(message => JsonValues.GetText(message) == id));
                seen.Add(id);
            }

            Wait();
            Reply(engine, child, "Fixture checked.");
            parent = await NextModel(engine, scripts);
            AssertReceipt("finished", "Fixture checked.");
            Reply(engine, parent, "The check finished.");
            await Until(engine, "completed", scripts);
        }
        finally { root.Delete(true); }
    }

    [TestMethod]
    public async Task ClosingACollectorLeavesTheWorkerRunningAndTheReportRemainsAuthorized()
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
            var url = SubagentRunSkill.Contract.Url("runUpdates");
            var presetDatabase = SessionFiles.PresetDatabase(SessionFiles.PresetDirectory(root.FullName, preset));
            using var parent = MemoryDb.ReadOnly(presetDatabase);
            using var unrelated = new MemoryDb(":memory:");
            Assert.ThrowsExactly<UnauthorizedAccessException>(() => coordinator.OpenRunUpdates(unrelated, preset));
            Assert.ThrowsExactly<UnauthorizedAccessException>(() => coordinator.OpenRunUpdates(parent, WorkspaceIds.New()));
            Assert.AreEqual("running", (await statuses.Reader.ReadAsync(token)).GetString("status"));
            var request = await requests.Reader.ReadAsync(token);
            using var cancelled = CancellationTokenSource.CreateLinkedTokenSource(token);
            JsonArray NextRequest() => new(new JsonObject { ["id"] = 1, ["reader"] = 1, ["mode"] = "next", ["url"] = url });
            using (var flow = new FlowSession(_ => coordinator.OpenRunUpdates(parent, preset)))
            {
                var waiting = flow.Drain(flow.Register(NextRequest()), cancelled.Token);
                Assert.IsFalse(waiting.IsCompleted);
                cancelled.Cancel();
                await Assert.ThrowsAsync<OperationCanceledException>(async () => await waiting);
            }
            using var observing = new FlowSession(_ => coordinator.OpenRunUpdates(parent, preset));
            var replies = observing.Register(NextRequest());
            var alsoWaiting = observing.Drain(replies, token);
            Assert.IsFalse(alsoWaiting.IsCompleted);
            var frame = new JsonObject { ["choices"] = new JsonArray(new JsonObject
                { ["delta"] = new JsonObject { ["content"] = "Fixture checked." } }) };
            port.Reply(new() { ["id"] = request.GetString("id"), ["done"] = true,
                ["data"] = "data: " + JsonValues.Serialize(frame) + "\n\n" });
            await alsoWaiting;
            var result = replies[0]!.GetArray("value").Single(update => update.GetString("run") == run);
            Assert.AreEqual("finished", result.GetString("status"));
            Assert.AreEqual("Fixture checked.", result.GetString("result"));
            Assert.AreEqual(id, result.GetString("id"));
            Assert.AreEqual(run, result.GetString("run"));
            var saved = coordinator.OpenRunUpdates(parent, preset);
            using var current = saved.Topic.Open("current", () => { }, saved.Authorize);
            Assert.IsTrue(current.Read(out var receipt));
            Assert.IsTrue(JsonNode.DeepEquals(result, receipt!.Value!.AsArray().Single(update => update.GetString("run") == run)));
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
            string RunId(JsonObject worker) => JsonValues.Serialize(worker["run"]);
            var code = $$"""
                const {runUpdates} = await api.Skills.open('subagents');
                async function report(run) {
                    for await (const updates of api.Hooks.stateFlow(runUpdates)) {
                        const terminal = updates.find(update => update.run === run && update.status !== 'running' && update.status !== 'message');
                        if (terminal) return terminal;
                    }
                }
                return await Promise.all([report({{RunId(worker1)}}), report({{RunId(worker2)}})]);
                """;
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
                "return (await (await api.Skills.open('subagents')).runUpdates.current()).find(update => update.run === " + RunId(worker1) + " && update.status === 'finished');" });
            parent = await NextModel(engine, scripts);
            var historical = JsonValues.ParseObject(SpawnResult(parent));
            Assert.AreEqual(results[0]!.ToJsonString(), historical.ToJsonString());
            Reply(engine, parent, "Both checks finished.");
            await Until(engine, "completed", scripts);
        }
        finally { root.Delete(true); }
    }
}
