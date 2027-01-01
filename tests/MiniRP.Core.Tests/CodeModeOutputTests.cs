using System.Text.Json.Nodes;
using MiniRP.Desktop;

namespace MiniRP.Core.Tests;

[TestClass]
public sealed class CodeModeOutputTests
{
    private sealed class Fixture : IDisposable
    {
        private readonly CancellationTokenSource timeout = new(TimeSpan.FromSeconds(60));
        internal HostPort Port { get; }
        internal PluginScripts Scripts { get; }
        internal CancellationToken Token => timeout.Token;

        internal Fixture()
        {
            HostPort? port = null;
            Scripts = new PluginScripts(message => port!.ScriptOutput(message));
            port = new HostPort(item => Assert.IsTrue(ExtensionTestFixtures.Script(port!, Scripts, item, timeout.Token)));
            Port = port;
        }

        internal Task<JsonNode?> Run(string code, ExecOutput? output = null, MemoryDb? database = null,
            AgentSkill.Turn? turn = null, Func<string, string, JsonObject, CancellationToken, Task<JsonNode?>>? invoke = null,
            CodeMode.RunVm? vm = null)
        {
            invoke ??= (_, _, _, _) => throw new AssertFailedException("Unexpected tool call.");
            return CodeMode.Run(Port, code, turn?.CodeSkills() ?? new(), (skill, name, args, _, ct) => invoke(skill, name, args, ct),
                Token, active: turn, database: database, runVm: vm, output: output);
        }

        internal static AgentSkill.Turn FixtureTurn() => new([
            new AgentSkill("Fixture", "Test service",
                new(Tools.Define("step", "Run a step"), Tools.Define("fail", "Fail a step")),
                (_, _, _) => Task.FromResult<JsonNode?>(null), Required: true)
            { PublicUrl = "minirp://skills/test.fixture/Fixture" }
        ]);

        public void Dispose()
        {
            timeout.Dispose();
            Scripts.Dispose();
        }
    }

    private static List<JsonObject> Blocks(ExecOutput output) =>
        output.Read(0, 4096).Blocks.Cast<JsonObject>().ToList();

    private static void AssertLog(JsonObject block, string type, string text)
    {
        Assert.AreEqual(type, block.GetString("type"), block.ToJsonString());
        Assert.AreEqual(text, block.GetString("text"), block.ToJsonString());
        Assert.AreEqual(2, block.Count, block.ToJsonString());
    }

    private static List<string> Lines(string jsonl) =>
        jsonl.Split('\n', StringSplitOptions.RemoveEmptyEntries).ToList();

    [TestMethod]
    public async Task ConsoleBlocksAreOrderedAndReadableIncrementallyDuringExecution()
    {
        using var fixture = new Fixture();
        var turn = Fixture.FixtureTurn();
        var output = new ExecOutput("lease-output-1");
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        async Task<JsonNode?> Invoke(string skill, string name, JsonObject args, CancellationToken ct)
        {
            Assert.AreEqual("Fixture", skill);
            Assert.AreEqual("step", name);
            entered.TrySetResult();
            await release.Task.WaitAsync(ct);
            return JsonValue.Create("done");
        }

        var execution = fixture.Run("""
            console.log("before\nline");
            console.info("[warn] literal");
            console.debug("debug text");
            console.warn("warned");
            console.error("errored");
            console.assert(false, "asserted");
            console.assert(true, "hidden");
            const value = await api.Fixture.step({op: "wait"});
            console.group("group text");
            console.groupEnd();
            console.count("hits");
            console.log("after\nline");
            return {value, ok: true};
            """, output, turn: turn, invoke: Invoke);

        await entered.Task.WaitAsync(fixture.Token);
        var partial = await output.ReadAsync(0, 64, fixture.Token);
        Assert.IsFalse(partial.Finished);
        Assert.AreEqual(6, partial.Blocks.Count);
        AssertLog(partial.Blocks[0], ExecOutput.LogVerbose, "before\nline");
        AssertLog(partial.Blocks[1], ExecOutput.LogVerbose, "[warn] literal");
        AssertLog(partial.Blocks[2], ExecOutput.LogVerbose, "[debug] debug text");
        AssertLog(partial.Blocks[3], ExecOutput.LogError, "[warn] warned");
        AssertLog(partial.Blocks[4], ExecOutput.LogError, "[error] errored");
        AssertLog(partial.Blocks[5], ExecOutput.LogError, "[error] Assertion failed: asserted");
        Assert.AreEqual(6, partial.NextCursor);

        release.SetResult();
        var legacy = await execution.WaitAsync(fixture.Token);
        Assert.AreEqual("done", legacy.GetString("value"));
        Assert.IsTrue(legacy.GetBoolean("ok"));

        var final = output.Read(0, 64);
        Assert.IsTrue(final.Finished);
        Assert.AreEqual(10, final.Blocks.Count);
        AssertLog(final.Blocks[6], ExecOutput.LogVerbose, "group text");
        AssertLog(final.Blocks[7], ExecOutput.LogVerbose, "hits: 1");
        AssertLog(final.Blocks[8], ExecOutput.LogVerbose, "after\nline");
        Assert.AreEqual(ExecOutput.ResultKind, final.Blocks[9].GetString("type"));
        Assert.IsTrue(final.Blocks[9]["value"] is JsonObject);
        Assert.AreEqual(2, final.Blocks[9].GetObject("value").Count);
        Assert.AreEqual(10, Lines(output.ReadJsonl(0)).Count);
        Assert.AreEqual(4, output.Read(6, 64).Blocks.Count);
        Assert.AreEqual(2, Lines(output.ReadJsonl(8)).Count);
        var tail = await output.ReadAsync(8, 64, fixture.Token);
        Assert.IsTrue(tail.Finished);
        Assert.AreEqual(2, tail.Blocks.Count);
    }

    [TestMethod]
    public async Task CompletionValuesKeepNullUndefinedFalseZeroTextAndLastExpressionDistinct()
    {
        using var fixture = new Fixture();
        var cases = new (string Code, bool Undefined, Func<JsonObject, bool> Matches)[]
        {
            ("1 + 2", false, block => block["value"]!.GetValue<int>() == 3),
            ("return null;", false, block => block.ContainsKey("value") && block["value"] is null),
            ("return false;", false, block => block["value"]!.GetValue<bool>() == false),
            ("return 0;", false, block => block["value"]!.GetValue<int>() == 0),
            ("return '';", false, block => block.GetString("value") == ""),
            ("return;", true, block => block.GetBoolean("undefined") && !block.ContainsKey("value")),
            ("return undefined;", true, block => block.GetBoolean("undefined") && !block.ContainsKey("value")),
            ("let hidden = 1;", true, block => block.GetBoolean("undefined") && !block.ContainsKey("value")),
        };
        foreach (var item in cases)
        {
            var output = new ExecOutput("lease-" + Guid.NewGuid().ToString("N"));
            await fixture.Run(item.Code, output);
            var blocks = Blocks(output);
            Assert.AreEqual(1, blocks.Count, item.Code);
            Assert.AreEqual(ExecOutput.ResultKind, blocks[0].GetString("type"), item.Code);
            Assert.IsTrue(item.Matches(blocks[0]), item.Code + ": " + blocks[0].ToJsonString());
            Assert.AreEqual(item.Undefined, blocks[0].GetBoolean("undefined"), item.Code);
            Assert.AreEqual(1, Lines(output.ReadJsonl(0)).Count, item.Code);
        }
    }

    [TestMethod]
    public async Task CaughtActionFailurePreservesResultAndUncaughtFailureOrCleanupRemainsTerminal()
    {
        using var fixture = new Fixture();
        var turn = Fixture.FixtureTurn();
        async Task<JsonNode?> Fail(string skill, string name, JsonObject args, CancellationToken ct)
        {
            await Task.Yield();
            ct.ThrowIfCancellationRequested();
            throw new ToolFailure("fixture failure", "fixture_rejected", "execution", "Retry after checking.");
        }

        var caughtOutput = new ExecOutput("caught");
        var caught = await fixture.Run("""
            try { await api.Fixture.fail({}); }
            catch (error) { return error.toolResult?.code ?? error.message; }
            """, caughtOutput, turn: turn, invoke: Fail);
        Assert.AreEqual("fixture_rejected", caught!.GetValue<string>());
        var caughtBlocks = Blocks(caughtOutput);
        Assert.AreEqual(2, caughtBlocks.Count);
        Assert.AreEqual(ExecOutput.ErrorKind, caughtBlocks[0].GetString("type"));
        Assert.AreEqual("caught", caughtBlocks[0].GetString("code"));
        Assert.IsFalse(caughtOutput.Read(0, 1).Finished);
        var issue = caughtBlocks[0].GetObject("diagnostic").GetArray("errors").Single();
        Assert.AreEqual("SkillError", issue.GetString("name"));
        Assert.AreEqual("fixture_rejected", issue.GetString("message"));
        Assert.DoesNotContain("fixture failure", caughtBlocks[0].ToJsonString());
        Assert.AreEqual(ExecOutput.ResultKind, caughtBlocks[1].GetString("type"));
        Assert.AreEqual("fixture_rejected", caughtBlocks[1].GetString("value"));

        var uncaughtOutput = new ExecOutput("uncaught");
        var uncaught = await fixture.Run("""
            console.log("before");
            await api.Fixture.fail({});
            """, uncaughtOutput, turn: turn, invoke: Fail);
        Assert.AreEqual("fixture failure", uncaught.GetString("error"));
        Assert.AreEqual("fixture_rejected", uncaught.GetObject("diagnostic").GetString("code"));
        var uncaughtBlocks = Blocks(uncaughtOutput);
        Assert.AreEqual(2, uncaughtBlocks.Count);
        AssertLog(uncaughtBlocks[0], ExecOutput.LogVerbose, "before");
        Assert.AreEqual(ExecOutput.ErrorKind, uncaughtBlocks[1].GetString("type"));
        Assert.AreEqual("fixture failure", uncaughtBlocks[1].GetString("error"));
        Assert.AreEqual("fixture_rejected", uncaughtBlocks[1].GetObject("diagnostic").GetString("code"));
        Assert.AreEqual("SkillError", uncaughtBlocks[1].GetObject("diagnostic").GetArray("errors").Single().GetString("name"));
        Assert.IsFalse(uncaughtBlocks[1].ContainsKey("value"));

        var thrownOutput = new ExecOutput("thrown");
        var thrown = await Assert.ThrowsExactlyAsync<ToolFailure>(() =>
            fixture.Run("console.warn('careful'); try { throw 'handled'; } catch {} throw new Error('boom');", thrownOutput));
        StringAssert.Contains(thrown.Message, "boom");
        var thrownBlocks = Blocks(thrownOutput);
        Assert.AreEqual(2, thrownBlocks.Count);
        AssertLog(thrownBlocks[0], ExecOutput.LogError, "[warn] careful");
        Assert.AreEqual(ExecOutput.ErrorKind, thrownBlocks[1].GetString("type"));
        StringAssert.Contains(thrownBlocks[1].GetString("error"), "boom");
        Assert.AreEqual("script_error", thrownBlocks[1].GetString("code"));
        CollectionAssert.AreEqual(new[] { "handled", "boom" },
            thrownBlocks[1].GetObject("diagnostic").GetArray("errors").Select(e => e.GetString("message")).ToArray());
        Assert.IsTrue(thrownOutput.IsCompleted);
        Assert.IsTrue(outputFinished(thrownOutput));

        var cleanupOutput = new ExecOutput("cleanup");
        var cleanup = await Assert.ThrowsExactlyAsync<ToolFailure>(() => fixture.Run("""
            using resource = { [Symbol.dispose]() { throw new Error("cleanup exploded"); } };
            return true;
            """, cleanupOutput));
        StringAssert.Contains(cleanup.Message, "cleanup exploded");
        var cleanupBlocks = Blocks(cleanupOutput);
        Assert.AreEqual(1, cleanupBlocks.Count);
        Assert.AreEqual(ExecOutput.ErrorKind, cleanupBlocks[0].GetString("type"));
        StringAssert.Contains(cleanupBlocks[0].GetString("error"), "cleanup exploded");
    }

    private static bool outputFinished(ExecOutput output) => output.Read(0, 1024).Finished;

    [TestMethod]
    public async Task LargeCompletionIsKeptInOutputAndLegacyResultWithoutTruncation()
    {
        using var fixture = new Fixture();
        using var database = new MemoryDb(":memory:");
        var length = 8 * 1024 * 1024 + 17;
        var output = new ExecOutput("large");
        var result = await fixture.Run($"return 'x'.repeat({length});", output, database);
        Assert.AreEqual(length, result!.GetValue<string>().Length);
        var blocks = Blocks(output);
        Assert.AreEqual(1, blocks.Count);
        Assert.AreEqual(length, blocks[0].GetString("value").Length);
        Assert.IsTrue(output.IsCompleted);
        Assert.IsTrue(output.ReadJsonl(0).Length > 8 * 1024 * 1024);
    }

    [TestMethod]
    public async Task OversizedSnapshotReportsExplicitResourceErrorInsteadOfTruncatedSuccess()
    {
        using var fixture = new Fixture();
        using var database = new MemoryDb(":memory:");
        var output = new ExecOutput("resource");
        var failure = await Assert.ThrowsExactlyAsync<ToolFailure>(() =>
            fixture.Run($"const retained = 'x'.repeat({5 * 1024 * 1024}); return 1;", output, database));
        Assert.AreEqual("resource_exhausted", failure.Code);
        StringAssert.Contains(failure.Message, "4194304-byte limit");
        var blocks = Blocks(output);
        Assert.AreEqual(1, blocks.Count);
        Assert.AreEqual(ExecOutput.ErrorKind, blocks[0].GetString("type"));
        Assert.AreEqual("resource_exhausted", blocks[0].GetString("code"));
        Assert.IsFalse(output.Read(0, 8).Blocks.Any(block => block.GetString("type") == ExecOutput.ResultKind));
        Assert.IsNull(database.Get(CodeMode.SessionKey));
    }

    [TestMethod]
    public async Task OutputReaderWakesForIncrementalBlocksAndStopsAtTerminal()
    {
        var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        try
        {
            var output = new ExecOutput("async-reader");
            var waiting = output.ReadAsync(0, 8, timeout.Token);
            Assert.IsFalse(waiting.IsCompleted);
            output.AppendLog(false, "first");
            var first = await waiting.WaitAsync(timeout.Token);
            Assert.IsFalse(first.Finished);
            Assert.AreEqual(1, first.NextCursor);
            AssertLog(first.Blocks[0], ExecOutput.LogVerbose, "first");
            var next = output.ReadAsync(first.NextCursor, 8, timeout.Token);
            Assert.IsFalse(next.IsCompleted);
            output.AppendResult(JsonValue.Create(7), false);
            output.AppendLog(false, "ignored after completion");
            var final = await next.WaitAsync(timeout.Token);
            Assert.IsTrue(final.Finished);
            Assert.AreEqual(1, final.Blocks.Count);
            Assert.AreEqual(ExecOutput.ResultKind, final.Blocks[0].GetString("type"));
            Assert.AreEqual(7, final.Blocks[0].GetInt32("value"));
            Assert.AreEqual(2, output.Count);
            Assert.IsTrue(output.IsCompleted);
        }
        finally { timeout.Dispose(); }
    }

    [TestMethod]
    public async Task EngineDispatchRoutesPluginScriptOutputIntoRegisteredExecOutput()
    {
        await Task.Yield();
        var root = ExtensionTestFixtures.NewRoot();
        await using var engine = new Engine(root, seedDefaultPreset: false);
        var run = WorkspaceIds.New();
        var isolate = WorkspaceIds.New();
        var output = new ExecOutput("dispatch");
        using (engine.Port.RegisterScriptOutput(run, isolate, output))
        {
            engine.Dispatch(new JsonObject
            {
                ["op"] = "plugin_script_output",
                ["run"] = run,
                ["isolate"] = isolate,
                ["stderr"] = true,
                ["text"] = "routed\nline"
            });
        }
        var blocks = Blocks(output);
        Assert.AreEqual(1, blocks.Count);
        AssertLog(blocks[0], ExecOutput.LogError, "routed\nline");
    }

    [TestMethod]
    public async Task HotRunVmCapturesEachExecutionIntoItsOwnOrderedOutput()
    {
        using var fixture = new Fixture();
        using var database = new MemoryDb(":memory:");
        var vm = new CodeMode.RunVm(fixture.Port);
        try
        {
            var first = new ExecOutput("hot-1");
            Assert.AreEqual(1, (await fixture.Run("let n = 1; console.log('first'); try { throw 'first'; } catch {} return n;", first, database, vm: vm))!.GetValue<int>());
            var second = new ExecOutput("hot-2");
            Assert.AreEqual(2, (await fixture.Run("console.log('second'); return ++n;", second, database, vm: vm))!.GetValue<int>());
            var firstBlocks = Blocks(first);
            var secondBlocks = Blocks(second);
            Assert.AreEqual(3, firstBlocks.Count);
            AssertLog(firstBlocks[0], ExecOutput.LogVerbose, "first");
            Assert.AreEqual("first", firstBlocks[1].GetObject("diagnostic").GetArray("errors").Single().GetString("message"));
            Assert.AreEqual(1, firstBlocks[2].GetInt32("value"));
            Assert.AreEqual(2, secondBlocks.Count);
            AssertLog(secondBlocks[0], ExecOutput.LogVerbose, "second");
            Assert.AreEqual(2, secondBlocks[1].GetInt32("value"));
        }
        finally { vm.Close(); }
    }
}
