using System.Collections.Concurrent;
using System.Text.Json.Nodes;
using MiniRP.Desktop;
using static MiniRP.Core.Tests.ExtensionTestFixtures;

namespace MiniRP.Core.Tests;

[TestClass]
public sealed class HookFlowTests
{
    private static JsonObject HookSource() => new() { ["type"] = "hook", ["href"] = "minirp://hooks/test.fixture/source" };

    [TestMethod]
    public async Task FlowCompletionDeliversTheTerminalValueToEachReaderAndThenEnds()
    {
        var topic = new FlowTopic();
        using var session = new FlowSession(_ => new(topic, _ => { }));
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        JsonArray ReadBoth(int offset) => new(
            new JsonObject { ["id"] = offset + 1, ["reader"] = 1, ["mode"] = "state", ["source"] = HookSource() },
            new JsonObject { ["id"] = offset + 2, ["reader"] = 2, ["mode"] = "state", ["source"] = HookSource() });

        var replies = await session.Register(ReadBoth(0));
        topic.Emit(JsonValue.Create("finished"), null);
        topic.Complete();
        topic.Emit(JsonValue.Create("late"), null);
        await session.Drain(replies, timeout.Token);
        Assert.HasCount(2, replies);
        Assert.IsTrue(replies.All(item => item.GetString("value") == "finished"));

        var eof = await session.Register(ReadBoth(2));
        await session.Drain(eof, timeout.Token);
        Assert.HasCount(2, eof);
        Assert.IsTrue(eof.All(item => item.GetBoolean("closed")));
    }

    [TestMethod]
    public async Task AssetFlowFiltersBeforeBufferingAndRechecksTheGrantBeforeReading()
    {
        var topic = new FlowTopic();
        var selected = new PluginAsset("selected", "dynamic", "text/plain", "public", "", "", false);
        var other = selected with { Id = "other" };
        var granted = true;
        var href = "minirp://assets/test.probe/selected";
        using var session = new FlowSession(_ => new(topic, _ =>
        {
            if (!granted) throw new UnauthorizedAccessException("Grant revoked.");
        }, Matches: item => item?.Id == selected.Id, Project: state => PluginRuntime.AssetChange(state?.Value, state?.Revision)));
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        JsonArray Next(int id) => new(new JsonObject { ["id"] = id, ["reader"] = 1, ["mode"] = "shared", ["source"] = AssetUrlValue.Write(href) });
        JsonObject Value(string url) => new()
        {
            ["url"] = url, ["source"] = "minirp://hooks/test.probe/changed",
            ["reason"] = "invalidate"
        };
        var revision = WorkspaceIds.New();
        var replies = await session.Register(Next(1));
        topic.Emit(Value(href), selected, revision);
        for (var i = 0; i < 128; i++) topic.Emit(Value("minirp://assets/test.probe/other"), other, WorkspaceIds.New());
        await session.Drain(replies, timeout.Token);
        var result = replies.Single().GetObject("value");
        Assert.AreEqual("asset", result.GetObject("url").GetString("type"));
        Assert.AreEqual(href, result.GetObject("url").GetString("href"));
        Assert.AreEqual("hook", result.GetObject("source").GetString("type"));
        Assert.AreEqual(revision, result.GetString("revision"));
        var next = await session.Register(Next(2));
        granted = false;
        topic.Emit(Value(href), selected, WorkspaceIds.New());
        await session.Drain(next, timeout.Token);
        Assert.AreEqual("Grant revoked.", next.Single().GetString("error"));
    }

    private sealed class SeededSubscriber(FlowTopic.Reader reader, bool isState, List<int?> pending, List<int?> read)
    {
        internal FlowTopic.Reader Reader { get; } = reader;
        internal bool IsState { get; } = isState;
        internal List<int?> Pending { get; } = pending;
        internal List<int?> Read { get; } = read;
        internal long Skipped;
        internal bool Faulted;
    }

    [TestMethod]
    public void SeededFlowTransitionsMatchTheStateAndSharedContracts()
    {
        for (var seed = 0; seed < 24; seed++)
        {
            var random = new Random(seed);
            var topic = new FlowTopic();
            var subscribers = new Dictionary<int, SeededSubscriber>();
            int? current = null;
            var hasCurrent = false;
            try
            {
                for (var step = 0; step < 512; step++)
                {
                    var slot = random.Next(4);
                    switch (random.Next(6))
                    {
                        case 0 when !subscribers.ContainsKey(slot):
                            var state = random.Next(2) == 0;
                            var reader = topic.Open(state ? "state" : "shared", () => { }, _ => { });
                            subscribers.Add(slot, new(reader, state, state && hasCurrent ? [current] : [], []));
                            break;
                        case 1 when subscribers.Remove(slot, out var released):
                            released.Reader.Dispose();
                            break;
                        case 2 when subscribers.TryGetValue(slot, out var subscriber):
                            if (!subscriber.IsState && subscriber.Pending.Count == 0 && subscriber.Skipped != 0)
                            {
                                Assert.IsTrue(subscriber.Reader.Read(out var gapValue, out var gap),
                                    $"Seed {seed}, step {step}, reader {slot}");
                                Assert.IsNull(gapValue);
                                Assert.IsNotNull(gap);
                                Assert.AreEqual(subscriber.Skipped, gap.Skipped);
                                Assert.IsTrue(subscriber.Reader.Completed);
                                subscriber.Skipped = 0;
                                subscriber.Faulted = true;
                                break;
                            }
                            var next = subscriber.IsState ? subscriber.Pending.LastOrDefault() : subscriber.Pending.FirstOrDefault();
                            var hasPending = subscriber.Pending.Count != 0;
                            var duplicate = subscriber.IsState && subscriber.Read.Count != 0 && subscriber.Read[^1] == next;
                            var expects = hasPending && !duplicate && !subscriber.Faulted;
                            var readResult = subscriber.Reader.Read(out var value, out var readGap);
                            Assert.IsNull(readGap, $"Seed {seed}, step {step}, reader {slot}");
                            Assert.AreEqual(expects, readResult, $"Seed {seed}, step {step}, reader {slot}");
                            if (expects)
                            {
                                Assert.AreEqual(next, value!.Value?.GetValue<int>(), $"Seed {seed}, step {step}, reader {slot}");
                                subscriber.Read.Add(next);
                            }
                            if (subscriber.IsState) subscriber.Pending.Clear();
                            else if (hasPending) subscriber.Pending.RemoveAt(0);
                            break;
                        case 3:
                            using (var peek = topic.Open("current", () => { }, _ => { }))
                            {
                                Assert.IsTrue(peek.Read(out var latest));
                                Assert.AreEqual(hasCurrent, latest is not null);
                                Assert.AreEqual(current, latest?.Value?.GetValue<int>());
                            }
                            break;
                        default:
                            var sample = random.Next(5);
                            current = sample == 0 ? null : sample;
                            hasCurrent = true;
                            topic.Emit(current is { } number ? JsonValue.Create(number) : null, null);
                            foreach (var consumer in subscribers.Values)
                            {
                                if (consumer.IsState)
                                {
                                    consumer.Pending.Clear();
                                    consumer.Pending.Add(current);
                                    continue;
                                }
                                if (consumer.Faulted) continue;
                                if (consumer.Skipped != 0 || consumer.Pending.Count == FlowTopic.SharedCapacity)
                                    consumer.Skipped++;
                                else
                                    consumer.Pending.Add(current);
                            }
                            break;
                    }
                }
                topic.Retire();
                foreach (var consumer in subscribers.Values)
                    Assert.ThrowsExactly<InvalidOperationException>(() => consumer.Reader.Read(out _));
                Assert.ThrowsExactly<InvalidOperationException>(() => topic.Open("shared", () => { }, _ => { }));
            }
            finally
            {
                foreach (var consumer in subscribers.Values) consumer.Reader.Dispose();
            }
        }
    }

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
        for (var index = 0; index < 2; index++)
        {
            Assert.IsTrue(shared.Read(out var empty, out var noGap));
            Assert.IsNull(noGap);
            Assert.IsNull(empty!.Value);
        }
        for (var expected = 1; expected <= 62; ++expected)
        {
            Assert.IsTrue(shared.Read(out var item, out var noGap));
            Assert.IsNull(noGap);
            Assert.AreEqual(expected, item!.Value!.GetValue<int>());
        }
        Assert.IsTrue(shared.Read(out var missing, out var gap));
        Assert.IsNull(missing);
        Assert.IsNotNull(gap);
        Assert.AreEqual(38, gap.Skipped);
        Assert.IsTrue(shared.Completed);
        Assert.IsFalse(shared.Read(out _));

        using var run = new FlowSession(_ => new(topic, _ => { }));
        var replies = await run.Register(new JsonArray(new JsonObject { ["mode"] = "next", ["reader"] = 1, ["id"] = 2, ["source"] = HookSource() }));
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
                "ping(): Promise<void>; readonly myHook: HookField<{line: string}>; readonly position: HookField<number>", "ping", """
                {"name":"Publisher","id":"source","packageName":"test.source","apiVersion":2,"entry":"index.js",
                 "actions":{"handlers":{"send":"send"}},
                 "skills":[{"name":"Notices","description":"New lines.","access":{"agents":["chat"],"plugins":["same-signer"]}}],
                 "assets":[{"id":"send","type":"dynamic","mimeType":"text/plain","accessibility":"public",
                    "handler":"minirp://hooks/test.source/send"}]}
                """, """
                globalThis.handlers = { async ping(_, api) {
                    const output = api.Hooks.source(parseURL("minirp://actions/test.source/fixture", "action"));
                    await output.myHook.emit({line:"from agent"});
                    for (const n of [1, 1, 2, 3]) await output.position.emit(n);
                }, async send(_, api) {
                    const output = api.Hooks.source(parseURL("minirp://actions/test.source/fixture", "action"));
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
                        {"name":"Private","description":"Private notices.","access":{"agents":["preset"],"plugins":["private"]},
                         "documentation":"minirp://assets/test.source/guide","service":"minirp://actions/test.source/private"}
                        """));
                    File.WriteAllBytes(manifestPath, LibraryDb.Document("manifest", manifest));
                    File.WriteAllText(Path.Combine(folder, "contract.ts"), """
                        interface Fixture {
                          /** Publish fixture values. */
                          ping(): Promise<void>;
                          /** Read published lines. */
                          readonly myHook: HookField<{line: string}>;
                          readonly position: HookField<number>;
                        }
                        interface PrivateService {
                          /** Private fixture operation. */
                          privateAction(): Promise<boolean>;
                        }
                        """);
                    File.AppendAllText(Path.Combine(folder, "index.js"), "\nservices.private = {async privateAction() { return true; }};");
                    ExtensionTestFixtures.AddGuideMember(Path.Combine(folder, "guide.library"), "actions", "ping", documented: true);
                    ExtensionTestFixtures.AddGuideMember(Path.Combine(folder, "guide.library"), "actions", "privateAction", documented: true);
                    ExtensionTestFixtures.AddGuideMember(Path.Combine(folder, "guide.library"), "hooks", "myHook", documented: true);
                    ExtensionTestFixtures.AddGuideMember(Path.Combine(folder, "guide.library"), "hooks", "position", documented: false);
                }), false);
            var subscriber = runtime.Install(PackService(root.FullName, "sink", signer,
                "note(data: {line: string}): Promise<void>", "note", """
                {"name":"Receiver","id":"sink","packageName":"test.sink","apiVersion":2,"entry":"index.ts",
                 "actions":{"handlers":{"start":"start","stop":"stop","status":"status","describe":"describe"},"subscriptions":{
                    "minirp://hooks/test.source/my-hook":{"service":"minirp://actions/test.sink/fixture","method":"note"}}},
                 "skills":[{"name":"Receive","description":"Keep lines.","access":{"plugins":["same-signer"]}}],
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
                        const url = parseURL("minirp://actions/test.source/fixture", "action");
                        const stub = api.Actions.stub(url);
                        try { api.Hooks.source(url); throw new Error("writer granted"); }
                        catch(e) { if (e.message === "writer granted") throw e; }
                        if (stub.onMyHook || stub.myHook.emit || stub.hooks) throw new Error("Unexpected member");
                        const peek = await stub.myHook.current();
                        return api.Text.encode(peek === undefined ? "empty" : peek.line);
                    },
                    async stop(_, api) {
                        const stub = api.Actions.stub(parseURL("minirp://actions/test.source/fixture", "action"));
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
                        const url = {type:"skill",href:"minirp://skills/test.source/Notices"};
                        const list = await api.Skills.list();
                        const summary = list.find(skill => skill.url.href === url.href);
                        if (!summary || summary.hooks || summary.actions || list.some(skill => skill.url.href.endsWith("/Private")))
                            throw new Error("Invalid discovery");
                        const info = await api.Skills.inspect(url);
                        await using db = await api.Library.read(info.documentation);
                        if (!(await db.get("actions", "ping")) || await db.get("actions", "privateAction"))
                            throw new Error("Private method leaked through the shared documentation");
                        await db.finish();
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
                     "skills":[{"name":"Receive","description":"Consume lines.","access":{"plugins":["same-signer"]}}]}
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
            var turn = ExtensionTestFixtures.ActivatedTurn(runtime.Skills("chat", new() { ["preset"] = preset }), ["minirp://skills/test.source/Notices"]);
            var result = await CodeMode.Run(port, """
                const client = api.Actions.stub((await api.Skills.inspect({type:'skill',href:'minirp://skills/test.source/Notices'})).service)
                const pending = client.myHook.next()
                await client.ping()
                const line = (await pending).line
                const info = await api.Skills.inspect({type:'skill',href:'minirp://skills/test.source/Notices'})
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
