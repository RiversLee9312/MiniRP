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
                 "actions":{"handlers":{}},"skills":[{"name":"Fixture","description":"Identify the immediate caller.",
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
                     "skills":[{"name":"Fixture","description":"Relay.","access":{"plugins":["public"]}}]}
                    """, """
                    globalThis.handlers = { async identity(event, api) {
                        const caller = await api.Harness.getCaller();
                        if (caller.name !== "test.entry") throw new Error("Expected entry");
                        const service = parseURL("minirp://actions/test.target/fixture", "action");
                        const listed = (await api.Skills.list()).some(s => s.service?.href === service.href);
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
                        api.Actions.stub(parseURL("minirp://actions/test." + name + "/fixture", "action")).identity({tag:name})));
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
                EmbeddingProvider = () => Provider.From(new() { ["model"] = "vectors", ["url"] = WebUrl.Parse("https://fixture.invalid/v1")!.ToJson() })
            };
            runtime.Load();
            runtime.Install(PackService(root.FullName, "target", signer, "echo(input: {tag: string}): Promise<string>", "echo", """
                {"id":"target","name":"Target","packageName":"test.target","apiVersion":2,"entry":"index.js",
                 "permissions":["model"],"actions":{"handlers":{}},
                 "skills":[{"name":"Fixture","description":"Wait for a result.","access":{"plugins":["public"]}}]}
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
                            const target = api.Actions.stub(parseURL("minirp://actions/test.target/fixture", "action"));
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
                EmbeddingProvider = () => Provider.From(new() { ["model"] = "vectors", ["url"] = WebUrl.Parse("https://fixture.invalid/v1")!.ToJson() })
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
                Assert.AreEqual("https://fixture.invalid/v1/embeddings", SkillUrlValue.Read(item["url"], "web"));
                Assert.AreEqual("fixture", JsonValues.ParseObject(item.GetString("body")).GetString("input"));
                requests++;
                port!.Reply(new() { ["id"] = item.GetString("id"), ["done"] = true,
                    ["data"] = """{"data":[{"embedding":[1,0]}],"private":"ignored"}""" });
            });
            await using var runtime = new PluginRuntime(root.FullName, port, _ => { }, (_, _, _, _, _) => throw new AssertFailedException())
            {
                EmbeddingProvider = () => Provider.From(new() { ["model"] = "vectors", ["url"] = WebUrl.Parse("https://fixture.invalid/v1")!.ToJson() })
            };
            runtime.Load();
            foreach (var (id, permissions, expected) in new[] { ("denied", "[]", "absent"), ("allowed", "[\"model\"]", "[[1,0],[1,0]]") })
            {
                var package = runtime.Install(Pack(root.FullName, id, signer, $$$"""
                    {"name":"Client","id":"{{{id}}}","packageName":"test.{{{id}}}","apiVersion":2,"entry":"index.js",
                     "permissions":{{{permissions}}},"actions":{"handlers":{"read":"read"}},
                     "assets":[{"id":"out","type":"dynamic","mimeType":"text/plain","accessibility":"public",
                       "handler":"minirp://hooks/test.{{{id}}}/read"},
                       {"id":"sample","type":"file","mimeType":"text/plain","accessibility":"private","path":"sample.txt"},
                       {"id":"picture","type":"file","mimeType":"image/png","accessibility":"private","path":"picture.png"}]}
                    """, """
                    globalThis.handlers = {async read(_, api) {
                        if (!api.Library.embed) return api.Text.encode("absent");
                        const sample = api.Assets.url("sample");
                        const picture = api.Assets.url("picture");
                        const results = [await api.Library.embed("fixture"), await api.Library.embed(sample, "text")];
                        for (const [input, modality] of [
                            [sample, undefined], [sample, "image"], [picture, "image"],
                            [{type:"asset",href:"minirp://assets/test.denied/sample"}, "text"]
                        ]) {
                            let denied = false;
                            try { await api.Library.embed(input, modality); } catch { denied = true; }
                            if (!denied) throw new Error("Accepted an unsupported or unauthorized embedding input.");
                        }
                        return api.Text.encode(JSON.stringify(results));
                    }};
                    """, dir =>
                    {
                        File.WriteAllText(Path.Combine(dir, "sample.txt"), "fixture");
                        File.WriteAllBytes(Path.Combine(dir, "picture.png"), [0x89, 0x50, 0x4e, 0x47]);
                    }), false);
                var asset = runtime.OpenAgentAsset($"minirp://assets/test.{id}/out", package.PackageName, package.Signer,
                    new() { ["preset"] = WorkspaceIds.New() });
                await using var stream = new AssetStream(asset, default);
                using var reader = new StreamReader(stream);
                Assert.AreEqual(expected, await reader.ReadToEndAsync());
            }
            Assert.AreEqual(2, requests);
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
                 "skills":[{"name":"Reports","description":"Read reports.","agents":["chat"],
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
                 "actions":{"handlers":{"publish":"publish"}},
                 "assets":[{"id":"counts","type":"dynamic","mimeType":"text/plain","accessibility":"public",
                    "handler":"minirp://hooks/test.source/publish"}]}
                """, """
                globalThis.handlers = {async publish(_,api) {
                    const source = api.Hooks.source(parseURL("minirp://actions/test.source/notices", "action"));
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
                     "skills":[{"name":"Receiver","description":"Count accepted events.","access":{"plugins":["same-signer"]}}],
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
            Assert.IsFalse(runtime.Skills("chat", environment).Any(s => s.Name == "minirp://skills/test.notifier/Notices"));
            foreach (var (id, key) in new[] { ("peer", signer), ("outsider", other) })
            {
                var archive = Pack(root.FullName, id, key, $$$"""
                    {"name":"Caller","id":"{{{id}}}","packageName":"test.{{{id}}}","apiVersion":2,"entry":"index.js",
                     "actions":{"handlers":{"read":"read"}},
                     "assets":[{"id":"out","type":"dynamic","mimeType":"text/plain","accessibility":"public",
                         "handler":"minirp://hooks/test.{{{id}}}/read"}]}
                    """, """
                    globalThis.handlers = {async read(_,api) {
                        const url = {type:"skill",href:"minirp://skills/test.notifier/Notices"};
                        const skills = await api.Skills.list();
                        const lifecycle = skills.find(s => s.url.href === "minirp://skills/minirp.api/Hooks");
                        await using guide = await api.Library.read(lifecycle.documentation);
                        const event = await guide.get("hooks", "onChatLoaded"); await guide.finish();
                        if (event.event !== "chat.loaded" || lifecycle.exports !== undefined ||
                            event.url?.type !== "hook" || event.url.href !== "minirp://hooks/minirp.app/chat-loaded" || !event.description)
                            throw new Error("Missing lifecycle declaration");
                        const visible = skills.some(s => s.url.href === url.href);
                        if (visible) {
                            const skill = await api.Skills.inspect(url);
                            await using reference = await api.Library.read(skill.documentation);
                            const declaration = await reference.get("hooks", "announce");
                            if (declaration.url?.type !== "hook" || declaration.url.href !== skill.hooks.announce.url.href)
                                throw new Error("The signed Hook guide differs from its reflected URL");
                        }
                        let bound = false, direct = false, hidden = false;
                        try {
                            const client = await api.Skills.open(url);
                            bound = typeof client.announce.current === "function";
                            hidden = !!client.local;
                        } catch {}
                        try {
                            const stub = api.Actions.stub(parseURL("minirp://actions/test.notifier/notices", "action"));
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
            const string id = "minirp://skills/test.notifier/Notices";
            Assert.IsFalse(runtime.Skills("env", environment).Any(s => s.Name == id));
            var inactive = new AgentSkill.Turn(runtime.Skills("chat", environment), []);
            Assert.IsFalse(inactive.CodeSkills().ContainsKey(id));
            var turn = ExtensionTestFixtures.ActivatedTurn(runtime.Skills("chat", environment), [id]);
            Assert.IsFalse(turn.OffersCodeTool("hook:announce", id));
            var reply = await CodeMode.Run(port, """
                const info = await api.Skills.inspect({type:'skill',href:'minirp://skills/test.notifier/Notices'});
                const {service} = info;
                const notices = api.Actions.stub(service);
                if (notices.local || typeof notices.announce !== "object") throw new Error("Invalid event");
                if (api.Hooks.watch || api.Hooks.unwatch) throw new Error("Obsolete subscription API was exposed");
                if ((await api.Hooks.stateFlow(notices.announce).current()) !== undefined) throw new Error("Unexpected current value");
                return info.hooks.announce.url;
                """, turn.CodeSkills(), (_, _, _, _, _) => throw new AssertFailedException(), default, turn);
            var hook = SkillUrlValue.Read(reply, "hook");
            Assert.AreEqual("minirp://hooks/test.notifier/announce", hook);
            var preset = environment.GetString("preset");
            var settings = Path.Combine(root.FullName, "plugins", "data", installed.StorageKey, "settings.sqlite");
            using (var log = new MemoryDb(settings))
            {
                log.Execute("CREATE TABLE IF NOT EXISTS hook_events(seq INTEGER PRIMARY KEY,preset TEXT,url TEXT,payload TEXT,delivery TEXT)");
                log.Execute("INSERT INTO hook_events(preset,url,payload,delivery) VALUES(?,?,?,?)", preset, hook, "{}", WorkspaceIds.New());
            }
            var origin = FlowOrigin.For(installed, PluginActions.Parse(hook))!;
            void Current(MemoryDb log) => log.Execute("""
                INSERT OR REPLACE INTO hook_current(preset,url,contract,payload,delivery) VALUES(?,?,?,?,?)
                """, preset, hook, origin.Contract, "{}", WorkspaceIds.New());
            using (var log = new MemoryDb(settings))
            {
                log.Execute("CREATE TABLE IF NOT EXISTS hook_current(preset TEXT,url TEXT,contract TEXT,payload TEXT,delivery TEXT,PRIMARY KEY(preset,url))");
                log.Execute("CREATE TABLE IF NOT EXISTS hook_subscribers(preset TEXT,url TEXT,session TEXT,PRIMARY KEY(preset,url,session))");
                log.Execute("INSERT INTO hook_subscribers VALUES(?,?,?)", preset, hook, WorkspaceIds.New());
                Current(log);
            }
            var model = new ModelClient(port, () => new("fixture", "Fixture", "openai", ProviderEndpoint.Parse("http://fixture.invalid")!, "", "fixture"));
            void CheckIdle(bool active, bool expected, string? priorOwner = null, string grant = "")
            {
                var path = Path.Combine(root.FullName, WorkspaceIds.New() + ".sqlite");
                using (var db = new MemoryDb(path))
                    db.WriteInternal(("_context/instructions", new JsonObject { ["active"] = active ? new JsonArray(AgentSkill.Binding(id, priorOwner ?? installed.StorageKey)) : new() }.ToJsonString()),
                        (AgentHookJournal.Subscriptions + WorkspaceIds.New(), new JsonObject
                        {
                            ["version"] = 2, ["owner"] = installed.StorageKey, ["preset"] = preset, ["mode"] = "state",
                            ["url"] = SkillUrlValue.Write(hook, "hook"), ["contract"] = origin.Contract,
                            ["seq"] = "0", ["grant"] = grant
                        }.ToJsonString()));
                using var session = TestAgentSession.Open("chat", path, model, _ => { });
                session.HookBus = runtime;
                session.HookPreset = () => preset;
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
                Current(log);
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
                "skills":[{"name":"Reports","description":"Generate reports.",
                    "service":"minirp://actions/test.report/report","documentation":"minirp://assets/test.report/docs"}]}
                """);
            ExtensionTestFixtures.WriteGuideLibrary(Path.Combine(source, "docs.library"), new JsonObject { ["text"] = "Report" },
                new JsonObject
                {
                    ["echo"] = new JsonObject(),
                    ["wrong"] = new JsonObject { ["description"] = "Reject the wrong fixture." },
                    ["report"] = new JsonObject { ["description"] = "Report a value." },
                    ["inspect"] = new JsonObject { ["description"] = "Inspect a report result." }
                },
                new JsonObject { ["ready"] = new JsonObject() });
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
                    /** Updated. */ readonly ready: HookField<number>;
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
                            const skill = await api.Skills.inspect({type:'skill',href:'minirp://skills/minirp.api/Ripgrep'});
                            const search = await api.Skills.open(skill.url);
                            const result = await search.search({asset:api.Assets.url("docs"),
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
                        return {kind:"text",value:input.string ?? input.asset?.href ?? input.path?.href};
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
                active ? ["minirp://skills/test.report/Reports"] : []);
            var args = new JsonObject { ["line"] = "世界" };
            await Assert.ThrowsExactlyAsync<ToolFailure>(() => Turn(false).Invoke("echo", args, default, "minirp://skills/test.report/Reports"));
            var turn = Turn(true);
            var reference = turn.LibraryReference("minirp://assets/test.report/docs")!;
            var bytes = await LibraryDb.ReadBytes(reference, MessageAttachments.MaxAssetBytes, default);
            using var guide = LibraryDb.ReadImage(bytes);
            guide.BeginSkillReferenceV3();
            var method = guide.Get("actions", "echo");
            guide.Commit();
            Assert.AreEqual("Echo a line with its caller.", method.GetString("description"));
            Assert.AreEqual("string", method.GetObject("returns").GetString("type"));
            Assert.IsFalse(turn.Prompt.Contains("Echo a line with its caller.", StringComparison.Ordinal));
            Assert.AreEqual("chat:世界", (await turn.Invoke("echo", args, default, "minirp://skills/test.report/Reports"))!.GetValue<string>());
            await Assert.ThrowsExactlyAsync<ToolFailure>(() => turn.Invoke("wrong", new(), default, "minirp://skills/test.report/Reports"));
            await Assert.ThrowsExactlyAsync<ToolFailure>(() => turn.Invoke("echo", new(), default, "minirp://skills/test.report/Reports"));
            foreach (var invalid in new[] { "{}", """{"blob":"not bytes"}""", """{"string":"x","asset":"minirp://assets/test.report/docs"}""",
                """{"asset":"ordinary string"}""", """{"path":"minirp://assets/test.report/docs"}""",
                """{"string":"x","extra":true}""", """{"blob":{"$minirpBinary":"blob","base64":"?","type":"text/plain"}}""" })
                await Assert.ThrowsExactlyAsync<ToolFailure>(() => turn.Invoke("report", JsonValues.ParseObject(invalid), default, "minirp://skills/test.report/Reports"));
            foreach (var invalid in new[] { """{"kind":"missing","value":"x"}""", """{"kind":"text","value":9}""",
                """{"kind":"data","value":"x"}""", """{"kind":"text","value":"invalid"}""" })
                await Assert.ThrowsExactlyAsync<ToolFailure>(() => turn.Invoke("inspect", JsonValues.ParseObject(invalid), default, "minirp://skills/test.report/Reports"));
            var binary = await CodeMode.Run(port, """
                const {service} = await api.Skills.inspect({type:'skill',href:'minirp://skills/test.report/Reports'});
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
                        const url = parseURL("minirp://actions/test.report/report", "action");
                        const guideUrl = parseURL("minirp://assets/test.report/docs", "asset");
                        const allowed = api.environment.caller === "allowed";
                        if (allowed) {
                            await using guide = await api.Library.read(guideUrl);
                            const root = await guide.get("documentation", "root");
                            if (root.text !== "Report") throw new Error("Missing guide");
                            await guide.finish();
                            let refused = false;
                            try { await using edit = await api.Library.transform(guideUrl); }
                            catch { refused = true; }
                            if (!refused) throw new Error("Writable signed guide");
                        } else {
                            for (const open of [() => api.Library.read(guideUrl), () => api.Assets.open(guideUrl)]) {
                                let refused = false;
                                try { await open(); } catch (error) { refused = error.message.includes("unavailable"); }
                                if (!refused) throw new Error("Unauthorized access to the signed guide");
                            }
                        }
                        const visible = (await api.Skills.list()).find(s => s.service?.href === url.href);
                        if (Boolean(visible) !== allowed) throw new Error("Discovery policy mismatch.");
                        try {
                            const dynamic = visible ? await api.Skills.open(visible.url) : api.Actions.stub(url);
                            const generated = api.Actions.stub(url);
                            if (visible && (dynamic !== generated || dynamic !== api[visible.name] || dynamic !== await api.Skills.open(visible.name)))
                                throw new Error("Dynamic Skill paths returned different clients");
                            for (const skill of await api.Skills.listActive()) {
                                if (!skill.url.href.startsWith("minirp://skills/minirp.api/")) continue;
                                const contract = await api.Skills.inspect(skill.url);
                                const native = await api.Skills.open(skill.url);
                                if (native !== api[skill.name] || native !== api.Actions.stub(contract.service))
                                    throw new Error("Different host client: " + skill.name);
                                const members = [...Object.keys(contract.actions), ...Object.keys(contract.hooks), ...Object.keys(contract.properties ?? {})].sort();
                                if (members.join() !== Object.keys(native).sort().join()) throw new Error("Different host members: " + skill.name);
                            }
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
            await Assert.ThrowsExactlyAsync<ToolFailure>(() => turn.Invoke("echo", args, default, "minirp://skills/test.report/Reports"));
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
                 "skills":[{"name":"Workspace","access":{"agents":["chat"]},"description":"Check workspace.",
                    "service":"minirp://actions/test.workspace/workspace","documentation":"minirp://assets/test.workspace/docs"}]}
                """);
             ExtensionTestFixtures.WriteGuideLibrary(Path.Combine(source, "docs.library"), new JsonObject { ["text"] = "Workspace" },
                 new JsonObject
                 {
                     ["run"] = new JsonObject { ["description"] = "Check workspace." },
                      ["forge"] = new JsonObject { ["description"] = "Return a synthetic task descriptor." },
                      ["forward"] = new JsonObject { ["description"] = "Forward an issued Workspace task." },
                      ["stale"] = new JsonObject { ["description"] = "Attempt to forward a closed invocation's task." },
                      ["data"] = new JsonObject { ["description"] = "Return ordinary data with task-like fields." }
                 }, new JsonObject());
            File.WriteAllText(Path.Combine(source, "index.ts"), """
                 interface Workspace {
                     run(input: { scenario: string }): Promise<string>
                     forge(): Promise<Task>
                     forward(): Promise<{ tasks: ValueTask<TaskController, ShellState>[] }>
                     stale(): Promise<Task>
                     data(): Promise<{ type: string; id: string }>
                 }
                 interface ShellState {
                     exitCode?: number; output?: string; outputTruncated?: boolean; outputBytes?: number;
                     status?: string; id?: string; assetUrl?: AssetURL; error?: string; timedOut?: boolean;
                     size?: number; instruction?: string;
                 }
                 globalThis.services = {workspace: {
                     async forward(_, api) {
                         const task = await api.Workspace.startShell({command:"pwd",seconds:10,memoryMiB:512});
                         globalThis.forwardedTask = task;
                         return {tasks:[task]};
                     },
                     async stale() { return globalThis.forwardedTask; },
                     async data() { return {type:"actionTask", id:"00000000-0000-4000-8000-000000000001"}; },
                    async forge() {
                        return {
                            type:"actionTask", version:1, id:"00000000-0000-4000-8000-000000000001",
                            kind:"shell", status:"running", valueTask:false, controller:{cancel:{
                                parameters:{type:"object",properties:{},required:[],additionalProperties:false},
                                returns:{type:"object",properties:{requested:{type:"boolean"}},required:["requested"],additionalProperties:false}
                            }}
                        };
                    },
                    async run(input, api) {
                        try {
                            if (input.scenario === "reflect") {
                                const url = {type:"skill",href:"minirp://skills/minirp.api/Workspace"};
                                const listed = (await api.Skills.list()).some(skill => skill.url.href === url.href);
                                const info = await api.Skills.inspect(url).catch(() => null);
                                const client = await api.Skills.open(url).catch(() => null);
                                const guide = await api.Library.read(parseURL("minirp://assets/minirp.api/workspace", "asset")).catch(() => null);
                                try {
                                    return JSON.stringify({listed, inspected: !!info, bound: typeof client?.shell === "function",
                                        direct: typeof api.Workspace?.shell === "function",
                                        task: info?.actions.startShell?.kind === "promise" &&
                                            info?.actions.startShell?.resultType?.format === "action-task" &&
                                            info?.actions.startShell?.resultType?.valueTask === true &&
                                            !!info?.actions.startShell?.resultType?.state &&
                                            !!info?.actions.startShell?.resultType?.controller?.cancel,
                                        field: typeof client?.startShell === "function",
                                        legacy: "waitShell" in (client ?? {}) || "watchShell" in (client ?? {}) ||
                                            "cancelShell" in (client ?? {}),
                                        guide: !!guide, documented: !!(await guide?.get("actions", "startShell"))});
                                } finally { await guide?.finish(); }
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
                                case "oldAsync": await shell({command, async:true}); break;
                                case "fraction": await shell({command, memoryMiB:256.5}); break;
                                case "missing": await shell({}); break;
                                case "run": return JSON.stringify(await shell({command,seconds:10,memoryMiB:512}));
                                 case "job": {
                                     const task = await api.Workspace.startShell({command,seconds:10,memoryMiB:512});
                                     if (!task || task.kind !== "shell" || task.status !== "running" ||
                                         typeof task.controller.cancel !== "function" || typeof task.watch !== "function" ||
                                         "state" in task || "type" in task)
                                         throw new Error("Missing Shell ValueTask");
                                     globalThis.previousJob = task;
                                     const history = await task.readHistory({cursor:"0", limit:1});
                                     const flow = await task.watch();
                                     const {requested} = await task.controller.cancel();
                                     return JSON.stringify({id:task.id, kind:task.kind, status:task.status,
                                         cursor:history.cursor, output:history.items[0].output,
                                         watching:typeof flow[Symbol.asyncIterator] === "function", requested});
                                 }
                                 case "stale": await globalThis.previousJob.controller.cancel(); break;
                            }
                            return "accepted invalid request";
                        } catch { return "denied"; }
                    }
                }};
                """);
             var preset = WorkspaceIds.New();
             const string jobId = "00000000-0000-4000-8000-000000000001";
             using var session = TestAgentSession.Open("chat", Path.Combine(root.FullName, "session.sqlite"),
                 new ModelClient(new HostPort(_ => { }), () => throw new AssertFailedException("Unexpected model call.")), _ => { });
             session.Db.WriteInternal((AgentRun.Prefix + "session", WorkspaceIds.New()));
             var context = AgentOutbox.Context(session);
             var sourceId = "shellProbe" + WorkspaceIds.New().Replace("-", "");
             AgentOutbox.RegisterSource(new(sourceId, ValueTask: true, StateSchema: WorkspaceSkill.StateStartShell.Schema, Kind: "shell"));
             using var job = AgentOutbox.Begin(session.Db, jobId, sourceId, context.Owner, context.SessionId, "probe",
                 null, null, default);
             AgentOutbox.PublishState(session.Db, jobId, context.Owner, context.SessionId,
                 WorkspaceSkill.StateStartShell.Write(new ShellOutput(0, "fixture", false, 7, "running", jobId, null,
                     null, false, null, null)));
             var calls = 0;
            var workspace = new AgentWorkspace((args, ct) =>
            {
                Assert.AreEqual("pwd", args.Command);
                Assert.AreEqual(10, args.Seconds);
                Assert.AreEqual(512, args.MemoryMiB);
                calls++;
                return Task.FromResult(new ShellOutput(0, "/workspace", true, 12345, null, null, null, null, false, null, null));
            }, start: (args, _) =>
            {
                Assert.AreEqual("pwd", args.Command);
                Assert.AreEqual(10, args.Seconds);
                Assert.AreEqual(512, args.MemoryMiB);
                calls++;
                var returns = WorkspaceSkill.MethodStartShell.Definition().GetObject("function").GetObject("returns");
                var task = new SkillValueTask<ShellController, ShellOutput>(jobId, "shell", "running",
                    returns.GetObject("controller"), returns.GetObject("state"));
                return Task.FromResult(task);
             }).ForPlugin(session);
            using var cancelled = new CancellationTokenSource();
            cancelled.Cancel();
            await Assert.ThrowsAsync<OperationCanceledException>(() =>
                workspace.Shell.Execute(new() { ["command"] = "pwd" }, cancelled.Token));
            using var scripts = new PluginScripts();
            HostPort? port = null;
            port = new(item => Assert.IsTrue(Script(port!, scripts, item)));
             foreach (var permission in new[] { false, true })
             {
                 if (permission)
                 {
                     manifest["permissions"] = new JsonArray("workspace.execute");
                     manifest.GetArray("skills")[0].GetObject("access")["plugins"] = new JsonArray(new JsonObject
                     {
                         ["packageName"] = "test.taskconsumer",
                         ["signer"] = signer.GetCertHashString(System.Security.Cryptography.HashAlgorithmName.SHA256).ToLowerInvariant()
                     });
                 }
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
                        workspace: current), ["minirp://skills/test.workspace/Workspace"]);
                    return JsonValues.GetText(await turn.Invoke("run", new() { ["scenario"] = scenario }, default, "minirp://skills/test.workspace/Workspace"));
                }
                async Task CheckReflection(AgentWorkspace? current, bool available, bool startable)
                {
                    var observed = JsonValues.ParseObject(await Run(current, "reflect"));
                    foreach (var key in new[] { "listed", "inspected", "bound", "direct", "guide" })
                        Assert.AreEqual(available, observed.GetBoolean(key, !available), key);
                    foreach (var key in new[] { "task", "field", "documented" })
                        Assert.AreEqual(startable, observed.GetBoolean(key, !startable), key + " " + observed.ToJsonString());
                    Assert.IsFalse(observed.GetBoolean("legacy", true), "legacy");
                }
                await CheckReflection(null, false, false);
                await CheckReflection(workspace, permission, permission);
                Assert.AreEqual("denied", await Run(null, "run"));
                Assert.AreEqual("denied", await Run(null, "job"));
                if (!permission)
                {
                    Assert.AreEqual("denied", await Run(workspace, "run"));
                    Assert.AreEqual("denied", await Run(workspace, "job"));
                    continue;
                }
                await CheckReflection(new AgentWorkspace((_, _) => throw new AssertFailedException()), true, false);
                foreach (var scenario in new[] { "private", "active", "legacy", "foreign", "snake", "array", "empty",
                    "tooLong", "negative", "type", "oldAsync", "fraction", "missing" })
                    Assert.AreEqual("denied", await Run(workspace, scenario), scenario);
                Assert.AreEqual(0, calls);
                var observedRun = JsonValues.ParseObject(await Run(workspace, "run"));
                var directRun = await workspace.ShellAction("shell").Execute(new JsonObject { ["command"] = "pwd", ["seconds"] = 10,
                    ["memoryMiB"] = 512 }, default);
                Assert.IsTrue(JsonNode.DeepEquals(directRun, observedRun));
                Assert.AreEqual(0, observedRun.GetInt32("exitCode", -1));
                Assert.AreEqual("/workspace", observedRun.GetString("output"));
                Assert.IsTrue(observedRun.GetBoolean("outputTruncated"));
                Assert.AreEqual(12345, observedRun.GetInt32("outputBytes"));
                Assert.IsFalse(observedRun.GetBoolean("timedOut", true));
                 var observedJob = JsonValues.ParseObject(await Run(workspace, "job"));
                 Assert.AreEqual(jobId, observedJob.GetString("id"));
                 Assert.AreEqual("shell", observedJob.GetString("kind"));
                 Assert.AreEqual("running", observedJob.GetString("status"));
                 Assert.AreEqual("0", observedJob.GetString("cursor"));
                 Assert.AreEqual("fixture", observedJob.GetString("output"));
                 Assert.IsTrue(observedJob.GetBoolean("watching"));
                 Assert.IsTrue(observedJob.GetBoolean("requested"));
                 Assert.AreEqual("denied", await Run(workspace, "stale"));
                  var turn = ActivatedTurn(runtime.Skills("chat", new() { ["preset"] = preset, ["agent"] = "chat" },
                      workspace: workspace).Append(OutboxSkill.Bind(new AgentRun(session, null), session)),
                      ["minirp://skills/test.workspace/Workspace"]);
                  var forged = await Assert.ThrowsExactlyAsync<InvalidOperationException>(() =>
                      turn.Invoke("forge", new(), default, "minirp://skills/test.workspace/Workspace"));
                  StringAssert.Contains(forged.Message, "Only a host-issued task");
                  var lookups = new List<string>();
                  var forwarded = await CodeMode.Run(port, """
                      const relay = await api.Skills.open({type:"skill", href:"minirp://skills/test.workspace/Workspace"});
                      const {tasks:[task]} = await relay.forward();
                      const outbox = await api.Skills.open("Outbox");
                      const tasks = await outbox.listTasks();
                      if (tasks.length !== 1 || tasks[0] !== task || await outbox.getTask({id:task.id}) !== task)
                          throw new Error("Forwarding did not preserve the same Outbox task.");
                      const history = await task.readHistory({cursor:"0", limit:1});
                      const ordinary = await relay.data();
                      if (ordinary.type !== "actionTask" || ordinary.id !== task.id ||
                          "controller" in ordinary || "watch" in ordinary)
                          throw new Error("An ordinary result gained Task methods.");
                      let denied = false;
                      try { await relay.stale(); } catch { denied = true; }
                      if (!denied) throw new Error("An old invocation issued a task.");
                      return history.items[0].output;
                      """, turn.CodeSkills(), (skill, name, args, _, ct) => turn.Invoke(name, args, ct, skill),
                      default, active: turn, taskTransport: OutboxSkill.Transport(null, session, controlMode: false),
                      taskLookup: (id, ct) =>
                      {
                          lookups.Add(id);
                          return OutboxSkill.Invoke(null, session, OutboxSkill.GetTaskName, new() { ["id"] = id },
                              controlMode: false, ct);
                      });
                  Assert.AreEqual("fixture", forwarded!.GetValue<string>());
                  CollectionAssert.AreEqual(new[] { jobId }, lookups);
                  Assert.HasCount(1, AgentOutbox.ListTasks(context));

                  var consumerSource = root.CreateSubdirectory("task-consumer").FullName;
                  WriteManifest(consumerSource, """
                      {"name":"Task Consumer","packageName":"test.taskconsumer","id":"task-consumer","apiVersion":2,"entry":"index.ts",
                       "permissions":["workspace.execute"],
                       "actions":{"services":{"consumer":{"source":"index.ts","interface":"Consumer"}}},
                       "assets":[{"type":"file","id":"docs","accessibility":"public","mimeType":"application/vnd.sqlite3","path":"docs.library"}],
                       "skills":[{"name":"TaskConsumer","access":{"agents":["chat"]},"description":"Read a forwarded task.",
                           "service":"minirp://actions/test.taskconsumer/consumer","documentation":"minirp://assets/test.taskconsumer/docs"}]}
                      """);
                  WriteGuideLibrary(Path.Combine(consumerSource, "docs.library"), new() { ["text"] = "Task Consumer" },
                      new() { ["read"] = new JsonObject { ["description"] = "Read a forwarded task." } }, new());
                  File.WriteAllText(Path.Combine(consumerSource, "index.ts"), """
                      interface Consumer { read(): Promise<string> }
                      globalThis.services = { consumer: {
                          async read(_, api) {
                              const service = api.Actions.stub(parseURL("minirp://actions/test.workspace/workspace", "action"));
                              const {tasks:[task]} = await service.forward();
                              const {items} = await task.readHistory({limit:1});
                              return task.id + ":" + items[0].output;
                          }
                      }};
                      """);
                  var consumerArchive = Path.Combine(root.FullName, "task-consumer.plugin");
                  PluginArchive.Pack(consumerSource, consumerArchive, signer);
                  runtime.Install(consumerArchive, false);
                  const string consumerUrl = "minirp://skills/test.taskconsumer/TaskConsumer";
                  var consumer = ActivatedTurn(runtime.Skills("chat", new() { ["preset"] = preset, ["agent"] = "chat" },
                      workspace: workspace), [consumerUrl]);
                  Assert.AreEqual(jobId + ":fixture", JsonValues.GetText(await consumer.Invoke("read", new(), default, consumerUrl)));
                  Assert.HasCount(1, AgentOutbox.ListTasks(context));
            }
             Assert.AreEqual(5, calls);
        }
        finally { root.Delete(true); }
    }
}
