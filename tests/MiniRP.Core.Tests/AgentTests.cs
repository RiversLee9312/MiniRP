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
    public async Task SearchCannotDirectlyWriteTheManagedCache()
    {
        var root = Path.Combine(Path.GetTempPath(), "minirp-test-" + Guid.NewGuid().ToString("N"));
        var workspace = new Workspace(root);
        workspace.Select(workspace.InitialPreset().Id, null);
        var requests = new List<JsonObject>();
        HostPort? port = null;
        port = new(request =>
        {
            if (request.GetString("kind") != "http_request") return;
            requests.Add(request);
            Assert.EndsWith("/v1/tools/search", SkillUrlValue.Read(request["url"], "web"));
            port!.Reply(new() { ["id"] = request.GetString("id"), ["done"] = true,
                ["data"] = """{"results":[{"url":"https://example.com/0","title":"Result 0","snippet":"世界 snippet"}]}""" });
        });
        var model = new ModelClient(port, () => Model);
        using var session = TestAgentSession.Open("chat", Path.Combine(root, "search.sqlite"), model, _ => { });
        var source = new PageSource(port, new LocalPageFetcher(port), () => new JsonObject
        {
            ["search_key"] = "fixture",
            ["search_url"] = WebUrl.Parse("http://research.fixture.invalid")!.ToJson()
        });
        var search = new SearchTurn("search", "世界", workspace, session);
        var result = await search.SearchAsync(source, "世界", 8, CancellationToken.None);
        var hit = result.GetArray("results").Single();
        Assert.AreEqual("https://example.com/0", WebUrl.Read(hit["url"])?.Href);
        Assert.AreEqual("世界 snippet", hit.GetString("snippet"));
        Assert.IsTrue(ResearchAssets.IsUrl(AssetUrlValue.Read(hit["assetUrl"])));
        var cache = SearchCache.ForRoom(workspace);
        var stored = cache.GetQuery("世界")!;
        Assert.HasCount(1, stored);
        Assert.AreEqual(AssetUrlValue.Read(hit["assetUrl"]), AssetUrlValue.Read(stored[0]!["assetUrl"]));
        Assert.IsFalse(workspace.State.ContainsKey("search_cache"));
        Assert.IsFalse(workspace.State.ContainsKey("pages"));
        Assert.IsFalse(workspace.State.ContainsKey(ResearchAssets.Index));
        Assert.AreEqual(1, requests.Count);
        Assert.IsFalse(session.History.Any(message => message.GetString("role") == "tool"));

        await using var plugins = new PluginRuntime(root, new HostPort(_ => { }), _ => { }, (_, _, _, _, _) => throw new NotSupportedException());
        var config = new JsonObject
        {
            ["preset"] = workspace.PresetId, ["room"] = workspace.ChatId, ["chat"] = workspace.ChatId, ["agent"] = "chat"
        };
        var assets = new AgentAssets(plugins, session.Db, Path.Combine(root, "attachments"), () => config, () => workspace, role: "chat");
        var url = await assets.LibraryResource(SearchCache.Library, default);
        Assert.IsFalse(url.DirectWrite);
        Assert.ThrowsExactly<UnauthorizedAccessException>(() => assets.PrepareWrite(SearchCache.Library));
        Assert.ThrowsExactly<UnauthorizedAccessException>(() => assets.PrepareWrite(SearchCache.LegacyLibrary));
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
