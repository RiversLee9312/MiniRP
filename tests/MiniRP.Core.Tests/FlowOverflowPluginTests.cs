using System.Text.Json.Nodes;
using MiniRP.Desktop;
using static MiniRP.Core.Tests.ExtensionTestFixtures;

namespace MiniRP.Core.Tests;

[TestClass]
public sealed class FlowOverflowPluginTests
{
    [TestMethod]
    public async Task PluginFlowIteratorSurfacesGapAndKeepsValueTypesAndState()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            using var signer = Certificate();
            using var scripts = new PluginScripts();
            HostPort? port = null;
            port = new(item => Assert.IsTrue(Script(port!, scripts, item)));
            await using var runtime = new PluginRuntime(root.FullName, port, _ => { }, (_, _, _, _, _) => throw new AssertFailedException());
            runtime.Load();
            runtime.Install(PackService(root.FullName, "source", signer,
                "readBurst(input: {count: number}): Promise<string>; readonly position: HookField<number>", "readBurst", """
                {"name":"Publisher","id":"source","packageName":"test.source","apiVersion":2,"entry":"index.js",
                 "actions":{"handlers":{}},
                 "skills":[{"name":"Notices","description":"Publish numbers.","access":{"agents":["chat"],"plugins":["same-signer"]}}]}
                """, """
                globalThis.handlers = { async readBurst(event, api) {
                    const url = parseURL("minirp://actions/test.source/fixture", "action");
                    const output = api.Hooks.source(url);
                    const client = api.Actions.stub(url);
                    const shared = api.Hooks.sharedFlow(client.position);
                    const iterator = shared[Symbol.asyncIterator]();
                    const first = iterator.next();
                    const emissions = [];
                    for (let i = 0; i < event.arguments.count; i++) emissions.push(output.position.emit(i));
                    await Promise.all(emissions);
                    const initial = await first;
                    if (initial.done) throw new Error("SharedFlow ended before overflow.");
                    const values = [initial.value];
                    for (let i = 1; i < 64; i++) {
                        const item = await iterator.next();
                        if (item.done) throw new Error("SharedFlow ended before gap.");
                        values.push(item.value);
                    }
                    let gap;
                    try {
                        const item = await iterator.next();
                        gap = {yielded: true, value: item.value};
                    } catch (error) {
                        gap = {name: error.name, code: error.code, needsResync: error.needsResync,
                            skipped: error.skipped, message: error.message};
                    }
                    const state = api.Hooks.stateFlow(client.position);
                    for await (const latest of state) {
                        return JSON.stringify({
                            count: values.length,
                            first: values[0],
                            last: values[values.length - 1],
                            types: values.every(value => typeof value === "number"),
                            gap,
                            state: latest
                        });
                    }
                    throw new Error("StateFlow ended without a value.");
                }};
                """), false);
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            var preset = WorkspaceIds.New();
            var environment = new JsonObject { ["preset"] = preset, ["agent"] = "chat" };
            var turn = ActivatedTurn(runtime.Skills("chat", environment),
                ["minirp://skills/test.source/Notices"]);
            var result = JsonValues.ParseObject((string)(await turn.Invoke("readBurst", new() { ["count"] = 70 },
                deadline.Token, "minirp://skills/test.source/Notices"))!);
            Assert.AreEqual(64, result.GetInt32("count"));
            Assert.AreEqual(0, result.GetInt32("first"));
            Assert.AreEqual(63, result.GetInt32("last"));
            Assert.IsTrue(result.GetBoolean("types"));
            var gap = result.GetObject("gap");
            Assert.AreEqual("FlowGapError", gap.GetString("name"));
            Assert.AreEqual("flow_gap", gap.GetString("code"));
            Assert.IsTrue(gap.GetBoolean("needsResync"));
            Assert.AreEqual(6, gap.GetInt32("skipped"));
            Assert.IsFalse(gap.ContainsKey("yielded"));
            Assert.AreEqual(69, result.GetInt32("state"));
        }
        finally { root.Delete(true); }
    }

    [TestMethod]
    public async Task CodeModeFlowIteratorSurfacesGapAndKeepsValueTypesAndState()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            using var signer = Certificate();
            using var scripts = new PluginScripts();
            HostPort? port = null;
            port = new(item => Assert.IsTrue(Script(port!, scripts, item)));
            await using var runtime = new PluginRuntime(root.FullName, port, _ => { }, (_, _, _, _, _) => throw new AssertFailedException());
            runtime.Load();
            runtime.Install(PackService(root.FullName, "source", signer,
                "burst(input: {count: number}): Promise<void>; readonly position: HookField<number>", "burst", """
                {"name":"Publisher","id":"source","packageName":"test.source","apiVersion":2,"entry":"index.js",
                 "actions":{"handlers":{}},
                 "skills":[{"name":"Notices","description":"Publish numbers.","access":{"agents":["chat"],"plugins":["same-signer"]}}]}
                """, """
                globalThis.handlers = { async burst(event, api) {
                    const output = api.Hooks.source(parseURL("minirp://actions/test.source/fixture", "action"));
                    for (let i = 0; i < event.arguments.count; i++) await output.position.emit(i);
                }};
                """), false);
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            var preset = WorkspaceIds.New();
            var environment = new JsonObject { ["preset"] = preset, ["agent"] = "chat" };
            var turn = ActivatedTurn(runtime.Skills("chat", environment),
                ["minirp://skills/test.source/Notices"]);
            var reply = await CodeMode.Run(port, """
                const info = await api.Skills.inspect({type:'skill',href:'minirp://skills/test.source/Notices'});
                const client = api.Actions.stub(info.service);
                const iterator = api.Hooks.sharedFlow(client.position)[Symbol.asyncIterator]();
                const first = iterator.next();
                await client.burst({count:70});
                const values = [(await first).value];
                for (let i = 1; i < 64; i++) values.push((await iterator.next()).value);
                let gap;
                try {
                    const item = await iterator.next();
                    gap = {yielded: true, value: item.value};
                } catch (error) {
                    gap = {name: error.name, code: error.code, needsResync: error.needsResync, skipped: error.skipped};
                }
                let state;
                for await (const latest of api.Hooks.stateFlow(client.position)) { state = latest; break; }
                return {count: values.length, first: values[0], last: values[values.length - 1],
                    types: values.every(value => typeof value === "number"), gap, state};
                """, turn.CodeSkills(), (skill, method, args, _, token) => turn.Invoke(method, args, token, skill),
                deadline.Token, turn);
            Assert.IsNotNull(reply);
            Assert.AreEqual(64, reply.GetInt32("count"));
            Assert.AreEqual(0, reply.GetInt32("first"));
            Assert.AreEqual(63, reply.GetInt32("last"));
            Assert.IsTrue(reply.GetBoolean("types"));
            var gap = reply.GetObject("gap");
            Assert.AreEqual("FlowGapError", gap.GetString("name"));
            Assert.AreEqual("flow_gap", gap.GetString("code"));
            Assert.IsTrue(gap.GetBoolean("needsResync"));
            Assert.AreEqual(6, gap.GetInt32("skipped"));
            Assert.IsFalse(gap.ContainsKey("yielded"));
            Assert.AreEqual(69, reply.GetInt32("state"));
        }
        finally { root.Delete(true); }
    }

    [TestMethod]
    public async Task FullHookListenerQueueRejectsBeforeEffectsAndRetryDoesNotDuplicate()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            using var signer = Certificate();
            using var scripts = new PluginScripts();
            var waiting = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var resumed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            HostPort? port = null;
            port = new(item => Assert.IsTrue(Script(port!, scripts, item)));
            await using var runtime = new PluginRuntime(root.FullName, port, _ => { }, async (plugin, _, operation, _, ct) =>
            {
                Assert.AreEqual("sink", plugin.Id);
                Assert.AreEqual("generate", operation);
                waiting.TrySetResult();
                await resumed.Task.WaitAsync(ct);
                return new JsonObject();
            });
            runtime.Load();
            var publisher = runtime.Install(PackService(root.FullName, "source", signer,
                "ping(): Promise<void>; readonly myHook: HookField<number>", "ping", """
                {"name":"Publisher","id":"source","packageName":"test.source","apiVersion":2,"entry":"index.js",
                 "actions":{"handlers":{"send":"send"}},
                 "skills":[{"name":"Notices","description":"Publish numbers.","access":{"plugins":["same-signer"]}}],
                 "assets":[{"id":"send","type":"dynamic","mimeType":"text/plain","accessibility":"public",
                    "handler":"minirp://hooks/test.source/send"}]}
                """, """
                let next = 0;
                globalThis.handlers = { async ping() {}, async send(_, api) {
                    const value = next + 1;
                    const output = api.Hooks.source(parseURL("minirp://actions/test.source/fixture", "action"));
                    try {
                        await output.myHook.emit(value);
                        next = value;
                        return api.Text.encode("sent:" + value);
                    } catch (error) {
                        return api.Text.encode("error:" + error.message);
                    }
                }};
                """), false);
            var sink = runtime.Install(PackService(root.FullName, "sink", signer,
                "note(input: {value: number}): Promise<void>", "note", """
                {"name":"Receiver","id":"sink","packageName":"test.sink","apiVersion":2,"entry":"index.js","permissions":["model"],
                 "actions":{"handlers":{"status":"status"},"subscriptions":{
                    "minirp://hooks/test.source/my-hook":{"service":"minirp://actions/test.sink/fixture","method":"note"}}},
                 "skills":[{"name":"Receive","description":"Receive numbers.","access":{"plugins":["same-signer"]}}],
                 "assets":[{"id":"status","type":"dynamic","mimeType":"text/plain","accessibility":"public",
                    "handler":"minirp://hooks/test.sink/status"}]}
                """, """
                const received = [];
                let first = true;
                globalThis.handlers = {
                    async note(event, api) {
                        if (first) {
                            first = false;
                            await api.Sessions.generate({text: "hold"});
                        }
                        received.push(event.arguments.value);
                    },
                    async status(_, api) { return api.Text.encode(received.join(",")); }
                };
                """), false);
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            var preset = WorkspaceIds.New();
            async Task<string> Read(PluginPackage package, string name)
            {
                var asset = runtime.OpenAgentAsset($"minirp://assets/{package.PackageName}/{name}", package.PackageName,
                    package.Signer, new() { ["preset"] = preset });
                await using var stream = new AssetStream(asset, deadline.Token);
                using var reader = new StreamReader(stream);
                return await reader.ReadToEndAsync(deadline.Token);
            }
            Assert.AreEqual("sent:1", await Read(publisher, "send"));
            await waiting.Task.WaitAsync(deadline.Token);
            for (var value = 2; value <= 129; value++)
                Assert.AreEqual($"sent:{value}", await Read(publisher, "send"));
            var rejected = await Read(publisher, "send");
            Assert.AreEqual("error:The plugin event queue is full.", rejected);

            resumed.TrySetResult();
            var expected = string.Join(",", Enumerable.Range(1, 129));
            while (await Read(sink, "status") != expected) await Task.Delay(5, deadline.Token);
            Assert.AreEqual("sent:130", await Read(publisher, "send"));
            var complete = expected + ",130";
            while (await Read(sink, "status") != complete) await Task.Delay(5, deadline.Token);
            Assert.AreEqual(complete, await Read(sink, "status"));
        }
        finally { root.Delete(true); }
    }
}
