using System.Security.Cryptography.X509Certificates;
using System.Text.Json.Nodes;
using MiniRP.Desktop;
using static MiniRP.Core.Tests.ExtensionTestFixtures;
using static MiniRP.Core.Tests.SkillContractFixtures;

namespace MiniRP.Core.Tests;

public sealed partial class PluginRpcTests
{
    private const string WorkspaceJobId = "00000000-0000-4000-8000-000000000001";
    private const string WorkspaceSkillUrl = "minirp://skills/test.workspace/Workspace";

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task WorkspaceRequiresADeclaredPermissionAndUsesOnlyTheInvokingAgentsShell(bool permission)
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            using var signer = Certificate();
            var archive = PackWorkspaceSkill(root, signer, permission);
            var preset = WorkspaceIds.New();
            using var session = TestAgentSession.Open("chat", Path.Combine(root.FullName, "session.sqlite"),
                new ModelClient(new HostPort(_ => { }), () => throw new AssertFailedException("Unexpected model call.")), _ => { });
            session.Db.WriteInternal((AgentRun.Prefix + "session", WorkspaceIds.New()));
            var context = AgentOutbox.Context(session);
            var sourceId = "shellProbe" + WorkspaceIds.New().Replace("-", "");
            AgentOutbox.RegisterSource(new(sourceId, ValueTask: true, StateSchema: WorkspaceSkill.StateStartShell.Schema, Kind: "shell"));
            using var job = AgentOutbox.Begin(session.Db, WorkspaceJobId, sourceId, context.Owner, context.SessionId, "probe",
                null, null, default);
            AgentOutbox.PublishState(session.Db, WorkspaceJobId, context.Owner, context.SessionId,
                WorkspaceSkill.StateStartShell.Write(new ShellOutput(0, "fixture", false, 7, "running", WorkspaceJobId, null,
                    null, false, null, null)));
            var calls = 0;
            void Record(ShellInput args)
            {
                Assert.AreEqual("pwd", args.Command);
                Assert.AreEqual(10, args.Seconds);
                Assert.AreEqual(512, args.MemoryMiB);
                calls++;
            }
            var workspace = new AgentWorkspace((args, ct) =>
            {
                Record(args);
                return Task.FromResult(new ShellOutput(0, "/workspace", true, 12345, null, null, null, null, false, null, null));
            }, start: (args, _) =>
            {
                Record(args);
                var returns = WorkspaceSkill.MethodStartShell.Definition().GetObject("function").GetObject("returns");
                var task = new SkillValueTask<ShellController, ShellOutput>(WorkspaceJobId, "shell", "running",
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
            await using var runtime = new PluginRuntime(root.CreateSubdirectory(WorkspaceIds.New()).FullName, port,
                _ => { }, (_, _, _, _, _) => throw new AssertFailedException());
            runtime.Load();
            runtime.Install(archive, false);
            async Task<string> Run(AgentWorkspace? current, string scenario)
            {
                var turn = ExtensionTestFixtures.ActivatedTurn(runtime.Skills("chat", new() { ["preset"] = preset, ["agent"] = "chat" },
                    workspace: current), [WorkspaceSkillUrl]);
                return JsonValues.GetText(await turn.Invoke("run", new() { ["scenario"] = scenario }, default, WorkspaceSkillUrl));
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
                Assert.AreEqual(0, calls);
                return;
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
            Assert.AreEqual(WorkspaceJobId, observedJob.GetString("id"));
            Assert.AreEqual("shell", observedJob.GetString("kind"));
            Assert.AreEqual("running", observedJob.GetString("status"));
            Assert.AreEqual("0", observedJob.GetString("cursor"));
            Assert.AreEqual("fixture", observedJob.GetString("output"));
            Assert.IsTrue(observedJob.GetBoolean("watching"));
            Assert.IsTrue(observedJob.GetBoolean("requested"));
            Assert.AreEqual("denied", await Run(workspace, "stale"));

            await VerifyForwardingToCodeMode(runtime, workspace, session, preset, port);
            Assert.HasCount(1, AgentOutbox.ListTasks(context));
            await VerifyForwardingToPlugin(runtime, workspace, root, signer, preset);
            Assert.HasCount(1, AgentOutbox.ListTasks(context));
            Assert.AreEqual(5, calls);
        }
        finally { root.Delete(true); }
    }

    private static async Task VerifyForwardingToCodeMode(PluginRuntime runtime, AgentWorkspace workspace,
        AgentSession session, string preset, HostPort port)
    {
        var turn = ActivatedTurn(runtime.Skills("chat", new() { ["preset"] = preset, ["agent"] = "chat" },
            workspace: workspace).Append(OutboxSkill.Bind(new AgentRun(session, null), session)),
            [WorkspaceSkillUrl]);
        var forged = await Assert.ThrowsExactlyAsync<InvalidOperationException>(() =>
            turn.Invoke("forge", new(), default, WorkspaceSkillUrl));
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
        CollectionAssert.AreEqual(new[] { WorkspaceJobId }, lookups);
    }

    private static async Task VerifyForwardingToPlugin(PluginRuntime runtime, AgentWorkspace workspace,
        DirectoryInfo root, X509Certificate2 signer, string preset)
    {
        var consumerSource = root.CreateSubdirectory("task-consumer").FullName;
        WriteManifest(consumerSource, """
            {"name":"Task Consumer","packageName":"test.taskconsumer","id":"task-consumer","apiVersion":2,"entry":"index.ts",
             "permissions":["workspace.execute"],
             "dependencies":["test.workspace"],
             "assets":[{"type":"file","id":"docs","accessibility":"public","mimeType":"application/vnd.sqlite3","path":"docs.library"}],
             "skills":[{"type":"asset","href":"minirp://assets/test.taskconsumer/docs"}]}
            """);
        File.WriteAllBytes(Path.Combine(consumerSource, "docs.library"), SkillDocumentation.Create(
            Metadata("TaskConsumer", "Read a forwarded task."), [ActionRow("read", "Read a forwarded task.", "string")], []));
        File.WriteAllText(Path.Combine(consumerSource, "index.ts"), """
            globalThis.skills = { TaskConsumer: {
                async read(_, api) {
                    const worker = await api.Skills.open(parseURL("minirp://skills/test.workspace/Workspace", "skill"));
                    const {tasks:[task]} = await worker.forward();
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
        Assert.AreEqual(WorkspaceJobId + ":fixture", JsonValues.GetText(await consumer.Invoke("read", new(), default, consumerUrl)));
    }

    private static string PackWorkspaceSkill(DirectoryInfo root, X509Certificate2 signer, bool permission)
    {
        var source = root.CreateSubdirectory("workspace").FullName;
        var manifest = JsonValues.ParseObject("""
            {"name":"Workspace","packageName":"test.workspace","id":"runner","apiVersion":2,"entry":"index.ts",
             "assets":[{"type":"file","id":"docs","accessibility":"public","mimeType":"application/vnd.sqlite3","path":"docs.library"}],
             "skills":[{"type":"asset","href":"minirp://assets/test.workspace/docs"}]}
            """);
        var metadata = Metadata("Workspace", "Check workspace.");
        JsonObject[] actions =
        [
            ActionRow("run", "Check workspace.", "string", ("scenario", "string")),
            ActionRow("forge", "Return a synthetic task descriptor.", "Task"),
            ActionRow("forward", "Forward an issued Workspace task.", "{ tasks: ValueTask<TaskController, ShellState>[] }"),
            ActionRow("stale", "Attempt to forward a closed invocation's task.", "Task"),
            ActionRow("data", "Return ordinary data with task-like fields.", "{ type: string; id: string }")
        ];
        var shellState = Alias("test.workspace.Workspace.ShellState", """
            {exitCode?: number; output?: string; outputTruncated?: boolean; outputBytes?: number;
             status?: string; id?: string; assetUrl?: AssetURL; error?: string; timedOut?: boolean;
             size?: number; instruction?: string}
            """);
        File.WriteAllText(Path.Combine(source, "index.ts"), """
            globalThis.skills = {Workspace: {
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
                                    guide: !!guide, documented: !!guide && (await Selector.where(Selector.key().eq("startShell"))
                                        .select(guide.tables.actions).result()).length === 1});
                            } finally { await guide?.finish(); }
                        }
                        const shell = api.Workspace.shell;
                        const command = "pwd";
                        switch (input.scenario) {
                            case "private": await shell({command, container: await api.Storage.getContainerAssetURL("plugin", {})}); break;
                            case "active": await shell({command, container: await api.Storage.getContainerAssetURL("workspace", {})}); break;
                            case "legacy": await shell(await api.Storage.getContainerAssetURL("workspace", {}), command); break;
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
        if (permission)
        {
            manifest["permissions"] = new JsonArray("workspace.execute");
            metadata.GetObject("access")["plugins"] = new JsonArray(new JsonObject
            {
                ["packageName"] = "test.taskconsumer",
                ["signer"] = signer.GetCertHashString(System.Security.Cryptography.HashAlgorithmName.SHA256).ToLowerInvariant()
            });
        }
        File.WriteAllBytes(Path.Combine(source, "docs.library"), AuthorSkill(metadata, actions, [], [shellState]));
        WriteManifest(source, manifest.ToJsonString());
        var archive = Path.Combine(root.FullName, $"workspace-{permission}.plugin");
        PluginArchive.Pack(source, archive, signer);
        return archive;
    }
}
