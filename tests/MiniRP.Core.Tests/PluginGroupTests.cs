using System.Text.Json.Nodes;

namespace MiniRP.Core.Tests;

[TestClass]
public sealed class PluginGroupTests
{
    private static PluginPackage Package(string name, string? group, char signer = 'a')
    {
        var manifest = new JsonObject { ["packageName"] = name };
        if (group is not null) manifest["groupId"] = group;
        return new(name, name, "", manifest, Signer: new string(signer, 64));
    }

    [TestMethod]
    public void GlobalScopeRoundTripsButAnUnknownModeCannotBecomeGlobal()
    {
        Assert.AreSame(PluginScope.Global, PluginScope.Parse(PluginScope.Global.Describe()));
        foreach (var invalid in new[] { "GLOBAL", "global ", "base", "include", "exclude", "" })
            Assert.ThrowsExactly<ArgumentException>(() => PluginScope.Parse(new() { ["mode"] = invalid }));
    }

    [TestMethod]
    public async Task VerifiedGroupsSurviveReloadAndRejectConflictingInstallOrUpgrade()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            using var first = ExtensionTestFixtures.Certificate();
            using var second = ExtensionTestFixtures.Certificate();
            string Pack(string id, string group, bool other = false) =>
                ExtensionTestFixtures.Pack(root.FullName, WorkspaceIds.New(), other ? second : first,
                    new JsonObject { ["id"] = id, ["packageName"] = "test." + id, ["name"] = id,
                        ["entry"] = "index.js", ["apiVersion"] = 2, ["groupId"] = group }.ToJsonString(),
                    "globalThis.handlers = {};");
            var errors = new List<JsonObject>();
            await using var runtime = new PluginRuntime(root.FullName, new HostPort(_ => { }), errors.Add,
                (_, _, _, _, _) => throw new AssertFailedException());
            runtime.Load();
            var owner = runtime.Install(Pack("owner", "test.shared"), false);
            var peer = runtime.Install(Pack("peer", "test.shared"), false);
            Assert.AreEqual(owner.Signer, peer.Signer);
            runtime.SetEnabled("peer", false, new());
            runtime.Install(Pack("outside", "test.other", true), false);
            var conflicting = Pack("intruder", "test.shared", true);
            foreach (var inspect in new[] { false, true })
                Assert.ThrowsExactly<InvalidDataException>(() => runtime.Install(conflicting, inspect));
            var replacement = Pack("outside", "test.shared", true);
            Assert.ThrowsExactly<InvalidDataException>(() => runtime.Install(replacement, false));
            runtime.Load();
            JsonObject Descriptor(string id) => runtime.List().OfType<JsonObject>().Single(item => item.GetString("id") == id);
            Assert.AreEqual("test.other", Descriptor("outside").GetString("groupId"));
            Assert.AreEqual("test.shared", Descriptor("owner").GetString("groupId"));
            Assert.IsFalse(Descriptor("peer").GetBoolean("enabled"));
            Assert.IsEmpty(errors);
            var copy = Path.Combine(root.FullName, "plugins", "intruder.plugin");
            File.Copy(conflicting, copy);
            runtime.Load();
            Assert.AreEqual(3, errors.Count(item => item.GetString("kind") == "plugin_error"));
            foreach (var id in new[] { "peer", "owner", "intruder" })
            {
                Assert.IsTrue(Descriptor(id).GetBoolean("compatibilityDisabled"));
                Assert.IsFalse(Descriptor(id).GetBoolean("enabled"));
                Assert.ThrowsExactly<ArgumentException>(() => runtime.SetEnabled(id, true, new()));
            }
            Assert.AreEqual("test.other", Descriptor("outside").GetString("groupId"));
            File.Delete(copy);
            runtime.Load();
            Assert.AreEqual(owner.Signer, Descriptor("owner").GetString("signer"));
        }
        finally { root.Delete(true); }
    }

    [TestMethod]
    public async Task ConflictingPackageNamesNeverChooseTheFirstArchiveOnReload()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            using var signer = ExtensionTestFixtures.Certificate();
            using var other = ExtensionTestFixtures.Certificate();
            string Pack(string id, bool foreign) =>
                ExtensionTestFixtures.Pack(root.FullName, WorkspaceIds.New(), foreign ? other : signer,
                    new JsonObject { ["id"] = id, ["packageName"] = "test.same", ["name"] = id,
                        ["entry"] = "index.js", ["apiVersion"] = 2, ["groupId"] = "test." + id }.ToJsonString(),
                    "globalThis.handlers = {};");
            await using var runtime = new PluginRuntime(root.FullName, new HostPort(_ => { }), _ => { },
                (_, _, _, _, _) => throw new AssertFailedException());
            runtime.Load();
            var owner = runtime.Install(Pack("middle", false), false);
            foreach (var (id, foreign) in new[] { ("first", true), ("zulu", true), ("duplicate", false) })
            {
                var copy = Path.Combine(root.FullName, "plugins", id + ".plugin");
                File.Copy(Pack(id, foreign), copy);
                runtime.Load();
                var blocked = runtime.List().Where(item => item.GetString("packageName") == "test.same").ToArray();
                Assert.HasCount(2, blocked);
                foreach (var item in blocked)
                {
                    Assert.IsTrue(item.GetBoolean("compatibilityDisabled"));
                    Assert.IsFalse(item.GetBoolean("enabled"));
                    Assert.ThrowsExactly<ArgumentException>(() => runtime.SetEnabled(item.GetString("id"), true, new()));
                }
                File.Delete(copy);
                runtime.Load();
                Assert.AreEqual(owner.Signer, runtime.List().Single(item => item.GetString("packageName") == "test.same").GetString("signer"));
            }
        }
        finally { root.Delete(true); }
    }

    [TestMethod]
    public async Task DirectPluginAgentsUseThePackageGroupEvenInsideTheHarnessOrAnotherPreset()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            using var certificate = ExtensionTestFixtures.Certificate();
            var workspace = new Workspace(root.FullName);
            workspace.UsePreset(workspace.InitialPreset().Id);
            var port = new HostPort(_ => throw new AssertFailedException());
            await using var runtime = new PluginRuntime(root.FullName, port, _ => { }, (_, _, _, _, _) => throw new AssertFailedException());
            runtime.Load();
            var owner = runtime.Install(ExtensionTestFixtures.Pack(root.FullName, "owner", certificate, """
                {"id":"owner","packageName":"test.owner","name":"Owner","entry":"index.js","apiVersion":2,"groupId":"test.team"}
                """, "globalThis.handlers = {};"), false);
            var factory = new AgentSession.Factory(port, runtime, Path.Combine(root.FullName, "attachments"), () => "", () => workspace);
            var context = new JsonObject { ["preset"] = workspace.PresetId, ["groupId"] = "base" };
            static Provider Model() => Provider.From(new() { ["model"] = "test" });
            using var host = HarnessExecution.Host().Enter();
            foreach (var role in new[] { "temporary", "plugin-generation" })
            {
                using var session = factory.OpenForPlugin(owner, role, Model, context);
                using var peer = HarnessExecution.Plugin(Package("test.peer", "other.group")).Enter();
                using var presetSession = factory.Open(AgentTemplate.BuiltIn(role), ":memory:", Model,
                    () => context, _ => { }, presetWorkspace: workspace, followAssignment: false);
                Assert.AreEqual(PrincipalGroup.FromPreset(workspace.PresetId, workspace.Config), presetSession.CreatorGroup());
                var run = new AgentRun(session, null);
                Assert.AreEqual(PrincipalGroup.Plugin(owner), run.Execution.Group);
                Assert.AreNotEqual(PrincipalGroup.Host, run.Execution.Group);
                Assert.AreNotEqual(PrincipalGroup.FromPreset(workspace.PresetId, workspace.Config), run.Execution.Group);
                run.End(AgentRun.TerminalStatus.Completed);
            }
            Assert.ThrowsExactly<UnauthorizedAccessException>(() => factory.OpenForPlugin(owner, "preset", Model, context));
            runtime.SetScope(owner.Id, PluginScope.Include(WorkspaceIds.New()));
            Assert.ThrowsExactly<UnauthorizedAccessException>(() => factory.OpenForPlugin(owner, "temporary", Model, context));
            Assert.ThrowsExactly<UnauthorizedAccessException>(() => factory.OpenForPlugin(owner, "plugin-generation", Model, context));
        }
        finally { root.Delete(true); }
    }

    [TestMethod]
    public async Task WaitingTemporaryReadsCannotOutliveCloseOrScopeRevocation()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            using var certificate = ExtensionTestFixtures.Certificate();
            var port = new HostPort(_ => throw new AssertFailedException());
            await using var runtime = new PluginRuntime(root.FullName, port, _ => { }, (_, _, _, _, _) => throw new AssertFailedException());
            runtime.Load();
            var owner = runtime.Install(ExtensionTestFixtures.Pack(root.FullName, "owner", certificate, """
                {"id":"owner","packageName":"test.owner","name":"Owner","entry":"index.js","apiVersion":2,"groupId":"test.team"}
                """, "globalThis.handlers = {};"), false);
            var factory = new AgentSession.Factory(port, runtime, Path.Combine(root.FullName, "attachments"), () => "");
            var context = new JsonObject { ["preset"] = WorkspaceIds.New() };
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            foreach (var close in new[] { true, false })
            {
                using var release = new ManualResetEventSlim();
                var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                var sessions = new TemporaryPluginSessions(runtime, factory, () => Provider.From(new() { ["model"] = "test" }),
                    input => input.GetString("text"), (_, _) =>
                    {
                        entered.TrySetResult();
                        release.Wait(timeout.Token);
                        return new JsonArray();
                    });
                var id = (await sessions.Run(owner, context, "createTemporarySession", new(), "", timeout.Token)).GetString("id");
                var active = Task.Run(() => sessions.Read(owner, new(), id, timeout.Token));
                await entered.Task.WaitAsync(timeout.Token);
                var closing = close ? sessions.Run(owner, context, "closeTemporary", new(), id, timeout.Token) : null;
                var waiting = sessions.Read(owner, new(), id, timeout.Token);
                if (!close) runtime.SetScope(owner.Id, PluginScope.Include(WorkspaceIds.New()));
                release.Set();
                await active;
                if (closing is not null)
                {
                    await closing;
                    await Assert.ThrowsExactlyAsync<ArgumentException>(() => waiting);
                }
                else await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(() => waiting);
                await sessions.Drain();
            }
        }
        finally { root.Delete(true); }
    }

    [TestMethod]
    public void HostCatalogChecksProtectedMembershipAndMethodBeforeDispatch()
    {
        var trusted = Package("dev.embedded", null) with { BuiltIn = true, Signer = "" };
        var impostor = Package("minirp.base", null) with { Id = "base" };
        foreach (var operation in new[] { "development.pluginPublish", "subagents.subagentSpawn", "search.search",
            "assetView.present", "codecs.image_preview", "codecs.video_frame", "codecs.audio_clip" })
        {
            var source = operation.Split('.')[0] switch
            {
                "development" => "PluginDev", "subagents" => "Subagents",
                "search" => "Search", "assetView" => "Assets", _ => null
            };
            PluginRuntime.RequireHostSkill(trusted, operation, source);
            if (source is not null)
            {
                var group = operation.Split('.')[0];
                Assert.IsFalse(PluginRuntime.HostSkillBindings(trusted).ContainsKey(group));
                Assert.IsTrue(PluginRuntime.HostSkillBindings(trusted, source).ContainsKey(group));
                Assert.IsFalse(PluginRuntime.HostSkillBindings(trusted, "unrelated").ContainsKey(group));
                Assert.ThrowsExactly<UnauthorizedAccessException>(() => PluginRuntime.RequireHostSkill(trusted, operation));
                Assert.ThrowsExactly<UnauthorizedAccessException>(() => PluginRuntime.RequireHostSkill(trusted, operation, "unrelated"));
            }
            Assert.ThrowsExactly<UnauthorizedAccessException>(() => PluginRuntime.RequireHostSkill(impostor, operation, source));
            Assert.ThrowsExactly<UnauthorizedAccessException>(() =>
                PluginRuntime.RequireHostSkill(impostor with { Signer = "" }, operation, source));
        }
        foreach (var method in new[] { "search.unknown", "development.run", "subagents.run", "development.run.extra", "assetEdit.patch", "codecs.image_encode",
            "viewer.__proto__", "codecs.pdf_invalid", "manual.read", "image.", "subagents.Run" })
            Assert.ThrowsExactly<UnauthorizedAccessException>(() => PluginRuntime.RequireHostSkill(trusted, method));
        PluginRuntime.RequireHostSkill(impostor, "codecs.pdf_page");
        Assert.ThrowsExactly<UnauthorizedAccessException>(() =>
            PluginRuntime.HostSkillReference(PluginRuntime.HostSkillAsset + "search"));
    }

    [TestMethod]
    public async Task ScopedHostActionsShareDocumentationAndClosedContracts()
    {
        var host = Package("dev.embedded", null) with { BuiltIn = true, Signer = "" };
        async Task<JsonObject> Contract(string source, string group, string method)
        {
            var url = PluginRuntime.HostSkillAsset + group;
            Assert.ThrowsExactly<UnauthorizedAccessException>(() => PluginRuntime.HostSkillReference(host, url));
            Assert.ThrowsExactly<UnauthorizedAccessException>(() => PluginRuntime.HostSkillReference(host, url, "unrelated"));
            var reference = PluginRuntime.HostSkillReference(host, url, source);
            using var bytes = new MemoryStream();
            await foreach (var chunk in reference.Chunks(default)) bytes.Write(chunk);
            using var db = LibraryDb.ReadImage(bytes.ToArray());
            db.BeginSkillReference();
            var declaration = db.Get("actions", method)!.AsObject();
            db.Commit();
            Assert.AreEqual(method, declaration.GetString("name"));
            Assert.IsFalse(string.IsNullOrWhiteSpace(declaration.GetString("desc")));
            Assert.IsNotNull(declaration["arguments"]);
            Assert.IsFalse(string.IsNullOrWhiteSpace(declaration.GetObject("result").GetString("type")));
            var skill = PluginRuntime.InspectHostSkill(host, group, source);
            Assert.IsFalse(skill.ContainsKey("service"));
            return skill.GetObject("actions").GetObject(method).GetObject("argTypes");
        }

        foreach (var (source, group, name) in new[] { ("PluginDev", "development", "pluginPublish"),
                     ("Subagents", "subagents", "subagentList") })
        {
            var schema = await Contract(source, group, name);
            ToolArguments.Validate(new(), schema);
            Assert.ThrowsExactly<ToolFailure>(() => ToolArguments.Validate(new() { ["action"] = "spoof" }, schema));
        }
        var search = await Contract("Search", "search", "search");
        ToolArguments.Validate(new() { ["query"] = "test", ["limit"] = 2 }, search);
        Assert.ThrowsExactly<ToolFailure>(() => ToolArguments.Validate(new() { ["query"] = "test", ["limit"] = "many" }, search));
        Assert.ThrowsExactly<ToolFailure>(() => ToolArguments.Validate(new(), search));
        var request = await Contract("Search", "search", "fetch");
        ToolArguments.Validate(new() { ["url"] = WebUrl.Parse("https://example.org/")!.ToJson() }, request);
        Assert.ThrowsExactly<ToolFailure>(() => ToolArguments.Validate(new() { ["url"] = WebUrl.Parse("https://example.org/")!.ToJson(),
            ["backend"] = "browser-search" }, request));
        Assert.ThrowsExactly<ToolFailure>(() => ToolArguments.Validate(new() { ["url"] = "x" }, request));
    }

    [TestMethod]
    public void ExportBindsOnlyTheExactLocalSkillAndRefusesUnrelatedContracts()
    {
        var package = Package("test.catalog", null);
        var skill = new JsonObject
        {
            ["name"] = "Reports",
            ["assetResults"] = new JsonArray("download")
        };
        package.Manifest["skills"] = new JsonArray(skill);
        package.Manifest["actions"] = new JsonObject
        {
            ["contracts"] = new JsonObject
            {
                ["Reports"] = new JsonObject { ["methods"] = new JsonObject { ["download"] = new JsonObject() } },
                ["Reader"] = new JsonObject { ["methods"] = new JsonObject { ["unrelated"] = new JsonObject() } }
            }
        };
        var binding = PluginSkillExports.Bindings(package).Single();
        Assert.AreEqual("Reports", binding.Name);
        Assert.AreEqual("minirp://skills/test.catalog/Reports", PluginSkillExports.Url(package, binding.Name));
        Assert.IsTrue(binding.Methods.ContainsKey("download") && binding.ReturnsAsset("download"));
        Assert.IsFalse(binding.Methods.ContainsKey("unrelated"));
        Assert.AreSame(skill, PluginSkillExports.Find(package, binding.Name));
        foreach (var address in new[] { "minirp://skills/test.foreign/Reader", "Missing", "reports" })
        {
            skill["name"] = address;
            Assert.ThrowsExactly<InvalidDataException>(() => PluginSkillExports.Bindings(package).Single());
        }
    }

    [TestMethod]
    public void HostTransportsResolveToOneDeclaredMethodAndRejectUnregisteredLibraryRoutes()
    {
        var caller = Package("test.contract", null);
        foreach (var (operation, skill, action) in new[]
        {
            ("skills.call", "skills", "open"), ("skills.streamNext", "skills", "open"), ("skills.streamClose", "skills", "open"),
            ("skills.publishOutput", "skills", "publishOutput"),
            ("library.begin", AgentLibrary.Name, "read"),
            ("library.commit", AgentLibrary.Name, "read"), ("library.select", AgentLibrary.Name, "read"),
            ("library.apply", AgentLibrary.Name, "modify"), ("library.schemaEdit", AgentLibrary.Name, "modify"),
            ("containerFS.directory", "containerFS", "getDirectory"),
            ("assets.openRead", "assets", "openRead"), ("assets.writeAbort", "assets", "openWrite"),
            ("storage.getLibraryAssetURL", "storage", "getLibraryAssetURL"), ("storage.listContainers", "storage", "listContainers")
        })
        {
            Assert.AreEqual((skill, action), PluginRuntime.ResolveHostOperation(operation));
            PluginRuntime.RequireHostSkill(caller, operation);
            Assert.ThrowsExactly<UnauthorizedAccessException>(() =>
                PluginRuntime.RequireHostSkill(caller with { Signer = "" }, operation));
        }
        foreach (var unknown in new[] { "library.", "library.transaction", "library.embed.extra", "Library.openDB", "library.openDB.raw",
            "library.get", "library.scan", "library.count", "library.nearest",
            "library.put", "library.add", "library.delete", "library.clear", "library.upgrade",
            "library.createStore", "library.deleteStore", "library.createIndex", "library.deleteIndex",
            "library.unknown", "library.Commit", "assets.writeAll", "containerFS.directory.move",
            "actions.stub", "actions.call", "actions.streamNext", "actions.streamClose", "actions.publishOutput" })
            Assert.ThrowsExactly<UnauthorizedAccessException>(() => PluginRuntime.RequireHostSkill(caller, unknown));
    }

    [TestMethod]
    public async Task SessionPermissionsMatchDiscoveryReferenceAndDispatchAcrossEveryGrantCombination()
    {
        var caller = Package("test.sessions", null);
        var url = PluginRuntime.HostSkillAsset + "harness";
        string[] grants = ["harness.read", "harness.write", "model"];
        for (var mask = 7; mask >= 0; --mask)
        {
            caller.Manifest["permissions"] = new JsonArray(grants.Where((_, i) => (mask & (1 << i)) != 0)
                .Select(grant => (JsonNode?)grant).ToArray());
            var catalog = PluginRuntime.HostSkillBindings(caller);
            Assert.AreEqual(mask != 0, catalog.ContainsKey("harness"));
            if (mask == 0)
                Assert.ThrowsExactly<UnauthorizedAccessException>(() => PluginRuntime.HostSkillReference(caller, url));
            var projected = catalog.GetObject("harness").GetArray("methods").Select(item => JsonValues.GetText(item)).ToHashSet();
            var hooks = catalog.GetObject("harness").GetObject("hooks");
            var documented = new HashSet<string>();
            if (mask != 0)
            {
                using var bytes = new MemoryStream();
                await foreach (var chunk in PluginRuntime.HostSkillReference(caller, url).Chunks(default)) bytes.Write(chunk);
                using var db = LibraryDb.ReadImage(bytes.ToArray());
                db.BeginSkillReference();
                foreach (var row in db.Scan("actions", new())) documented.Add(row.GetString("key"));
                foreach (var row in db.Scan("hooks", new())) documented.Add(row.GetString("key"));
                db.Commit();
            }
            Assert.IsTrue(documented.SetEquals(projected.Concat(hooks.Select(hook => hook.Key))));
            Assert.IsEmpty(hooks);
            foreach (var (method, required) in new[] { ("getSessionInfo", 1), ("send", 2), ("generate", 4),
                ("branchChat", 2), ("createTemporarySession", 2), ("insertSystemMessage", 2),
                ("watchCommand", 2), ("waitCommand", 2), ("cancelCommand", 2) })
            {
                var allowed = (mask & required) != 0;
                Assert.AreEqual(allowed, projected.Contains(method), $"{mask}: {method}");
                if (allowed) PluginRuntime.RequireHostSkill(caller, "harness." + method);
                else Assert.ThrowsExactly<UnauthorizedAccessException>(() => PluginRuntime.RequireHostSkill(caller, "harness." + method));
            }
        }
    }

    [TestMethod]
    public async Task HostMethodPermissionMatchesBindingsDispatchAndDocumentation()
    {
        var caller = Package("test.guide", null);
        var url = PluginRuntime.HostSkillAsset + AgentLibrary.Name;
        foreach (var permission in new[] { false, true, false })
        {
            caller.Manifest["permissions"] = permission ? new JsonArray("model") : new JsonArray();
            var names = PluginRuntime.HostSkillBindings(caller).GetObject(AgentLibrary.Name).GetArray("methods");
            Assert.AreEqual(permission, names.Any(item => JsonValues.GetText(item) == "embed"));
            if (permission) PluginRuntime.RequireHostSkill(caller, "library.embed");
            else Assert.ThrowsExactly<UnauthorizedAccessException>(() => PluginRuntime.RequireHostSkill(caller, "library.embed"));
            PluginRuntime.RequireHostSkill(caller, "Library.read");
            var reference = PluginRuntime.HostSkillReference(caller, url);
            using var bytes = new MemoryStream();
            await foreach (var chunk in reference.Chunks(default)) bytes.Write(chunk);
            using var db = LibraryDb.ReadImage(bytes.ToArray());
            db.BeginSkillReference();
            Assert.AreEqual(permission, db.Get("actions", "embed") is JsonObject);
            Assert.AreEqual("read", db.Get("actions", "read").GetString("name"));
            Assert.AreEqual("modify", db.Get("actions", "modify").GetString("name"));
            Assert.IsNull(db.Get("actions", "openDB"));
            db.Commit();
        }
        var unsigned = caller with { Signer = "" };
        Assert.AreEqual(0, PluginRuntime.HostSkillBindings(unsigned).Count);
        Assert.ThrowsExactly<UnauthorizedAccessException>(() => PluginRuntime.HostSkillReference(unsigned, url));
    }

    [TestMethod]
    public void GroupAndIdentityAreIndependentlyCheckedForEveryCaller()
    {
        var target = Package("dev.target", "dev.shared");
        var policies = new[] { "private", "protected", "public", "same-signer" };
        foreach (var policy in policies)
        {
            var access = new JsonObject { ["plugins"] = new JsonArray(policy) };
            PluginRpc.ValidateAccess(access);
            foreach (var name in new[] { "dev.target", "dev.peer" })
            foreach (var group in new[] { "dev.shared", "dev.other" })
            foreach (var signer in new[] { 'a', 'b' })
            {
                var caller = Package(name, group, signer);
                var expected = policy == "public" || signer == 'a' &&
                    (policy == "private" ? name == target.PackageName : group == target.GroupId);
                Assert.AreEqual(expected, PluginRpc.AllowsPlugin(access, caller, target));
                Assert.IsFalse(PluginRpc.AllowsPlugin(access, caller with { Signer = "" }, target));
                if (group == target.GroupId && signer != 'a')
                    Assert.ThrowsExactly<InvalidDataException>(() => caller.CheckGroup([target]));
                else caller.CheckGroup([target]);
            }
        }
    }

    [TestMethod]
    public void LegacySameSignerRequiresMatchingDeclaredOrDefaultGroup()
    {
        var access = new JsonObject { ["plugins"] = new JsonArray("same-signer") };
        var owner = Package("dev.owner", null);
        var peer = Package("dev.peer", null);
        Assert.IsTrue(PluginRpc.AllowsPlugin(access, peer, owner));
        Assert.IsFalse(PluginRpc.AllowsPlugin(access, peer with { Signer = new string('b', 64) }, owner));
        Assert.IsTrue(PluginRpc.AllowsPlugin(access, Package("dev.peer", "dev.owner"), owner));
        Assert.IsFalse(PluginRpc.AllowsPlugin(access, Package("dev.peer", "dev.other"), owner));
        Assert.IsTrue(PluginRpc.AllowsPlugin(access, peer, Package("dev.owner", "dev.peer")));
        Assert.IsFalse(PluginRpc.AllowsPlugin(access, peer, Package("dev.owner", "dev.other")));
        Assert.IsTrue(PluginRpc.AllowsPlugin(access, Package("dev.peer", "dev.shared"), Package("dev.owner", "dev.shared")));
        Assert.IsFalse(PluginRpc.AllowsPlugin(access, Package("dev.peer", "dev.other"), Package("dev.owner", "dev.shared")));
    }

    [TestMethod]
    public void AgentRoleNeverOverridesCreatorGroupOrVisibility()
    {
        var target = Package("dev.owner", "dev.team");
        var access = new JsonObject { ["agents"] = new JsonArray("chat"), ["visibility"] = "protected" };
        PluginRpc.ValidateAccess(access);
        var creator = PrincipalGroup.Plugin(Package("dev.peer", "dev.team"));
        Assert.IsTrue(PluginRpc.AllowsAgent(access, "chat", target, creator));
        var worker = HarnessExecution.Agent("fixture", "chat") with { Group = creator };
        using (worker.Enter())
        {
            Assert.IsTrue(PluginRpc.AllowsAgent(access, "chat", target, HarnessExecution.AgentGroup));
            using (HarnessExecution.Plugin(target).Enter())
                Assert.IsFalse(PluginRpc.AllowsAgent(access, "chat", target, HarnessExecution.AgentGroup));
            using (HarnessExecution.Host().Enter())
                Assert.IsFalse(PluginRpc.AllowsAgent(access, "chat", target, HarnessExecution.AgentGroup));
            using var cancelled = new CancellationTokenSource();
            using (worker.Enter(cancelled.Token))
            {
                cancelled.Cancel();
                Assert.IsNull(HarnessExecution.AgentGroup);
            }
            Assert.AreEqual(creator, HarnessExecution.AgentGroup);
        }
        Assert.IsFalse(PluginRpc.AllowsAgent(access, "env", target, creator));
        Assert.IsFalse(PluginRpc.AllowsAgent(access, "chat", target, PrincipalGroup.Host));
        Assert.IsFalse(PluginRpc.AllowsAgent(access, "chat", target, PrincipalGroup.Preset(WorkspaceIds.New(), "dev.team")));
        Assert.IsFalse(PluginRpc.AllowsAgent(access, "chat", target));
        access["visibility"] = "private";
        Assert.IsFalse(PluginRpc.AllowsAgent(access, "chat", target, creator));
        access["visibility"] = "invalid";
        Assert.ThrowsExactly<InvalidDataException>(() => PluginRpc.ValidateAccess(access));
    }

    [TestMethod]
    public void EqualLabelsCannotCrossTrustBoundaries()
    {
        var owner = Package("dev.owner", "dev.team");
        var asset = new PluginAsset("file", "file", "text/plain", "protected", "notes", "", false);
        Assert.IsTrue(PluginAssetStore.CanReadAsset(owner, asset, Package("dev.peer", "dev.team")));
        Assert.IsFalse(PluginAssetStore.CanReadAsset(owner, asset, Package("dev.peer", "dev.other")));
        Assert.IsFalse(PluginAssetStore.CanReadAsset(owner, asset, Package("dev.peer", "dev.team", 'b')));
        var first = PrincipalGroup.Preset(WorkspaceIds.New(), "dev.team");
        var clone = PrincipalGroup.Preset(WorkspaceIds.New(), "dev.team");
        Assert.AreNotEqual(first, clone);
        Assert.AreNotEqual(first, PrincipalGroup.Plugin(owner));
        Assert.ThrowsExactly<InvalidDataException>(() => PrincipalGroup.Preset(WorkspaceIds.New(), "base"));
    }

    [TestMethod]
    public void ExclusionRequiresAnIdentifiablePresetBeforeAndAfterReload()
    {
        var blocked = WorkspaceIds.Named("scope/blocked");
        var allowed = WorkspaceIds.Named("scope/allowed");
        foreach (var excluded in new[] { new JsonArray(), new JsonArray(blocked) })
        {
            var scope = PluginScope.Parse(new() { ["mode"] = "exclude", ["presets"] = excluded });
            foreach (var policy in new[] { scope, PluginScope.Parse(JsonValues.ParseObject(scope.Describe().ToJsonString())) })
            {
                Assert.AreEqual(excluded.Count == 0, policy.Allows(blocked));
                Assert.IsTrue(policy.Allows(allowed));
                foreach (var invalid in new[] { "", "legacy", Guid.Empty.ToString("D"), blocked.ToUpperInvariant(),
                             " " + blocked, blocked + " ", "{" + blocked + "}", blocked.Replace("-", "") })
                    Assert.IsFalse(policy.Allows(invalid), invalid);
            }
        }
        Assert.IsTrue(PluginScope.Global.Allows(""));
    }

    [TestMethod]
    public void MissingOrMalformedExclusionListsNeverBecomeGlobalGrants()
    {
        foreach (var mode in new[] { "include", "exclude" })
        {
            var policy = new JsonObject { ["mode"] = mode };
            Assert.ThrowsExactly<ArgumentException>(() => PluginScope.Parse(policy));
            foreach (var json in new[] { "null", "true", "0", "{}", "[null]", "[{}]", "[123]", "[\"base\"]" })
            {
                policy["presets"] = JsonNode.Parse(json);
                Assert.ThrowsExactly<ArgumentException>(() => PluginScope.Parse(policy));
            }
        }
        Assert.IsFalse((PluginScope.Global with { Mode = "unknown" }).Allows(WorkspaceIds.New()));
        Assert.IsFalse(default(PrincipalAccess).Allows("private", default));
        Assert.IsFalse(default(PrincipalAccess).Allows("protected", default));
        Assert.IsFalse(default(PrincipalAccess).Allows("unknown", default));
    }

    [TestMethod]
    [DataRow(419)]
    [DataRow(1879)]
    public void RandomizedScopeRoundTripsKeepExactMembership(int seed)
    {
        var random = new Random(seed);
        var presets = Enumerable.Range(0, 16).Select(i => WorkspaceIds.Named("scope/" + i)).ToArray();
        for (var iteration = 0; iteration < 256; iteration++)
        {
            var selected = Enumerable.Range(0, random.Next(33)).Select(_ => presets[random.Next(presets.Length)]).ToArray();
            var exclude = random.Next(2) == 1;
            var scope = PluginScope.Parse(new()
            {
                ["mode"] = exclude ? "exclude" : "include",
                ["presets"] = new JsonArray(selected.Select(id => (JsonNode?)JsonValue.Create(id)).ToArray())
            });
            var restored = PluginScope.Parse(JsonValues.ParseObject(scope.Describe().ToJsonString()));
            foreach (var id in presets)
                Assert.AreEqual(selected.Contains(id) != exclude, restored.Allows(id));
        }
    }

    [TestMethod]
    public async Task PluginActivationRequiresTheOriginalSignerEvenWhenTheLegacySlugIsUnique()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            await using var runtime = new PluginRuntime(root.FullName, new HostPort(_ => { }), _ => { },
                (_, _, _, _, _) => throw new AssertFailedException());
            runtime.Load();
            void Install()
            {
                using var signer = ExtensionTestFixtures.Certificate();
            runtime.Install(ExtensionTestFixtures.PackSkill(root.FullName, WorkspaceIds.New(), signer,
                    "echo(): Promise<string>", "echo", """
                    {"id":"example","packageName":"test.example","name":"Example","apiVersion":2,"entry":"index.js",
                     "actions":{"handlers":{"echo":"echo"}},
                     "skills":[{"name":"Lines","description":"Read lines.","access":{"agents":["chat"]}}]}
                    """, "globalThis.handlers = { echo() { return 'ok'; } };"), false);
            }
            const string url = "minirp://skills/test.example/Lines";
            const string slug = "example-lines";
            var context = new JsonObject { ["preset"] = WorkspaceIds.New(), ["agent"] = "chat" };
            AgentSkill.Turn Restore(IEnumerable<string> saved) => new(runtime.Skills("chat", context), saved);
            static Task<JsonNode?> Activate(AgentSkill.Turn turn, string name) =>
                turn.Invoke("activateSkill", new() { ["names"] = new JsonArray(ExtensionTestFixtures.FixtureSkillUrl(name)) }, default);

            Install();
            var first = Restore([slug, url]);
            Assert.IsFalse(first.ActiveNames.Contains(url));
            await Assert.ThrowsExactlyAsync<ToolFailure>(() => Activate(first, slug));
            await Activate(first, url);
            var saved = first.SavedActivations.ToArray();
            Assert.IsTrue(Restore(saved).ActiveNames.Contains(url));
            runtime.Uninstall("example");
            Install();
            var replacement = Restore([.. saved, slug, url]);
            Assert.IsFalse(replacement.ActiveNames.Contains(url));
            await Activate(replacement, url);
            Assert.IsTrue(Restore(replacement.SavedActivations).ActiveNames.Contains(url));
        }
        finally { root.Delete(true); }
    }

    [TestMethod]
    public async Task CanonicalSkillNamesAreCaseSensitiveAndScopedByPackage()
    {
        var first = Package("dev.first", null);
        var other = Package("dev.second", null);
        Assert.IsTrue(SkillNaming.Skill("RoomStatus"));
        Assert.IsTrue(SkillNaming.Skill("ContainerFS"));
        Assert.AreNotEqual(PluginSkillExports.Url(first, "RoomStatus"), PluginSkillExports.Url(other, "RoomStatus"));
        foreach (var invalid in new[] { "room-status", "room_status", "roomStatus", "Room.Status", "Room-Status", "role/../room", "1name", "", "__proto__" })
            Assert.IsFalse(SkillNaming.Skill(invalid), invalid);

        AgentSkill Skill(PluginPackage owner)
        {
            var url = PluginSkillExports.Url(owner, "RoomStatus");
            return new(url, "Read the room status.", new(), (_, _, _) => throw new InvalidOperationException())
                { PublicUrl = url, Symbol = "RoomStatus" };
        }
        var one = new AgentSkill.Turn([Skill(first)]);
        var activated = await one.Invoke("activateSkill", new() { ["names"] = new JsonArray(
            SkillUrl.Write(PluginSkillExports.Url(first, "RoomStatus"))) }, default);
        var summary = activated.GetArray("skills").Single();
        Assert.AreEqual("RoomStatus", summary.GetString("name"));
        Assert.AreEqual("skill", summary.GetObject("url").GetString("type"));
        Assert.AreEqual(PluginSkillExports.Url(first, "RoomStatus"), summary.GetObject("url").GetString("href"));

        var both = new AgentSkill.Turn([Skill(first), Skill(other)]);
        await Assert.ThrowsExactlyAsync<ToolFailure>(() =>
            both.Invoke("activateSkill", new() { ["names"] = new JsonArray("RoomStatus") }, default));
        _ = Assert.ThrowsExactly<ArgumentException>(() => both.InspectSkill("RoomStatus"));
        await both.Invoke("activateSkill", new() { ["names"] = new JsonArray(
            SkillUrl.Write(PluginSkillExports.Url(other, "RoomStatus"))) }, default);
        Assert.IsTrue(both.IsActive(PluginSkillExports.Url(other, "RoomStatus")));
        Assert.IsFalse(both.IsActive(PluginSkillExports.Url(first, "RoomStatus")));
    }

    [TestMethod]
    public void PluginPackageNamesMatchTheGrammarAcrossPublicUrls()
    {
        foreach (var package in new[] { "a", "7", "123.tools", "example..reports2", new string('a', 150) })
        {
            Assert.AreEqual(package, PluginPackage.PackageIdentifier(package));
            Assert.AreEqual(package, SkillUrl.Parse($"minirp://skills/{package}/Report2").Package);
            Assert.AreEqual(package, PluginActions.Parse($"minirp://hooks/{package}/report-ready").Package);
            var asset = $"minirp://assets/{package}/report";
            Assert.AreEqual(asset, AssetUrl.Parse(asset)?.Href);
            Assert.AreEqual(package, PluginRuntime.ParseAssetUrl(asset).Package);
        }

        foreach (var package in new[] { "", ".", ".report", "report.", "Report", "rep_ort", "rep-ort", "réport", "report\n", new string('a', 151) })
        {
            Assert.ThrowsExactly<InvalidDataException>(() => PluginPackage.PackageIdentifier(package), package);
            Assert.ThrowsExactly<ArgumentException>(() => SkillUrl.Parse($"minirp://skills/{package}/Report"), package);
            Assert.ThrowsExactly<InvalidDataException>(() => PluginActions.Parse($"minirp://hooks/{package}/report"), package);
            Assert.IsNull(AssetUrl.Parse($"minirp://assets/{package}/report"), package);
            Assert.ThrowsExactly<ArgumentException>(() => PluginRuntime.ParseAssetUrl($"minirp://assets/{package}/report"), package);
        }

        foreach (var package in new[] { "base", "minirp", "minichat", "minirp.base", "minichat.legacy" })
        {
            Assert.ThrowsExactly<InvalidDataException>(() => PluginPackage.PackageIdentifier(package), package);
            Assert.AreEqual(package, PluginPackage.PackageIdentifier(package, allowReserved: true));
        }
    }

    [TestMethod]
    public void ReservedAndMalformedGroupsCannotBeClaimed()
    {
        var target = Package("dev.target", null);
        Assert.AreEqual("dev.target", target.GroupId);
        foreach (var group in new[] { "base", "minirp.base", "", "dev..peer", "dev.Peer", "dev.peer ", "dev.\0", new string('x', 151) })
            Assert.ThrowsExactly<InvalidDataException>(() => Package("dev.peer", group).CheckGroup([]));
        Assert.ThrowsExactly<InvalidDataException>(() => Package("dev.peer", "dev.target", 'b').CheckGroup([target]));
        Assert.ThrowsExactly<InvalidDataException>(() => (Package("dev.peer", "dev.target") with { Signer = "" }).CheckGroup([target]));
    }
}
