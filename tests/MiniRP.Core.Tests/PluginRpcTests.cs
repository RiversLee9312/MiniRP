using System.Text.Json.Nodes;
using MiniRP.Desktop;
using static MiniRP.Core.Tests.ExtensionTestFixtures;

namespace MiniRP.Core.Tests;

[TestClass]
public sealed class PluginRpcTests
{
    [TestMethod]
    public async Task NestedProtectedCallUsesOnlyTheImmediateSignerAndGroup()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(45));
            using var signer = Certificate();
            using var scripts = new PluginScripts();
            HostPort? port = null;
            port = new(item => Assert.IsTrue(Script(port!, scripts, item)));
            await using var runtime = new PluginRuntime(root.FullName, port, _ => { },
                (_, _, _, _, _) => throw new AssertFailedException());
            runtime.Load();
            const string contract = "identity(input: {tag: string}): Promise<string>";
            runtime.Install(PackService(root.FullName, "target", signer, contract, "identity", """
                {"id":"target","name":"Target","packageName":"test.target","groupId":"test.team","apiVersion":2,"entry":"index.js",
                 "actions":{"handlers":{}},"skills":[{"name":"fixture","description":"Identify the immediate caller.",
                 "access":{"visibility":"protected","plugins":["*"]}}]}
                """, """
                globalThis.handlers = { async identity(event, api) {
                    const caller = await api.Harness.getCaller();
                    return caller.name + ":" + caller.uuid + ":" + caller.execution;
                }};
                """), false);
            var preset = WorkspaceIds.New();
            foreach (var allowed in new[] { false, true })
            {
                var relay = allowed ? "member" : "outside";
                var group = allowed ? "test.team" : "test.other";
                runtime.Install(PackService(root.FullName, relay, signer, contract, "identity", $$$"""
                    {"id":"{{{relay}}}","name":"Relay","packageName":"test.{{{relay}}}","groupId":"{{{group}}}",
                     "apiVersion":2,"entry":"index.js","actions":{"handlers":{}},
                     "skills":[{"name":"fixture","description":"Relay.","access":{"plugins":["public"]}}]}
                    """, """
                    globalThis.handlers = { async identity(event, api) {
                        const caller = await api.Harness.getCaller();
                        if (caller.name !== "test.entry") throw new Error("Expected entry");
                        const service = "minirp://actions/test.target/fixture";
                        const listed = (await api.Skills.list()).some(s => s.service === service);
                        try {
                            const id = await api.Actions.stub(service).identity(event.arguments);
                            const expected = api.Harness.selfUUID + ":" + api.Harness.execution;
                            return listed && id === "test.member:" + expected ? "member" : "wrong-caller";
                        } catch (error) {
                            return listed ? "listed-but-denied" : "denied";
                        }
                    }};
                    """), false);
            }
            var client = runtime.Install(Pack(root.FullName, "entry", signer, """
                {"id":"entry","name":"Entry","packageName":"test.entry","groupId":"test.team","apiVersion":2,
                 "entry":"index.js","actions":{"handlers":{"read":"read"}},"assets":[{"id":"out","type":"dynamic",
                 "mimeType":"text/plain","accessibility":"public","handler":"minirp://hooks/test.entry/read"}]}
                """, """
                globalThis.handlers = { async read(_, api) {
                    const values = await Promise.all(["outside","member"].map(name =>
                        api.Actions.stub("minirp://actions/test." + name + "/fixture").identity({tag:name})));
                    return api.Text.encode(values.join(","));
                }};
                """), false);
            var asset = runtime.OpenAgentAsset("minirp://assets/test.entry/out", client.PackageName, client.Signer,
                new() { ["preset"] = preset });
            await using var stream = new AssetStream(asset, timeout.Token);
            using var reader = new StreamReader(stream);
            Assert.AreEqual("denied,member", await reader.ReadToEndAsync(timeout.Token));
        }
        finally { root.Delete(true); }
    }

    [TestMethod]
    public async Task RevokingOneCallerCancelsItsActiveCrossPackageCallOnly()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            using var signer = Certificate();
            using var scripts = new PluginScripts();
            var requests = new System.Collections.Concurrent.ConcurrentDictionary<string, string>();
            var bothPending = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var cancelled = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            HostPort? port = null;
            port = new(item =>
            {
                if (Script(port!, scripts, item)) return;
                if (item.GetString("kind") == "cancel_io")
                {
                    cancelled.TrySetResult(item.GetString("id"));
                    return;
                }
                Assert.AreEqual("http_request", item.GetString("kind"));
                var tag = JsonValues.ParseObject(item.GetString("body")).GetString("input");
                Assert.IsTrue(requests.TryAdd(tag, item.GetString("id")));
                if (requests.Count == 2) bothPending.TrySetResult();
            });
            await using var runtime = new PluginRuntime(root.FullName, port, _ => { }, (_, _, _, _, _) => throw new AssertFailedException())
            {
                EmbeddingProvider = () => Provider.From(new() { ["model"] = "vectors", ["url"] = "https://fixture.invalid/v1" })
            };
            runtime.Load();
            runtime.Install(PackService(root.FullName, "target", signer, "echo(input: {tag: string}): Promise<string>", "echo", """
                {"id":"target","name":"Target","packageName":"test.target","apiVersion":2,"entry":"index.js",
                 "permissions":["model"],"actions":{"handlers":{}},
                 "skills":[{"name":"fixture","description":"Wait for a result.","access":{"plugins":["public"]}}]}
                """, """
                globalThis.handlers = { async echo(event, api) {
                    await api.Library.embed(event.arguments.tag);
                    return event.arguments.tag;
                }};
                """), false);
            var preset = WorkspaceIds.New();
            var reads = new Dictionary<string, Task<string>>();
            var streams = new List<AssetStream>();
            try
            {
                foreach (var id in new[] { "alpha", "beta" })
                {
                    var caller = runtime.Install(Pack(root.FullName, id, signer, $$$"""
                        {"id":"{{{id}}}","name":"Caller","packageName":"test.{{{id}}}","apiVersion":2,"entry":"index.js",
                         "actions":{"handlers":{"read":"read"}},
                         "assets":[{"id":"out","type":"dynamic","mimeType":"text/plain","accessibility":"public",
                           "handler":"minirp://hooks/test.{{{id}}}/read"}]}
                        """, $$$"""
                        globalThis.handlers = {async read(_, api) {
                            const target = api.Actions.stub("minirp://actions/test.target/fixture");
                            return api.Text.encode(await target.echo({tag:"{{{id}}}"}));
                        }};
                        """), false);
                    var asset = runtime.OpenAgentAsset($"minirp://assets/test.{id}/out", caller.PackageName, caller.Signer,
                        new() { ["preset"] = preset });
                    var stream = new AssetStream(asset, timeout.Token);
                    streams.Add(stream);
                    reads[id] = new StreamReader(stream).ReadToEndAsync(timeout.Token);
                }
                await bothPending.Task.WaitAsync(timeout.Token);
                runtime.SetScope("alpha", PluginScope.Include(WorkspaceIds.New()));
                await Assert.ThrowsAsync<OperationCanceledException>(() => reads["alpha"].WaitAsync(TimeSpan.FromSeconds(5)));
                Assert.AreEqual(requests["alpha"], await cancelled.Task.WaitAsync(timeout.Token), "The target's affected I/O must be cancelled.");
                Assert.IsFalse(reads["beta"].IsCompleted, "An unrelated caller must remain active.");
                port.Reply(new() { ["id"] = requests["beta"], ["done"] = true,
                    ["data"] = """{"data":[{"embedding":[1,0]}]}""" });
                Assert.AreEqual("beta", await reads["beta"].WaitAsync(timeout.Token));
                Assert.IsFalse(timeout.IsCancellationRequested);
            }
            finally { foreach (var stream in streams) await stream.DisposeAsync(); }
        }
        finally { root.Delete(true); }
    }

    [TestMethod]
    public void ManifestRequiresAnUnambiguousClosedObjectForEveryVariant()
    {
        static JsonObject Record(string field, string tag) => new()
        {
            ["type"] = "object", ["additionalProperties"] = false,
            ["properties"] = new JsonObject { [field] = new JsonObject { ["type"] = "string", ["const"] = tag } },
            ["required"] = new JsonArray(field)
        };
        static void Check(JsonObject branch) => PluginRpc.Schema(new JsonObject
        {
            ["type"] = "object", ["oneOf"] = new JsonArray(Record("kind", "ok"), branch)
        }, 0);

        Check(Record("kind", "error"));
        Check(Record("other", "ok"));
        Assert.ThrowsExactly<InvalidDataException>(() => Check(Record("kind", "ok")));
        Assert.ThrowsExactly<InvalidDataException>(() => Check(Record("$minirpBinary", "blob")));
        foreach (var invalid in new JsonObject[]
        {
            new() { ["required"] = new JsonArray() },
            new() { ["required"] = new JsonArray("kind", "kind") },
            new() { ["required"] = new JsonArray("missing") },
            new() { ["additionalProperties"] = true },
            new() { ["unexpected"] = true }
        })
        {
            var branch = Record("kind", "error");
            foreach (var (key, value) in invalid) branch[key] = value?.DeepClone();
            Assert.ThrowsExactly<InvalidDataException>(() => Check(branch));
        }
    }

    [TestMethod]
    public async Task RestoringScopeCannotReviveAnInFlightRequest()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            using var signer = Certificate();
            using var scripts = new PluginScripts();
            var pending = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            HostPort? port = null;
            port = new(item =>
            {
                if (Script(port!, scripts, item) || item.GetString("kind") == "cancel_io") return;
                Assert.AreEqual("http_request", item.GetString("kind"));
                pending.TrySetResult();
            });
            await using var runtime = new PluginRuntime(root.FullName, port, _ => { }, (_, _, _, _, _) => throw new AssertFailedException())
            {
                EmbeddingProvider = () => Provider.From(new() { ["model"] = "vectors", ["url"] = "https://fixture.invalid/v1" })
            };
            runtime.Load();
            var package = runtime.Install(Pack(root.FullName, "scoped", signer, """
                {"name":"Scope","id":"scoped","packageName":"test.scoped","apiVersion":2,"entry":"index.js",
                 "permissions":["model"],"actions":{"handlers":{"read":"read"}},
                 "assets":[{"id":"out","type":"dynamic","mimeType":"text/plain","accessibility":"public",
                   "handler":"minirp://hooks/test.scoped/read"}]}
                """, """
                globalThis.handlers = {async read(_, api) {
                    await api.Library.embed("fixture");
                    return api.Text.encode("must never publish");
                }};
                """), false);
            var preset = WorkspaceIds.New();
            var asset = runtime.OpenAgentAsset("minirp://assets/test.scoped/out", package.PackageName, package.Signer,
                new() { ["preset"] = preset });
            await using var stream = new AssetStream(asset, timeout.Token);
            using var reader = new StreamReader(stream);
            var read = reader.ReadToEndAsync(timeout.Token);
            await pending.Task.WaitAsync(timeout.Token);
            runtime.SetScope(package.Id, PluginScope.Include(WorkspaceIds.New()));
            runtime.SetScope(package.Id, PluginScope.Global);
            await Assert.ThrowsAsync<OperationCanceledException>(() => read.WaitAsync(TimeSpan.FromSeconds(5)));
            Assert.IsFalse(timeout.IsCancellationRequested);
        }
        finally { root.Delete(true); }
    }

    [TestMethod]
    public async Task EmbeddingDependsOnModelPermissionAndKeepsTheProviderPrivate()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            using var signer = Certificate();
            using var scripts = new PluginScripts();
            var requests = 0;
            HostPort? port = null;
            port = new(item =>
            {
                if (Script(port!, scripts, item) || item.GetString("kind") == "cancel_io") return;
                Assert.AreEqual("http_request", item.GetString("kind"));
                Assert.AreEqual("https://fixture.invalid/v1/embeddings", item.GetString("url"));
                Assert.AreEqual("fixture", JsonValues.ParseObject(item.GetString("body")).GetString("input"));
                requests++;
                port!.Reply(new() { ["id"] = item.GetString("id"), ["done"] = true,
                    ["data"] = """{"data":[{"embedding":[1,0]}],"private":"ignored"}""" });
            });
            await using var runtime = new PluginRuntime(root.FullName, port, _ => { }, (_, _, _, _, _) => throw new AssertFailedException())
            {
                EmbeddingProvider = () => Provider.From(new() { ["model"] = "vectors", ["url"] = "https://fixture.invalid/v1" })
            };
            runtime.Load();
            foreach (var (id, permissions, expected) in new[] { ("denied", "[]", "absent"), ("allowed", "[\"model\"]", "[1,0]") })
            {
                var package = runtime.Install(Pack(root.FullName, id, signer, $$$"""
                    {"name":"Client","id":"{{{id}}}","packageName":"test.{{{id}}}","apiVersion":2,"entry":"index.js",
                     "permissions":{{{permissions}}},"actions":{"handlers":{"read":"read"}},
                     "assets":[{"id":"out","type":"dynamic","mimeType":"text/plain","accessibility":"public",
                       "handler":"minirp://hooks/test.{{{id}}}/read"}]}
                    """, """
                    globalThis.handlers = {async read(_, api) {
                        return api.Text.encode(api.Library.embed ? JSON.stringify(await api.Library.embed("fixture")) : "absent");
                    }};
                    """), false);
                var asset = runtime.OpenAgentAsset($"minirp://assets/test.{id}/out", package.PackageName, package.Signer,
                    new() { ["preset"] = WorkspaceIds.New() });
                await using var stream = new AssetStream(asset, default);
                using var reader = new StreamReader(stream);
                Assert.AreEqual(expected, await reader.ReadToEndAsync());
            }
            Assert.AreEqual(1, requests);
        }
        finally { root.Delete(true); }
    }

    [TestMethod]
    public void LegacyToolDeclarationsCannotExposeHandlersToAgents()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            using var signer = Certificate();
            var error = Assert.ThrowsExactly<InvalidDataException>(() => Pack(root.FullName, "legacy", signer, """
                {"id":"legacy","name":"Legacy","packageName":"test.legacy","apiVersion":2,"entry":"index.js",
                 "actions":{"handlers":{"read":"read"}},
                 "skills":[{"name":"reports","description":"Read reports.","agents":["chat"],
                   "tools":[{"name":"read","description":"Read.","parameters":{"type":"object"},
                   "handler":"minirp://hooks/test.legacy/read"}]}]}
                """, "globalThis.handlers = {read(){}};"));
            StringAssert.Contains(error.Message, "PresetAgent");
        }
        finally { root.Delete(true); }
    }

    [TestMethod]
    public void HookOnlyServiceRequiresReadableDocumentation()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            using var signer = Certificate();
            const string manifest = """
                {"name":"Notifier","id":"notifier","packageName":"test.notifier","apiVersion":2,"entry":"index.js",
                 "actions":{"handlers":{"announce":"announce"}}}
                """;
            foreach (var store in new[] { "empty", "documentation" })
            {
                Assert.ThrowsExactly<InvalidDataException>(() => Pack(root.FullName, store, signer, manifest,
                    "globalThis.handlers = {announce(){}};", folder =>
                    {
                        ExportHook(folder, "announce");
                        File.WriteAllBytes(Path.Combine(folder, "reference.library"),
                            LibraryDb.Document(store, new() { ["text"] = "  " }));
                    }));
                Assert.IsFalse(File.Exists(Path.Combine(root.FullName, store + ".plugin")));
            }
        }
        finally { root.Delete(true); }
    }

    [TestMethod]
    public async Task EventDeliveryRequiresASkillExportAndAuthorizedSubscriber()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            using var signer = Certificate();
            using var other = Certificate();
            using var scripts = new PluginScripts();
            HostPort? port = null;
            port = new(item => Assert.IsTrue(Script(port!, scripts, item)));
            await using var runtime = new PluginRuntime(root.FullName, port, _ => { }, (_, _, _, _, _) => throw new AssertFailedException());
            runtime.Load();
            var source = runtime.Install(Pack(root.FullName, "source", signer, """
                {"name":"Source","id":"source","packageName":"test.source","apiVersion":2,"entry":"index.js",
                 "actions":{"handlers":{"publish":"publish"},"events":["ready","internal"]},
                 "assets":[{"id":"counts","type":"dynamic","mimeType":"text/plain","accessibility":"public",
                    "handler":"minirp://hooks/test.source/publish"}]}
                """, """
                globalThis.handlers = {async publish(_,api) {
                    const source = api.Hooks.source("minirp://actions/test.source/notices");
                    if (source.internal || source.ready.next || source.ready.current) throw new Error("Unexpected source access");
                    await source.ready.emit({});
                    return api.Text.encode("sent");
                }};
                """, path => ExportHook(path, "ready")), false);
            var environment = new JsonObject { ["preset"] = WorkspaceIds.New() };
            foreach (var (id, key) in new[] { ("other", other), ("peer", signer) })
            {
                runtime.Install(PackService(root.FullName, id, key, "receive(): Promise<void>", "receive", $$$$"""
                    {"name":"Subscriber","id":"{{{{id}}}}","packageName":"test.{{{{id}}}}","apiVersion":2,"entry":"index.js",
                     "actions":{"handlers":{"status":"status"},"subscriptions":{
                       "minirp://actions/test.source/events/ready":{"service":"minirp://actions/test.{{{{id}}}}/fixture","method":"receive"}}},
                     "skills":[{"name":"receiver","description":"Count accepted events.","access":{"plugins":["same-signer"]}}],
                     "assets":[{"id":"status","type":"dynamic","mimeType":"text/plain","accessibility":"public",
                       "handler":"minirp://hooks/test.{{{{id}}}}/status"}]}
                    """, "let n = 0; globalThis.handlers = {receive(){n++},status(_,api){return api.Text.encode(String(n))}};"), false);
            }
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            async Task<string> Read(string plugin, string name)
            {
                var asset = runtime.OpenAgentAsset($"minirp://assets/test.{plugin}/{name}", source.PackageName, source.Signer, environment);
                await using var stream = new AssetStream(asset, timeout.Token);
                using var reader = new StreamReader(stream);
                return await reader.ReadToEndAsync(timeout.Token);
            }
            Assert.AreEqual("sent", await Read("source", "counts"));
            while (await Read("peer", "status") != "1") await Task.Delay(5, timeout.Token);
            Assert.AreEqual("0", await Read("other", "status"));
        }
        finally { root.Delete(true); }
    }

    [TestMethod]
    public async Task PluginOnlyHookRequiresAnExportingSkillAndAnAuthorizedCaller()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            using var signer = Certificate();
            using var other = Certificate();
            using var scripts = new PluginScripts();
            HostPort? port = null;
            port = new(item => Assert.IsTrue(Script(port!, scripts, item)));
            await using var runtime = new PluginRuntime(root.FullName, port, _ => { }, (_, _, _, _, _) => throw new AssertFailedException());
            runtime.Load();
            var target = Pack(root.FullName, "notifier", signer, """
                {"name":"Notifier","id":"notifier","packageName":"test.notifier","apiVersion":2,"entry":"index.js",
                 "actions":{"handlers":{"announce":"announce","local":"local"}}}
                """, "globalThis.handlers = {announce(){}, local(){}};", path => ExportHook(path, "announce"));
            runtime.Install(target, false);
            var environment = new JsonObject { ["preset"] = WorkspaceIds.New() };
            Assert.IsFalse(runtime.Skills("chat", environment).Any(s => s.Name == "minirp://skills/test.notifier/notices"));
            foreach (var (id, key) in new[] { ("peer", signer), ("outsider", other) })
            {
                var archive = Pack(root.FullName, id, key, $$$"""
                    {"name":"Caller","id":"{{{id}}}","packageName":"test.{{{id}}}","apiVersion":2,"entry":"index.js",
                     "actions":{"handlers":{"read":"read"}},
                     "assets":[{"id":"out","type":"dynamic","mimeType":"text/plain","accessibility":"public",
                         "handler":"minirp://hooks/test.{{{id}}}/read"}]}
                    """, """
                    globalThis.handlers = {async read(_,api) {
                        const url = "minirp://skills/test.notifier/notices";
                        const skills = await api.Skills.list();
                        const lifecycle = skills.find(s => s.url === "minirp://skills/minirp.api/hooks");
                        const guide = await api.Library.openDB(lifecycle.documentation);
                        const tx = guide.transaction("methods");
                        const event = await tx.store.get("event:chat-loaded"); await tx.done;
                        await guide.close();
                        if (event.event !== "chat.loaded" || lifecycle.exports !== undefined ||
                            event.url !== "minirp://hooks/minirp.app/chat-loaded" || !event.description)
                            throw new Error("Missing lifecycle declaration");
                        const visible = skills.some(s => s.url === url);
                        let bound = false, direct = false, hidden = false;
                        try {
                            const client = await api.Skills.open(url);
                            bound = typeof client.announce.current === "function";
                            hidden = !!client.local;
                        } catch {}
                        try {
                            const stub = api.Actions.stub("minirp://actions/test.notifier/notices");
                            direct = typeof stub.announce.next === "function";
                        } catch {}
                        if (api.Hooks.invoke) throw new Error("A Hook cannot be invoked");
                        return api.Text.encode(JSON.stringify([visible,bound,direct,hidden]));
                    }};
                    """);
                var caller = runtime.Install(archive, false);
                var asset = runtime.OpenAgentAsset($"minirp://assets/test.{id}/out", caller.PackageName, caller.Signer, environment);
                await using var stream = new AssetStream(asset, default);
                using var reader = new StreamReader(stream);
                Assert.AreEqual(id == "peer" ? "[true,true,true,false]" : "[false,false,false,false]", await reader.ReadToEndAsync());
            }
        }
        finally { root.Delete(true); }
    }

    [TestMethod]
    public async Task OnlyAnActivatedAuthorizedSkillBindsAgentHooksInCodeMode()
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
            var target = Pack(root.FullName, "notifier", signer, """
                {"name":"Notifier","id":"notifier","packageName":"test.notifier","apiVersion":2,"entry":"index.js",
                 "actions":{"handlers":{"announce":"announce","local":"local"}}}
                """, """
                globalThis.handlers = {announce() {throw new Error("Invoked an event");}, local() {}};
                """, path =>
                {
                    ExportHook(path, "announce");
                    var manifestPath = Path.Combine(path, PluginPackage.ManifestFile);
                    var manifest = LibraryDb.ReadDocument("manifest", File.ReadAllBytes(manifestPath));
                    manifest["skills"]![0]!["access"] = new JsonObject { ["agents"] = new JsonArray("chat") };
                    WriteManifest(path, manifest.ToJsonString());
                });
            var installed = runtime.Install(target, false);
            var environment = new JsonObject { ["preset"] = WorkspaceIds.New(), ["agent"] = "chat" };
            const string id = "minirp://skills/test.notifier/notices";
            Assert.IsFalse(runtime.Skills("env", environment).Any(s => s.Name == id));
            var inactive = new AgentSkill.Turn(runtime.Skills("chat", environment), []);
            Assert.IsFalse(inactive.CodeSkills().ContainsKey(id));
            var turn = ExtensionTestFixtures.ActivatedTurn(runtime.Skills("chat", environment), [id]);
            Assert.IsFalse(turn.OffersCodeTool("hook:announce", id));
            var reply = await CodeMode.Run(port, """
                const {service} = await api.Skills.inspect("minirp://skills/test.notifier/notices");
                const notices = api.Actions.stub(service);
                if (notices.local || typeof notices.announce !== "object") throw new Error("Invalid event");
                return await api.Hooks.watch(notices.announce);
                """, turn.CodeSkills(), (skill, method, args, _, _) =>
                {
                    Assert.AreEqual("Communications", skill);
                    Assert.AreEqual("watch", method);
                    return Task.FromResult<JsonNode?>(args.DeepClone());
                }, default);
            Assert.AreEqual("minirp://hooks/test.notifier/announce", reply.GetString("hook"));
            var hook = reply.GetString("hook");
            var preset = environment.GetString("preset");
            var settings = Path.Combine(root.FullName, "plugins", "data", installed.StorageKey, "settings.sqlite");
            using (var log = new MemoryDb(settings))
            {
                log.Execute("CREATE TABLE IF NOT EXISTS hook_events(seq INTEGER PRIMARY KEY,preset TEXT,url TEXT,payload TEXT,delivery TEXT)");
                log.Execute("INSERT INTO hook_events(preset,url,payload,delivery) VALUES(?,?,?,?)", preset, hook, "{}", WorkspaceIds.New());
            }
            var model = new ModelClient(port, () => new("fixture", "Fixture", "openai", "http://fixture.invalid", "", "fixture"));
            void CheckIdle(bool active, bool expected, string? priorOwner = null, string grant = "")
            {
                var path = Path.Combine(root.FullName, WorkspaceIds.New() + ".sqlite");
                using (var db = new MemoryDb(path))
                    db.WriteInternal(("_context/instructions", new JsonObject { ["active"] = active ? new JsonArray(AgentSkill.Binding(id, priorOwner ?? installed.StorageKey)) : new() }.ToJsonString()),
                        (AgentRun.ExternalPrefix + hook, new JsonObject { ["owner"] = installed.StorageKey, ["preset"] = preset, ["seq"] = "0", ["grant"] = grant }.ToJsonString()));
                using var session = TestAgentSession.Open("chat", path, model, _ => { });
                runtime.ReadAgentHooks(session, preset);
                runtime.ReadAgentHooks(session, preset);
                Assert.AreEqual(expected ? 1 : 0, session.PendingSteers().Count());
            }
            CheckIdle(false, false);
            CheckIdle(true, false, "different-signer");
            CheckIdle(true, true);
            var sibling = WorkspaceIds.New();
            using (var log = new MemoryDb(settings))
            {
                log.Execute("INSERT INTO hook_events(preset,url,payload,delivery) VALUES(?,?,?,?)", sibling, hook, "{}", WorkspaceIds.New());
                log.Execute("CREATE TRIGGER fail_policy BEFORE INSERT ON hook_revocations BEGIN SELECT RAISE(ABORT,'policy test'); END");
                Assert.ThrowsExactly<InvalidOperationException>(() => runtime.SetScope("notifier", PluginScope.Include(sibling)));
                Assert.IsTrue(runtime.Scope(installed).Allows(preset));
                Assert.AreEqual(2, log.Query("SELECT seq FROM hook_events").Count);
                log.Execute("DROP TRIGGER fail_policy");
            }
            CheckIdle(true, true);
            runtime.SetScope("notifier", PluginScope.Include(sibling));
            CheckIdle(true, false);
            Assert.IsFalse(runtime.Skills("chat", environment).Any(s => s.Name == id));
            runtime.SetScope("notifier", PluginScope.Global);
            string renewed;
            using (var log = new MemoryDb(settings))
            {
                Assert.AreEqual(sibling, log.Query("SELECT preset FROM hook_events").Single()["preset"]);
                renewed = log.Query("SELECT grant_id FROM hook_revocations WHERE preset=?", preset).Single()["grant_id"];
                Assert.IsTrue(WorkspaceIds.IsValid(renewed));
                log.Execute("INSERT INTO hook_events(preset,url,payload,delivery) VALUES(?,?,?,?)", preset, hook, "{}", WorkspaceIds.New());
            }
            runtime.Load();
            CheckIdle(true, false);
            CheckIdle(true, true, grant: renewed);
            runtime.SetEnabled("notifier", false, environment);
            runtime.SetEnabled("notifier", true, environment);
            using (var log = new MemoryDb(settings))
            {
                Assert.IsEmpty(log.Query("SELECT seq FROM hook_events"));
                log.Execute("INSERT INTO hook_events(preset,url,payload,delivery) VALUES(?,?,?,?)", preset, hook, "{}", WorkspaceIds.New());
            }
            CheckIdle(true, false, grant: renewed);
        }
        finally { root.Delete(true); }
    }

    [TestMethod]
    public async Task SignedCallersUseTheSameGeneratedContractAsActivatedAgents()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            using var signer = Certificate();
            using var other = Certificate();
            var source = root.CreateSubdirectory("service").FullName;
            var manifest = JsonValues.ParseObject("""
                {"name":"Report","packageName":"test.report","id":"report","apiVersion":2,"entry":"index.ts",
                "actions":{"services":{"report":{"source":"index.ts","interface":"Reports"}}},
                "assets":[{"type":"file","id":"docs","accessibility":"public","mimeType":"application/vnd.sqlite3","path":"docs.library"}],
                "skills":[{"name":"reports","description":"Generate reports.",
                    "service":"minirp://actions/test.report/report","documentation":"minirp://assets/test.report/docs"}]}
                """);
            File.WriteAllBytes(Path.Combine(source, "docs.library"), LibraryDb.Document("documentation", new() { ["text"] = "Report" }));
            File.WriteAllText(Path.Combine(source, "index.ts"), """
                interface Request { line: string }
                type Source = {string:string}|{blob:Blob}|{asset:AssetURL}|{path:PathURL}
                type Report = {kind:"text", value:string}|{kind:"data", value:Blob}
                interface Reports {
                    /** Echo a line with its caller. */
                    echo(args: Request): Promise<string>;
                    wrong(): Promise<boolean>;
                    report(input: Source): Promise<Report>;
                    inspect(input: Report): Promise<Report>;
                    /** Updated. */ readonly ready: AsyncIterable<number>;
                }
                globalThis.services = {report: {
                    async echo(input: Request, api) {
                        const caller = await api.Harness.getCaller();
                        if (arguments.length !== 2 || caller.uuid !== api.Harness.callerUUID ||
                            caller.execution !== api.Harness.callerExecution || caller.uuid === caller.execution ||
                            (await api.Harness.getExecution()).uuid !== api.Harness.selfUUID)
                            throw new Error("Invalid caller identity");
                        if (input.line === "identity") {
                            await Promise.resolve();
                            return JSON.stringify([api.Harness.selfUUID, api.Harness.execution,
                                api.Harness.callerUUID, api.Harness.callerExecution]);
                        }
                        if (caller.kind === "agent") {
                            if (api.library || api.assets || api.skills || api.harness || api.Library.open)
                                throw new Error("Legacy API escaped into the Skill projection");
                            const skill = await api.Skills.inspect("minirp://skills/minirp.api/Ripgrep");
                            const search = await api.Skills.open(skill.url);
                            const result = await search.search({asset:"minirp://assets/test.report/docs",
                                pattern:"Report", stores:["documentation"], pointers:["/text"]});
                            if (result.total !== 1 || result.matches[0].pointer !== "/text")
                                throw new Error("Missing authorized Library result");
                            let denied = false;
                            try { await api.Harness.getExecution("00000000-0000-4000-8000-000000000000"); }
                            catch { denied = true; }
                            if (!denied) throw new Error("Leaked unrelated execution");
                        }
                        return caller.name + ":" + input.line;
                    },
                    async report(input: Source) {
                        if ("blob" in input) return {kind:"data", value:input.blob.slice(0, input.blob.size, input.blob.type)};
                        return {kind:"text",value:input.string ?? input.asset ?? input.path};
                    },
                    async inspect(input: Report) {
                        return input.value === "invalid" ? {kind:"data", value:"not a blob"} : input;
                    },
                    async wrong() { return "false"; }
                }};
                """);
            var archive = Path.Combine(root.FullName, "service.plugin");
            WriteManifest(source, manifest.ToJsonString());
            Assert.ThrowsExactly<InvalidDataException>(() => PluginArchive.Pack(source, archive, signer));
            var declarations = manifest["skills"]!;
            manifest.Remove("skills");
            manifest["actions"]!["services"]!["report"]!["access"] = new JsonObject { ["plugins"] = new JsonArray("*") };
            WriteManifest(source, manifest.ToJsonString());
            Assert.ThrowsExactly<InvalidDataException>(() => PluginArchive.Pack(source, archive, signer));
            manifest["actions"]!["services"]!["report"]!.AsObject().Remove("access");
            WriteManifest(source, manifest.ToJsonString());
            Assert.ThrowsExactly<InvalidDataException>(() => PluginArchive.Pack(source, archive, signer));
            manifest["skills"] = declarations;
            manifest["skills"]![0]!["access"] = JsonValues.ParseObject("""
                {"agents":["chat"],"plugins":["same-signer"]}
                """);
            WriteManifest(source, manifest.ToJsonString());
            PluginArchive.Pack(source, archive, signer);
            using var scripts = new PluginScripts();
            HostPort? port = null;
            port = new(item => Assert.IsTrue(Script(port!, scripts, item)));
            await using var runtime = new PluginRuntime(root.FullName, port, _ => { }, (_, _, _, _, _) => throw new AssertFailedException());
            runtime.Load();
            runtime.Install(archive, false);
            var preset = WorkspaceIds.New();
            AgentSkill.Turn Turn(bool active) => ExtensionTestFixtures.ActivatedTurn(runtime.Skills("chat", new() { ["preset"] = preset, ["agent"] = "chat" }),
                active ? ["minirp://skills/test.report/reports"] : []);
            var args = new JsonObject { ["line"] = "世界" };
            await Assert.ThrowsExactlyAsync<ToolFailure>(() => Turn(false).Invoke("echo", args, default, "minirp://skills/test.report/reports"));
            var turn = Turn(true);
            var reference = turn.LibraryReference("minirp://assets/test.report/docs")!;
            var bytes = await LibraryDb.ReadBytes(reference, MessageAttachments.MaxAssetBytes, default);
            using var guide = LibraryDb.ReadImage(bytes);
            guide.Begin(["methods"], "readonly");
            var method = guide.Get("methods", "echo");
            guide.Commit();
            Assert.AreEqual("Echo a line with its caller.", method.GetString("description"));
            Assert.AreEqual("string", method.GetObject("returns").GetString("type"));
            Assert.IsFalse(turn.Prompt.Contains("Echo a line with its caller.", StringComparison.Ordinal));
            Assert.AreEqual("chat:世界", (await turn.Invoke("echo", args, default, "minirp://skills/test.report/reports"))!.GetValue<string>());
            await Assert.ThrowsExactlyAsync<ToolFailure>(() => turn.Invoke("wrong", new(), default, "minirp://skills/test.report/reports"));
            await Assert.ThrowsExactlyAsync<ToolFailure>(() => turn.Invoke("echo", new(), default, "minirp://skills/test.report/reports"));
            foreach (var invalid in new[] { "{}", """{"blob":"not bytes"}""", """{"string":"x","asset":"minirp://assets/test.report/docs"}""",
                """{"asset":"ordinary string"}""", """{"path":"minirp://assets/test.report/docs"}""",
                """{"string":"x","extra":true}""", """{"blob":{"$minirpBinary":"blob","base64":"?","type":"text/plain"}}""" })
                await Assert.ThrowsExactlyAsync<ToolFailure>(() => turn.Invoke("report", JsonValues.ParseObject(invalid), default, "minirp://skills/test.report/reports"));
            foreach (var invalid in new[] { """{"kind":"missing","value":"x"}""", """{"kind":"text","value":9}""",
                """{"kind":"data","value":"x"}""", """{"kind":"text","value":"invalid"}""" })
                await Assert.ThrowsExactlyAsync<ToolFailure>(() => turn.Invoke("inspect", JsonValues.ParseObject(invalid), default, "minirp://skills/test.report/reports"));
            var binary = await CodeMode.Run(port, """
                const {service} = await api.Skills.inspect("minirp://skills/test.report/reports");
                const reports = api.Actions.stub(service);
                const source = new Blob([new Uint8Array([0,128,255])], { type: "application/octet-stream" });
                const output = await reports.inspect(await reports.report({blob:source}));
                return (await output.value.bytes()).toBase64();
                """, turn.CodeSkills(), (skill, method, input, _, token) =>
                    turn.Invoke(method, input, token, skill), default, turn);
            Assert.AreEqual("AID/", binary!.GetValue<string>());

            foreach (var (id, cert) in new[] { ("allowed", signer), ("denied", other) })
            {
                var client = Pack(root.FullName, id, cert, $$$$"""
                    {"name":"Caller","packageName":"test.{{{{id}}}}","id":"{{{{id}}}}","apiVersion":2,"entry":"index.js",
                     "actions":{"handlers":{"call":"call"}},
                     "assets":[{"type":"dynamic","id":"out","handler":"minirp://hooks/test.{{{{id}}}}/call",
                       "mimeType":"text/plain","accessibility":"public"}]}
                    """, """
                    globalThis.handlers = { async call(_, api) {
                        const url = "minirp://actions/test.report/report";
                        const guideUrl = "minirp://assets/test.report/docs";
                        const allowed = api.environment.caller === "allowed";
                        if (allowed) {
                            const guide = await api.Library.openDB(guideUrl);
                            const root = await guide.get("documentation", "root");
                            if (root.text !== "Report") throw new Error("Missing guide");
                            let refused = false;
                            try { await guide.transaction(["documentation"], "readwrite").done; }
                            catch { refused = true; }
                            if (!refused) throw new Error("Writable signed guide");
                            await guide.close();
                        } else {
                            for (const open of [() => api.Library.openDB(guideUrl), () => api.Assets.open(guideUrl)]) {
                                let refused = false;
                                try { await open(); } catch (error) { refused = error.message.includes("unavailable"); }
                                if (!refused) throw new Error("Unauthorized access to the signed guide");
                            }
                        }
                        const visible = (await api.Skills.list()).find(s => s.service === url);
                        if (Boolean(visible) !== allowed) throw new Error("Discovery policy mismatch.");
                        try {
                            const dynamic = visible ? await api.Skills.open(visible.url) : api.Actions.stub(url);
                            const generated = api.Actions.stub(url);
                            const data = await generated.report({blob:new Blob(["é"], {type:"text/plain"})});
                            if (data.kind !== "data" || data.value.type !== "text/plain" || await data.value.text() !== "é")
                                throw new Error("Binary variant did not round-trip");
                            const text = await dynamic.inspect(await generated.report({string:"ordinary"}));
                            if (text.kind !== "text" || text.value !== "ordinary") throw new Error("Wrong text variant");
                            for (const input of [{}, {string:"a",path:"minirp://files/x"}]) {
                                let rejected = false;
                                try { await generated.report(input); } catch { rejected = true; }
                                if (!rejected) throw new Error("Ambiguous variant accepted");
                            }
                            if (typeof dynamic.ready.current !== "function" ||
                                typeof generated.ready.next !== "function") throw new Error("Missing Hook");
                            const pair = await Promise.all([dynamic.echo({line:"identity"}), generated.echo({line:"identity"})]);
                            const [a,b] = pair.map(JSON.parse);
                            if (a[0] !== b[0] || a[1] === b[1] || a[0] === api.Harness.selfUUID ||
                                [a,b].some(row => row[2] !== api.Harness.selfUUID || row[3] !== api.Harness.execution ||
                                    row.some(id => !/^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/.test(id))))
                                throw new Error("Invocation context crossed a concurrent call");
                            return api.Text.encode(JSON.stringify([await dynamic.echo({line:"a"}), await generated.echo({line:"b"})]));
                        } catch (e) { return api.Text.encode(e.message); }
                    }};
                    """);
                var plugin = runtime.Install(client, false);
                var asset = runtime.OpenAgentAsset($"minirp://assets/test.{id}/out", plugin.PackageName, plugin.Signer,
                    new() { ["preset"] = preset, ["caller"] = id });
                await using var stream = new AssetStream(asset, default);
                using var reader = new StreamReader(stream);
                var result = await reader.ReadToEndAsync();
                if (id == "allowed") Assert.AreEqual("[\"test.allowed:a\",\"test.allowed:b\"]", result);
                else StringAssert.Contains(result, "unavailable");
            }
            runtime.SetScope("report", PluginScope.Include(WorkspaceIds.New()));
            await Assert.ThrowsExactlyAsync<ToolFailure>(() => turn.Invoke("echo", args, default, "minirp://skills/test.report/reports"));
            Assert.ThrowsExactly<UnauthorizedAccessException>(() => reference.Authorize!());
        }
        finally { root.Delete(true); }
    }
    [TestMethod]
    public async Task WorkspaceRequiresADeclaredPermissionAndUsesOnlyTheInvokingAgentsShell()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            using var signer = Certificate();
            var source = root.CreateSubdirectory("workspace").FullName;
            var manifest = JsonValues.ParseObject("""
                {"name":"Workspace","packageName":"test.workspace","id":"runner","apiVersion":2,"entry":"index.ts",
                 "actions":{"services":{"workspace":{"source":"index.ts","interface":"Workspace"}}},
                 "assets":[{"type":"file","id":"docs","accessibility":"public","mimeType":"application/vnd.sqlite3","path":"docs.library"}],
                 "skills":[{"name":"workspace","access":{"agents":["chat"]},"description":"Check workspace.",
                    "service":"minirp://actions/test.workspace/workspace","documentation":"minirp://assets/test.workspace/docs"}]}
                """);
            File.WriteAllBytes(Path.Combine(source, "docs.library"), LibraryDb.Document("documentation", new() { ["text"] = "Workspace" }));
            File.WriteAllText(Path.Combine(source, "index.ts"), """
                interface Workspace { run(input: { scenario: string }): Promise<string> }
                globalThis.services = {workspace: {
                    async run(input, api) {
                        try {
                            if (input.scenario === "reflect") {
                                const url = "minirp://skills/minirp.api/workspace";
                                const listed = (await api.Skills.list()).some(skill => skill.url === url);
                                const info = await api.Skills.inspect(url).catch(() => null);
                                const client = await api.Skills.open(url).catch(() => null);
                                const guide = await api.Library.openDB("minirp://assets/minirp.api/workspace").catch(() => null);
                                try {
                                    return JSON.stringify({listed, inspected: !!info, bound: typeof client?.shell === "function",
                                        direct: typeof api.Workspace?.shell === "function", hook: !!info?.hooks.shellJobs,
                                        field: typeof client?.shellJobs?.current === "function", guide: !!guide,
                                        documented: !!(await guide?.get("methods", "event:shellJobs"))});
                                } finally { await guide?.close(); }
                            }
                            const shell = api.Workspace.shell;
                            const command = "pwd";
                            switch (input.scenario) {
                                case "private": await shell({command, container: await api.Storage.getContainer("plugin")}); break;
                                case "active": await shell({command, container: await api.Storage.getContainer("workspace")}); break;
                                case "legacy": await shell(await api.Storage.getContainer("workspace"), command); break;
                                case "foreign": await shell({command, container:"minirp://containers/other"}); break;
                                case "snake": await shell({command, memory_mib:512}); break;
                                case "array": await shell([command]); break;
                                case "empty": await shell({command:""}); break;
                                case "tooLong": await shell({command:"x".repeat(12001)}); break;
                                case "negative": await shell({command, seconds:-1}); break;
                                case "type": await shell({command, async:"true"}); break;
                                case "fraction": await shell({command, memoryMiB:256.5}); break;
                                case "missing": await shell({}); break;
                                case "waitInvalid": await api.Hooks.stateFlow("minirp://hooks/minirp.app/workspace-shell-jobs")[Symbol.asyncIterator]().next(); break;
                                case "wait": return JSON.stringify((await api.Actions.stub("minirp://actions/minirp.app/workspace").shellJobs.current())[0]);
                                case "run":
                                case "job":
                                    return JSON.stringify(await shell({command,seconds:10,memoryMiB:512,async:input.scenario === "job"}));
                            }
                            return "accepted invalid request";
                        } catch { return "denied"; }
                    }
                }};
                """);
            var preset = WorkspaceIds.New();
            var calls = 0;
            var workspace = new AgentWorkspace((args, ct) =>
            {
                Assert.AreEqual("pwd", args.Command);
                Assert.AreEqual(10, args.Seconds);
                Assert.AreEqual(512, args.MemoryMiB);
                calls++;
                return Task.FromResult(args.Async == true
                    ? new ShellResult(null, null, null, null, "running", "job-key", null, null, null, null, null)
                    : new ShellResult(0, "/workspace", true, 12345, null, null, null, null, false, null, null));
            }, shellJobs: () =>
            {
                var sourceHook = WorkspaceSkill.NewShellJobs();
                sourceHook.Publish([new(0, null, null, null, "success", "job-key",
                    new AssetURL("minirp://assets/test.workspace/output"), null, false, null, null)]);
                return sourceHook.Source.Binding;
            });
            using var cancelled = new CancellationTokenSource();
            cancelled.Cancel();
            await Assert.ThrowsAsync<OperationCanceledException>(() =>
                workspace.Shell.Execute(new() { ["command"] = "pwd" }, cancelled.Token));
            using var scripts = new PluginScripts();
            HostPort? port = null;
            port = new(item => Assert.IsTrue(Script(port!, scripts, item)));
            foreach (var permission in new[] { false, true })
            {
                if (permission) manifest["permissions"] = new JsonArray("workspace.execute");
                WriteManifest(source, manifest.ToJsonString());
                var archive = Path.Combine(root.FullName, $"workspace-{permission}.plugin");
                PluginArchive.Pack(source, archive, signer);
                await using var runtime = new PluginRuntime(root.CreateSubdirectory(WorkspaceIds.New()).FullName, port,
                    _ => { }, (_, _, _, _, _) => throw new AssertFailedException());
                runtime.Load();
                runtime.Install(archive, false);
                async Task<string> Run(AgentWorkspace? current, string scenario)
                {
                    var turn = ExtensionTestFixtures.ActivatedTurn(runtime.Skills("chat", new() { ["preset"] = preset, ["agent"] = "chat" },
                        workspace: current), ["minirp://skills/test.workspace/workspace"]);
                    return JsonValues.GetText(await turn.Invoke("run", new() { ["scenario"] = scenario }, default, "minirp://skills/test.workspace/workspace"));
                }
                async Task CheckReflection(AgentWorkspace? current, bool available, bool hook)
                {
                    var observed = JsonValues.ParseObject(await Run(current, "reflect"));
                    foreach (var key in new[] { "listed", "inspected", "bound", "direct", "guide" })
                        Assert.AreEqual(available, observed.GetBoolean(key, !available), key);
                    foreach (var key in new[] { "hook", "field", "documented" })
                        Assert.AreEqual(hook, observed.GetBoolean(key, !hook), key);
                }
                await CheckReflection(null, false, false);
                await CheckReflection(workspace, permission, permission);
                Assert.AreEqual("denied", await Run(null, "run"));
                Assert.AreEqual("denied", await Run(null, "wait"));
                if (!permission)
                {
                    Assert.AreEqual("denied", await Run(workspace, "run"));
                    Assert.AreEqual("denied", await Run(workspace, "wait"));
                    continue;
                }
                await CheckReflection(new AgentWorkspace((_, _) => throw new AssertFailedException()), true, false);
                foreach (var scenario in new[] { "private", "active", "legacy", "foreign", "snake", "array", "empty",
                    "tooLong", "negative", "type", "fraction", "missing", "waitInvalid" })
                    Assert.AreEqual("denied", await Run(workspace, scenario), scenario);
                var finished = JsonValues.ParseObject(await Run(workspace, "wait"));
                Assert.AreEqual("success", finished.GetString("status"));
                Assert.AreEqual("job-key", finished.GetString("dbKey"));
                Assert.AreEqual("minirp://assets/test.workspace/output", finished.GetString("assetUrl"));
                Assert.AreEqual(0, calls);
                foreach (var scenario in new[] { "run", "job" })
                {
                    var observed = JsonValues.ParseObject(await Run(workspace, scenario));
                    var direct = await workspace.Shell.Execute(new JsonObject { ["command"] = "pwd", ["seconds"] = 10,
                        ["memoryMiB"] = 512, ["async"] = scenario == "job" }, default);
                    Assert.IsTrue(JsonNode.DeepEquals(direct, observed));
                    if (scenario == "job") Assert.AreEqual("job-key", observed.GetString("dbKey"));
                    else
                    {
                        Assert.AreEqual(0, observed.GetInt32("exitCode", -1));
                        Assert.AreEqual("/workspace", observed.GetString("output"));
                        Assert.IsTrue(observed.GetBoolean("outputTruncated"));
                        Assert.AreEqual(12345, observed.GetInt32("outputBytes"));
                        Assert.IsFalse(observed.GetBoolean("timedOut", true));
                    }
                }
            }
            Assert.AreEqual(4, calls);
        }
        finally { root.Delete(true); }
    }
}
