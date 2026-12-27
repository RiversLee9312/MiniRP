using MiniRP.Desktop;
using System.Reflection;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace MiniRP.Core.Tests;

[TestClass]
public sealed class AgentRuntimeTests
{
    [TestMethod]
    public void DurableBatchAndUsagePrefixPreserveExistingSerialization()
    {
        var provider = new Provider("fixture", "Fixture", "openai", ProviderEndpoint.Parse("http://fixture.invalid")!, "", "fixture");
        var model = new ModelClient(new HostPort(_ => { }), () => provider);
        using var session = TestAgentSession.Open("chat", ":memory:", model, _ => { });
        var history = new JsonArray(new JsonObject { ["role"] = "user", ["content"] = "中文 < & \" \n 👋" },
            new JsonObject { ["role"] = "assistant", ["tool_calls"] = new JsonArray(new JsonObject { ["id"] = "fixture" }) });
        var instructions = new JsonObject { ["base"] = "测试", ["active"] = new JsonArray("Library") };
        var run = new AgentRun(session, null);
        run.BeginBatch(history, "fixture summary", instructions, ["one", "two"]);
        var stored = session.Db.Get(AgentRun.Batch)!;
        var frame = JsonValues.ParseObject(stored);
        Assert.AreEqual(new JsonObject { ["id"] = frame.GetString("id"), ["history"] = history.DeepClone(),
            ["summary"] = "fixture summary", ["instructions"] = instructions.DeepClone(),
            ["deliveries"] = new JsonArray("one", "two") }.ToJsonString(), stored);
        var tools = new JsonArray(Tools.Define("fixture", "检查"));
        var usage = new ContextUsage(session.Db);
        usage.Observe(model, history, tools, 100, 130);
        var (_, record) = usage.Record();
        var expected = ContextUsage.Fingerprint(JsonValues.Serialize(tools) + "\n" + JsonValues.Serialize(history));
        Assert.AreEqual(expected, JsonValues.ParseObject(record).GetString("prefix"));
        history.AddNode(new JsonObject { ["role"] = "tool", ["content"] = "fixture result" });
        Assert.AreEqual(150, usage.Forecast(model, history, tools, 120));
        history[0]!["content"] = "changed";
        Assert.AreEqual(120, usage.Forecast(model, history, tools, 120));
        Assert.AreEqual(stored, session.Db.Get(AgentRun.Batch));
        run.End(AgentRun.TerminalStatus.Completed);
    }

    private static void SeedLegacyDeferredReceipt(MemoryDb db, JsonObject call)
    {
        call["deferred"] = true;
        call["hook"] = AgentRun.HookPrefix + "tool-" + call.GetString("id");
        db.WriteInternal((AgentRun.Calls + call.GetString("id"), call.ToJsonString()),
            (AgentRun.Prefix + "watches/" + call.GetString("hook"), "1"));
    }

    [TestMethod]
    public async Task TheFirstOutboxTerminalCommitSurvivesRestartsAndLaterOutcomes()
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            var path = Path.Combine(folder.FullName, "session.sqlite");
            var model = new ModelClient(new HostPort(_ => { }), () => Provider.From(new()));
            var random = new Random(149);
            var statuses = Enum.GetValues<AgentRun.TerminalStatus>();
            var outcomes = new Dictionary<string, (string Status, string Result)>();
            string[] terminal = ["finished", "failed", "cancelled", "interrupted"];
            using (var session = TestAgentSession.Open("chat", path, model, _ => { }))
            {
                var run = new AgentRun(session, null);
                var context = run.OutboxContext();
                for (var index = 0; index < 48; index++)
                {
                    using var source = new CancellationTokenSource();
                    var id = WorkspaceIds.New();
                    var handle = AgentOutbox.Begin(session.Db, id, AgentOutbox.SourceExec, context.Owner,
                        context.SessionId, "send", null, new(), default, source);
                    if (random.Next(2) == 0) Assert.IsTrue(AgentOutbox.CancelTask(context, id).Requested);
                    var chosen = terminal[random.Next(terminal.Length)];
                    var value = "first-" + index;
                    Assert.IsTrue(AgentOutbox.Complete(session.Db, id, context.Owner, context.SessionId, chosen, value).Changed);
                    for (var attempt = 0; attempt < 6; attempt++)
                        Assert.IsFalse(AgentOutbox.Complete(session.Db, id, context.Owner, context.SessionId,
                            terminal[random.Next(terminal.Length)], "duplicate").Changed);
                    Assert.IsFalse(AgentOutbox.CancelTask(context, id).Requested);
                    outcomes.Add(id, (chosen, value));
                    handle.Dispose();
                }
                run.End(AgentRun.TerminalStatus.Completed);
                run.End(AgentRun.TerminalStatus.Failed);
                var durableRun = JsonValues.ParseObject(session.Db.Get(AgentRun.Prefix + "runs/" + run.Id)!);
                Assert.AreEqual("completed", durableRun.GetString("status"));
            }
            using var reopened = TestAgentSession.Open("chat", path, model, _ => { });
            var next = new AgentRun(reopened, null);
            var reopenedContext = next.OutboxContext();
            Assert.HasCount(outcomes.Count, AgentOutbox.ListTasks(reopenedContext));
            foreach (var (id, expected) in outcomes)
            {
                var receipt = AgentOutbox.GetTask(reopenedContext, id);
                Assert.AreEqual(expected.Item1, receipt.Status);
                var record = AgentOutbox.Find(reopened.Db, id);
                Assert.AreEqual(expected.Item2, record?.Result);
            }
            next.End(AgentRun.TerminalStatus.Completed);
        }
        finally { folder.Delete(true); }
    }

    [TestMethod]
    public async Task ForkKeepsCompletedReceiptsWithoutInheritingSubscriptionsOrLiveChildren()
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            var model = new ModelClient(new HostPort(_ => { }), () => new("fixture", "Fixture", "openai", ProviderEndpoint.Parse("http://fixture.invalid")!, "", "fixture"));
            using var parent = TestAgentSession.Open("chat", Path.Combine(folder.FullName, "parent.sqlite"), model, _ => { });
            var original = new AgentRun(parent, null);
            using var cancel = new CancellationTokenSource();
            var id = WorkspaceIds.New();
            var handle = AgentOutbox.Begin(parent.Db, id, AgentOutbox.SourceExec, original.Execution.Subject,
                original.SessionId, "report", null, new JsonObject { ["parent_tool_call_id"] = "ancestor" }, default, cancel);
            var legacyWatch = AgentRun.Prefix + "watches/" + id;
            Assert.AreEqual(id, AgentOutbox.ListTasks(original.OutboxContext()).Single().Id);
            parent.Db.WriteInternal((legacyWatch, "1"));
            var result = new string('界', 30000);
            AgentOutbox.Complete(parent.Db, id, original.Execution.Subject, original.SessionId, "finished", result, notify: false);
            handle.Dispose();
            Assert.IsFalse(parent.PendingSteers().Any());
            Assert.IsTrue(AgentRun.PreviewResult(result).Length < result.Length);
            var done = WorkspaceIds.New();
            var pending = WorkspaceIds.New();
            AgentRun.RegisterChild(parent.Db, done);
            AgentRun.CompleteChild(parent.Db, done, new() { ["role"] = "user", ["content"] = "complete" });
            AgentRun.RegisterChild(parent.Db, pending);
            parent.Db.WriteInternal((SessionNotifications.NotificationPrefix + "run-" + done, null));
            var path = Path.Combine(folder.FullName, "fork.sqlite");
            parent.Db.SnapshotSession(path, branchHistory: true);
            AgentRun.CompleteChild(parent.Db, pending, new() { ["content"] = "future" });
            using var child = TestAgentSession.Open("chat", path, model, _ => { });
            var fork = new AgentRun(child, null);
            var inbox = await fork.InboxStatus(new(), default);
            Assert.AreNotEqual(original.SessionId, inbox.Session);
            Assert.IsEmpty(inbox.Subscriptions);
            Assert.IsNull(child.Db.Get(legacyWatch));
            var forkContext = fork.OutboxContext();
            Assert.IsEmpty(AgentOutbox.ListTasks(forkContext));
            Assert.ThrowsExactly<UnauthorizedAccessException>(() => AgentOutbox.GetTask(forkContext, id));
            Assert.IsFalse(AgentOutbox.CancelTask(forkContext, id).Requested);
            Assert.IsNull(child.Db.Get(AgentRun.Prefix + "children/" + pending));
            Assert.IsFalse(inbox.Pending.Any(entry => entry.Id == "run-" + pending));
            Assert.ThrowsExactly<ArgumentException>(() => AgentOutbox.GetTask(forkContext, "unknown"));
        }
        finally { folder.Delete(true); }
    }

    [TestMethod]
    public void PausedForkRecoversToolBatchBeforeSelectingInputWithoutParentHooks()
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            var model = new ModelClient(new HostPort(_ => { }), () => new("fixture", "Fixture", "openai", ProviderEndpoint.Parse("http://fixture.invalid")!, "", "fixture"));
            using var token = new CancellationTokenSource();
            using var parent = TestAgentSession.Open("chat", Path.Combine(folder.FullName, "parent.sqlite"), model, _ => { });
            var turn = InteractiveRun.Create(parent, "Original", "Original", "user", new(), false, false, null);
            turn.Begin();
            var run = new AgentRun(parent, null);
            var frame = JsonValues.ParseObject("""
                {"role":"assistant","tool_calls":[{"id":"a","type":"function","function":{"name":"deferred","arguments":"{}"}},
                 {"id":"b","type":"function","function":{"name":"saved","arguments":"{}"}}]}
                """);
            run.BeginBatch(new JsonArray(new JsonObject { ["role"] = "user", ["content"] = "Original" }, frame),
                "", new(), [turn.Delivery]);
            var slow = run.Start("a", "deferred", token);
            SeedLegacyDeferredReceipt(parent.Db, slow);
            run.Finish(run.Start("b", "saved", token), AgentRun.TerminalStatus.Completed, "saved-once");
            var version = Path.Combine(folder.FullName, "versions", JsonValues.NewId(), "chat.sqlite");
            Directory.CreateDirectory(Path.GetDirectoryName(version)!);
            ConversationStorage.Capture(parent.Db, version, paused: true);
            run.Finish(slow, AgentRun.TerminalStatus.Completed, "parent-only");
            var path = Path.Combine(folder.FullName, "child.sqlite");
            ConversationVersions.Restore(version, path);
            for (var attempt = 0; attempt < 2; attempt++)
            {
                using var child = TestAgentSession.Open("chat", path, model, _ => { });
                var resumed = new AgentRun(child, null, () =>
                {
                    Assert.IsTrue(InteractiveRun.Read(child)!.InputDelivered);
                    return default;
                });
                var history = AgentSession.ReadHistory(child.Db);
                Assert.AreEqual(4, history.Count);
                Assert.AreEqual("saved-once", history.Single(item => item.GetString("tool_call_id") == "b").GetString("content"));
                var result = history.Single(item => item.GetString("tool_call_id") == "a").GetString("content");
                StringAssert.Contains(result, "Check its effects");
                Assert.IsFalse(result.Contains(AgentRun.HookPrefix));
                Assert.IsFalse(child.PendingSteers().Any());
                resumed.End(AgentRun.TerminalStatus.Completed);
            }
            Assert.IsFalse(parent.PendingSteers().Any());
        }
        finally { folder.Delete(true); }
    }

    [TestMethod]
    public void ReopeningAfterToolCompletionRecoversOneResultForEveryCall()
    {
        var folder = Path.Combine(Path.GetTempPath(), "minirp-outbox-" + WorkspaceIds.New());
        Directory.CreateDirectory(folder);
        try
        {
            var path = Path.Combine(folder, "session.sqlite");
            var model = new ModelClient(new HostPort(_ => { }), () => new("fixture", "Fixture", "openai", ProviderEndpoint.Parse("http://fixture.invalid")!, "", "fixture"));
            using var token = new CancellationTokenSource();
            string longId;
            using (var original = TestAgentSession.Open("chat", path, model, _ => { }))
            {
                var run = new AgentRun(original, null);
                var frame = JsonValues.ParseObject("""
                    {"role":"assistant","tool_calls":[{"id":"a","type":"function","function":{"name":"long_task","arguments":"{}"}},
                     {"id":"b","type":"function","function":{"name":"lookup","arguments":"{}"}}]}
                    """);
                run.BeginBatch(new JsonArray(frame), "", new(), []);
                var slow = run.Start("a", "long_task", token);
                longId = slow.GetString("id");
                SeedLegacyDeferredReceipt(original.Db, slow);
                run.Finish(run.Start("b", "lookup", token), AgentRun.TerminalStatus.Completed, "917");
            }
            using var reopened = TestAgentSession.Open("chat", path, model, _ => { });
            var resumed = new AgentRun(reopened, null);
            var messages = AgentSession.ReadHistory(reopened.Db);
            Assert.AreEqual("917", messages.Single(item => item.GetString("tool_call_id") == "b").GetString("content"));
            var receipt = messages.Single(item => item.GetString("tool_call_id") == "a").GetString("content");
            StringAssert.Contains(receipt, "host stopped");
            Assert.IsFalse(reopened.PendingSteers().Any(item => item.Id == "tool-" + longId));
            resumed.End(AgentRun.TerminalStatus.Completed);
            var next = new AgentRun(reopened, null);
            Assert.AreEqual(3, AgentSession.ReadHistory(reopened.Db).Count);
            Assert.IsFalse(reopened.PendingSteers().Any(item => item.Id == "tool-" + longId));
            next.End(AgentRun.TerminalStatus.Completed);
        }
        finally { Directory.Delete(folder, recursive: true); }
    }

    [TestMethod]
    public void OnlyTheAgentRuntimeCanConstructSessionsAndSendModelRequests()
    {
        const BindingFlags members = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
        Assert.IsTrue(typeof(AgentSession).GetConstructors(members).All(constructor => constructor.IsPrivate));
        Assert.IsTrue(typeof(AgentSession).GetMethod("Complete", members)!.IsPrivate);
        Assert.IsTrue(typeof(AgentSession).GetMethod("CompleteResponses", members)!.IsPrivate);
        Assert.IsNull(typeof(ModelClient).GetMethod("Complete", members));

        var core = Path.Combine(TestWorkspace.Root, "src", "MiniRP.Core");
        var allowed = new HashSet<string> { "AgentSession.Factory.cs", "AgentSession.Model.cs", "AgentSession.Responses.cs" };
        foreach (var source in Directory.EnumerateFiles(core, "*.cs"))
        {
            var name = Path.GetFileName(source);
            if (allowed.Contains(name)) continue;
            var text = File.ReadAllText(source);
            Assert.IsFalse(Regex.IsMatch(text, @"\b(?:new\s+AgentSession|ModelEvents\s*\.\s*Read)\s*\(", RegexOptions.CultureInvariant),
                $"{name} bypasses the agent session factory or model transport.");
        }
    }

    [TestMethod]
    public async Task RecordsModelUsageAndRunDurationWithoutChangingTheReplay()
    {
        var requests = new List<JsonObject>();
        var trace = new List<JsonObject>();
        var usage = """{"prompt_tokens":2400,"prompt_cache_hit_tokens":1800,"completion_tokens":42,"completion_tokens_details":{"reasoning_tokens":0}}""";
        HostPort? port = null;
        port = new(request =>
        {
            if (request.GetString("kind") != "http_request") return;
            requests.Add(JsonValues.ParseObject(request.GetString("body")));
            port!.Reply(new() { ["id"] = request.GetString("id"), ["done"] = true,
                ["data"] = "data: {\"choices\":[{\"delta\":{\"content\":\"Reply.\"}}]}\n\ndata: {\"usage\":" + usage + "}\n\n" });
        });
        var model = new ModelClient(port, () => new("fixture", "Fixture", "openai", ProviderEndpoint.Parse("http://fixture.invalid")!, "", "fixture"));
        using var session = TestAgentSession.Open("temporary", ":memory:", model, trace.Add);
        await session.Run("Follow the fixture.", "First input.", CancellationToken.None);
        await session.Run("Follow the fixture.", "Second input.", CancellationToken.None);

        var firstPrompt = requests[0].GetArray("messages");
        var nextPrompt = requests[1].GetArray("messages");
        Assert.IsTrue(firstPrompt.Zip(nextPrompt).All(pair => JsonNode.DeepEquals(pair.First, pair.Second)));
        Assert.IsTrue(JsonNode.DeepEquals(requests[0]["tools"], requests[1]["tools"]));
        var metrics = trace.Last(item => item.GetString("kind") == "turn_end").GetObject("metrics");
        var measured = metrics.GetObject("usage");
        Assert.AreEqual(2400, measured.GetInt32("input_tokens"));
        Assert.AreEqual(1800, measured.GetInt32("cached_input_tokens"));
        Assert.AreEqual(42, measured.GetInt32("output_tokens"));
        Assert.AreEqual(0, measured["reasoning_tokens"]!.GetValue<int>());
        Assert.IsNull(metrics["first_reasoning_ms"]);
        Assert.IsNotNull(metrics["first_text_ms"]);
        var records = session.Db.Query("SELECT content FROM entries WHERE key GLOB ?", AgentRun.Prefix + "runs/*");
        Assert.HasCount(2, records);
        Assert.IsTrue(records.Select(row => JsonValues.ParseObject(row["content"]))
            .All(run => run.GetInt32("model_requests") == 1 && run["elapsed_ms"] is not null));
        Assert.HasCount(2, session.Db.Query("SELECT key FROM entries WHERE key GLOB ?", AgentRun.Measurements + "*"));
    }

    [TestMethod]
    public void ModelUsagePreservesPartialProviderReportsAndUnknownCounts()
    {
        var anthropic = default(ModelUsage)
            .Observe("anthropic", JsonValues.ParseObject("""{"usage":{},"message":{"usage":{"input_tokens":100}}}"""))
            .Observe("anthropic", JsonValues.ParseObject("""{"usage":{"cache_read_input_tokens":800,"cache_creation_input_tokens":100}}"""))
            .Observe("anthropic", JsonValues.ParseObject("""{"usage":{"output_tokens":60,"output_tokens_details":{"thinking_tokens":19}}}"""));
        Assert.AreEqual(new ModelUsage(1000, 800, 100, 60, 19), anthropic);
        var gemini = default(ModelUsage)
            .Observe("gemini", JsonValues.ParseObject("""{"usageMetadata":{"promptTokenCount":900,"cachedContentTokenCount":0,"candidatesTokenCount":20}}"""))
            .Observe("gemini", JsonValues.ParseObject("""{"usageMetadata":{"thoughtsTokenCount":8}}"""));
        Assert.AreEqual(new ModelUsage(900, 0, null, 28, 8), gemini);
        var responses = default(ModelUsage).Observe("responses", JsonValues.ParseObject("""{"usage":{"input_tokens":800,"input_tokens_details":{"cached_tokens":0},"output_tokens":50,"output_tokens_details":{"reasoning_tokens":30}}}"""));
        Assert.AreEqual(new ModelUsage(800, 0, null, 50, 30), responses);
    }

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
                    Program("unknown", """return await api.Skills.inspect("unknown");"""),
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

    [TestMethod]
    [DataRow("temporary", false)]
    [DataRow("temporary", true)]
    [DataRow("plugin-generation", false)]
    [DataRow("plugin-generation", true)]
    public async Task LongToolRunsFinishOrHonorCancellation(string role, bool cancel)
    {
        using var scripts = new PluginScripts();
        const int steps = 64;
        var executed = 0;
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        HostPort? port = null;
        port = new(request =>
        {
            if (ExtensionTestFixtures.Script(port!, scripts, request)) return;
            if (request.GetString("kind") != "http_request") return;
            var delta = executed == steps ? new JsonObject { ["content"] = "Done." } : new JsonObject
            {
                ["tool_calls"] = new JsonArray(ExtensionTestFixtures.CodeCall("advance", new(),
                    JsonValues.ParseObject(request.GetString("body")), "step-" + executed))
            };
            var response = new JsonObject { ["choices"] = new JsonArray(new JsonObject { ["delta"] = delta }) };
            port!.Reply(new() { ["id"] = request.GetString("id"), ["data"] = "data: " + JsonValues.Serialize(response) + "\n\n",
                ["done"] = true });
        });
        var model = new ModelClient(port, () => new("fixture", "Fixture", "openai", ProviderEndpoint.Parse("http://fixture.invalid")!, "", "fixture",
            ContextWindow: 128000));
        using var session = TestAgentSession.Open(role, ":memory:", model, _ => { });
        var skill = new AgentSkill("Fixture", "Advance the task.", new JsonArray(Tools.Define("advance", "Advance the task.")),
            (_, _, _) =>
            {
                Assert.IsLessThanOrEqualTo(steps, ++executed);
                // Bound stalls per step. The test exercises 64 complete V8 calls
                // and explicit cancellation, independent of host throughput.
                if (cancel && executed == steps) cancellation.Cancel();
                else cancellation.CancelAfter(TimeSpan.FromSeconds(15));
                return Task.FromResult<JsonNode?>(JsonValue.Create("Advanced."));
            }, Required: true);
        Task<JsonObject> Run() => session.Run("Instructions.", "Run the task.", skill, cancellation.Token);
        if (cancel) await Assert.ThrowsExactlyAsync<OperationCanceledException>(Run);
        else Assert.AreEqual("Done.", (await Run()).GetString("content"));
        Assert.AreEqual(steps, executed);
    }

    [TestMethod]
    [DataRow("chat")]
    [DataRow("media-description")]
    [DataRow("env")]
    [DataRow("preset")]
    [DataRow("temporary")]
    [DataRow("model-help")]
    [DataRow("plugin-generation")]
    public async Task CancelledStreamingReplyIsAvailableToTheNextRequest(string role)
    {
        const string input = "The first request.";
        const string partial = "The displayed reply before stopping.";
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        JsonArray? nextPrompt = null;
        var requests = 0;
        HostPort? port = null;
        port = new(request =>
        {
            if (request.GetString("kind") != "http_request") return;
            var first = ++requests == 1;
            if (!first) nextPrompt = JsonValues.ParseObject(request.GetString("body")).GetArray("messages");
            var content = first ? partial : "The next reply.";
            var delta = new JsonObject { ["content"] = content };
            if (first) delta["reasoning_content"] = "Unfinished reasoning";
            var response = new JsonObject { ["choices"] = new JsonArray(new JsonObject { ["delta"] = delta }) };
            port!.Reply(new()
            {
                ["id"] = request.GetString("id"), ["data"] = "data: " + JsonValues.Serialize(response) + "\n\n",
                ["done"] = !first
            });
        });
        var model = new ModelClient(port, () => new("fixture", "Fixture", "openai", ProviderEndpoint.Parse("http://fixture.invalid")!, "", "fixture"));
        using var session = TestAgentSession.Open(role, ":memory:", model, item =>
        {
            if (item.GetString("kind") == "delta" && item.GetString("text") == partial)
                cancellation.Cancel();
        });
        await Assert.ThrowsExactlyAsync<OperationCanceledException>(() =>
            session.Run("Instructions.", input, cancellation.Token));
        var saved = AgentSession.ReadHistory(session.Db);
        CollectionAssert.AreEqual(new[] { input, partial }, saved.Select(item => item.GetString("content")).ToArray());
        Assert.IsFalse(session.HasAssistantReply, "An interrupted bootstrap reply must remain eligible for recovery.");
        Assert.IsFalse(JsonValues.Serialize(saved).Contains("Unfinished reasoning", StringComparison.Ordinal));
        await session.Run("Instructions.", "Please continue.", CancellationToken.None);
        Assert.IsNotNull(nextPrompt);
        CollectionAssert.AreEqual(new[] { input, partial, "Please continue." }, nextPrompt
            .Where(item => item.GetString("role") is "user" or "assistant").Select(item => item.GetString("content")).ToArray());
    }

    [TestMethod]
    [DataRow(false, false, 271)]
    [DataRow(false, true, 353)]
    [DataRow(true, false, 733)]
    [DataRow(true, true, 941)]
    public void SeededInboxSignalsMatchFinishAndGenerationCancellation(bool keepOpen, bool interruptGeneration, int seed)
    {
        using var db = new MemoryDb(":memory:");
        var random = new Random(seed);
        var accepted = 0;
        for (var run = 0; run < 16; run++)
        {
            var inbox = new TurnInbox("room", "chat", _ => null, keepOpen: keepOpen, interruptGeneration: interruptGeneration);
            inbox.Bind(db);
            var open = true;
            var signaled = false;
            for (var step = 0; step < 24; step++)
            {
                switch (random.Next(6))
                {
                    case 0:
                        var interrupt = random.Next(2) == 0;
                        try
                        {
                            var generation = inbox.BeginGeneration(default);
                            Assert.ThrowsExactly<InvalidOperationException>(() => inbox.BeginGeneration(default));
                            Assert.AreEqual(interruptGeneration && signaled, generation.IsCancellationRequested);
                            Assert.AreEqual(open, inbox.SignalInput(interrupt));
                            Assert.AreEqual(interruptGeneration && signaled || open && (interruptGeneration || interrupt),
                                generation.IsCancellationRequested);
                            signaled |= open;
                        }
                        finally { inbox.EndGeneration(); }
                        break;
                    case 1:
                        var selectedRoom = random.Next(2) == 0;
                        var posted = inbox.TryPost(selectedRoom ? "room" : "other", "chat", new() { ["text"] = "Fixture input" });
                        Assert.AreEqual(open && selectedRoom, posted);
                        if (posted) accepted++;
                        signaled |= posted;
                        break;
                    case 2:
                        inbox.ClearInputSignal();
                        signaled = false;
                        break;
                    case 3:
                        Assert.AreEqual(!signaled, inbox.TryFinish());
                        if (!signaled && !keepOpen) open = false;
                        break;
                    case 4:
                        inbox.Complete();
                        open = false;
                        break;
                    case 5:
                        Assert.AreEqual(open, inbox.SignalInput());
                        signaled |= open;
                        break;
                }
            }
        }
        Assert.HasCount(accepted, SessionNotifications.Pending(db).ToArray());
    }

    [TestMethod]
    public void LegacySessionHistoryAssetUrlsMigrateWithAnAtomicRecoveryCopy()
    {
        using var db = new MemoryDb(":memory:");
        const string href = "minirp://assets/test.fixture/guide";
        var history = new JsonArray(new JsonObject
        {
            ["role"] = "user", ["content"] = "Fixture",
            ["attachments"] = new JsonArray(new JsonObject { ["url"] = href, ["mime"] = "text/plain" })
        }).ToJsonString();
        db.WriteInternal(("_context/history", history));
        var read = AgentSession.ReadHistory(db);
        Assert.AreEqual(href, AssetUrlValue.Read(read[0].GetArray("attachments")[0]!["url"]));
        Assert.AreEqual(history, db.Get("_context/history"));
        read = AgentSession.ReadHistory(db, migrate: true);
        Assert.IsTrue(JsonNode.DeepEquals(read, JsonNode.Parse(db.Get("_context/history")!)));
        var backups = db.Query("SELECT content FROM entries WHERE key GLOB ?", "_context/migration/history-asset-urls/*");
        Assert.AreEqual(history, backups.Single()["content"]);
        AgentSession.ReadHistory(db, migrate: true);
        Assert.HasCount(1, db.Query("SELECT content FROM entries WHERE key GLOB ?", "_context/migration/history-asset-urls/*"));
    }

    [TestMethod]
    public async Task AcceptedSteerPreventsFinishWhileTranscriptCallbacksArePending()
    {
        using var db = new MemoryDb(":memory:");
        var callbackStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseCallback = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var inbox = new TurnInbox("room", "chat", _ => "accepted-steer", queued: _ =>
        {
            callbackStarted.SetResult();
            releaseCallback.Task.GetAwaiter().GetResult();
        });
        inbox.Bind(db);
        var generation = inbox.BeginGeneration(default);
        var posting = Task.Run(() => inbox.TryPost("room", "chat", new() { ["text"] = "Accepted input." }));
        try
        {
            await callbackStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.IsFalse(inbox.TryFinish(), "The committed input must prevent the current turn from finishing.");
            Assert.IsTrue(generation.IsCancellationRequested);
            Assert.AreEqual("accepted-steer", SessionNotifications.Pending(db).Single().Id);
        }
        finally
        {
            releaseCallback.TrySetResult();
            inbox.EndGeneration();
        }
        Assert.IsTrue(await posting.WaitAsync(TimeSpan.FromSeconds(5)));
        inbox.ClearInputSignal();
        Assert.IsTrue(inbox.TryFinish());
        Assert.IsFalse(inbox.TryPost("room", "chat", new() { ["text"] = "Too late." }));
    }

    [TestMethod]
    public async Task StoppingAfterASteerKeepsTheAcceptedConversationInOrder()
    {
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var inbox = new TurnInbox("", "chat", _ => "steer-fixture");
        var requests = 0;
        HostPort? port = null;
        port = new(request =>
        {
            if (request.GetString("kind") != "http_request") return;
            var text = ++requests == 1 ? "First reply fragment." : "Second reply fragment.";
            var response = new JsonObject
            {
                ["choices"] = new JsonArray(new JsonObject { ["delta"] = new JsonObject { ["content"] = text } })
            };
            port!.Reply(new()
            {
                ["id"] = request.GetString("id"), ["data"] = "data: " + JsonValues.Serialize(response) + "\n\n"
            });
        });
        var model = new ModelClient(port, () => new("fixture", "Fixture", "openai", ProviderEndpoint.Parse("http://fixture.invalid")!, "", "fixture"));
        using var session = TestAgentSession.Open("chat", ":memory:", model, item =>
        {
            if (item.GetString("kind") != "delta") return;
            if (item.GetString("text") == "First reply fragment.")
                Assert.IsTrue(inbox.TryPost("", "chat", new() { ["text"] = "An accepted steer." }));
            else
                cancellation.Cancel();
        });
        session.Inbox = inbox;
        await Assert.ThrowsExactlyAsync<OperationCanceledException>(() =>
            session.Run("Instructions.", "Start the reply.", cancellation.Token));
        session.CompleteInbox();
        session.Receive("steer-fixture", "An accepted steer.");
        CollectionAssert.AreEqual(
            new[] { "Start the reply.", "First reply fragment.", "An accepted steer.", "Second reply fragment." },
            AgentSession.ReadHistory(session.Db).Select(item => item.GetString("content")).ToArray());
    }

    [TestMethod]
    public void ClosingASessionInboxRetainsQueuedInputAndRejectsNewInput()
    {
        var model = new ModelClient(new HostPort(_ => { }), () => new("fixture", "Fixture", "openai", ProviderEndpoint.Parse("http://fixture.invalid")!, "", "fixture"));
        using var session = TestAgentSession.Open("temporary", ":memory:", model, _ => { });
        var inbox = new TurnInbox("", "temporary", _ => null);
        session.Inbox = inbox;
        Assert.IsTrue(inbox.TryPost("", "temporary", new() { ["text"] = "Queued follow-up" }));
        session.CompleteInbox();
        Assert.IsFalse(inbox.TryPost("", "temporary", new() { ["text"] = "Too late" }));
        Assert.IsNull(session.Inbox);
        Assert.AreEqual("Queued follow-up", session.PendingSteers().Single().Input.GetString("content"));
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task ADrainedSteerIsRetainedExactlyOnceEvenWhenTheModelFails(bool fail)
    {
        using var scripts = new PluginScripts();
        var inbox = new TurnInbox("", "temporary", _ => "room-fixture");
        var requests = 0;
        HostPort? port = null;
        port = new(request =>
        {
            if (ExtensionTestFixtures.Script(port!, scripts, request)) return;
            if (request.GetString("kind") != "http_request") return;
            if (++requests > 1 && fail)
            {
                port!.Reply(new() { ["id"] = request.GetString("id"), ["error"] = "Model unavailable.", ["done"] = true });
                return;
            }
            var response = requests == 1
                ? FixtureCall("queueSteer", "step")
                : """{"choices":[{"delta":{"content":"Done."}}]}""";
            port!.Reply(new() { ["id"] = request.GetString("id"), ["data"] = "data: " + response + "\n\n", ["done"] = true });
        });
        var model = new ModelClient(port, () => new("fixture", "Fixture", "openai", ProviderEndpoint.Parse("http://fixture.invalid")!, "", "fixture"));
        using var session = TestAgentSession.Open("temporary", ":memory:", model, _ => { });
        session.Inbox = inbox;
        var skill = new AgentSkill("Fixture", "Queue a new instruction.", new JsonArray(Tools.Define("queueSteer", "Queue the input.")),
            (_, _, _) =>
            {
                Assert.IsTrue(inbox.TryPost("", "temporary", new() { ["text"] = "Keep the exact steer." }));
                return Task.FromResult<JsonNode?>(JsonValue.Create("Queued"));
            }, Required: true);
        Task Run() => session.Run("Instructions.", "Original task.", skill, CancellationToken.None);
        if (fail) await Assert.ThrowsExactlyAsync<IOException>(Run);
        else await Run();
        Assert.AreEqual(2, requests);
        session.CompleteInbox();
        if (fail)
        {
            Assert.AreEqual("Keep the exact steer.", session.PendingSteers().Single(item => item.Id == "room-fixture").Input.GetString("content"));
            Assert.IsFalse(AgentSession.ReadHistory(session.Db).Any(message => message.GetString("_inbox_id") == "room-fixture"));
            return;
        }
        session.Receive("room-fixture", "Duplicate from the Room log.");
        var saved = AgentSession.ReadHistory(session.Db);
        Assert.AreEqual(1, saved.Count(item => item.GetString("content") == "Keep the exact steer."));
        Assert.IsFalse(saved.Any(item => item.GetString("content") == "Duplicate from the Room log."));
    }

    [TestMethod]
    [DataRow(false, false)]
    [DataRow(true, false)]
    [DataRow(false, true)]
    public async Task DurableSteerWaitsForTheDeclaredToolResult(bool subagentReply, bool synchronousTool)
    {
        using var scripts = new PluginScripts();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var output = "Completed fixture work.\n" + new string('x', 16_000);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var resume = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var processed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var requests = new List<JsonArray>();
        HostPort? port = null;
        port = new(request =>
        {
            if (ExtensionTestFixtures.Script(port!, scripts, request)) return;
            if (request.GetString("kind") != "http_request") return;
            requests.Add(JsonValues.ParseObject(request.GetString("body")).GetArray("messages"));
            var response = requests.Count switch
            {
                1 => FixtureCall("waitForWork", "work"),
                2 => FixtureCall("lookup", "fast"),
                3 => """{"choices":[{"delta":{"content":"The lookup returned 917."}}]}""",
                _ => """{"choices":[{"delta":{"content":"The tool has finished."}}]}"""
            };
            port!.Reply(new() { ["id"] = request.GetString("id"), ["data"] = "data: " + response + "\n\n", ["done"] = true });
            if (requests.Count == 3) processed.TrySetResult();
        });
        using var session = TestAgentSession.Open("chat", ":memory:",
            new(port, () => new Provider("fixture", "Fixture", "openai", ProviderEndpoint.Parse("http://fixture.invalid")!, "", "fixture")), _ => { });
        if (!subagentReply) session.Inbox = new TurnInbox("", "chat", _ => null, interruptGeneration: false);
        var skill = new AgentSkill("Fixture", "Wait for a background operation.", new(Tools.Define("waitForWork", "Wait for work."), Tools.Define("lookup", "Read the fixture value.")),
            async (name, _, token) =>
            {
                if (name == "lookup") return JsonValue.Create("917");
                started.TrySetResult();
                if (synchronousTool) resume.Task.Wait(token);
                else await resume.Task.WaitAsync(token);
                return JsonValue.Create(output);
            }, Required: true);
        var turn = session.Run("Instructions.", "Start work.", skill, deadline.Token);
        await started.Task.WaitAsync(deadline.Token);
        const string message = "New message while the tool runs.";
        if (subagentReply)
        {
            using var worker = TestAgentSession.Open("temporary", ":memory:",
                new(port, () => new Provider("fixture", "Fixture", "openai", ProviderEndpoint.Parse("http://fixture.invalid")!, "", "fixture")), _ => { });
            var tool = new AgentSkill.Turn([session.RepliesFrom(worker)]);
            var receipt = await tool.Invoke("sendMessage", new() { ["to"] = "ChatAgent", ["text"] = message }, deadline.Token);
            Assert.IsTrue(receipt.GetBoolean("accepted"));
            Assert.AreEqual("ChatAgent", receipt.GetString("to"));
        }
        else session.QueueSteer("fixture-steer", new() { ["role"] = "user", ["content"] = message });
        Assert.IsFalse(turn.IsCompleted);
        Assert.HasCount(1, requests);
        resume.TrySetResult();
        await processed.Task.WaitAsync(deadline.Token);
        await turn.WaitAsync(deadline.Token);
        Assert.HasCount(3, requests);
        Assert.IsTrue(requests[1].Any(input => input.GetString("content").Contains(message, StringComparison.Ordinal)));
        if (subagentReply) Assert.IsTrue(requests[1].Any(input => input.GetString("content").Contains("TemporaryAgent", StringComparison.Ordinal)));
        var result = requests[1].Single(message => message.GetString("tool_call_id") == "work");
        Assert.AreEqual(output, result.GetString("content"));
        Assert.IsTrue(requests[2].Any(item => item.GetString("tool_call_id") == "fast" && JsonValues.GetText(JsonNode.Parse(item.GetString("content"))) == "917"));
        Assert.IsFalse(session.PendingSteers().Any());
    }

    [TestMethod]
    public async Task ToolResultBudgetUsesTheRouteBoundAtTheStartOfTheTurn()
    {
        using var scripts = new PluginScripts();
        var root = ExtensionTestFixtures.NewRoot();
        var provider = new Provider("fixture", "Fixture", "openai", ProviderEndpoint.Parse("http://fixture.invalid")!, "", "first",
            ContextWindow: 12000, MaxOutput: 1024, CompactAt: 4000, BackgroundCompaction: false);
        var bodies = new List<JsonObject>();
        HostPort? port = null;
        port = new(request =>
        {
            if (ExtensionTestFixtures.Script(port!, scripts, request)) return;
            if (request.GetString("kind") != "http_request") return;
            bodies.Add(JsonValues.ParseObject(request.GetString("body")));
            var response = bodies.Count == 1
                ? FixtureCall("updateModel", "route")
                : """{"choices":[{"delta":{"content":"Done."}}]}""";
            port!.Reply(new() { ["id"] = request.GetString("id"), ["data"] = "data: " + response + "\n\n", ["done"] = true });
        });
        await using var runtime = new PluginRuntime(root, port, _ => { }, (_, _, _, _, _) => throw new NotSupportedException());
        var factory = new AgentSession.Factory(port, runtime, Path.Combine(root, "attachments"), () => "");
        using var session = factory.Open(AgentTemplate.BuiltIn("temporary"), Path.Combine(root, "session.sqlite"), () => provider, () => new(), _ => { });
        var output = new string('x', 3500);
        var skill = new AgentSkill("Fixture", "Change the configured model.", new JsonArray(Tools.Define("updateModel", "Update the route.")),
            (_, _, _) =>
            {
                provider = provider with { Model = "next", ContextWindow = 128000, CompactAt = 0 };
                return Task.FromResult<JsonNode?>(JsonValue.Create(output));
            }, Required: true);
        await session.Run("Instructions.", "Start.", skill, CancellationToken.None);
        Assert.AreEqual("first", bodies[1].GetString("model"));
        var projected = bodies[1].GetArray("messages").Single(item => item.GetString("tool_call_id") == "route").GetString("content");
        var url = AssetUrlValue.Read(JsonValues.ParseObject(projected)["assetUrl"]);
        Assert.IsTrue(AgentAssetStorage.IsUrl(url), projected);
        var asset = session.Assets!.Open(url, new());
        using var reader = new StreamReader(new AssetStream(asset, default));
        Assert.AreEqual(output, await reader.ReadToEndAsync());
    }

    private static string FixtureCall(string tool, string id) => JsonValues.Serialize(new JsonObject
    {
        ["choices"] = new JsonArray(new JsonObject { ["delta"] = new JsonObject
        {
            ["tool_calls"] = new JsonArray(ExtensionTestFixtures.CodeCall(tool, new(), id: id))
        } })
    });

}
