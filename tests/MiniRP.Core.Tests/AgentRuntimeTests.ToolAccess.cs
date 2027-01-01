using MiniRP.Desktop;
using System.Reflection;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace MiniRP.Core.Tests;

public sealed partial class AgentRuntimeTests
{
    [TestMethod]
    [DataRow("chat")]
    [DataRow("copilot")]
    [DataRow("env")]
    [DataRow("preset")]
    [DataRow("temporary")]
    [DataRow("model-help")]
    [DataRow("media-description")]
    [DataRow("plugin-generation")]
    public async Task EachRoleRefreshesSkillsAndEmitsTheSameDeltaBeforeTheNextRequest(string role)
    {
        using var scripts = new PluginScripts();
        var updated = false;
        var bodies = new List<JsonObject>();
        HostPort? port = null;
        port = new(request =>
        {
            if (ExtensionTestFixtures.Script(port!, scripts, request)) return;
            if (request.GetString("kind") != "http_request") return;
            bodies.Add(JsonValues.ParseObject(request.GetString("body")));
            var step = bodies.Count == 1
                ? new JsonObject { ["tool_calls"] = new JsonArray(ExtensionTestFixtures.CodeCall("replaceCatalog", new(), bodies[0], "edit")) }
                : new JsonObject { ["content"] = "Done." };
            var reply = new JsonObject { ["choices"] = new JsonArray(new JsonObject { ["delta"] = step }) };
            port!.Reply(new() { ["id"] = request.GetString("id"), ["data"] = "data: " + JsonValues.Serialize(reply) + "\n\n", ["done"] = true });
        });
        IEnumerable<AgentSkill> Skills()
        {
            var name = updated ? "NewCatalog" : "OldCatalog";
            var tool = updated ? "readUpdatedCatalog" : "replaceCatalog";
            yield return new(name, "Current task skill", new JsonArray(Tools.Define(tool, "Update or read the task catalog.")),
                (_, _, _) =>
                {
                    updated = true;
                    return Task.FromResult<JsonNode?>(JsonValue.Create("Catalog replaced."));
                }, Required: true);
        }
        var model = new ModelClient(port, () => new("fixture", "Fixture", "openai", ProviderEndpoint.Parse("http://fixture.invalid")!, "", "fixture"));
        using var session = TestAgentSession.Open(role, ":memory:", model, _ => { }, Skills);
        Assert.AreEqual("Done.", (await session.Run("Shared instructions.", "Start", CancellationToken.None)).GetString("content"));
        Assert.AreEqual(2, bodies.Count);
        string[] ToolsIn(JsonObject request) => request.GetArray("tools").Select(tool => tool.GetObject("function").GetString("name")).ToArray();
        CollectionAssert.AreEqual(new[] { "activateSkill", "exec", "reset" }, ToolsIn(bodies[0]));
        CollectionAssert.AreEqual(new[] { "activateSkill", "exec", "reset" }, ToolsIn(bodies[1]));
        Assert.IsTrue(ExtensionTestFixtures.OffersInBody(bodies[0], "replaceCatalog"));
        Assert.IsFalse(ExtensionTestFixtures.OffersInBody(bodies[1], "replaceCatalog"));
        Assert.IsTrue(ExtensionTestFixtures.OffersInBody(bodies[1], "readUpdatedCatalog"));
        var messages = bodies[1].GetArray("messages");
        Assert.AreEqual(bodies[0].GetArray("messages")[0].GetString("content"), messages[0].GetString("content"));
        StringAssert.Contains(messages.Last().GetString("content"), "Skill removed: OldCatalog");
        StringAssert.Contains(messages.Last().GetString("content"), "Skill added: NewCatalog");
        Assert.IsFalse(SessionHistory.IsVisible(session.History.Last(SessionInstructions.IsFrame)));
    }

    [TestMethod]
    public async Task DuplicateCodeArgumentsAreRejectedWithoutEndingTheTurn()
    {
        const string tool = "chatSend";
        const string duplicate = """{"code":"first","code":"second"}""";
        var events = new List<JsonObject>();
        var attempts = 0;
        var result = "";
        HostPort? port = null;
        port = new(request =>
        {
            if (request.GetString("kind") != "http_request") return;
            var delta = ++attempts == 1
                ? new JsonObject { ["tool_calls"] = new JsonArray(new JsonObject { ["index"] = 0, ["id"] = "duplicate",
                    ["function"] = new JsonObject { ["name"] = "exec", ["arguments"] = duplicate } }) }
                : new JsonObject { ["content"] = "Turn continued." };
            if (attempts == 2) result = JsonValues.ParseObject(request.GetString("body")).GetArray("messages")
                .Single(item => item.GetString("tool_call_id") == "duplicate").GetString("content");
            var reply = new JsonObject { ["choices"] = new JsonArray(new JsonObject { ["delta"] = delta }) };
            port!.Reply(new() { ["id"] = request.GetString("id"), ["data"] = "data: " + JsonValues.Serialize(reply) + "\n\n", ["done"] = true });
        });
        var skill = new AgentSkill("Fixture", "Post a message.", new JsonArray(Tools.Define(tool, "Post the fixture.")),
            (_, _, _) => throw new AssertFailedException("Malformed arguments reached the tool."), Required: true)
        {
            PresentTool = (name, phase, text, plain) => BuiltInToolCards.Present(name, phase, text, plain, null)
                is { } display ? new(display, new()) : null,
        };
        var model = new ModelClient(port, () => new("fixture", "Fixture", "openai", ProviderEndpoint.Parse("https://fixture.invalid")!, "", "fixture"));
        using var session = TestAgentSession.Open("chat", ":memory:", model, events.Add, () => [skill]);
        Assert.AreEqual("Turn continued.", (await session.Run("Shared instructions.", "Start", CancellationToken.None)).GetString("content"));
        Assert.AreEqual(2, attempts);
        Assert.AreEqual("invalid_arguments", JsonValues.ParseObject(result).GetString("code"));
        var starts = events.Where(item => item.GetString("kind") == "tool_start").ToArray();
        var rejected = starts.Single(item => item.GetString("name") == CodeMode.Name);
        Assert.IsFalse(starts.Any(item => item.GetString("name") is not ("activateSkill" or CodeMode.Name)));
        var terminal = events.Single(item => item.GetString("kind") == "tool_end" &&
            item.GetString("block") == rejected.GetString("block"));
        Assert.AreEqual("failed", JsonValues.ParseObject(terminal.GetString("text")).GetString("status"));
        Assert.IsFalse(events.Any(item => item.GetString("kind") == "error"));
        Assert.IsNull(ToolPresentation.Render("root = Text($data)", "Fixture", tool, ToolPresentation.Arguments,
            """{"message":{"text":"first","text":"second"}}"""));
        Assert.IsNull(ToolPresentation.Render("root = Text($data)", "Fixture", tool, ToolPresentation.Result,
            """{"messages":[{"text":"first","\u0074ext":"second"}]}"""));
        Assert.IsNotNull(ToolPresentation.Render("root = Text($data)", "Fixture", tool, ToolPresentation.Result,
            """{"messages":[{"text":"first"},{"text":"second"}]}"""));
    }

    [TestMethod]
    public async Task AToolCanRunOnlyAfterItsSkillWasOfferedToTheModel()
    {
        using var scripts = new PluginScripts();
        const string owned = "ownedTool";
        var requests = new List<JsonObject>();
        var events = new List<JsonObject>();
        var executions = 0;
        var skill = new AgentSkill("Fixture", "Run the owned tool.", new JsonArray(Tools.Define(owned, "Call the fixture.")),
            (_, args, _) => Task.FromResult<JsonNode?>(args.GetString("mode") switch
            {
                "timeout" => throw new HostPort.PlatformError("fixture_platform", "The fixture timed out.", timedOut: true),
                "reported" => JsonValues.Error("The fixture rejected the operation.", "fixture_rejected"),
                _ => JsonValue.Create(++executions),
            }))
        {
            PresentTool = (name, phase, text, plain) => ToolPresentation.Render("root = Text($data)", "Fixture", name,
                phase, text, plain) is { } display ? new(display, new()) : null
        };
        HostPort? port = null;
        port = new(request =>
        {
            if (ExtensionTestFixtures.Script(port!, scripts, request)) return;
            if (request.GetString("kind") != "http_request") return;
            requests.Add(JsonValues.ParseObject(request.GetString("body")));
            JsonObject Program(string id, string code) =>
                ExtensionTestFixtures.CodeCall("exec", new() { ["code"] = code }, id: id);
            var delta = requests.Count switch
            {
                1 => new JsonObject { ["tool_calls"] = new JsonArray(
                    Program("too_soon", """return await api.Skills.inspect("Fixture");"""),
                    Program("unknown", """return await api.Skills.inspect("Unknown");"""),
                    ExtensionTestFixtures.CodeCall("activateSkill", new() { ["names"] = new JsonArray("Fixture") }, id: "activate")) },
                2 => new JsonObject { ["tool_calls"] = new JsonArray(
                    Program("allowed", "return await (await api.Skills.open('Fixture')).ownedTool();"),
                    new JsonObject { ["id"] = "not_offered", ["type"] = "function", ["function"] = new JsonObject
                        { ["name"] = "ownedTool", ["arguments"] = "{}" } },
                    new JsonObject { ["id"] = "malformed", ["type"] = "function",
                        ["function"] = new JsonObject { ["name"] = "exec", ["arguments"] = "{\"code\":" } },
                    Program("timeout", """return await (await api.Skills.open('Fixture')).ownedTool({mode:"timeout"});"""),
                    Program("reported", """return await (await api.Skills.open('Fixture')).ownedTool({mode:"reported"});""")) },
                _ => new JsonObject { ["content"] = "Done." }
            };
            var reply = new JsonObject { ["choices"] = new JsonArray(new JsonObject { ["delta"] = delta }) };
            port!.Reply(new() { ["id"] = request.GetString("id"), ["data"] = "data: " + JsonValues.Serialize(reply) + "\n\n", ["done"] = true });
        });
        var model = new ModelClient(port, () => new("fixture", "Fixture", "openai", ProviderEndpoint.Parse("http://fixture.invalid")!, "", "fixture"));
        using var session = TestAgentSession.Open("plugin-generation", ":memory:", model, events.Add, () => [skill]);
        await session.Run("Instructions.", "Start.", CancellationToken.None);

        string[] ToolNames(int request) => requests[request].GetArray("tools").Select(tool => tool.GetObject("function").GetString("name")).ToArray();
        string Response(string id) => requests[2].GetArray("messages").Single(item => item.GetString("tool_call_id") == id).GetString("content");
        JsonObject Diagnostic(string id) => JsonValues.ParseObject(Response(id)).GetObject("diagnostic");
        CollectionAssert.AreEqual(new[] { "activateSkill", "exec", "reset" }, ToolNames(0));
        CollectionAssert.AreEqual(new[] { "activateSkill", "exec", "reset" }, ToolNames(1));
        StringAssert.Contains(Response("too_soon"), "Activate the skill before inspecting");
        StringAssert.Contains(Response("not_offered"), "tool_unavailable");
        Assert.AreEqual("access_denied", Diagnostic("unknown").GetString("code"));
        Assert.AreEqual("arguments", Diagnostic("malformed").GetString("phase"));
        Assert.AreEqual(1, Diagnostic("malformed").GetObject("details").GetInt32("line"));
        Assert.AreEqual("timeout", Diagnostic("timeout").GetString("code"));
        Assert.AreEqual("fixture_platform", Diagnostic("timeout").GetObject("details").GetString("operation"));
        Assert.AreEqual("fixture_rejected", JsonValues.ParseObject(Response("reported")).GetString("code"));
        Assert.AreEqual("fixture_rejected", Diagnostic("reported").GetString("code"));
        Assert.AreEqual(1, executions);
        var activation = events.Single(item => item.GetString("kind") == "skill_activated");
        Assert.AreEqual("minirp://skills/minirp.base/Fixture", SkillUrl.Read(activation["skill"]));
        var starts = events.Where(item => item.GetString("kind") == "tool_start")
            .Select(item => item.GetString("name")).ToArray();
        Assert.HasCount(6, starts.Where(name => name == CodeMode.Name).ToArray());
        CollectionAssert.AreEqual(new[] { "activateSkill", owned, owned, owned },
            starts.Where(name => name != CodeMode.Name).ToArray());
        var start = events.Single(item => item.GetString("name") == owned && item.GetString("kind") == "tool_start" &&
            item.GetString("arguments") == "{}");
        var end = events.Single(item => item.GetString("block") == start.GetString("block") && item.GetString("kind") == "tool_end");
        Assert.AreEqual("{}", start.GetString("arguments"));
        Assert.IsInstanceOfType<JsonObject>(start.GetObject("tool_arguments_ui").GetObject("state")["data"]);
        Assert.AreEqual(1, end.GetObject("tool_result_ui").GetObject("state").GetInt32("data"));
        Assert.AreEqual("1", Response("allowed"));
        Assert.IsFalse(requests.Any(request => request.ToJsonString().Contains("tool_result_ui", StringComparison.Ordinal)));
        Assert.IsFalse(events.Any(item => item.GetString("block") == "malformed" && item.ContainsKey("tool_arguments_ui")));
    }

    [TestMethod]
    public void IdenticalNamesAreScopedToTheirSkillAndInactiveBindingsStayUnavailable()
    {
        AgentSkill Skill(string name, bool required) => new(name, "Fixture", new JsonArray(Tools.Define("ownedTool", "Call the fixture.")),
            (_, _, _) => Task.FromResult<JsonNode?>(null), Required: required);
        var turn = new AgentSkill.Turn([Skill("Active", true), Skill("Inactive", false)]);
        Assert.IsTrue(turn.Offers("ownedTool", "Active"));
        Assert.IsFalse(turn.Offers("ownedTool", "Inactive"));
        Assert.IsFalse(turn.Offers("ownedTool"));
        Assert.ThrowsExactly<ArgumentException>(() => new AgentSkill.Turn([Skill("Active", true), Skill("Active", true)]));
    }
}
