using System.Text.Json.Nodes;
using MiniRP.Desktop;
using MiniRP.Core;

namespace MiniRP.Core.Tests;

[TestClass]
public sealed class AgentTests
{
    private static readonly Provider Model = new("fixture", "Fixture", "openai", ProviderEndpoint.Parse("http://fixture.invalid/v1")!, "test-key", "test-model");

    [TestMethod]
    public async Task BatchReadsReauthorizeAfterCompletionAndNeverEvictANewerRead()
    {
        var reads = new AgentSession.BatchReads();
        var first = new TaskCompletionSource<JsonNode?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var next = new TaskCompletionSource<JsonNode?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        Task<JsonNode?> Read(TaskCompletionSource<JsonNode?> source) =>
            reads.Read("Ripgrep/search/fixture", () => { calls++; return source.Task; }, false, default);
        var old = Enumerable.Range(0, 64).Select(_ => Read(first)).ToArray();
        Assert.AreEqual(1, calls);
        reads.Clear();
        var afterWrite = Read(next);
        first.SetResult(new JsonObject { ["value"] = "before" });
        var copies = await Task.WhenAll(old);
        copies[0]!["value"] = "local";
        Assert.AreEqual("before", copies[1].GetString("value"));
        var stillActive = Read(next);
        Assert.AreEqual(2, calls);
        next.SetResult(new JsonObject { ["value"] = "after" });
        Assert.AreEqual("after", (await afterWrite).GetString("value"));
        Assert.AreEqual("after", (await stillActive).GetString("value"));
        await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(() =>
            reads.Read("Ripgrep/search/fixture", () => throw new UnauthorizedAccessException(), false, default));
        Assert.AreEqual("after", (await Read(next)).GetString("value"));
        Assert.AreEqual(3, calls);
    }

    [TestMethod]
    public async Task RepeatedPresetReadsShareOneBatchUntilMutationAndResetOnNextRequest()
    {
        using var scripts = new PluginScripts();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var programs = new Queue<string>([
            """
            const search = async () => (await api.Skills.open('Fixture')).search({pattern:"needle"});
            const hits = await Promise.all(Array.from({length:96}, search));
            if (hits.some(hit => hit !== "before")) throw new Error("Missing initial results");
            return "initial-results-" + hits.length;
            """,
            """
            const search = async () => (await api.Skills.open('Fixture')).search({pattern:"needle"});
            const initial = await search();
            await (await api.Skills.open('Fixture')).writeFixture();
            return [initial, await search(), await search()];
            """,
            """
            for (let i = 0; i < 16; ++i) {
              const topic = "section-" + i;
              await (await api.Skills.open('Fixture')).readTopic({topic});
              await (await api.Skills.open('Fixture')).readTopic({topic});
            }
            return await (await api.Skills.open('Fixture')).readTopic({topic:"overflow"});
            """,
            """
            return [await (await api.Skills.open('Fixture')).search({pattern:"needle"}),
                    await (await api.Skills.open('Fixture')).readTopic({topic:"overflow"})];
            """
        ]);
        var searches = 0;
        var manuals = 0;
        var writes = 0;
        var skill = new AgentSkill("Fixture", "Exercise preset reads.",
            new(Tools.Define("search", "Search.", new() { ["pattern"] = Tools.String() }),
                Tools.Define("readTopic", "Read.", new() { ["topic"] = Tools.String() }),
                Tools.Define("writeFixture", "Write.")),
            (name, args, _) =>
            {
                if (name == "search") Interlocked.Increment(ref searches);
                if (name == "readTopic") Interlocked.Increment(ref manuals);
                if (name == "writeFixture") Interlocked.Increment(ref writes);
                var value = name == "readTopic" ? args.GetString("topic") : writes == 0 ? "before" : "after";
                return Task.FromResult<JsonNode?>(JsonValue.Create(value));
            }, Required: true)
        {
            Behavior = static name => name is "search" or "readTopic" ? new(CacheWithinBatch: true) : default
        };
        HostPort? port = null;
        port = new(request =>
        {
            if (ExtensionTestFixtures.Script(port!, scripts, request, timeout.Token)) return;
            if (request.GetString("kind") != "http_request") return;
            var delta = programs.TryDequeue(out var code)
                ? new JsonObject { ["tool_calls"] = new JsonArray(ExtensionTestFixtures.CodeCall(CodeMode.Name, new() { ["code"] = code })) }
                : new JsonObject { ["content"] = "Done." };
            var frame = new JsonObject { ["choices"] = new JsonArray(new JsonObject { ["delta"] = delta }) };
            port!.Reply(new() { ["id"] = request.GetString("id"), ["done"] = true,
                ["data"] = "data: " + JsonValues.Serialize(frame) + "\n\ndata: [DONE]\n\n" });
        });
        using var session = TestAgentSession.Open("preset", ":memory:", new ModelClient(port, () => Model), _ => { });
        await session.Run("Use the fixture.", "Read.", skill, timeout.Token);
        var results = session.History.Where(m => m.GetString("role") == "tool").Select(m => m.GetString("content")).ToArray();
        Assert.HasCount(4, results);
        StringAssert.Contains(results[0], "initial-results-96");
        StringAssert.Contains(results[1], "before");
        StringAssert.Contains(results[1], "after");
        StringAssert.Contains(results[2], "overflow");
        StringAssert.Contains(results[3], "overflow");
        Assert.AreEqual(4, searches);
        Assert.AreEqual(18, manuals);
        Assert.AreEqual(1, writes);
    }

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
            Assert.EndsWith("/chat/completions", SkillUrlValue.Read(request["url"], "web"));
            var calls = new JsonArray();
            if (round++ == 0)
            {
                calls.AddNode(Call(CodeMode.Name, new()
                {
                    ["code"] = """
                        const search = (await api.Skills.open('SearchWorkflow'));
                        await using research = await api.Library.transform(await api.Storage.getLibrary("research"));
                        await research.put("queries", Array.from({length:20}, (_,i) =>
                            ({ title: "Result " + i, url: parseURL("https://example.com/" + i, "web"), snippet: "世界" })), "世界");
                        await research.finish();
                        return await search.submitSearchResults({});
                        """
                }));
            }
            else if (round == 2)
            {
                calls.AddNode(Call(CodeMode.Name, new()
                {
                    ["code"] = """
                        await using research = await api.Library.read(await api.Storage.getLibrary("research"));
                        return {results: await research.get("queries", "世界")};
                        """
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
                calls.AddNode(Call("submitSearchResults", new()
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
        Assert.IsTrue(workspace.State.GetObject("search_cache").GetArray("世界").All(item => ResearchAssets.IsUrl(AssetUrlValue.Read(item))));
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
                var functions = toolNames.Select(name => $"(await api.Skills.open('Fixture')).{name}()");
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

        AgentSkill Skill(Action<string> invoked) => new("Fixture", "Exercise the room tool queue.",
            new(Tools.Define("chatSend", "Send a chat message."), Tools.Define("lookupFixture", "Read a fixture.")),
            (name, _, _) =>
            {
                invoked(name);
                return Task.FromResult<JsonNode?>(JsonValue.Create("ok"));
            }, Required: true) { Behavior = static name => name == "chatSend" ? EnsembleChatsSkill.MethodChatSend.Behavior : default };

        using var sender = TestAgentSession.Open("chat", ":memory:", FixtureModel("chatSend", "lookupFixture"), item =>
        {
            if (item.GetString("kind") == "tool_start" && item.GetString("name") == "chatSend") senderWaiting.TrySetResult();
        });
        using var independent = TestAgentSession.Open("chat", ":memory:", FixtureModel("lookupFixture"), _ => { });
        sender.Pacing = independent.Pacing = workspace.Pacing;
        var sending = sender.Run("Use the fixture tools.", "Send and then look up.", Skill(name => { senderTools.Enqueue(name); if (name == "lookupFixture") senderLookup.TrySetResult(); }), timeout.Token);
        await senderWaiting.Task.WaitAsync(timeout.Token);
        var reading = independent.Run("Use the fixture tools.", "Look up.", Skill(_ => separateLookup.TrySetResult()), timeout.Token);
        await separateLookup.Task.WaitAsync(timeout.Token);
        Assert.IsFalse(sending.IsCompleted);
        await senderLookup.Task.WaitAsync(timeout.Token);
        CollectionAssert.AreEqual(new[] { "lookupFixture" }, senderTools.ToArray());
        workspace.Pacing.Watch("garden");
        await Task.WhenAll(reading, sending);
        CollectionAssert.AreEqual(new[] { "lookupFixture", "chatSend" }, senderTools.ToArray());
    }

    [TestMethod]
    public async Task CancelUnresponsiveNetworkDoesNotBlockCommandDispatch()
    {
        await using var engine = new Engine(Path.Combine(Path.GetTempPath(), "minirp-cancel-" + Guid.NewGuid().ToString("N")));
        engine.Dispatch(new()
        {
            ["op"] = "configure",
            ["provider"] = new JsonObject { ["url"] = Model.Endpoint!.Url.ToJson(), ["model"] = Model.Model }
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
