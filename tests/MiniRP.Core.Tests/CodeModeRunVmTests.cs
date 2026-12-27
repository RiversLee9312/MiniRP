using System.Text.Json.Nodes;
using MiniRP.Desktop;

namespace MiniRP.Core.Tests;

[TestClass]
public sealed class CodeModeRunVmTests
{
    [TestMethod]
    public async Task HotExecutionsRebindIdentityAndRecoverOnlyCommittedState()
    {
        using var fixture = new Fixture();
        var firstCaller = HarnessExecution.Host();
        var first = firstCaller.CreateChild();
        var initial = (await fixture.Execute("""
            let tally = 40;
            const retainedExecution = () => api.Harness.execution;
            const retainedCaller = api.Harness.getCaller;
            return [++tally, retainedExecution(), (await retainedCaller()).execution];
            """, execution: first))!.AsArray();
        Assert.AreEqual(41, initial[0]!.GetValue<int>());
        Assert.AreEqual(first.Id, initial[1]!.GetValue<string>());
        Assert.AreEqual(firstCaller.Id, initial[2]!.GetValue<string>());
        var firstSnapshot = fixture.Database.Get(CodeMode.SessionKey);
        Assert.IsNotNull(firstSnapshot);

        var secondCaller = HarnessExecution.Host();
        var second = secondCaller.CreateChild();
        var next = (await fixture.Execute("return [++tally, retainedExecution(), (await retainedCaller()).execution];",
            execution: second))!.AsArray();
        Assert.AreEqual(42, next[0]!.GetValue<int>());
        Assert.AreEqual(second.Id, next[1]!.GetValue<string>());
        Assert.AreEqual(secondCaller.Id, next[2]!.GetValue<string>());
        CollectionAssert.AreEqual(new[] { false, true }, fixture.Reused.ToArray());
        Assert.IsTrue(fixture.BindingsOnly[1]);

        var secondSnapshot = fixture.Database.Get(CodeMode.SessionKey);
        await Assert.ThrowsExactlyAsync<ToolFailure>(() => fixture.Execute("tally = 900; throw new Error('fixture failure');"));
        Assert.AreEqual(secondSnapshot, fixture.Database.Get(CodeMode.SessionKey));
        Assert.AreEqual(43, (await fixture.Execute("return ++tally;"))!.GetValue<int>());
        Assert.IsFalse(fixture.Reused.Last());

        // A branch or repair may restore a different committed snapshot. The live
        // object must not override that choice, even within the same Agent Run.
        fixture.Database.WriteInternal((CodeMode.SessionKey, firstSnapshot));
        Assert.AreEqual(42, (await fixture.Execute("return ++tally;"))!.GetValue<int>());
        Assert.IsFalse(fixture.Reused.Last());
        Assert.AreEqual(1, fixture.Isolates.Distinct().Count());
        Assert.AreEqual(fixture.Contexts[0], fixture.Contexts[1]);
        Assert.AreNotEqual(fixture.Contexts[1], fixture.Contexts[3]);
        Assert.AreNotEqual(fixture.Contexts[3], fixture.Contexts[4]);
    }

    [TestMethod]
    public async Task CatalogChangeResetAndDirtyIntrinsicsUseThePersistedState()
    {
        using var fixture = new Fixture();
        var catalog = new JsonObject
        {
            ["Fixture"] = new JsonObject { ["methods"] = new JsonArray(new JsonObject { ["name"] = "read" }) }
        };
        await fixture.Execute("let value = 7; return value;", catalog);
        await fixture.Execute("return value;", catalog);
        CollectionAssert.AreEqual(new[] { false, true }, fixture.Reused.ToArray());

        Assert.AreEqual(7, (await fixture.Execute("return value;"))!.GetValue<int>());
        Assert.IsFalse(fixture.Reused.Last());
        await fixture.Execute("Object.prototype.labMarker = 'touched'; return value;");
        Assert.AreEqual("touched", (await fixture.Execute("return ({}).labMarker;"))!.GetValue<string>());
        Assert.IsFalse(fixture.Reused.Last());

        fixture.Database.WriteInternal((CodeMode.SessionKey, null));
        await fixture.Vm.Reset();
        Assert.AreEqual("undefined", (await fixture.Execute("return typeof value;"))!.GetValue<string>());
        Assert.IsFalse(fixture.Reused.Last());
        Assert.AreEqual(1, fixture.Isolates.Distinct().Count());
    }

    [TestMethod]
    public async Task DeferredCommitWaitsForTheOwningToolScope()
    {
        using var fixture = new Fixture();
        await fixture.Execute("let count = 1; return count;", deferCommit: true);
        Assert.IsNotNull(fixture.Database.Get(CodeMode.SessionKey));
        Assert.AreEqual(0, fixture.Commits);
        await fixture.Vm.CommitStaged();
        Assert.AreEqual(1, fixture.Commits);
        Assert.AreEqual(2, (await fixture.Execute("return ++count;"))!.GetValue<int>());
        Assert.IsTrue(fixture.Reused.Last());
        Assert.AreEqual(2, fixture.Commits);
    }

    [TestMethod]
    public async Task BundleMissRetriesOnlyLoadAtTheSameContextAddress()
    {
        using var fixture = new Fixture(bundleCache: true);
        Assert.AreEqual(1, (await fixture.Execute("let n = 1; return n;"))!.GetValue<int>());
        await fixture.Vm.Reset();
        fixture.MissCompactBundle = true;
        Assert.AreEqual(2, (await fixture.Execute("return ++n;"))!.GetValue<int>());
        CollectionAssert.AreEqual(new[] { true, false, true }, fixture.LoadMessages.Select(message => message.ContainsKey("source")).ToArray());
        Assert.AreEqual(fixture.LoadMessages[0].GetString("code_mode_bundle"), fixture.LoadMessages[1].GetString("code_mode_bundle"));
        Assert.AreEqual(fixture.LoadMessages[1].GetString("run_vm_context"), fixture.LoadMessages[2].GetString("run_vm_context"));
        Assert.AreEqual(fixture.LoadMessages[1]["run_vm_epoch"]!.GetValue<long>(), fixture.LoadMessages[2]["run_vm_epoch"]!.GetValue<long>());
        Assert.AreEqual(fixture.LoadMessages[1].GetString("run"), fixture.LoadMessages[2].GetString("run"));
        Assert.AreEqual(2, fixture.Runs.Count);
        Assert.AreEqual(2, fixture.Commits);
    }

    [TestMethod]
    public async Task PreparedContextIsConsumedOnlyForTheMatchingSnapshotAndCatalog()
    {
        using var fixture = new Fixture();
        var turn = new AgentSkill.Turn([]);
        fixture.Vm.TryWarm(fixture.Database, turn, fixture.Token);
        await fixture.PrepareFinished.Task.WaitAsync(fixture.Token);
        Assert.AreEqual(0, fixture.Runs.Count);
        Assert.AreEqual(7, (await fixture.Execute("let value = 7; return value;", active: turn))!.GetValue<int>());
        Assert.IsTrue(fixture.Prepared.Last());
        Assert.AreEqual(fixture.PrepareRun, fixture.Runs.Last());
        Assert.AreEqual(1, fixture.Loads);
        var snapshot = fixture.Database.Get(CodeMode.SessionKey);
        Assert.IsNotNull(snapshot);
        Assert.AreEqual(8, (await fixture.Execute("return ++value;", active: turn))!.GetValue<int>());
        Assert.IsTrue(fixture.Reused.Last() && fixture.BindingsOnly.Last());
        Assert.AreNotEqual(snapshot, fixture.Database.Get(CodeMode.SessionKey));

        await fixture.Vm.Reset();
        fixture.ResetPrepareSignal();
        fixture.Vm.TryWarm(fixture.Database, turn, fixture.Token);
        await fixture.PrepareFinished.Task.WaitAsync(fixture.Token);
        Assert.AreEqual(9, (await fixture.Execute("return ++value;", active: turn))!.GetValue<int>());
        Assert.IsTrue(fixture.Prepared.Last() && fixture.BindingsOnly.Last());
        Assert.AreEqual(2, fixture.Loads);

        // A speculative restore never owns the saved state. Replacing it with
        // another committed snapshot forces a fresh authoritative restore.
        await fixture.Vm.Reset();
        fixture.ResetPrepareSignal();
        fixture.Vm.TryWarm(fixture.Database, turn, fixture.Token);
        await fixture.PrepareFinished.Task.WaitAsync(fixture.Token);
        fixture.Database.WriteInternal((CodeMode.SessionKey, snapshot));
        Assert.AreEqual(7, (await fixture.Execute("return value;", active: turn))!.GetValue<int>());
        Assert.IsFalse(fixture.Prepared.Last());
        Assert.IsFalse(fixture.Reused.Last());
        Assert.AreEqual(4, fixture.Loads);
        Assert.AreEqual(1, fixture.Isolates.Distinct().Count());
    }

    [TestMethod]
    public async Task PreparationFailureOrChangedCatalogFallsBackToOrdinaryExecution()
    {
        using var fixture = new Fixture();
        var initial = new AgentSkill.Turn([]);
        fixture.RejectPreparation = true;
        fixture.Vm.TryWarm(fixture.Database, initial, fixture.Token);
        await fixture.PrepareFinished.Task.WaitAsync(fixture.Token);
        Assert.AreEqual(4, (await fixture.Execute("let n = 4; return n;", active: initial))!.GetValue<int>());
        Assert.IsFalse(fixture.Prepared.Last());
        Assert.AreEqual(2, fixture.Loads);

        await fixture.Vm.Reset();
        fixture.RejectPreparation = false;
        fixture.ResetPrepareSignal();
        fixture.Vm.TryWarm(fixture.Database, initial, fixture.Token);
        await fixture.PrepareFinished.Task.WaitAsync(fixture.Token);
        var added = new AgentSkill("Fixture", "Fixture", new JsonArray(Tools.Define("read", "Read fixture.")),
            (_, _, _) => throw new AssertFailedException("No speculative tool dispatch."), Required: true);
        var changed = new AgentSkill.Turn([added]);
        Assert.AreEqual(4, (await fixture.Execute("return n;", active: changed))!.GetValue<int>());
        Assert.IsFalse(fixture.Prepared.Last());
        Assert.AreEqual(4, fixture.Loads);
    }

    [TestMethod]
    public async Task ResetRetiresPendingPreparationBeforeLoadingAnotherContext()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        using var database = new MemoryDb(":memory:");
        var load = new TaskCompletionSource<JsonObject>(TaskCreationOptions.RunContinuationsAsynchronously);
        var reset = new TaskCompletionSource<JsonObject>(TaskCreationOptions.RunContinuationsAsynchronously);
        HostPort? port = null;
        port = new(item =>
        {
            if (item.GetString("action") == "load") load.TrySetResult(item);
            if (item.GetString("action") == "reset_context")
            {
                reset.TrySetResult(item);
                port!.Reply(new() { ["id"] = item.GetString("id"), ["result"] = new JsonObject() });
            }
        });
        var vm = new CodeMode.RunVm(port);
        try
        {
            vm.TryWarm(database, new AgentSkill.Turn([]), timeout.Token);
            var pending = await load.Task.WaitAsync(timeout.Token);
            await vm.Reset().WaitAsync(timeout.Token);
            var retired = await reset.Task.WaitAsync(timeout.Token);
            Assert.AreEqual(pending.GetString("isolate"), retired.GetString("isolate"));
            Assert.AreEqual(pending.GetString("run_vm_context"), retired.GetString("run_vm_context"));
            Assert.AreEqual(pending["run_vm_epoch"]!.GetValue<long>(), retired["run_vm_epoch"]!.GetValue<long>());
            // The old reply is no longer awaited and cannot install a ready Context.
            port.Reply(new() { ["id"] = pending.GetString("id"), ["result"] = new JsonObject() });
            vm.MarkLoading();
            var next = new JsonObject();
            vm.Address(next);
            Assert.AreNotEqual(pending.GetString("run_vm_context"), next.GetString("run_vm_context"));
            Assert.AreEqual(pending["run_vm_epoch"]!.GetValue<long>() + 1, next["run_vm_epoch"]!.GetValue<long>());
        }
        finally { vm.Close(); }
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task TextOnlyOrCancelledRunDoesNotWaitForUnconsumedPreparation(bool cancelled)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(timeout.Token);
        var modelRequested = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var loadRequested = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var closed = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        HostPort? port = null;
        port = new(item =>
        {
            switch (item.GetString("kind"))
            {
                case "http_request": modelRequested.TrySetResult(item.GetString("id")); break;
                case "plugin_script":
                    Assert.AreEqual("load", item.GetString("action"));
                    loadRequested.TrySetResult(item.GetString("isolate"));
                    // Deliberately never complete the speculative platform call.
                    break;
                case "plugin_isolate_close": closed.TrySetResult(item.GetString("isolate")); break;
            }
        }) { SupportsRunVm = true, SupportsRunVmPreparation = true };
        var provider = new Provider("fixture", "Fixture", "openai", ProviderEndpoint.Parse("http://fixture.invalid")!, "", "fixture");
        using var session = TestAgentSession.Open("temporary", ":memory:", new ModelClient(port, () => provider), _ => { }, () => []);
        var run = session.Run("Fixture.", "Reply with text.", cancellation.Token);
        var requestId = await modelRequested.Task.WaitAsync(timeout.Token);
        var isolate = await loadRequested.Task.WaitAsync(timeout.Token);
        Assert.IsFalse(run.IsCompleted);
        if (cancelled)
        {
            cancellation.Cancel();
            await Assert.ThrowsExactlyAsync<OperationCanceledException>(async () => await run.WaitAsync(timeout.Token));
        }
        else
        {
            port.Reply(new()
            {
                ["id"] = requestId, ["done"] = true,
                ["data"] = "data: {\"choices\":[{\"delta\":{\"content\":\"Complete.\"}}]}\n\n"
            });
            Assert.AreEqual("Complete.", (await run.WaitAsync(timeout.Token)).GetString("content"));
        }
        Assert.AreEqual(isolate, await closed.Task.WaitAsync(timeout.Token));
    }

    private sealed class Fixture : IDisposable
    {
        private readonly PluginScripts scripts = new();
        private readonly HostPort port;
        private readonly CancellationTokenSource timeout = new(TimeSpan.FromSeconds(30));
        internal MemoryDb Database { get; } = new(":memory:");
        internal CodeMode.RunVm Vm { get; }
        internal List<bool> Reused { get; } = [];
        internal List<bool> Prepared { get; } = [];
        internal List<bool> BindingsOnly { get; } = [];
        internal List<string> Runs { get; } = [];
        internal List<string> Isolates { get; } = [];
        internal List<string> Contexts { get; } = [];
        internal int Commits { get; private set; }
        internal int Loads { get; private set; }
        internal List<JsonObject> LoadMessages { get; } = [];
        internal bool MissCompactBundle { get; set; }
        internal string PrepareRun { get; private set; } = "";
        internal bool RejectPreparation { get; set; }
        internal CancellationToken Token => timeout.Token;
        internal TaskCompletionSource PrepareFinished { get; private set; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        internal void ResetPrepareSignal() => PrepareFinished = new(TaskCreationOptions.RunContinuationsAsynchronously);

        internal Fixture(bool bundleCache = false)
        {
            port = new(item =>
            {
                var action = item.GetString("action");
                ScriptProtocolFixtures.InlinePayload(port!, item);
                if (action == "load")
                {
                    Loads++;
                    LoadMessages.Add((JsonObject)item.DeepClone());
                    if (MissCompactBundle && !item.ContainsKey("source"))
                    {
                        MissCompactBundle = false;
                        port!.Reply(new() { ["id"] = item.GetString("id"), ["result"] = new JsonObject { ["bundle_missing"] = true } });
                        return;
                    }
                }
                if (action == "prepare")
                {
                    PrepareRun = item.GetString("run");
                    var payload = JsonValues.ParseObject(item.GetString("payload"));
                    Assert.IsFalse(payload.ContainsKey("code") || payload.ContainsKey("executionInfo") ||
                        payload.ContainsKey("callerInfo") || payload.ContainsKey("flowProof"));
                    if (RejectPreparation)
                    {
                        port!.Reply(new() { ["id"] = item.GetString("id"), ["error"] = "Fixture preparation failed." });
                        PrepareFinished.TrySetResult();
                        return;
                    }
                }
                if (action == "start")
                {
                    var payload = JsonValues.ParseObject(item.GetString("payload"));
                    Reused.Add(payload.GetBoolean("reuse"));
                    Prepared.Add(payload.GetBoolean("prepared"));
                    BindingsOnly.Add(payload["previous"] is JsonObject previous &&
                        previous["bindings"] is JsonObject && !previous.ContainsKey("data"));
                    Runs.Add(item.GetString("run"));
                    Isolates.Add(item.GetString("isolate"));
                    Contexts.Add(item.GetString("run_vm_context"));
                }
                if (action == "commit") Commits++;
                Assert.IsTrue(ExtensionTestFixtures.Script(port!, scripts, item, timeout.Token));
                if (action == "prepare") PrepareFinished.TrySetResult();
            }) { SupportsCodeModeBundleCache = bundleCache };
            Vm = new(port);
        }

        internal Task<JsonNode?> Execute(string code, JsonObject? catalog = null, HarnessExecution? execution = null,
            bool deferCommit = false, AgentSkill.Turn? active = null) =>
            CodeMode.Run(port, code, catalog ?? active?.CodeSkills() ?? new(), (_, _, _, _, _) => throw new AssertFailedException("Unexpected tool."),
                timeout.Token, active: active, database: Database, execution: execution, runVm: Vm, deferVmCommit: deferCommit);

        public void Dispose()
        {
            Vm.Close();
            scripts.Dispose();
            timeout.Dispose();
            Database.Dispose();
        }
    }
}
