using System.Text.Json.Nodes;
using MiniRP.Desktop;
using MiniRP.Core;

namespace MiniRP.Core.Tests;

[TestClass]
public sealed class AgentTests
{
    private static readonly Provider Model = new("fixture", "Fixture", "openai", "http://fixture.invalid/v1", "test-key", "test-model");

    [TestMethod]
    public async Task SearchCanSubmitManyVirtualResultsWithoutRealSearchAndRecallThem()
    {
        var root = Path.Combine(Path.GetTempPath(), "minirp-test-" + Guid.NewGuid().ToString("N"));
        var workspace = new Workspace(root);
        workspace.Select(workspace.InitialPreset().Id, null);
        var round = 0;
        HostPort? port = null;
        using var scripts = new PluginScripts();
        port = new(request =>
        {
            if (request.GetString("kind") == "cancel_io")
            {
                return;
            }
            if (request.GetString("kind") == "plugin_isolate_close")
            {
                scripts.Close(request.GetString("isolate"));
                return;
            }
            if (request.GetString("kind") == "plugin_script")
            {
                port!.Reply(new() { ["id"] = request.GetString("id"),
                    ["result"] = scripts.Step(request, CancellationToken.None, port.TakeBinary, port.WriteBinary) });
                return;
            }
            Assert.AreEqual("http_request", request.GetString("kind"));
            Assert.EndsWith("/chat/completions", request.GetString("url"));
            var calls = new JsonArray();
            if (round++ == 0)
            {
                calls.AddNode(Call(CodeMode.Name, new()
                {
                    ["code"] = """
                        const search = skills["search-workflow"];
                        for (let i = 0; i < 20; i++) {
                            await search.add_result({ title: "Result " + i, url: "https://example.com/" + i, snippet: "世界" });
                        }
                        return await search.submit_search_results({});
                        """
                }));
            }
            else if (round == 2)
            {
                calls.AddNode(Call("virtual_search", new()
                {
                    ["query"] = "世界"
                }));
            }
            else if (round == 3)
            {
                var messages = JsonValues.ParseObject(request.GetString("body")).GetArray("messages");
                var recalled = JsonValues.ParseObject(messages.Last()!.GetString("content")).GetArray("results");
                var refs = new JsonArray();
                foreach (var item in recalled)
                {
                    refs.AddNode(item.GetString("ref"));
                }
                calls.AddNode(Call("submit_search_results", new()
                {
                    ["refs"] = refs
                }));
            }
            else
            {
                Assert.Fail("The model made an unexpected search request.");
            }
            var delta = ExtensionTestFixtures.CodeCalls(new() { ["tool_calls"] = calls }, JsonValues.ParseObject(request.GetString("body")));
            var data = new JsonObject { ["choices"] = new JsonArray(new JsonObject { ["delta"] = delta }) };
            var stream = "data: " + JsonValues.Serialize(data) + "\n\ndata: [DONE]\n\n";
            // Verify the SSE parser carries lines across arbitrary network chunk boundaries.
            port!.Reply(new()
            {
                ["id"] = request.GetString("id"),
                ["data"] = stream[..17]
            });
            port.Reply(new()
            {
                ["id"] = request.GetString("id"),
                ["data"] = stream[17..],
                ["done"] = true
            });
        });
        var model = new ModelClient(port, () => Model);
        await using var plugins = new PluginRuntime(root, port, _ => { }, (_, _, _, _, _) => throw new NotSupportedException());
        plugins.Load();
        var factory = new AgentSession.Factory(port, plugins, Path.Combine(root, "attachments"), () => "", () => workspace);
        using var session = factory.Open(AgentTemplate.BuiltIn("search"), Path.Combine(root, "search.sqlite"), () => Model, () => new()
        {
            ["agent"] = "search", ["preset"] = workspace.PresetId, ["chat"] = workspace.ChatId, ["room"] = workspace.ChatId
        }, _ => { });
        var fetch = new BrowserAgent(port, job => TestAgentSession.Open("fetch",
            Path.Combine(root, "fetch", job + ".sqlite"), model, _ => { }));
        var search = new SearchAgent(workspace, session, new PageSource(port, fetch, () => new()));
        var result = await search.Run("search", "世界", CancellationToken.None);
        Assert.AreEqual(20, result.GetArray("results").Count);
        Assert.AreEqual(20, workspace.State.GetObject("search_cache").GetArray("世界").Count);
        Assert.IsTrue(workspace.State.GetObject("search_cache").GetArray("世界").All(item => ResearchAssets.IsUrl(JsonValues.GetText(item))));
        Assert.AreEqual(1, round);
        var recalledResult = await search.Run("search", "世界", CancellationToken.None);
        Assert.AreEqual(20, recalledResult.GetArray("results").Count);
        Assert.AreEqual(3, round);
        Assert.IsTrue(session.History.Any(message => message.GetString("role") == "tool"));
    }

    [TestMethod]
    public async Task AQueuedChatPostLetsIndependentToolsInBothSessionsProceed()
    {
        var root = Path.Combine(Path.GetTempPath(), "minirp-pacing-" + Guid.NewGuid().ToString("N"));
        var workspace = new Workspace(root, seedDefaultPreset: false);
        workspace.Pacing.Activate();
        workspace.Pacing.Watch("atrium");
        workspace.Pacing.Reveal("atrium", new string('x', 600));
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var senderWaiting = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var senderTools = new System.Collections.Concurrent.ConcurrentQueue<string>();
        var senderLookup = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var separateLookup = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var scripts = new PluginScripts();

        ModelClient FixtureModel(params string[] toolNames)
        {
            var turn = 0;
            HostPort? port = null;
            port = new(request =>
            {
                if (ExtensionTestFixtures.Script(port!, scripts, request, timeout.Token)) return;
                if (request.GetString("kind") != "http_request") return;
                var first = Interlocked.Increment(ref turn) == 1;
                var functions = toolNames.Select(name => $"skills.fixture.{name}()");
                var program = $"return await Promise.all([{string.Join(", ", functions)}]);";
                var delta = first
                    ? new JsonObject { ["tool_calls"] = new JsonArray(ExtensionTestFixtures.CodeCall(CodeMode.Name, new() { ["code"] = program })) }
                    : new JsonObject { ["content"] = "Done." };
                var chunk = new JsonObject { ["choices"] = new JsonArray(new JsonObject { ["delta"] = delta }) };
                port!.Reply(new() { ["id"] = request.GetString("id"), ["done"] = true,
                    ["data"] = "data: " + JsonValues.Serialize(chunk) + "\n\ndata: [DONE]\n\n" });
            });
            return new ModelClient(port, () => Model);
        }

        AgentSkill Skill(Action<string> invoked) => new("fixture", "Exercise the room tool queue.",
            new(Tools.Define("chat_send", "Send a chat message."), Tools.Define("lookup_fixture", "Read a fixture.")),
            (name, _, _) =>
            {
                invoked(name);
                return Task.FromResult<JsonNode?>(JsonValue.Create("ok"));
            }, Required: true);

        using var sender = TestAgentSession.Open("chat", ":memory:", FixtureModel("chat_send", "lookup_fixture"), item =>
        {
            if (item.GetString("kind") == "tool_start" && item.GetString("name") == "chat_send") senderWaiting.TrySetResult();
        });
        using var independent = TestAgentSession.Open("chat", ":memory:", FixtureModel("lookup_fixture"), _ => { });
        sender.Pacing = independent.Pacing = workspace.Pacing;
        var sending = sender.Run("Use the fixture tools.", "Send and then look up.", Skill(name => { senderTools.Enqueue(name); if (name == "lookup_fixture") senderLookup.TrySetResult(); }), timeout.Token);
        await senderWaiting.Task.WaitAsync(timeout.Token);
        var reading = independent.Run("Use the fixture tools.", "Look up.", Skill(_ => separateLookup.TrySetResult()), timeout.Token);
        await separateLookup.Task.WaitAsync(timeout.Token);
        Assert.IsFalse(sending.IsCompleted);
        await senderLookup.Task.WaitAsync(timeout.Token);
        CollectionAssert.AreEqual(new[] { "lookup_fixture" }, senderTools.ToArray());
        workspace.Pacing.Watch("garden");
        await Task.WhenAll(reading, sending);
        CollectionAssert.AreEqual(new[] { "lookup_fixture", "chat_send" }, senderTools.ToArray());
    }

    [TestMethod]
    public async Task CancelUnresponsiveNetworkDoesNotBlockCommandDispatch()
    {
        await using var engine = new Engine(Path.Combine(Path.GetTempPath(), "minirp-cancel-" + Guid.NewGuid().ToString("N")));
        engine.Dispatch(new()
        {
            ["op"] = "configure",
            ["provider"] = new JsonObject { ["url"] = Model.Url, ["model"] = Model.Model }
        });
        engine.Dispatch(new()
        {
            ["op"] = "select_chat",
            ["preset"] = engine.Workspace.PresetId
        });
        engine.Dispatch(new()
        {
            ["op"] = "message",
            ["text"] = "test"
        });
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        bool requested = false;
        while (!requested)
        {
            requested = engine.Poll().Any(item => item.GetString("kind") == "http_request");
            await Task.Delay(10, timeout.Token);
        }
        engine.Dispatch(new()
        {
            ["op"] = "cancel"
        });
        bool cancelled = false;
        while (!cancelled)
        {
            cancelled = engine.Poll().Any(item => item.GetString("kind") == "cancelled");
            await Task.Delay(10, timeout.Token);
        }
        Assert.IsTrue(cancelled);
    }

    private static JsonObject Call(string name, JsonObject args) => new()
    {
        ["id"] = JsonValues.NewId(),
        ["function"] = new JsonObject { ["name"] = name, ["arguments"] = JsonValues.Serialize(args) }
    };
}
