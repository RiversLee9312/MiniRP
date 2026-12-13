using System.Text.Json.Nodes;
using MiniRP.Desktop;
using static MiniRP.Core.Tests.ExtensionTestFixtures;

namespace MiniRP.Core.Tests;

[TestClass]
public sealed class PluginRpcTests
{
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
                        return api.text.encode(api.library.embed ? JSON.stringify(await api.library.embed("fixture")) : "absent");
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
                    const source = api.hooks.source("minirp://actions/test.source/notices");
                    if (source.internal || source.ready.next || source.ready.current) throw new Error("Unexpected source access");
                    await source.ready.emit({});
                    return api.text.encode("sent");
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
                    """, "let n = 0; globalThis.handlers = {receive(){n++},status(_,api){return api.text.encode(String(n))}};"), false);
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
            Assert.IsFalse(runtime.Skills("chat", environment).Any(s => s.Name == "notifier-notices"));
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
                        const skills = await api.skills.list();
                        const lifecycle = skills.find(s => s.url === "minirp://skills/minirp.api/hooks");
                        const guide = await api.library.open(lifecycle.documentation);
                        const event = await guide.transaction("methods", "readonly", tx => tx.objectStore("methods").get("event:chat-loaded"));
                        await guide.close();
                        if (event.event !== "chat.loaded" || lifecycle.exports !== undefined ||
                            event.url !== "minirp://hooks/minirp.app/chat-loaded" || !event.description)
                            throw new Error("Missing lifecycle declaration");
                        const visible = skills.some(s => s.url === url);
                        let bound = false, direct = false, hidden = false;
                        try {
                            const client = await api.skills.open(url);
                            bound = typeof client.announce.current === "function";
                            hidden = !!client.local;
                        } catch {}
                        try {
                            const stub = api.actions.stub("minirp://actions/test.notifier/notices");
                            direct = typeof stub.announce.next === "function";
                        } catch {}
                        if (api.hooks.invoke) throw new Error("A Hook cannot be invoked");
                        return api.text.encode(JSON.stringify([visible,bound,direct,hidden]));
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
            const string id = "notifier-notices";
            Assert.IsFalse(runtime.Skills("env", environment).Any(s => s.Name == id));
            var inactive = new AgentSkill.Turn(runtime.Skills("chat", environment), []);
            Assert.IsFalse(inactive.CodeSkills().ContainsKey(id));
            var turn = new AgentSkill.Turn(runtime.Skills("chat", environment), [id]);
            Assert.IsFalse(turn.OffersCodeTool("hook:announce", id));
            var reply = await CodeMode.Run(port, """
                const {service} = await inspect_skill("notifier-notices");
                const notices = actions.stub(service);
                if (notices.local || typeof notices.announce !== "object") throw new Error("Invalid event");
                return await hooks.watch(notices.announce);
                """, turn.CodeSkills(), (skill, method, args, _, _) =>
                {
                    Assert.AreEqual("communications", skill);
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
            void CheckIdle(bool active, bool expected)
            {
                var path = Path.Combine(root.FullName, WorkspaceIds.New() + ".sqlite");
                using (var db = new MemoryDb(path))
                    db.WriteInternal(("_context/instructions", new JsonObject { ["active"] = active ? new JsonArray(id) : new() }.ToJsonString()),
                        (AgentRun.ExternalPrefix + hook, new JsonObject { ["owner"] = installed.StorageKey, ["preset"] = preset, ["seq"] = "0" }.ToJsonString()));
                using var session = TestAgentSession.Open("chat", path, model, _ => { });
                runtime.ReadAgentHooks(session, preset);
                runtime.ReadAgentHooks(session, preset);
                Assert.AreEqual(expected ? 1 : 0, session.PendingSteers().Count());
            }
            CheckIdle(false, false);
            CheckIdle(true, true);
            runtime.SetScope("notifier", PluginScope.Include(WorkspaceIds.New()));
            CheckIdle(true, false);
            Assert.IsFalse(runtime.Skills("chat", environment).Any(s => s.Name == id));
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
                interface Reports {
                    /** Echo a line with its caller. */
                    echo(args: Request): Promise<string>;
                    wrong(): Promise<boolean>;
                    /** Updated. */ readonly ready: AsyncIterable<number>;
                }
                globalThis.services = {report: {
                    async echo(input: Request, api, caller) { return (caller.agent || caller.sender) + ":" + input.line; },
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
            AgentSkill.Turn Turn(bool active) => new(runtime.Skills("chat", new() { ["preset"] = preset, ["agent"] = "chat" }),
                active ? ["report-reports"] : []);
            var args = new JsonObject { ["line"] = "世界" };
            await Assert.ThrowsExactlyAsync<ToolFailure>(() => Turn(false).Invoke("echo", args, default, "report-reports"));
            var turn = Turn(true);
            var reference = await turn.Invoke("transaction", new()
            {
                ["url"] = "minirp://assets/test.report/docs", ["store"] = "methods",
                ["operations"] = new JsonArray(new JsonObject { ["op"] = "get", ["key"] = "echo" })
            }, default, "library");
            var method = reference.GetArray("results")[0];
            Assert.AreEqual("Echo a line with its caller.", method.GetString("description"));
            Assert.AreEqual("string", method.GetObject("returns").GetString("type"));
            Assert.IsFalse(turn.Prompt.Contains("Echo a line with its caller.", StringComparison.Ordinal));
            Assert.AreEqual("chat:世界", (await turn.Invoke("echo", args, default, "report-reports"))!.GetValue<string>());
            await Assert.ThrowsExactlyAsync<ToolFailure>(() => turn.Invoke("wrong", new(), default, "report-reports"));
            await Assert.ThrowsExactlyAsync<ToolFailure>(() => turn.Invoke("echo", new(), default, "report-reports"));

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
                        const guide = await api.library.open("minirp://assets/test.report/docs");
                        const root = await guide.transaction(["documentation"], "readonly", tx => tx.objectStore("documentation").get("root"));
                        if (root.text !== "Report") throw new Error("Missing guide");
                        let refused = false;
                        try { await guide.transaction(["documentation"], "readwrite", () => {}); }
                        catch { refused = true; }
                        if (!refused) throw new Error("Writable signed guide");
                        await guide.close();
                        const visible = (await api.skills.list()).find(s => s.service === url);
                        const allowed = api.environment.caller === "allowed";
                        if (Boolean(visible) !== allowed) throw new Error("Discovery policy mismatch.");
                        try {
                            const dynamic = visible ? await api.skills.open(visible.url) : api.actions.stub(url);
                            const generated = api.actions.stub(url);
                            if (typeof dynamic.ready.current !== "function" ||
                                typeof generated.ready.next !== "function") throw new Error("Missing Hook");
                            return api.text.encode(JSON.stringify([await dynamic.echo({line:"a"}), await generated.echo({line:"b"})]));
                        } catch (e) { return api.text.encode(e.message); }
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
            await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(() => turn.Invoke("echo", args, default, "report-reports"));
        }
        finally { root.Delete(true); }
    }
    [TestMethod]
    public async Task WorkspaceRequiresADeclaredPermissionAnActiveTurnAndTheMatchingLinuxContainer()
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
                interface Workspace { run(input: { privateFile: boolean }): Promise<string> }
                globalThis.services = {workspace: {
                    async run(input, api) {
                        try {
                            const container = input.privateFile ? await api.storage.plugin() : await api.storage.workspace();
                            return (await api.workspace.shell(container, "pwd")).output;
                        } catch { return "denied"; }
                    }
                }};
                """);
            var preset = WorkspaceIds.New();
            var calls = 0;
            var workspace = new AgentWorkspace((args, ct) =>
            {
                Assert.AreEqual("pwd", args.GetString("command"));
                calls++;
                return Task.FromResult<JsonNode?>(new JsonObject { ["output"] = "/workspace" });
            });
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
                async Task<string> Run(AgentWorkspace? current, bool privateFile)
                {
                    var turn = new AgentSkill.Turn(runtime.Skills("chat", new() { ["preset"] = preset, ["agent"] = "chat" },
                        workspace: current), ["runner-workspace"]);
                    return JsonValues.GetText(await turn.Invoke("run", new() { ["privateFile"] = privateFile }, default, "runner-workspace"));
                }
                Assert.AreEqual("denied", await Run(null, false));
                Assert.AreEqual("denied", await Run(workspace, true));
                Assert.AreEqual(permission ? "/workspace" : "denied", await Run(workspace, false));
            }
            Assert.AreEqual(1, calls);
        }
        finally { root.Delete(true); }
    }
}
