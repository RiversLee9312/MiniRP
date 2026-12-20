using System.Text.Json.Nodes;
using MiniRP.Desktop;

namespace MiniRP.Core.Tests;

[TestClass]
public sealed class BuiltInSkillProjectionTests
{
    [TestMethod]
    public void EveryAuthorizedHostSkillUsesItsReflectedMembersInV8()
    {
        using var scripts = new PluginScripts();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(40));
        var manifest = new JsonObject { ["permissions"] = new JsonArray("workspace.execute", "http", "picker", "secrets", "harness.read", "harness.write", "model") };
        var host = new PluginPackage("base", "Fixture", "", manifest, BuiltIn: true);
        var workspace = new AgentWorkspace((_, _) => throw new AssertFailedException(), start: (_, _) => throw new AssertFailedException(),
            wait: (_, _) => throw new AssertFailedException(), cancel: (_, _) => throw new AssertFailedException(), watch: _ => throw new AssertFailedException());
        var covered = new HashSet<string>(StringComparer.Ordinal);
        foreach (var source in new string?[] { null, "plugin-dev", "subagents", "search-full", "assets" })
        {
            var bindings = PluginRuntime.HostSkillBindings(host, source, workspace);
            var reflected = new JsonArray(bindings.Select(pair => (JsonNode)PluginRuntime.InspectHostSkill(host, pair.Key, source, workspace)).ToArray());
            foreach (var skill in reflected)
            {
                covered.Add(skill.GetString("name"));
                foreach (var hook in skill.GetObject("hooks")) Assert.IsNotNull(hook.Value?["stateType"]);
            }
            var isolate = WorkspaceIds.New();
            var load = PluginIsolates.LoadRequest(isolate);
            load["source"] = """
                globalThis.handlers = { audit(infos, api) {
                    for (const info of infos) {
                        const client = api[info.name];
                        const names = [...Object.keys(info.actions), ...Object.keys(info.properties ?? {}), ...Object.keys(info.hooks)].sort();
                        if (names.join() !== Object.keys(client).sort().join() || client !== api.Actions.stub(info.service)) throw new Error(info.name);
                        for (const hook of Object.keys(info.hooks))
                            if (typeof client[hook].current !== "function" || typeof client[hook].next !== "function") throw new Error(hook);
                    }
                    const url = api.Assets.url("fixture");
                    if (url.type !== "asset" || typeof url.then !== "undefined") throw new Error("Assets.url must be synchronous");
                    const shell = api.Workspace.watchShell({id:"fixture"});
                    if (typeof shell[Symbol.asyncIterator] !== "function" || "current" in shell) throw new Error("Workspace streaming contract");
                    return true;
                }};
                """;
            scripts.Step(load, deadline.Token);
            var run = WorkspaceIds.New();
            var execution = new JsonObject { ["uuid"] = WorkspaceIds.New(), ["execution"] = WorkspaceIds.New() };
            var payload = new JsonObject { ["executionInfo"] = execution, ["callerInfo"] = execution.DeepClone(),
                ["packageName"] = "test.audit", ["hostSkills"] = bindings, ["services"] = new JsonObject(),
                ["handler"] = "audit", ["event"] = reflected, ["environment"] = new JsonObject() };
            var result = scripts.Step(new() { ["action"] = "start", ["isolate"] = isolate, ["run"] = run, ["payload"] = payload.ToJsonString() }, deadline.Token);
            Assert.IsTrue(result.GetBoolean("done") && result.GetBoolean("result"), result.ToJsonString());
            scripts.Step(new() { ["action"] = "finish", ["isolate"] = isolate, ["run"] = run }, deadline.Token);
            scripts.Close(isolate);
        }
        var sdk = JsonValues.ParseObject(PluginRuntime.Resource("MiniRP.HostSkills.json"));
        CollectionAssert.AreEquivalent(sdk.Select(pair => pair.Value.GetString("name")).ToArray(), covered.ToArray());
        var hooks = PluginRuntime.InspectHostSkill(host, "hooks").GetObject("hooks");
        Assert.AreEqual(sdk.GetObject("hooks").GetArray("events").Count, hooks.Count);
        Assert.AreEqual("sync", PluginRuntime.InspectHostSkill(host, "actions").GetObject("actions").GetObject("stub").GetString("kind"));
        Assert.AreEqual("sync", PluginRuntime.InspectHostSkill(host, "assets").GetObject("actions").GetObject("url").GetString("kind"));
    }

    [TestMethod]
    public async Task EveryGeneratedNativeSkillProjectsItsContractInPsychoScript()
    {
        using var scripts = new PluginScripts();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(80));
        HostPort? port = null;
        port = new(item => Assert.IsTrue(ExtensionTestFixtures.Script(port!, scripts, item, deadline.Token)));
        foreach (var native in NativeSkillDirectory.Entries)
        {
            var methods = native.Describe().Where(definition => definition.GetObject("function").GetString("kind") != "stream")
                .Select(definition => new SkillAction(definition.GetObject("function").GetString("name"), definition,
                    new(Communication: native.CommunicationActions.Contains(definition.GetObject("function").GetString("name"))),
                    (_, _) => throw new AssertFailedException("This test binds but does not invoke native Actions."))).ToArray();
            var streams = native.Describe().Where(definition => definition.GetObject("function").GetString("kind") == "stream")
                .Select(definition => new SkillStreamAction(definition.GetObject("function").GetString("name"), definition,
                    (_, _) => throw new AssertFailedException("This test binds but does not collect streams."))).ToArray();
            var skill = native.Id == "SubagentRun" ? new AgentSkill("Subagents", "Fixture", new(methods.Select(method => (JsonNode)method.Definition).ToArray()),
                (_, _, _) => throw new AssertFailedException(), Required: true)
                { ActionUrl = "minirp://actions/minirp.base/subagents", Streams = streams }
                : native.Contract.Bind(native.Contract.AgentRoles[0], true, methods, [], streams: streams);
            var turn = new AgentSkill.Turn([skill]);
            var result = await CodeMode.Run(port, """
                for (const item of await api.Skills.listActive()) {
                    const info = await api.Skills.inspect(item.url);
                    const client = await api.Skills.open(item.url);
                    const expected = [...Object.keys(info.actions), ...Object.keys(info.hooks), ...Object.keys(info.properties ?? {})].sort();
                    if (expected.join() !== Object.keys(client).sort().join() || client !== api[item.name] || client !== await api.Skills.open(item.name)) throw new Error(item.name);
                    if (info.service && client !== api.Actions.stub(info.service)) throw new Error(item.name + " service");
                }
                if (api.Workspace?.watchShell && "current" in api.Workspace.watchShell({id:"fixture"})) throw new Error("Ordinary stream");
                if (api.Subagents?.watchRun && typeof api.Subagents.watchRun({run:"fixture"}).current !== "function") throw new Error("Run StateFlow");
                if (api.EnsembleManagement?.watchLifecycle && typeof api.EnsembleManagement.watchLifecycle({request:"fixture"}).current !== "function") throw new Error("Lifecycle StateFlow");
                return true;
                """, turn.CodeSkills(), (id, name, args, _, ct) => turn.Invoke(name, args, ct, id), deadline.Token, active: turn);
            Assert.AreEqual(true, result!.GetValue<bool>(), native.Id);
        }
    }

    [TestMethod]
    public async Task CheckpointProjectionDoesNotAdvertiseWritableMembers()
    {
        using var scripts = new PluginScripts();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        HostPort? port = null;
        port = new(item => Assert.IsTrue(ExtensionTestFixtures.Script(port!, scripts, item, deadline.Token)));
        var library = new AgentSkill("Library", "Fixture", new(), (_, _, _) => throw new AssertFailedException(), Required: true) { IsLibrary = true };
        var turn = new AgentSkill.Turn([library], allowActivation: false);
        turn.RequireClientMember("Library", "read");
        Assert.ThrowsExactly<UnauthorizedAccessException>(() => turn.RequireClientMember("Library", "transform"));
        Assert.ThrowsExactly<UnauthorizedAccessException>(() => turn.RequireClientMember("Library", "watch"));
        Assert.ThrowsExactly<UnauthorizedAccessException>(() => turn.RequireClientMember("Storage", "getContainer"));
        Assert.ThrowsExactly<UnauthorizedAccessException>(() => turn.RequireClientMember("Assets", "openRead"));
        var result = await CodeMode.Run(port, """
            const library = await api.Skills.open("Library");
            const info = await api.Skills.inspect("Library");
            const storage = await api.Skills.inspect("Storage");
            const ripgrep = await api.Skills.inspect("Ripgrep");
            return [Object.keys(library), Object.keys(info.actions), Object.keys(storage.actions),
                ripgrep.actions.replace.argTypes.overloads.length, typeof api.ContainerFS,
                (await api.Skills.inspect("Actions")).actions.stub.kind];
            """, turn.CodeSkills(), (id, name, args, _, ct) => turn.Invoke(name, args, ct, id), deadline.Token, active: turn);
        Assert.IsTrue(JsonNode.DeepEquals(JsonNode.Parse("""[["read"],["read"],["listLibraries","getLibrary"],2,"undefined","sync"]"""), result));
    }
}
