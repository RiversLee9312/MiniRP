using System.Text.Json.Nodes;
using MiniRP.Desktop;
using static MiniRP.Core.Tests.ExtensionTestFixtures;
using static MiniRP.Core.Tests.SkillContractFixtures;

namespace MiniRP.Core.Tests;

public sealed partial class PluginRpcTests
{
    [TestMethod]
    public void HookOnlySkillRequiresReadableDocumentation()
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
                    const source = api.Hooks.source(parseURL("minirp://skills/test.source/Notices", "skill"));
                    if (source.internal || source.ready.next || source.ready.current) throw new Error("Unexpected source access");
                    await source.ready.emit({});
                    return api.Text.encode("sent");
                }};
                """, path => ExportHook(path, "ready")), false);
            var environment = new JsonObject { ["preset"] = WorkspaceIds.New() };
            foreach (var (id, key) in new[] { ("other", other), ("peer", signer) })
            {
                runtime.Install(PackSkill(root.FullName, id, key, "receive(): Promise<void>", "receive", $$$$"""
                    {"name":"Subscriber","id":"{{{{id}}}}","packageName":"test.{{{{id}}}}","apiVersion":2,"entry":"index.js",
                     "actions":{"handlers":{"status":"status"},"subscriptions":[
                       {"source":{"type":"hook","href":"minirp://hooks/test.source/ready"},
                        "target":{"skill":{"type":"skill","href":"minirp://skills/test.{{{{id}}}}/Receiver"},"method":"receive"}}]},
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
                        const [event] = await Selector.where(Selector.key().eq("onChatLoaded")).select(guide.tables.hooks).result(); await guide.finish();
                        const reflected = (await api.Skills.inspect(lifecycle.url)).hooks.onChatLoaded;
                        if (event.name !== "onChatLoaded" || lifecycle.exports !== undefined || !event.type || !event.summary ||
                            reflected.url?.type !== "hook" || reflected.url.href !== "minirp://hooks/minirp.app/chat-loaded" || !event.desc)
                            throw new Error("Missing lifecycle declaration");
                        const visible = skills.some(s => s.url.href === url.href);
                        if (visible) {
                            const skill = await api.Skills.inspect(url);
                            await using reference = await api.Library.read(skill.documentation);
                            const [declaration] = await Selector.where(Selector.key().eq("announce")).select(reference.tables.hooks).result();
                            if (declaration.name !== "announce" || !declaration.type || declaration.desc !== skill.hooks.announce.description ||
                                skill.hooks.announce.url.href !== "minirp://hooks/test.notifier/announce")
                                throw new Error("The signed Hook declaration differs from reflection");
                        }
                        let bound = false, direct = false, hidden = false;
                        try {
                            const client = await api.Skills.open(url);
                            bound = typeof client.announce.current === "function";
                            hidden = !!client.local;
                        } catch {}
                        try {
                            const notices = await api.Skills.open("Notices");
                            direct = notices === api.Notices && typeof notices.announce.next === "function";
                        } catch {}
                        let emitted = false;
                        try { api.Hooks.source(url); emitted = true; } catch {}
                        if (emitted || api.Actions) throw new Error("Foreign source or obsolete API exposed");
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
                    EditRow(Path.Combine(path, "reference.library"), "metadata", "root",
                        row => row["access"] = new JsonObject { ["agents"] = new JsonArray("chat") });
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
                if (api.Actions || info.service) throw new Error("Obsolete service projection");
                const notices = await api.Skills.open(info.url);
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
}
