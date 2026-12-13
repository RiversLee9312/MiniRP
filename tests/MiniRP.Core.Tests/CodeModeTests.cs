using System.Text.Json.Nodes;
using MiniRP.Desktop;

namespace MiniRP.Core.Tests;

[TestClass]
public sealed class CodeModeTests
{
    [TestMethod]
    public async Task CancellingExecSettlesItsForegroundChildBeforeTheNextModelRequest()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        using var scripts = new PluginScripts();
        AgentSession? session = null;
        HostPort? port = null;
        var requests = 0;
        var childStatus = "";
        port = new(item =>
        {
            if (ExtensionTestFixtures.Script(port!, scripts, item, timeout.Token) || item.GetString("kind") != "http_request") return;
            JsonObject delta;
            if (requests++ == 0)
            {
                delta = Tool("exec", new() { ["code"] = """
                    const outbox = await skills.communications.outbox_status({});
                    const id = outbox.find(call => call.name === "exec").id;
                    return await Promise.all([
                      skills.fixture.wait_forever({}),
                      skills.communications.cancel_call({id})
                    ]);
                    """ });
            }
            else
            {
                childStatus = session!.Db.Query("SELECT content FROM entries WHERE key GLOB ?", AgentRun.Calls + "*")
                    .Select(row => JsonValues.ParseObject(row["content"]))
                    .Single(row => row.GetString("name") == "wait_forever").GetString("status");
                delta = new() { ["content"] = "Cancellation checked." };
            }
            var response = new JsonObject { ["choices"] = new JsonArray(new JsonObject { ["delta"] = delta }) };
            port!.Reply(new() { ["id"] = item.GetString("id"), ["done"] = true,
                ["data"] = "data: " + JsonValues.Serialize(response) + "\n\n" });
        });
        var provider = new Provider("fixture", "Fixture", "openai", "http://fixture.invalid", "", "fixture");
        using (session = TestAgentSession.Open("chat", ":memory:", new ModelClient(port, () => provider), _ => { }, () =>
        [
            new AgentSkill("fixture", "Cancellation fixture.", new(Tools.Define("wait_forever", "Wait for cancellation.")),
                async (_, _, ct) => { await Task.Delay(Timeout.InfiniteTimeSpan, ct); return null; }, Required: true)
        ]))
        {
            var reply = await session.Run("Exercise cancellation.", "Cancel the program.", timeout.Token);
            Assert.AreEqual("Cancellation checked.", reply.GetString("content"));
            Assert.AreEqual(2, requests);
            Assert.AreEqual("cancelled", childStatus);
        }
    }

    [TestMethod]
    public async Task ModelCanRecoverFromUsingValueInsteadOfContentWithoutCreatingANote()
    {
        var root = ExtensionTestFixtures.NewRoot();
        await using var engine = new Engine(root);
        using var scripts = new PluginScripts();
        ExtensionTestFixtures.Configure(engine);
        engine.Dispatch(new() { ["op"] = "message", ["agent"] = "preset", ["text"] = "Save the fixture note." });
        var request = await ExtensionTestFixtures.NextModel(engine, scripts);
        ExtensionTestFixtures.ReplyTool(engine, request, CodeMode.Name, new()
        {
            ["code"] = """
                const memory = skills["library"];
                let invalid;
                try { await memory.db_write({key: "fixture-note", value: "x".repeat(623)}); }
                catch (error) { invalid = error.toolResult; }
                const before = await memory.db_list({prefix: "fixture-note"});
                const saved = await memory.db_write({key: "fixture-note", content: "Verified note", expected_revision: 0});
                return {invalid, before, saved};
                """
        });
        request = await ExtensionTestFixtures.NextModel(engine, scripts);
        var result = JsonValues.ParseObject(JsonValues.ParseObject(request.GetString("body")).GetArray("messages")
            .Last(item => item.GetString("role") == "tool").GetString("content"));
        Assert.AreEqual("invalid_arguments", result.GetObject("invalid").GetString("code"));
        Assert.AreEqual("content", result.GetObject("invalid").GetObject("diagnostic").GetObject("details").GetString("field"));
        Assert.IsEmpty(result.GetObject("before").GetArray("entries"));
        Assert.AreEqual(1, result.GetObject("saved").GetInt32("revision"));
        Assert.AreEqual(13, result.GetObject("saved").GetInt32("total_chars"));
        ExtensionTestFixtures.Reply(engine, request, "Saved.");
        await ExtensionTestFixtures.Until(engine, "completed", scripts);
    }

    [TestMethod]
    public async Task InspectCanReadAnActivatedSkillWithOnlyInstructions()
    {
        var skill = new AgentSkill("guide", "Fixture instructions.", new JsonArray(),
            (_, _, _) => throw new AssertFailedException("An instruction skill has no business tools."),
            Instructions: "Read this guide before completing the fixture.");
        var turn = new AgentSkill.Turn([skill], [CodeMode.Skill, skill.Name]);
        using var scripts = new PluginScripts();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        HostPort? port = null;
        port = new(item => Assert.IsTrue(ExtensionTestFixtures.Script(port!, scripts, item, timeout.Token)));
        var result = await CodeMode.Run(port, """return await inspect_skill("guide");""", turn.CodeSkills(),
            (_, _, _, _, _) => throw new AssertFailedException("Inspect is local to V8."), timeout.Token);
        Assert.IsFalse(result!.AsObject().ContainsKey("instructions"));
        Assert.IsFalse(result.AsObject().ContainsKey("methods"));
        Assert.IsFalse(turn.Prompt.Contains("Read this guide before completing the fixture.", StringComparison.Ordinal));
        var query = new JsonObject
        {
            ["url"] = result.GetString("documentation"), ["store"] = "documentation",
            ["operations"] = new JsonArray(new JsonObject { ["op"] = "get", ["key"] = "root" })
        };
        var guide = await turn.Invoke("transaction", query, timeout.Token, "library");
        Assert.AreEqual("Read this guide before completing the fixture.", guide.GetArray("results")[0].GetString("instructions"));
        query["mode"] = "readwrite";
        await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(() => turn.Invoke("transaction", query, timeout.Token, "library"));
    }

    [TestMethod]
    public async Task BuiltInCodeModeLibraryIsSearchableReadableAndReadOnly()
    {
        var root = ExtensionTestFixtures.NewRoot();
        await using var engine = new Engine(root);
        using var scripts = new PluginScripts();
        ExtensionTestFixtures.Configure(engine);
        engine.Dispatch(new() { ["op"] = "message", ["agent"] = "preset", ["text"] = "Read the Code Mode guide." });
        var request = await ExtensionTestFixtures.NextModel(engine, scripts);
        ExtensionTestFixtures.ReplyTool(engine, request, "activate_skill", new() { ["names"] = new JsonArray("library", "assets") });
        request = await ExtensionTestFixtures.NextModel(engine, scripts);
        ExtensionTestFixtures.ReplyTool(engine, request, CodeMode.Name, new()
        {
            ["code"] = """
                const found = await skills.library.query({
                  library: "minirp://assets/minirp.base/codemode-library", query: "execution"
                });
                const [entry] = found.items;
                const read = await skills.library.read_library_entry({asset_url: entry.asset_url});
                const guide = read.text ?? (await skills.assets.grep({url: entry.asset_url, pattern: "Combine calls", literal: true}));
                let writeDenied = false;
                try { await skills.library.write_library_entry({asset_url: entry.asset_url, body: "Do not write this."}); }
                catch (error) { writeDenied = Boolean(error.toolResult?.diagnostic); }
                return {entry, guide, writeDenied};
                """
        });
        request = await ExtensionTestFixtures.NextModel(engine, scripts);
        var history = JsonValues.ParseObject(request.GetString("body")).GetArray("messages");
        var result = JsonValues.ParseObject(history.Last(item => item.GetString("role") == "tool").GetString("content"));
        Assert.AreEqual(CodeMode.GuideUrl, result.GetObject("entry").GetString("asset_url"));
        Assert.AreEqual(CodeMode.LibraryUrl, result.GetObject("entry").GetString("library"));
        Assert.IsFalse(result.GetObject("entry").GetBoolean("writable", true));
        Assert.IsTrue(result.GetBoolean("writeDenied"));
        StringAssert.Contains(JsonValues.Serialize(result["guide"]), "Combine calls");
        ExtensionTestFixtures.Reply(engine, request, "Guide checked.");
        await ExtensionTestFixtures.Until(engine, "completed", scripts);
    }

    [TestMethod]
    public async Task PsychoScriptRetainsTheCorrectUncaughtDiagnosticAndHidesTheHost()
    {
        using var scripts = new PluginScripts();
        HostPort? port = null;
        port = new(item =>
        {
            if (item.GetString("action") == "load")
            {
                Assert.IsFalse(string.IsNullOrEmpty(item.GetString("web_crypto_provider")));
                Assert.DoesNotContain("guestMarker", item.GetString("source"));
                Assert.DoesNotContain("guestMarker", item.GetString("bootstrap"));
            }
            Assert.IsTrue(ExtensionTestFixtures.Script(port!, scripts, item));
        });
        var skills = JsonValues.ParseObject("""{"probe":{"methods":[{"name":"fail"}]}}""");
        var result = await CodeMode.Run(port, """
            const guestMarker: string = crypto.randomUUID();
            if (guestMarker.length !== 36 || typeof __minirp !== "undefined") throw new Error("Invalid guest environment");
            try { await skills.probe.fail({ step: 1 }); } catch (issue) {
                if (issue.toolResult.diagnostic.step !== 1) throw issue;
            }
            return await skills.probe.fail({ step: 2 });
            """, skills, (_, _, args, _, _) => Task.FromResult<JsonNode?>(new JsonObject
            {
                ["error"] = "Rejected by host", ["diagnostic"] = args.DeepClone()
            }), CancellationToken.None);
        Assert.AreEqual(2, result.GetObject("diagnostic").GetInt32("step"));

        var command = await CodeMode.Run(port, "return await skills.probe.fail({});", skills,
            (_, _, _, _, _) => Task.FromResult<JsonNode?>(new JsonObject
            {
                ["exit_code"] = 1,
                ["diagnostic"] = new JsonObject { ["tool"] = "ffprobe", ["code"] = "command_failed" }
            }), CancellationToken.None);
        Assert.AreEqual(1, command.GetInt32("exit_code"));
        Assert.AreEqual("command_failed", command.GetObject("diagnostic").GetString("code"));
    }

    [TestMethod]
    public async Task RunawayAndExpiredCodeIsolatesAreClosedAndTheNextProgramCanRun()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        using var scripts = new PluginScripts();
        var opened = new List<string>();
        var closed = new List<string>();
        HostPort? port = null;
        port = new(item =>
        {
            if (item.GetString("kind") == "plugin_script" && item.GetString("action") == "load")
                opened.Add(item.GetString("isolate"));
            if (item.GetString("kind") == "plugin_isolate_close") closed.Add(item.GetString("isolate"));
            Assert.IsTrue(ExtensionTestFixtures.Script(port!, scripts, item, timeout.Token));
        });
        Task<JsonNode?> Run(string source) => CodeMode.Run(port, source, new(), (_, _, _, _, _) =>
            throw new AssertFailedException("The program invoked an unexpected tool."), timeout.Token);
        var interrupted = await Assert.ThrowsExactlyAsync<HostPort.PlatformError>(() => Run("while (true) {}"));
        Assert.IsTrue(interrupted.TimedOut);
        var next = await Run("interface Item { value: number } const item: Item = { value: 42 }; return item.value;");
        Assert.IsNotNull(next);
        Assert.AreEqual(42, next.GetValue<int>());
        Assert.HasCount(2, opened.Distinct().ToArray());
        CollectionAssert.AreEqual(opened, closed);
    }

    [TestMethod]
    [DataRow("openai")]
    [DataRow("responses")]
    [DataRow("anthropic")]
    [DataRow("gemini")]
    [DataRow("ollama")]
    public void ProviderWireExposesActivationAndExecOnTheFirstRequest(string protocol)
    {
        var provider = new Provider("fixture", "Fixture", protocol, "http://fixture.invalid", "", "fixture");
        var client = new ModelClient(new HostPort(_ => { }), () => provider);
        var unused = new AgentSkill("optional", "Optional fixture.", new(Tools.Define("hidden_tool", "Optional fixture.")),
            (_, _, _) => throw new AssertFailedException("The fixture was executed."));
        var offered = new AgentSkill("fixture", "Required fixture.", new(Tools.Define("direct_tool", "Required fixture.")),
            (_, _, _) => throw new AssertFailedException("The fixture was executed."), Required: true);
        JsonObject Body(params string[] active) =>
            JsonValues.ParseObject(client.Request(provider, new(), new([unused, offered], active)).GetString("body"));
        string[] Names(JsonObject body)
        {
            var tools = body.GetArray("tools");
            if (protocol == "gemini") tools = tools.Single().GetArray("functionDeclarations");
            return tools.Select(tool => tool.GetString("name", tool.GetObject("function").GetString("name"))).ToArray();
        }
        var body = Body();
        CollectionAssert.AreEqual(new[] { "activate_skill", "exec" }, Names(body));
        Assert.IsFalse(JsonValues.Serialize(body).Contains("hidden_tool", StringComparison.Ordinal));
        CollectionAssert.AreEqual(new[] { "activate_skill", "exec" }, Names(Body("optional")));
    }

    [TestMethod]
    public async Task ExecRunsBeforeActivationAndNativeActivationDeliversInstructions()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        using var scripts = new PluginScripts();
        var calls = new System.Collections.Concurrent.ConcurrentQueue<string>();
        var events = new List<JsonObject>();
        var workloads = 0;
        var closed = 0;
        HostPort? port = null;
        port = new(item =>
        {
            var kind = item.GetString("kind");
            if (kind == "plugin_isolate_close")
            {
                scripts.Close(item.GetString("isolate"));
                closed++;
                return;
            }
            if (kind == "plugin_script")
            {
                port!.Reply(new() { ["id"] = item.GetString("id"), ["result"] = scripts.Step(item, timeout.Token) });
                return;
            }
            if (kind != "http_request") return;
            var body = JsonValues.ParseObject(item.GetString("body"));
            var names = body.GetArray("tools").Select(tool => tool.GetObject("function").GetString("name")).ToArray();
            var messages = body.GetArray("messages");
            var last = messages.LastOrDefault(message => message.GetString("role") == "tool").GetString("content");
            CollectionAssert.AreEqual(new[] { "activate_skill", "exec" }, names);
            StringAssert.Contains(messages[0].GetString("content"), CodeMode.PromptMarker);
            StringAssert.Contains(messages[0].GetString("content"), CodeMode.GuideUrl);
            JsonObject delta;
            switch (workloads++)
            {
                case 0:
                    Assert.IsFalse(ExtensionTestFixtures.OffersInBody(body, "same"));
                    delta = Tool("exec", new() { ["code"] = "return await inspect_skill();" });
                    break;
                case 1:
                    var active = ((JsonArray)JsonNode.Parse(last)!).Select(x => JsonValues.GetText(x)).ToArray();
                    CollectionAssert.Contains(active, CodeMode.Skill);
                    CollectionAssert.DoesNotContain(active, "alpha");
                    CollectionAssert.DoesNotContain(active, "beta");
                    delta = Tool("activate_skill", new() { ["names"] = new JsonArray("alpha", "beta") });
                    break;
                case 2:
                    var activated = JsonValues.ParseObject(last).GetArray("skills");
                    CollectionAssert.AreEqual(new[] { "alpha", "beta" }, activated.Select(skill => skill.GetString("name")).ToArray());
                    foreach (var skill in activated.OfType<JsonObject>())
                    {
                        Assert.IsFalse(skill.ContainsKey("methods") || skill.ContainsKey("instructions") || skill.ContainsKey("tools"));
                        Assert.StartsWith("minirp://assets/", skill.GetString("documentation"));
                    }
                    Assert.IsFalse(last.Contains("Return your qualified value.", StringComparison.Ordinal));
                    delta = Tool("same", new());
                    break;
                case 3:
                    Assert.IsEmpty(calls);
                    StringAssert.Contains(last, "tool_unavailable");
                    delta = Tool("exec", new() { ["code"] = """
                        const info = await inspect_skill("alpha");
                        const guide = await inspect_skill("codemode");
                        const ref = await skills.library.transaction({url:info.documentation,store:"methods",operations:[{op:"get",key:"same"}]});
                        const method = ref.results[0];
                        const a = skills.alpha.same({input: "a"});
                        const b = skills.beta.same({input: "b"});
                        const values = await Promise.all([a, b]);
                        return { values, guide: guide.tools[0].name, promises: a instanceof Promise && b instanceof Promise,
                          typed: !info.methods && method.signature.includes("Promise<") && method.parameters.required[0] === "input" && method.description === "Return your qualified value.",
                          ambient: [typeof process, typeof require, typeof fetch, typeof activate_skill, typeof skills.codemode,
                                    typeof globalThis, typeof Proxy, typeof __minirp, typeof __minirpRuntime] };
                        """ });
                    break;
                default:
                    var result = JsonValues.ParseObject(last);
                    Assert.IsTrue(ExtensionTestFixtures.OffersInBody(body, "same"));
                    Assert.IsTrue(result.GetBoolean("promises"));
                    Assert.IsTrue(result.GetBoolean("typed"));
                    Assert.AreEqual("exec", result.GetString("guide"));
                    Assert.AreEqual("alpha:a", JsonValues.GetText(result.GetArray("values")[0]));
                    Assert.AreEqual("beta:b", JsonValues.GetText(result.GetArray("values")[1]));
                    Assert.IsTrue(result.GetArray("ambient").All(x => JsonValues.GetText(x) == "undefined"));
                    delta = new() { ["content"] = "Complete." };
                    break;
            }
            var response = new JsonObject { ["choices"] = new JsonArray(new JsonObject { ["delta"] = delta }) };
            port!.Reply(new()
            {
                ["id"] = item.GetString("id"),
                ["done"] = true,
                ["data"] = "data: " + JsonValues.Serialize(response) + "\n\n"
            });
        });
        AgentSkill Skill(string name) => new(name, "Fixture tool.",
            new(Tools.Define("same", "Return your qualified value.", new()
            {
                ["input"] = Tools.String()
            }, "input")),
            (_, args, _) =>
            {
                calls.Enqueue(name);
                return Task.FromResult<JsonNode?>(JsonValue.Create(name + ":" + args.GetString("input")));
            }, Instructions: $"Use the {name} fixture for its value.");
        var provider = new Provider("fixture", "Fixture", "openai", "http://fixture.invalid", "", "fixture");
        using var session = TestAgentSession.Open("temporary", ":memory:", new ModelClient(port, () => provider), events.Add,
            () => [Skill("alpha"), Skill("beta")]);
        var reply = await session.Run("Exercise tools.", "Call both fixtures.", timeout.Token);
        Assert.AreEqual("Complete.", reply.GetString("content"));
        Assert.AreEqual(5, workloads);
        Assert.AreEqual(2, closed);
        CollectionAssert.AreEquivalent(new[] { "alpha", "beta" }, calls.ToArray());
        var traces = events.Where(item => item.GetString("kind") == "tool_end" && item.GetString("name") == "same");
        CollectionAssert.AreEquivalent(new[] { "alpha", "beta" }, traces.Select(x => x.GetObject(ToolTrace.Source).GetString("skill")).ToArray());
    }

    private static JsonObject Tool(string name, JsonObject arguments) => new()
    {
        ["tool_calls"] = new JsonArray(new JsonObject
        {
            ["id"] = WorkspaceIds.New(),
            ["type"] = "function",
            ["function"] = new JsonObject { ["name"] = name, ["arguments"] = JsonValues.Serialize(arguments) }
        })
    };
}
