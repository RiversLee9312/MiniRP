using System.Collections.Concurrent;
using System.Text;
using System.Text.Json.Nodes;
using MiniRP.Desktop;

namespace MiniRP.Core.Tests;

[TestClass]
public sealed partial class CodeModeTests
{
    [TestMethod]
    [DataRow("openai")]
    [DataRow("responses")]
    [DataRow("anthropic")]
    [DataRow("gemini")]
    [DataRow("ollama")]
    public void ProviderWireExposesActivationAndExecOnTheFirstRequest(string protocol)
    {
        var provider = new Provider("fixture", "Fixture", protocol, ProviderEndpoint.Parse("http://fixture.invalid")!, "", "fixture");
        var client = new ModelClient(new HostPort(_ => { }), () => provider);
        var unused = new AgentSkill("Optional", "Optional fixture.", new(Tools.Define("hiddenTool", "Optional fixture.")),
            (_, _, _) => throw new AssertFailedException("The fixture was executed."));
        var offered = new AgentSkill("Fixture", "Required fixture.", new(Tools.Define("directTool", "Required fixture.")),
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
        CollectionAssert.AreEqual(new[] { "activateSkill", "exec", "reset" }, Names(body));
        JsonObject ExecParameters(JsonObject requestBody)
        {
            var tools = requestBody.GetArray("tools");
            if (protocol == "gemini") tools = tools.Single().GetArray("functionDeclarations");
            var exec = tools.OfType<JsonObject>().Single(tool =>
                tool.GetString("name", tool.GetObject("function").GetString("name")) == CodeMode.Name);
            return protocol switch
            {
                "responses" or "gemini" => exec.GetObject("parameters"),
                "anthropic" => exec.GetObject("input_schema"),
                _ => exec.GetObject("function").GetObject("parameters")
            };
        }
        var timeout = ExecParameters(body).GetObject("properties").GetObject("timeoutSeconds");
        Assert.AreEqual("number", timeout.GetString("type"));
        Assert.AreEqual(CodeMode.MinTimeoutSeconds, timeout["minimum"]!.GetValue<double>());
        Assert.AreEqual(CodeMode.MaxTimeoutSeconds, timeout["maximum"]!.GetValue<double>());
        Assert.IsFalse(timeout.ContainsKey("exclusiveMinimum"));
        Assert.IsFalse(JsonValues.Serialize(body).Contains("hiddenTool", StringComparison.Ordinal));
        CollectionAssert.AreEqual(new[] { "activateSkill", "exec", "reset" }, Names(Body("optional")));
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task ExecRunsBeforeActivationAndNativeActivationDeliversInstructions(bool runVm)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        using var scripts = new PluginScripts();
        var calls = new ConcurrentQueue<string>();
        var events = new ConcurrentQueue<JsonObject>();
        var scenario = ActivationScenario(calls);
        var lifecycle = new List<(string Action, string Isolate, string Run, string Context, long Epoch, bool Marked, bool Reuse)>();
        var eligibility = new List<bool>();
        var stagedResults = new Dictionary<string, MemoryStream>(StringComparer.Ordinal);
        HostPort? port = null;
        port = new(item =>
        {
            var kind = item.GetString("kind");
            if (kind == "plugin_isolate_close")
            {
                scripts.Close(item.GetString("isolate"));
                lifecycle.Add(("close", item.GetString("isolate"), "", "", 0, false, false));
                return;
            }
            if (kind == "plugin_script")
            {
                var action = item.GetString("action");
                ScriptProtocolFixtures.InlinePayload(port!, item);
                if (action != "chunk")
                    lifecycle.Add((action, item.GetString("isolate"), item.GetString("run"),
                        item.GetString("run_vm_context"), item["run_vm_epoch"]?.GetValue<long>() ?? 0,
                        item.GetBoolean("run_vm"), action == "start" && JsonValues.ParseObject(item.GetString("payload")).GetBoolean("reuse")));
                var isolate = item.GetString("isolate");
                var result = scripts.Step(item, timeout.Token, port.TakeBinary, (id, bytes) =>
                {
                    if (action == "chunk")
                    {
                        if (!stagedResults.TryGetValue(isolate, out var buffer))
                            stagedResults[isolate] = buffer = new MemoryStream();
                        buffer.Write(bytes, 0, bytes.Length);
                    }
                    port.WriteBinary(id, bytes);
                });
                if (action == "chunk" && result.GetBoolean("chunkDone"))
                {
                    var completed = JsonValues.ParseObject(Encoding.UTF8.GetString(stagedResults[isolate].ToArray()));
                    stagedResults[isolate].SetLength(0);
                    if (completed.GetBoolean("done")) eligibility.Add(completed.GetBoolean("hot_eligible"));
                }
                else if (action != "chunk" && result.GetBoolean("done")) eligibility.Add(result.GetBoolean("hot_eligible"));
                port.Reply(new() { ["id"] = item.GetString("id"), ["result"] = result });
                return;
            }
            if (kind != "http_request") return;
            var body = JsonValues.ParseObject(item.GetString("body"));
            var names = body.GetArray("tools").Select(tool => tool.GetObject("function").GetString("name")).ToArray();
            var messages = body.GetArray("messages");
            var last = messages.LastOrDefault(message => message.GetString("role") == "tool").GetString("content");
            CollectionAssert.AreEqual(new[] { "activateSkill", "exec", "reset" }, names);
            StringAssert.Contains(messages[0].GetString("content"), CodeMode.PromptMarker);
            StringAssert.Contains(messages[0].GetString("content"), CodeMode.GuideUrl);
            var delta = scenario.Dequeue()(body, last);
            var response = new JsonObject { ["choices"] = new JsonArray(new JsonObject { ["delta"] = delta }) };
            port!.Reply(new()
            {
                ["id"] = item.GetString("id"),
                ["done"] = true,
                ["data"] = "data: " + JsonValues.Serialize(response) + "\n\n"
            });
        }) { SupportsRunVm = runVm };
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
        var provider = new Provider("fixture", "Fixture", "openai", ProviderEndpoint.Parse("http://fixture.invalid")!, "", "fixture");
        using var session = TestAgentSession.Open("temporary", ":memory:", new ModelClient(port, () => provider), events.Enqueue,
            () => [Skill("Alpha"), Skill("Beta")]);
        var reply = await session.Run("Exercise tools.", "Call both fixtures.", timeout.Token);
        Assert.AreEqual("Complete.", reply.GetString("content"));
        Assert.IsEmpty(scenario);
        var loads = lifecycle.Where(item => item.Action == "load").ToArray();
        var starts = lifecycle.Where(item => item.Action == "start").ToArray();
        var actions = lifecycle.Where(item => item.Action != "resume").Select(item => item.Action).ToArray();
        Assert.HasCount(2, loads);
        Assert.HasCount(2, starts);
        Assert.HasCount(2, eligibility);
        Assert.AreNotEqual(starts[0].Run, starts[1].Run);
        CollectionAssert.AreEqual(loads.Select(item => item.Run).ToArray(), starts.Select(item => item.Run).ToArray());
        if (runVm)
        {
            // The first snapshot is eligible, but activating new Skills changes the
            // authorized catalog. Its Context must be retired before the next exec.
            Assert.IsTrue(eligibility[0]);
            Assert.IsTrue(lifecycle.Where(item => item.Action != "close").All(item => item.Marked));
            Assert.AreEqual(1, lifecycle.Select(item => item.Isolate).Distinct().Count());
            Assert.AreNotEqual(loads[0].Context, loads[1].Context);
            Assert.IsTrue(WorkspaceIds.IsValid(loads[0].Context) && WorkspaceIds.IsValid(loads[1].Context));
            CollectionAssert.AreEqual(new long[] { 1, 2 }, loads.Select(item => item.Epoch).ToArray());
            CollectionAssert.AreEqual(loads.Select(item => item.Context).ToArray(), starts.Select(item => item.Context).ToArray());
            Assert.IsTrue(starts.All(item => !item.Reuse));
            CollectionAssert.AreEqual(new[]
            {
                "load", "start", "commit", "reset_context", "load", "start",
                eligibility[1] ? "commit" : "reset_context", "close"
            }, actions);
            var reset = lifecycle.First(item => item.Action == "reset_context");
            Assert.AreEqual(loads[0].Context, reset.Context);
            Assert.AreEqual(loads[0].Epoch, reset.Epoch);
        }
        else
        {
            Assert.IsFalse(lifecycle.Any(item => item.Marked || item.Reuse));
            Assert.AreNotEqual(loads[0].Isolate, loads[1].Isolate);
            CollectionAssert.AreEqual(loads.Select(item => item.Isolate).ToArray(), starts.Select(item => item.Isolate).ToArray());
            CollectionAssert.AreEqual(loads.Select(item => item.Isolate).ToArray(),
                lifecycle.Where(item => item.Action == "close").Select(item => item.Isolate).ToArray());
            CollectionAssert.AreEqual(new[] { "load", "start", "close", "load", "start", "close" }, actions);
        }
        CollectionAssert.AreEquivalent(new[] { "Alpha", "Beta" }, calls.ToArray());
        var traces = events.Where(item => item.GetString("kind") == "tool_end" && item.GetString("name") == "same");
        CollectionAssert.AreEquivalent(new[] { "Alpha", "Beta" }, traces.Select(x => x.GetObject(ToolTrace.Source).GetString("skill")).ToArray());
    }

    private static Queue<Func<JsonObject, string, JsonObject>> ActivationScenario(ConcurrentQueue<string> calls) =>
        new([
            (body, _) =>
            {
                StringAssert.Contains(body.GetArray("messages")[0].GetString("content"), "Use the session memory Library proactively");
                Assert.IsFalse(ExtensionTestFixtures.OffersInBody(body, "same"));
                return Tool("exec", new() { ["code"] = "return (await api.Skills.listActive()).map(s => s.name);" });
            },
            (_, last) =>
            {
                var active = ((JsonArray)JsonNode.Parse(last)!).Select(x => JsonValues.GetText(x)).ToArray();
                CollectionAssert.Contains(active, CodeMode.Skill);
                CollectionAssert.DoesNotContain(active, "Alpha");
                CollectionAssert.DoesNotContain(active, "Beta");
                return Tool("activateSkill", new() { ["names"] = new JsonArray(
                    ExtensionTestFixtures.FixtureSkillUrl("Alpha"), ExtensionTestFixtures.FixtureSkillUrl("Beta")) });
            },
            (_, last) =>
            {
                var activated = JsonValues.ParseObject(last).GetArray("skills");
                CollectionAssert.AreEqual(new[] { "Alpha", "Beta" }, activated.Select(skill => skill.GetString("name")).ToArray());
                foreach (var skill in activated.OfType<JsonObject>())
                {
                    Assert.IsFalse(skill.ContainsKey("methods") || skill.ContainsKey("instructions") || skill.ContainsKey("tools"));
                    Assert.StartsWith("minirp://assets/", skill.GetObject("documentation").GetString("href"));
                }
                Assert.IsFalse(last.Contains("Return your qualified value.", StringComparison.Ordinal));
                return Tool("same", new());
            },
            (_, last) =>
            {
                Assert.IsEmpty(calls);
                StringAssert.Contains(last, "tool_unavailable");
                return Tool("exec", new() { ["code"] = """
                    const info = await api.Skills.inspect("Alpha");
                    const guide = await api.Skills.inspect("CodeMode");
                    await using db = await api.Library.read(info.documentation);
                    const [method] = await Selector.where(Selector.key().eq("same")).select(db.tables.actions).result();
                    const a = (await api.Skills.open('Alpha')).same({input: "a"});
                    const b = (await api.Skills.open('Beta')).same({input: "b"});
                    const values = await Promise.all([a, b]);
                    return { values, guide: guide.tools[0].name, promises: a instanceof Promise && b instanceof Promise,
                      typed: !info.methods && !!method.result.type && method.arguments[0].name === "input" && !method.arguments[0].optional && method.desc === "Return your qualified value.",
                      ambient: [typeof process, typeof require, typeof fetch, typeof activateSkill, typeof skills,
                                typeof globalThis, typeof Proxy, typeof __minirp, typeof __minirpRuntime] };
                    """ });
            },
            (body, last) =>
            {
                var result = JsonValues.ParseObject(last);
                Assert.IsTrue(ExtensionTestFixtures.OffersInBody(body, "same"));
                Assert.IsTrue(result.GetBoolean("promises"));
                Assert.IsTrue(result.GetBoolean("typed"));
                Assert.AreEqual("exec", result.GetString("guide"));
                Assert.AreEqual("Alpha:a", JsonValues.GetText(result.GetArray("values")[0]));
                Assert.AreEqual("Beta:b", JsonValues.GetText(result.GetArray("values")[1]));
                Assert.IsTrue(result.GetArray("ambient").All(x => JsonValues.GetText(x) == "undefined"));
                return new() { ["content"] = "Complete." };
            }
        ]);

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
