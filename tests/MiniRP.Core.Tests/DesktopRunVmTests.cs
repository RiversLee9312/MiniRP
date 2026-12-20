using System.Security.Cryptography;
using System.Text.Json.Nodes;
using MiniRP.Desktop;

namespace MiniRP.Core.Tests;

[TestClass]
public sealed class DesktopRunVmTests
{
    private const string Bootstrap = """
        const __minirpPatchSource = "fixture";
        let current;
        let prepared;
        let tally = 0;
        function check(run) {
            if (run !== current) throw new Error("Wrong execution.");
        }
        globalThis.__minirp = {
            prepare(run, payload) {
                if (current !== undefined || prepared !== undefined) throw new Error("Already preparing.");
                prepared = run;
                tally = JSON.parse(payload).amount ?? 0;
                return true;
            },
            start(run, payload) {
                if (current !== undefined) throw new Error("Already running.");
                if (prepared !== undefined && prepared !== run) throw new Error("Wrong preparation.");
                prepared = undefined;
                current = run;
                const { amount, spin } = JSON.parse(payload);
                tally += amount;
                if (spin) while (true) {}
            },
            poll(run) { check(run); return JSON.stringify({done: true, result: tally}); },
            commit(run) { check(run); current = undefined; },
            finish(run) { check(run); current = undefined; }
        };
        """;

    [TestMethod]
    public void PersistentRunContextKeepsGlobalsUntilResetAndIsolatesOtherRuns()
    {
        using var scripts = new PluginScripts();
        var first = Context.Create();
        var second = Context.Create();
        Load(scripts, first);
        Load(scripts, second);
        Assert.AreEqual(7, Execute(scripts, first, 7));
        Assert.AreEqual(11, Execute(scripts, first, 4));
        Assert.AreEqual(2, Execute(scripts, second, 2));

        scripts.Step(Request(first, Guid.NewGuid().ToString("D"), "reset_context"), default);
        var replacement = first.Next();
        Load(scripts, replacement);
        Assert.AreEqual(3, Execute(scripts, replacement, 3));
        Assert.AreEqual(4, Execute(scripts, second, 2));

        var late = scripts.Prepare(Request(replacement, Guid.NewGuid().ToString("D"), "start"));
        scripts.Close(first.Isolate);
        Assert.ThrowsExactly<InvalidOperationException>(() => late(default).GetAwaiter().GetResult());
        // A late context reset after close is harmless and cannot recreate the Runtime.
        scripts.Step(Request(replacement, Guid.NewGuid().ToString("D"), "reset_context"), default);
        Assert.ThrowsExactly<InvalidOperationException>(() =>
            scripts.Step(Request(replacement, Guid.NewGuid().ToString("D"), "start"), default));
    }

    [TestMethod]
    public void TimeoutDiscardsTheContextAndNextExecutionStartsClean()
    {
        using var scripts = new PluginScripts();
        var context = Context.Create();
        Load(scripts, context);
        Assert.AreEqual(9, Execute(scripts, context, 9));
        var execution = Guid.NewGuid().ToString("D");
        var start = Request(context, execution, "start");
        start["payload"] = "{\"amount\":100,\"spin\":true}";
        Assert.ThrowsExactly<TimeoutException>(() => scripts.Step(start, default));
        var replacement = context.Next();
        Load(scripts, replacement);
        Assert.AreEqual(3, Execute(scripts, replacement, 3));
    }

    [TestMethod]
    public void OrdinaryPluginCannotSwitchItsIsolateToThePersistentRunProtocol()
    {
        using var scripts = new PluginScripts();
        var context = Context.Create();
        var load = Request(context, Guid.NewGuid().ToString("D"), "load");
        load.Remove("run_vm");
        load["bootstrap"] = "void 0;";
        load["source"] = "globalThis.pluginValue = 1;";
        scripts.Step(load, default);
        Assert.ThrowsExactly<InvalidOperationException>(() =>
            scripts.Step(Request(context, Guid.NewGuid().ToString("D"), "reset_context"), default));
    }

    [TestMethod]
    public void LateRequestsCannotRetireOrMutateTheNewContextOrExecution()
    {
        using var scripts = new PluginScripts();
        var old = Context.Create();
        Load(scripts, old);
        var oldRun = Guid.NewGuid().ToString("D");
        Assert.AreEqual(8, Start(scripts, old, oldRun, 8));
        scripts.Step(Request(old, oldRun, "commit"), default);
        scripts.Step(Request(old, oldRun, "reset_context"), default);

        var current = old.Next();
        Load(scripts, current);
        var completedRun = Guid.NewGuid().ToString("D");
        Assert.AreEqual(3, Start(scripts, current, completedRun, 3));
        scripts.Step(Request(current, completedRun, "commit"), default);
        var active = Guid.NewGuid().ToString("D");
        Assert.AreEqual(5, Start(scripts, current, active, 2));

        scripts.Step(Request(old, oldRun, "reset_context"), default);
        foreach (var action in new[] { "load", "start", "resume", "commit", "finish" })
        {
            var obsolete = action == "load" ? LoadRequest(old) : Request(old, oldRun, action);
            Assert.ThrowsExactly<InvalidOperationException>(() => scripts.Step(obsolete, default));
        }
        foreach (var action in new[] { "start", "resume", "commit", "finish" })
            Assert.ThrowsExactly<InvalidOperationException>(() => scripts.Step(Request(current, completedRun, action), default));
        scripts.Step(Request(current, active, "commit"), default);
        Assert.AreEqual(6, Execute(scripts, current, 1));
    }

    [TestMethod]
    public void ResetCanOvertakeAnUnexecutedLoadWithoutResurrectingThatEpoch()
    {
        using var scripts = new PluginScripts();
        var obsolete = Context.Create();
        var lateLoad = scripts.Prepare(LoadRequest(obsolete));
        scripts.Step(Request(obsolete, Guid.NewGuid().ToString("D"), "reset_context"), default);
        Assert.ThrowsExactly<InvalidOperationException>(() => lateLoad(default).GetAwaiter().GetResult());
        var current = obsolete.Next();
        Load(scripts, current);
        Assert.AreEqual(1, Execute(scripts, current, 1));
    }

    [TestMethod]
    public void PreparationCanOnlyBeConsumedByItsReservedExecution()
    {
        using var scripts = new PluginScripts();
        var context = Context.Create();
        var load = LoadRequest(context);
        var reserved = load.GetString("run");
        scripts.Step(load, default);
        var prepare = Request(context, reserved, "prepare");
        prepare["payload"] = "{\"amount\":4}";
        Assert.IsTrue(scripts.Step(prepare, default).GetBoolean("prepared"));
        Assert.ThrowsExactly<InvalidOperationException>(() => scripts.Step(prepare, default));
        Assert.ThrowsExactly<InvalidOperationException>(() => Start(scripts, context, Guid.NewGuid().ToString("D"), 100));
        Assert.ThrowsExactly<InvalidOperationException>(() => scripts.Step(Request(context, reserved, "resume"), default));
        Assert.AreEqual(7, Start(scripts, context, reserved, 3));
        scripts.Step(Request(context, reserved, "commit"), default);
        Assert.ThrowsExactly<InvalidOperationException>(() => scripts.Step(prepare, default));
        Assert.AreEqual(9, Execute(scripts, context, 2));

        scripts.Step(Request(context, reserved, "reset_context"), default);
        var replacement = context.Next();
        Load(scripts, replacement);
        Assert.ThrowsExactly<InvalidOperationException>(() => scripts.Step(prepare, default));
        Assert.AreEqual(1, Execute(scripts, replacement, 1));
    }

    [TestMethod]
    public void FixedBundleMissDoesNotAdmitTheContextAndVerifiedLoadsCanReuseIt()
    {
        using var scripts = new PluginScripts();
        var bundle = new CodeModeBundle("void 0;", Bootstrap, "", "");
        var key = Convert.ToHexStringLower(SHA256.HashData(bundle.FingerprintInput()));
        var first = Context.Create();
        var run = Guid.NewGuid().ToString("D");
        var missing = Request(first, run, "load");
        missing[CodeModeBundle.Key] = key;
        Assert.IsTrue(scripts.Step(missing, default).GetBoolean("bundle_missing"));

        var unverified = Request(first, run, "load");
        unverified[CodeModeBundle.Key] = key;
        bundle.Write(unverified);
        unverified["source"] = Bootstrap + "\nthrow new Error('tampered');";
        Assert.ThrowsExactly<InvalidOperationException>(() => scripts.Step(unverified, default));

        var full = Request(first, run, "load");
        full[CodeModeBundle.Key] = key;
        bundle.Write(full);
        Assert.IsTrue(scripts.Step(full, default).GetBoolean("bundle_cached"));
        Assert.AreEqual(3, Execute(scripts, first, 3));
        scripts.Close(first.Isolate);

        var second = Context.Create();
        var compact = Request(second, Guid.NewGuid().ToString("D"), "load");
        compact[CodeModeBundle.Key] = key;
        Assert.IsTrue(scripts.Step(compact, default).GetBoolean("bundle_cached"));
        Assert.AreEqual(4, Execute(scripts, second, 4));

        var plugin = LoadRequest(Context.Create());
        plugin.Remove("run_vm");
        plugin[CodeModeBundle.Key] = key;
        Assert.ThrowsExactly<InvalidOperationException>(() => scripts.Step(plugin, default));
        Assert.AreEqual(6, Execute(scripts, second, 2));
    }

    [TestMethod]
    public void DirectBridgeCallsPreservePerReplyMicrotaskOrderAndRawStrings()
    {
        using var scripts = new PluginScripts();
        var context = Context.Create();
        var load = LoadRequest(context);
        load["source"] = """
            const __minirpPatchSource = "fixture";
            let state = [];
            globalThis.__minirp = Object.freeze({
                start(run, payload) { Promise.resolve().then(() => state.push(JSON.parse(payload).value)); },
                reply(run, payload) {
                    const {result, expected} = JSON.parse(payload);
                    if (state.length !== expected) throw new Error("Previous microtask did not complete.");
                    Promise.resolve().then(() => state.push(result));
                },
                poll() { return JSON.stringify({done:true, result:state}); },
                commit() {}
            });
            """;
        scripts.Step(load, default);
        var run = Guid.NewGuid().ToString("D");
        var start = Request(context, run, "start");
        const string text = "quote\"\\\u2028\u2029";
        start["payload"] = JsonValues.Serialize(new JsonObject { ["value"] = text });
        var result = scripts.Step(start, default);
        Assert.AreEqual(text, result.GetArray("result")[0]!.GetValue<string>());

        var resume = Request(context, run, "resume");
        resume["replies"] = new JsonArray(
            new JsonObject { ["result"] = "one", ["expected"] = 1 },
            new JsonObject { ["result"] = "two", ["expected"] = 2 });
        result = scripts.Step(resume, default);
        CollectionAssert.AreEqual(new[] { text, "one", "two" },
            result.GetArray("result").Select(node => node!.GetValue<string>()).ToArray());
        scripts.Step(Request(context, run, "commit"), default);
    }

    private sealed record Context(string Isolate, string Id, long Epoch)
    {
        internal static Context Create() => new(Guid.NewGuid().ToString("D"), Guid.NewGuid().ToString("D"), 1);
        internal Context Next() => new(Isolate, Guid.NewGuid().ToString("D"), Epoch + 1);
    }

    private static JsonObject Request(Context context, string execution, string action) => new()
    {
        ["isolate"] = context.Isolate, ["run"] = execution, ["action"] = action, ["run_vm"] = true,
        ["run_vm_context"] = context.Id, ["run_vm_epoch"] = context.Epoch
    };

    private static JsonObject LoadRequest(Context context)
    {
        var load = Request(context, Guid.NewGuid().ToString("D"), "load");
        load["bootstrap"] = "void 0;";
        load["source"] = Bootstrap;
        return load;
    }

    private static void Load(PluginScripts scripts, Context context) => scripts.Step(LoadRequest(context), default);

    private static int Execute(PluginScripts scripts, Context context, int amount)
    {
        var execution = Guid.NewGuid().ToString("D");
        var result = Start(scripts, context, execution, amount);
        scripts.Step(Request(context, execution, "commit"), default);
        return result;
    }

    private static int Start(PluginScripts scripts, Context context, string execution, int amount)
    {
        var start = Request(context, execution, "start");
        start["payload"] = JsonValues.Serialize(new JsonObject { ["amount"] = amount });
        var result = scripts.Step(start, default);
        Assert.IsTrue(result.GetBoolean("done"));
        return result.GetInt32("result");
    }
}
