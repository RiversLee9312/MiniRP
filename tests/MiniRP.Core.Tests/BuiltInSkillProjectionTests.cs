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
        var workspace = new AgentWorkspace((_, _) => throw new AssertFailedException(), start: (_, _) => throw new AssertFailedException());
        var covered = new HashSet<string>(StringComparer.Ordinal);
        foreach (var source in new string?[] { null, "PluginDev", "Subagents", "Search", "Assets" })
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
                        if (names.join() !== Object.keys(client).sort().join() || "service" in info || "Actions" in api) throw new Error(info.name);
                        for (const hook of Object.keys(info.hooks))
                            if (typeof client[hook].current !== "function" || typeof client[hook].next !== "function") throw new Error(hook);
                    }
                    const url = api.Assets.url("fixture");
                    if (url.type !== "asset" || typeof url.then !== "undefined") throw new Error("Assets.url must be synchronous");
                    const workspace = infos.find(info => info.name === "Workspace");
                    if (!workspace || workspace.actions.startShell?.kind !== "promise" ||
                        workspace.actions.startShell?.resultType?.format !== "action-task" ||
                        workspace.actions.startShell?.resultType?.valueTask !== true ||
                        workspace.actions.startShell?.resultType?.state?.properties?.output?.type !== "string" ||
                        workspace.actions.startShell?.resultType?.controller?.cancel?.returns?.properties?.requested?.type !== "boolean" ||
                        workspace.actions.waitShell || workspace.actions.watchShell || workspace.actions.cancelShell ||
                        typeof api.Workspace.startShell !== "function" ||
                        "waitShell" in api.Workspace || "watchShell" in api.Workspace || "cancelShell" in api.Workspace)
                        throw new Error("Workspace ValueTask contract");
                    return true;
                }};
                """;
            scripts.Step(load, deadline.Token);
            var run = WorkspaceIds.New();
            var execution = new JsonObject { ["uuid"] = WorkspaceIds.New(), ["execution"] = WorkspaceIds.New() };
            var payload = new JsonObject { ["executionInfo"] = execution, ["callerInfo"] = execution.DeepClone(),
                ["packageName"] = "test.audit", ["hostSkills"] = bindings, ["pluginSkills"] = new JsonObject(),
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
        Assert.IsFalse(sdk.ContainsKey("actions"));
        Assert.AreEqual("sync", PluginRuntime.InspectHostSkill(host, "assets").GetObject("actions").GetObject("url").GetString("kind"));
    }

    [TestMethod]
    public async Task HostSkillLibrariesPreserveOverloadsPropertiesAndGenericMethods()
    {
        static async Task<SkillDocument> Read(string key)
        {
            var source = PluginRuntime.HostSkillReference(PluginRuntime.HostSkillAsset + key);
            return SkillDocumentation.Read(await LibraryDb.ReadBytes(source, MessageAttachments.MaxAssetBytes, default));
        }

        var library = await Read("Library");
        Assert.AreEqual("Library", library.Metadata.GetString("name"));
        Assert.IsFalse(library.Metadata.ContainsKey("service"));
        Assert.IsNotEmpty(library.ImportedTypes);
        var methods = library.ExportedTypes.Single(item => item.GetString("id") == "minirp.api.Library.Library").GetObject("methods");
        var storage = await Read("storage");
        var getContainerAssetUrl = storage.ExportedTypes.Single(item => item.GetString("id") == "minirp.api.Storage.Storage")
            .GetObject("methods").GetArray("getContainerAssetURL");
        Assert.HasCount(2, getContainerAssetUrl);
        Assert.AreEqual("\"plugin\"", getContainerAssetUrl[0].GetArray("arguments")[0].GetString("type"));
        Assert.AreEqual("\"workspace\"", getContainerAssetUrl[1].GetArray("arguments")[0].GetString("type"));
        foreach (var method in getContainerAssetUrl)
        {
            Assert.IsFalse(method.GetBoolean("static", true));
            Assert.IsNotEmpty(method.GetObject("example").GetString("plugin"));
            Assert.IsFalse(method.GetObject("example").ContainsKey("codemode"));
            foreach (var argument in method.GetArray("arguments"))
            {
                Assert.IsNotEmpty(argument.GetString("desc"));
                Assert.IsTrue(argument!.AsObject().ContainsKey("optional"));
            }
        }
        Assert.AreEqual("minirp.api.Hooks.SharedFlow<minirp.api.Library.LibraryChange>",
            methods.GetArray("watch")[0].GetObject("result").GetString("type"));
        Assert.AreEqual("minirp.api.Library.LibraryRead", library.Actions.Single(a => a.GetString("name") == "read").GetObject("result").GetString("type"));
        var harness = await Read("Harness");
        Assert.IsFalse(harness.Actions.Any(a => a.GetString("name") == "selfUUID"));
        var field = harness.ExportedTypes.Single(item => item.GetString("id") == "minirp.api.Harness.Harness")
            .GetObject("fields").GetObject("selfUUID");
        Assert.IsTrue(field.GetBoolean("readonly"));
        Assert.IsFalse(field.GetBoolean("static", true));
        Assert.IsFalse(field.GetBoolean("optional", true));
        var skills = await Read("skills");
        var open = skills.ExportedTypes.Single(item => item.GetString("id") == "minirp.api.Skills.Skills").GetObject("methods").GetArray("open");
        Assert.IsTrue(open.Any(method => method.GetArray("typeParameters").Count > 0));
        var code = await Read("CodeMode");
        Assert.IsTrue(code.ExportedTypes.Any(item => item.GetString("id") == "minirp.api.CodeMode.TypedURL"));
        var where = code.ExportedTypes.Single(item => item.GetString("id") == "minirp.api.CodeMode.Selector")
            .GetObject("methods").GetArray("where");
        CollectionAssert.AreEquivalent(new[] { false, true }, where.Select(method => method.GetBoolean("static")).ToArray());
        var apply = code.ExportedTypes.Single(item => item.GetString("id") == "minirp.api.CodeMode.Transform")
            .GetObject("methods").GetArray("apply").Single();
        Assert.IsNotEmpty(apply.GetArray("typeParameters"));
        Assert.IsNotEmpty(apply.GetObject("example").GetString("plugin"));
        Assert.IsFalse(apply.GetObject("example").ContainsKey("codemode"));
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
            if (native.Id == "SubagentRun") continue;
            var methods = native.Describe().Where(definition => definition.GetObject("function").GetString("kind") != "stream")
                .Select(definition => new SkillAction(definition.GetObject("function").GetString("name"), definition,
                    new(Communication: native.CommunicationActions.Contains(definition.GetObject("function").GetString("name"))),
                    (_, _) => throw new AssertFailedException("This test binds but does not invoke native Actions."))).ToArray();
            var streams = native.Describe().Where(definition => definition.GetObject("function").GetString("kind") == "stream")
                .Select(definition => new SkillStreamAction(definition.GetObject("function").GetString("name"), definition,
                    (_, _) => throw new AssertFailedException("This test binds but does not collect streams."))).ToArray();
            var skill = native.Contract.Bind(native.Contract.AgentRoles[0], true, methods, [], streams: streams);
            var turn = new AgentSkill.Turn([skill]);
            var reference = AssetUrlValue.Read(turn.InspectSkill(skill.SkillUrl)["documentation"]);
            var doc = SkillDocumentation.Read(await LibraryDb.ReadBytes(turn.LibraryReference(reference)!,
                MessageAttachments.MaxAssetBytes, deadline.Token));
            Assert.AreEqual(native.Id, doc.Metadata.GetString("name"));
            foreach (var action in doc.Actions)
            {
                Assert.IsNotEmpty(action.GetObject("example").GetString("codemode"));
                Assert.IsNotEmpty(action.GetObject("result").GetString("type"));
                Assert.IsFalse(action.ContainsKey("parameters") || action.ContainsKey("signature"));
            }
            if (native.Id == "Workspace")
            {
                var task = doc.Actions.Single(action => action.GetString("name") == "startShell");
                Assert.AreEqual("minirp.api.CodeMode.ValueTask<minirp.api.Workspace.ShellController, minirp.api.Workspace.ShellOutput>",
                    task.GetObject("result").GetString("type"));
                Assert.IsTrue(doc.ExportedTypes.Any(type => type.GetString("id") == "minirp.api.Workspace.ShellOutput"));
            }
            if (native.Id == "EnsembleManagement")
            {
                var stream = doc.Actions.Single(action => action.GetString("name") == "watchLifecycle");
                Assert.AreEqual("stream", stream.GetString("kind"));
                Assert.AreEqual("minirp.base.EnsembleManagement.LifecycleRequestReceipt", stream.GetObject("result").GetString("type"));
                var type = doc.ExportedTypes.Single(type => type.GetString("id") == "minirp.base.EnsembleManagement.EnsembleManagement");
                Assert.AreEqual("minirp.api.Hooks.StateFlow<minirp.base.EnsembleManagement.LifecycleRequestReceipt>",
                    type.GetObject("methods").GetArray("watchLifecycle")[0].GetObject("result").GetString("type"));
            }
            var result = await CodeMode.Run(port, """
                for (const item of await api.Skills.listActive()) {
                    const info = await api.Skills.inspect(item.url);
                    const client = await api.Skills.open(item.url);
                    const expected = [...Object.keys(info.actions), ...Object.keys(info.hooks), ...Object.keys(info.properties ?? {})].sort();
                    if (expected.join() !== Object.keys(client).sort().join() || client !== api[item.name] || client !== await api.Skills.open(item.name)) throw new Error(item.name);
                    if ("service" in info || "Actions" in api) throw new Error(item.name + " exposed a legacy service");
                }
                const workspaceSummary = (await api.Skills.listActive()).find(item => item.name === "Workspace");
                if (workspaceSummary) {
                    const workspaceInfo = await api.Skills.inspect(workspaceSummary.url);
                    if (workspaceInfo.actions.startShell?.kind !== "promise" ||
                        workspaceInfo.actions.startShell?.resultType?.format !== "action-task" ||
                        workspaceInfo.actions.startShell?.resultType?.valueTask !== true ||
                        workspaceInfo.actions.startShell?.resultType?.state?.properties?.output?.type !== "string" ||
                        workspaceInfo.actions.startShell?.resultType?.controller?.cancel?.returns?.properties?.requested?.type !== "boolean" ||
                        workspaceInfo.actions.waitShell || workspaceInfo.actions.watchShell || workspaceInfo.actions.cancelShell ||
                        "waitShell" in api.Workspace || "watchShell" in api.Workspace || "cancelShell" in api.Workspace)
                        throw new Error("Workspace ValueTask contract");
                }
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
        Assert.ThrowsExactly<UnauthorizedAccessException>(() => turn.RequireClientMember("Library", "modify"));
        Assert.ThrowsExactly<UnauthorizedAccessException>(() => turn.RequireClientMember("Library", "init"));
        Assert.ThrowsExactly<UnauthorizedAccessException>(() => turn.RequireClientMember("Library", "upgrade"));
        Assert.ThrowsExactly<UnauthorizedAccessException>(() => turn.RequireClientMember("Library", "watch"));
        Assert.ThrowsExactly<UnauthorizedAccessException>(() => turn.RequireClientMember("Storage", "getContainerAssetURL"));
        Assert.ThrowsExactly<UnauthorizedAccessException>(() => turn.RequireClientMember("Assets", "openRead"));
        var reference = AssetUrlValue.Read(turn.InspectSkill("Library")["documentation"]);
        var doc = SkillDocumentation.Read(await LibraryDb.ReadBytes(turn.LibraryReference(reference)!,
            MessageAttachments.MaxAssetBytes, deadline.Token));
        Assert.AreEqual("read", doc.Actions.Single().GetString("name"));
        var client = doc.ExportedTypes.Single(item => item.GetString("id") == "minirp.api.Library.Library");
        Assert.AreEqual("read", client.GetObject("methods").Single().Key);
        var result = await CodeMode.Run(port, """
            const library = await api.Skills.open("Library");
            const info = await api.Skills.inspect("Library");
            const storage = await api.Skills.inspect("Storage");
            const ripgrep = await api.Skills.inspect("Ripgrep");
            return [Object.keys(library), Object.keys(info.actions), Object.keys(storage.actions),
                ripgrep.actions.replace.argTypes.overloads.length, typeof api.ContainerFS,
                typeof api.Actions];
            """, turn.CodeSkills(), (id, name, args, _, ct) => turn.Invoke(name, args, ct, id), deadline.Token, active: turn);
        Assert.IsTrue(JsonNode.DeepEquals(JsonNode.Parse("""[["read"],["read"],["listLibraries","listContainers","getLibraryAssetURL"],2,"undefined","undefined"]"""), result));
    }
}
