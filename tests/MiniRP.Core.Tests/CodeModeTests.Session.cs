using System.Text.Json.Nodes;
using MiniRP.Desktop;

namespace MiniRP.Core.Tests;

public sealed partial class CodeModeTests
{
    [TestMethod]
    public async Task IndependentPromiseCanResumeAndReleaseAnotherWaitInOneExec()
    {
        using var scripts = new PluginScripts();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        HostPort? port = null;
        port = new(item => Assert.IsTrue(ExtensionTestFixtures.Script(port!, scripts, item, timeout.Token)));
        var finish = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = new List<string>();
        var skill = new AgentSkill("Fixture", "Test", new JsonArray(Tools.Define("step", "Run a step")),
            (_, _, _) => Task.FromResult<JsonNode?>(null));
        var turn = new AgentSkill.Turn([skill], ["Fixture"]);
        var value = await CodeMode.Run(port, """
            const worker = await api.Skills.open("Fixture");
            const report = worker.step({op: "wait"});
            const ticket = await worker.step({op: "start"});
            await worker.step({op: ticket});
            return await report;
            """, turn.CodeSkills(), async (_, _, input, _, ct) =>
        {
            var op = input.GetString("op");
            calls.Add(op);
            if (op == "start") return JsonValue.Create("finish");
            if (op == "finish") finish.SetResult();
            if (op == "wait") await finish.Task.WaitAsync(ct);
            return JsonValue.Create("done");
        }, timeout.Token);
        Assert.AreEqual("done", value!.GetValue<string>());
        CollectionAssert.AreEqual(new[] { "wait", "start", "finish" }, calls);
    }

    [TestMethod]
    public async Task ReplacingSignerCannotRetargetSavedClosuresOrActivation()
    {
        using var scripts = new PluginScripts();
        using var db = new MemoryDb(":memory:");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        HostPort? port = null;
        port = new(item => Assert.IsTrue(ExtensionTestFixtures.Script(port!, scripts, item, timeout.Token)));
        const string url = "minirp://skills/dev.fixture/Example";
        AgentSkill Skill(string owner) => new(url, "Test", new JsonArray(Tools.Define("echo", "Echo")),
            (_, _, _) => Task.FromResult<JsonNode?>(null))
            { ResourceOwner = owner, Symbol = "Example", PublicUrl = url };
        var original = Skill("dev.fixture.a");
        var replacement = Skill("dev.fixture.b");
        var first = new AgentSkill.Turn([original], [original.BindingId]);
        var saved = first.SavedActivations.ToArray();
        Assert.IsTrue(new AgentSkill.Turn([original], saved).ActiveNames.Contains(url));
        var next = new AgentSkill.Turn([replacement], saved);
        Assert.IsFalse(next.ActiveNames.Contains(url));
        await next.Invoke("activateSkill", new() { ["names"] = new JsonArray(SkillUrl.Write(url)) }, default);
        next = new AgentSkill.Turn([replacement], next.SavedActivations);
        var calls = 0;
        Task<JsonNode?> Eval(AgentSkill.Turn turn, string code) => CodeMode.Run(port, code, turn.CodeSkills(),
            (_, _, _, _, _) => Task.FromResult<JsonNode?>(JsonValue.Create(++calls)), timeout.Token, database: db);
        await Eval(first, """
            const retained = (await api.Skills.open({type:'skill',href:'minirp://skills/dev.fixture/Example'})).echo;
            const local = 42;
            return await retained({});
            """);
        var result = await Eval(next, """
            let denied = false;
            try { await retained({}); } catch { denied = true; }
            const current = await api.Skills.open({type:'skill',href:'minirp://skills/dev.fixture/Example'});
            return [denied, local, await current.echo({})];
            """);
        Assert.AreEqual("[true,42,2]", result!.ToJsonString());
        Assert.AreEqual(2, calls);
    }

    [TestMethod]
    public async Task RestoredClosuresReadOnlyTheCurrentExecutionAndDirectCaller()
    {
        using var scripts = new PluginScripts();
        using var db = new MemoryDb(":memory:");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        HostPort? port = null;
        port = new(item => Assert.IsTrue(ExtensionTestFixtures.Script(port!, scripts, item, timeout.Token)));
        var first = HarnessExecution.Agent("fixture", "chat") with { Upstream = HarnessExecution.Host() };
        var second = HarnessExecution.Agent("fixture", "chat") with { Upstream = HarnessExecution.Agent("peer", "env") };
        var executions = new HashSet<string>(StringComparer.Ordinal);
        foreach (var current in new[] { first, first, second })
        {
            using var scope = current.Enter();
            var code = (executions.Count == 0 ? "const identity = () => api.Harness;" : "") + """
                var info = identity();
                return [info.selfUUID, info.execution, info.callerUUID, info.callerExecution,
                    (await info.getCaller()).kind, (await info.getExecution()).uuid];
                """;
            var result = await CodeMode.Run(port, code, new(), (_, _, _, _, _) => throw new AssertFailedException(),
                timeout.Token, database: db);
            var values = result!.AsArray().Select(item => JsonValues.GetText(item)).ToArray();
            Assert.IsTrue(WorkspaceIds.IsValid(values[1]));
            Assert.AreNotEqual(current.Id, values[1]);
            Assert.IsTrue(executions.Add(values[1]));
            CollectionAssert.AreEqual(new[] { current.Subject, current.Subject, current.Id, current.Kind, current.Subject },
                new[] { values[0], values[2], values[3], values[4], values[5] });
            Assert.AreSame(current, HarnessExecution.Current);
        }
        Assert.AreEqual(first.Subject, second.Subject);
        Assert.AreNotEqual(first.Id, second.Id);
        Assert.IsNull(HarnessExecution.Current);
    }

    [TestMethod]
    public async Task SessionClosuresSurviveReopenAndDivergeAfterSnapshot()
    {
        using var scripts = new PluginScripts();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        HostPort? port = null;
        port = new(item => Assert.IsTrue(ExtensionTestFixtures.Script(port!, scripts, item, timeout.Token)));
        Task<JsonNode?> Eval(MemoryDb db, string code) => CodeMode.Run(port, code, new(),
            (_, _, _, _, _) => throw new AssertFailedException(), timeout.Token, database: db);
        var root = Directory.CreateTempSubdirectory("minirp-code-mode-");
        try
        {
            var path = Path.Combine(root.FullName, "session.sqlite");
            var fork = Path.Combine(root.FullName, "fork.sqlite");
            using (var db = new MemoryDb(path))
            {
                await Eval(db, "let n = 1; const add = x => n += x; return add(2);");
                db.SnapshotSession(fork);
            }
            using var parent = new MemoryDb(path);
            using var child = new MemoryDb(fork);
            Assert.AreEqual("7", (await Eval(parent, "return add(4);"))!.ToJsonString());
            Assert.AreEqual("5", (await Eval(child, "return add(2);"))!.ToJsonString());
            Assert.AreEqual("8", (await Eval(parent, "return add(1);"))!.ToJsonString());
        }
        finally { root.Delete(true); }
    }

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
                    const tasks = await api.Outbox.listTasks();
                    const self = tasks.find(task => task.kind === "exec" && task.status === "running");
                    if (!self) throw new Error("missing running exec task");
                    return await Promise.all([
                      (await api.Skills.open('Fixture')).waitForever({}),
                      self.controller.cancel()
                    ]);
                    """ });
            }
            else
            {
                childStatus = session!.Db.Query("SELECT content FROM entries WHERE key GLOB ?", AgentRun.Calls + "*")
                    .Select(row => JsonValues.ParseObject(row["content"]))
                    .Single(row => row.GetString("name") == "waitForever").GetString("status");
                delta = new() { ["content"] = "Cancellation checked." };
            }
            var response = new JsonObject { ["choices"] = new JsonArray(new JsonObject { ["delta"] = delta }) };
            port!.Reply(new() { ["id"] = item.GetString("id"), ["done"] = true,
                ["data"] = "data: " + JsonValues.Serialize(response) + "\n\n" });
        });
        var provider = new Provider("fixture", "Fixture", "openai", ProviderEndpoint.Parse("http://fixture.invalid")!, "", "fixture");
        using (session = TestAgentSession.Open("chat", ":memory:", new ModelClient(port, () => provider), _ => { }, () =>
        [
            new AgentSkill("Fixture", "Cancellation fixture.", new(Tools.Define("waitForever", "Wait for cancellation.")),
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
            try { await (await api.Skills.open('probe')).fail({ step: 1 }); } catch (issue) {
                if (issue.toolResult.diagnostic.step !== 1) throw issue;
            }
            return await (await api.Skills.open('probe')).fail({ step: 2 });
            """, skills, (_, _, args, _, _) => throw new CodeMode.CallFailure(new JsonObject
            {
                ["error"] = "Rejected by host", ["diagnostic"] = args.DeepClone()
            }), CancellationToken.None);
        Assert.AreEqual(2, result.GetObject("diagnostic").GetInt32("step"));

        var stored = await CodeMode.Run(port, """
            const record = await (await api.Skills.open('probe')).fail({});
            return record.diagnostic.step + 1;
            """, skills, (_, _, _, _, _) => Task.FromResult<JsonNode?>(new JsonObject
            {
                ["error"] = "User data", ["diagnostic"] = new JsonObject { ["step"] = 2 }
            }), CancellationToken.None);
        Assert.AreEqual("3", stored?.ToJsonString());

        var command = await CodeMode.Run(port, "return await (await api.Skills.open('probe')).fail({});", skills,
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
}
