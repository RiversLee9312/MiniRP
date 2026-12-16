using System.Collections.Concurrent;
using System.Text.Json.Nodes;
using MiniRP.Desktop;
using static MiniRP.Core.Tests.ExtensionTestFixtures;

namespace MiniRP.Core.Tests;

[TestClass]
public sealed class HookFlowTests
{
    [TestMethod]
    public async Task SlowCollectorsHaveIndependentBuffersAndPendingReadsAreCancelled()
    {
        var topic = new FlowTopic();
        using var state = topic.Open("state", () => { }, _ => { });
        using var shared = topic.Open("shared", () => { }, _ => { });
        Assert.IsFalse(state.Read(out _));
        topic.Emit(null, null);
        Assert.IsTrue(state.Read(out var initial));
        Assert.IsNotNull(initial);
        Assert.IsNull(initial.Value);
        topic.Emit(null, null);
        Assert.IsFalse(state.Read(out _));
        for (var value = 1; value <= 100; ++value) topic.Emit(value, null);
        Assert.IsTrue(state.Read(out var latest));
        Assert.AreEqual(100, latest!.Value!.GetValue<int>());
        Assert.IsFalse(state.Read(out _));
        for (var expected = 37; expected <= 100; ++expected)
        {
            Assert.IsTrue(shared.Read(out var item));
            Assert.AreEqual(expected, item!.Value!.GetValue<int>());
        }
        Assert.IsFalse(shared.Read(out _));

        using var run = new FlowSession(_ => new(topic, _ => { }));
        var replies = run.Register(new JsonArray(new JsonObject { ["mode"] = "next", ["reader"] = 1, ["id"] = 2 }));
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var wait = run.Drain(replies, deadline.Token);
        Assert.IsFalse(wait.IsCompleted);
        topic.Retire();
        await wait;
        Assert.AreEqual(2, replies.Single().GetInt32("flow"));
        Assert.IsTrue(replies.Single().GetString("error").Length > 0);
    }

    [TestMethod]
    public async Task StaticActionsAndConsumersAreIsolatedAndScoped()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            using var signer = Certificate();
            using var scripts = new PluginScripts();
            var errors = new ConcurrentQueue<string>();
            var waiting = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var resumed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            HostPort? port = null;
            port = new(item => Assert.IsTrue(Script(port!, scripts, item)));
            await using var runtime = new PluginRuntime(root.FullName, port, item =>
            {
                if (item.GetString("kind") == "plugin_error") errors.Enqueue(item.GetString("plugin"));
            }, async (plugin, _, operation, _, ct) =>
            {
                Assert.AreEqual("blocked", plugin.Id);
                Assert.AreEqual("generate", operation);
                waiting.TrySetResult();
                await resumed.Task.WaitAsync(ct);
                return new JsonObject();
            });
            runtime.Load();
            var publisher = runtime.Install(PackService(root.FullName, "source", signer,
                "ping(): Promise<void>; readonly myHook: AsyncIterable<{line: string}>; readonly position: AsyncIterable<number>", "ping", """
                {"name":"Publisher","id":"source","packageName":"test.source","apiVersion":2,"entry":"index.js",
                 "actions":{"handlers":{"send":"send"}},
                 "skills":[{"name":"notices","description":"New lines.","access":{"agents":["chat"],"plugins":["same-signer"]}}],
                 "assets":[{"id":"send","type":"dynamic","mimeType":"text/plain","accessibility":"public",
                    "handler":"minirp://hooks/test.source/send"}]}
                """, """
                globalThis.handlers = { async ping(_, api) {
                    const output = api.Hooks.source("minirp://actions/test.source/fixture");
                    await output.myHook.emit({line:"from agent"});
                    for (const n of [1, 1, 2, 3]) await output.position.emit(n);
                }, async send(_, api) {
                    const output = api.Hooks.source("minirp://actions/test.source/fixture");
                    if (output.myHook.next || output.myHook.current) throw new Error("Source must be write-only");
                    try {
                        await output.myHook.emit({line: 1});
                        throw new Error("invalid event accepted");
                    } catch (e) { if (e.message === "invalid event accepted") throw e; }
                    await output.myHook.emit({line:"received"});
                    return api.Text.encode("sent");
                }};
                """, folder =>
                {
                    var manifestPath = Path.Combine(folder, PluginPackage.ManifestFile);
                    var manifest = LibraryDb.ReadDocument("manifest", File.ReadAllBytes(manifestPath));
                    manifest.GetObject("actions").GetObject("services")["private"] =
                        new JsonObject { ["interface"] = "PrivateService", ["source"] = "contract.ts" };
                    manifest.GetArray("skills").Add(JsonValues.ParseObject("""
                        {"name":"private","description":"Private notices.","access":{"agents":["preset"],"plugins":["private"]},
                         "documentation":"minirp://assets/test.source/guide","service":"minirp://actions/test.source/private"}
                        """));
                    File.WriteAllBytes(manifestPath, LibraryDb.Document("manifest", manifest));
                    File.WriteAllText(Path.Combine(folder, "contract.ts"), """
                        interface Fixture {
                          /** Publish fixture values. */
                          ping(): Promise<void>;
                          /** Read published lines. */
                          readonly myHook: AsyncIterable<{line: string}>;
                          readonly position: AsyncIterable<number>;
                        }
                        interface PrivateService {
                          /** Private fixture operation. */
                          privateAction(): Promise<boolean>;
                        }
                        """);
                    File.AppendAllText(Path.Combine(folder, "index.js"), "\nservices.private = {async privateAction() { return true; }};");
                }), false);
            var subscriber = runtime.Install(PackService(root.FullName, "sink", signer,
                "note(data: {line: string}): Promise<void>", "note", """
                {"name":"Receiver","id":"sink","packageName":"test.sink","apiVersion":2,"entry":"index.ts",
                 "actions":{"handlers":{"start":"start","stop":"stop","status":"status","describe":"describe"},"subscriptions":{
                    "minirp://hooks/test.source/my-hook":{"service":"minirp://actions/test.sink/fixture","method":"note"}}},
                 "skills":[{"name":"receive","description":"Keep lines.","access":{"plugins":["same-signer"]}}],
                 "assets":[
                   {"id":"start","type":"dynamic","mimeType":"text/plain","accessibility":"public","handler":"minirp://hooks/test.sink/start"},
                   {"id":"stop","type":"dynamic","mimeType":"text/plain","accessibility":"public","handler":"minirp://hooks/test.sink/stop"},
                   {"id":"describe","type":"dynamic","mimeType":"text/plain","accessibility":"public","handler":"minirp://hooks/test.sink/describe"},
                   {"id":"status","type":"dynamic","mimeType":"text/plain","accessibility":"public","handler":"minirp://hooks/test.sink/status"}]}
                """, """
                const lines = [];
                globalThis.handlers = {
                    async note(event) { lines.push("static:" + event.arguments.line); },
                    async start(_, api) {
                        const url = "minirp://actions/test.source/fixture";
                        const stub = api.Actions.stub(url);
                        try { api.Hooks.source(url); throw new Error("writer granted"); }
                        catch(e) { if (e.message === "writer granted") throw e; }
                        if (stub.onMyHook || stub.myHook.emit || stub.hooks) throw new Error("Unexpected member");
                        const peek = await stub.myHook.current();
                        return api.Text.encode(peek === undefined ? "empty" : peek.line);
                    },
                    async stop(_, api) {
                        const stub = api.Actions.stub("minirp://actions/test.source/fixture");
                        const pending = stub.myHook.next();
                        const shared = api.Hooks.sharedFlow(stub.position)[Symbol.asyncIterator]();
                        const first = shared.next();
                        await stub.ping();
                        const numbers = [(await first).value];
                        for (let i = 0; i < 3; i++) numbers.push((await shared.next()).value);
                        await shared.return();
                        const current = api.Hooks.stateFlow(stub.position);
                        for await (const value of current) { numbers.push(value); break; }
                        return api.Text.encode(JSON.stringify([(await pending).line, ...numbers]));
                    },
                    async describe(_, api) {
                        const url = "minirp://skills/test.source/notices";
                        const list = await api.Skills.list();
                        const summary = list.find(skill => skill.url === url);
                        if (!summary || summary.hooks || summary.actions || list.some(skill => skill.url.endsWith("/private")))
                            throw new Error("Invalid discovery");
                        const info = await api.Skills.inspect(url);
                        const db = await api.Library.openDB(info.documentation);
                        try {
                            if (!(await db.get("methods", "ping")) || await db.get("methods", "privateAction"))
                                throw new Error("Private method leaked through the shared documentation");
                        } finally { await db.close(); }
                        const bytes = (await api.Assets.read(info.documentation)).bytes;
                        if (Array.from(bytes, byte => String.fromCharCode(byte)).join("").includes("privateAction"))
                            throw new Error("Private method leaked in the raw SQLite image");
                        return api.Text.encode(JSON.stringify({actions:info.actions,hooks:info.hooks}));
                    },
                    async status(_, api) { return api.Text.encode(lines.join(",")); }
                };
                """, dir => File.Move(Path.Combine(dir, "index.js"), Path.Combine(dir, "index.ts"))), false);
            foreach (var id in new[] { "broken", "blocked" })
                runtime.Install(PackService(root.FullName, id, signer,
                    "receive(value: {line:string}): Promise<void>", "receive", $$$$"""
                    {"name":"Consumer","id":"{{{{id}}}}","packageName":"test.{{{{id}}}}","apiVersion":2,"entry":"index.js",
                     "permissions":["model"],"actions":{"subscriptions":{
                       "minirp://hooks/test.source/my-hook":{"service":"minirp://actions/test.{{{{id}}}}/fixture","method":"receive"}}},
                     "skills":[{"name":"receive","description":"Consume lines.","access":{"plugins":["same-signer"]}}]}
                    """, id == "broken"
                    ? "globalThis.handlers = {async receive(){throw new Error('subscriber failure')}};"
                    : "globalThis.handlers = {async receive(_, api){await api.Sessions.generate({text:'hold'})}};"), false);
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            var preset = WorkspaceIds.New();
            async Task<string> Read(PluginPackage package, string name, string? scope = null)
            {
                var asset = runtime.OpenAgentAsset($"minirp://assets/{package.PackageName}/{name}", package.PackageName,
                    package.Signer, new() { ["preset"] = scope ?? preset });
                await using var stream = new AssetStream(asset, deadline.Token);
                using var reader = new StreamReader(stream);
                return await reader.ReadToEndAsync(deadline.Token);
            }
            var reflected = JsonValues.ParseObject(await Read(subscriber, "describe"));
            Assert.AreEqual("Publish fixture values.", reflected.GetObject("actions").GetObject("ping").GetString("description"));
            Assert.AreEqual("Read published lines.", reflected.GetObject("hooks").GetObject("myHook").GetString("description"));
            Assert.AreEqual("empty", await Read(subscriber, "start"));
            Assert.AreEqual("sent", await Read(publisher, "send"));
            await waiting.Task.WaitAsync(deadline.Token);
            while (errors.IsEmpty || await Read(subscriber, "status") != "static:received")
                await Task.Delay(5, deadline.Token);
            Assert.AreEqual("broken", errors.Single());
            Assert.AreEqual("received", await Read(subscriber, "start"));
            Assert.AreEqual("empty", await Read(subscriber, "start", WorkspaceIds.New()));
            Assert.AreEqual("sent", await Read(publisher, "send"));
            Assert.IsFalse(resumed.Task.IsCompleted);
            resumed.TrySetResult();
            runtime.SetScope("blocked", PluginScope.Include(WorkspaceIds.New()));
            runtime.SetScope("broken", PluginScope.Include(WorkspaceIds.New()));
            Assert.AreEqual("""["from agent",1,1,2,3,3]""", await Read(subscriber, "stop"));
            var turn = ExtensionTestFixtures.ActivatedTurn(runtime.Skills("chat", new() { ["preset"] = preset }), ["minirp://skills/test.source/notices"]);
            var result = await CodeMode.Run(port, """
                const client = api.Actions.stub((await api.Skills.inspect("minirp://skills/test.source/notices")).service)
                const pending = client.myHook.next()
                await client.ping()
                const line = (await pending).line
                const info = await api.Skills.inspect("minirp://skills/test.source/notices")
                return {line,actions:info.actions,hooks:info.hooks}
                """, turn.CodeSkills(), (skill, method, args, _, token) => turn.Invoke(method, args, token, skill),
                deadline.Token, turn);
            Assert.AreEqual("from agent", result.GetString("line"));
            result!.AsObject().Remove("line");
            Assert.IsTrue(JsonNode.DeepEquals(reflected, result));
            runtime.Load();
            Assert.AreEqual("empty", await Read(subscriber, "start"));
        }
        finally { root.Delete(true); }
    }
}
