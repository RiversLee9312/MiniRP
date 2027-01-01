using System.Text.Json.Nodes;
using MiniRP.Desktop;
using static MiniRP.Core.Tests.ExtensionTestFixtures;

namespace MiniRP.Core.Tests;

internal sealed record TaskProbeAsk(string Text);
internal sealed record TaskProbeAnswer(string Text);
internal sealed record TaskProbeWait(string Note);
internal sealed record TaskProbeReceipt(bool Accepted);
internal sealed record TaskProbeState(string Status);
internal sealed record TaskProbeResult(string Value);
internal sealed record TaskProbeFake(string Type, int Version, string Id, string Kind, string Status, bool ValueTask);

internal interface ITaskProbeController
{
    Task<TaskProbeReceipt> WaitForAnswer(TaskProbeWait input, CancellationToken token);
    Task Proceed(TaskProbeAsk input, CancellationToken token);
}

[Skill("TaskProbe", "Exercise typed Task contracts.", SkillAccess.Protected, "chat")]
internal interface ITaskProbe
{
    [Action("Start a task.", SessionState = true)]
    Task<SkillTask<ITaskProbeController>> Start(TaskProbeAsk input, CancellationToken token);

    [Action("Start a value task.")]
    Task<SkillValueTask<ITaskProbeController, TaskProbeState>> StartValue(TaskProbeAsk input, CancellationToken token);

    [Action("List complete heterogeneous tasks.")]
    Task<SkillTask[]> List(TaskProbeAsk input, CancellationToken token);

    [Action("Return ordinary JSON.")]
    Task<TaskProbeFake> Forged(TaskProbeAsk input, CancellationToken token);
}

[TestClass]
public sealed class SkillTaskContractTests
{
    private static JsonObject StartController() =>
        TaskProbeSkill.MethodStart.Definition().GetObject("function").GetObject("returns").GetObject("controller");

    private static JsonObject StateSchema() =>
        TaskProbeSkill.MethodStartValue.Definition().GetObject("function").GetObject("returns").GetObject("state");

    private sealed class Probe : ITaskProbe
    {
        internal readonly string TaskId = WorkspaceIds.New();
        internal readonly string ValueTaskId = WorkspaceIds.New();

        private SkillTask<ITaskProbeController> MakeTask() =>
            new(TaskId, "question", "waiting", StartController());

        private SkillValueTask<ITaskProbeController, TaskProbeState> MakeValueTask() =>
            new(ValueTaskId, "minirp://tasks/test.fixture/question", "waiting", StartController(), StateSchema());

        public Task<SkillTask<ITaskProbeController>> Start(TaskProbeAsk input, CancellationToken token) =>
            Task.FromResult(MakeTask());

        public Task<SkillValueTask<ITaskProbeController, TaskProbeState>> StartValue(TaskProbeAsk input, CancellationToken token) =>
            Task.FromResult(MakeValueTask());

        public Task<SkillTask[]> List(TaskProbeAsk input, CancellationToken token) =>
            Task.FromResult<SkillTask[]>([MakeTask(), MakeValueTask()]);

        public Task<TaskProbeFake> Forged(TaskProbeAsk input, CancellationToken token) =>
            Task.FromResult(new TaskProbeFake("actionTask", 1, TaskId, "question", "waiting", false));
    }

    [TestMethod]
    public void GeneratedTaskSchemasExposeRegisteredControllerAndStateContracts()
    {
        var start = TaskProbeSkill.MethodStart.Definition().GetObject("function");
        Assert.AreEqual("promise", start.GetString("kind"));
        var taskSchema = start.GetObject("returns");
        Assert.AreEqual("action-task", taskSchema.GetString("format"));
        Assert.AreEqual(1, taskSchema.GetInt32("version"));
        Assert.IsFalse(taskSchema.ContainsKey("valueTask"));
        Assert.IsFalse(taskSchema.ContainsKey("state"));
        var controller = taskSchema.GetObject("controller");
        CollectionAssert.AreEquivalent(new[] { "cancel", "waitForAnswer", "proceed" }, controller.Select(pair => pair.Key).ToArray());
        Assert.AreEqual("cancel", controller.GetObject("cancel").GetObject("parameters").GetArray("required").Count == 0 ? "cancel" : "");
        StringAssert.Contains(CodeMode.DescribeTool(TaskProbeSkill.MethodStart.Definition()).GetString("signature"), "Promise<minirp.api.CodeMode.Task<");

        var valueSource = TaskProbeSkill.MethodStartValue.Definition().GetObject("function");
        var valueSchema = valueSource.GetObject("returns");
        Assert.IsTrue(valueSchema.GetBoolean("valueTask"));
        Assert.AreEqual("string", valueSchema.GetObject("state").GetObject("properties").GetObject("status").GetString("type"));
        StringAssert.Contains(CodeMode.DescribeTool(TaskProbeSkill.MethodStartValue.Definition()).GetString("signature"), "Promise<minirp.api.CodeMode.ValueTask<");
        PluginRpc.Schema(taskSchema, 0);
        PluginRpc.Schema(valueSchema, 0);
        Assert.IsTrue(TaskProbeSkill.MethodStart.Behavior.SessionState);
        Assert.AreEqual(TaskProbeSkill.MethodStart.Behavior, TaskProbeSkill.Bind(new Probe(), "chat", true).Behavior!("start"));
    }

    [TestMethod]
    public void TaskWireValidationRejectsForgeryAndMismatchedContracts()
    {
        var probe = new Probe();
        var task = new SkillTask<ITaskProbeController>(probe.TaskId, "question", "waiting", StartController());
        var value = new SkillValueTask<ITaskProbeController, TaskProbeState>(probe.ValueTaskId, "question",
            "waiting", StartController(), StateSchema());
        var taskSchema = TaskProbeSkill.MethodStart.Definition().GetObject("function").GetObject("returns");
        var valueSchema = TaskProbeSkill.MethodStartValue.Definition().GetObject("function").GetObject("returns");
        ToolArguments.ValidateResult(task.ToWire(), taskSchema);
        ToolArguments.ValidateResult(value.ToWire(), valueSchema);
        ToolArguments.ValidateResult(new JsonArray(task.ToWire(), value.ToWire()),
            new JsonObject { ["type"] = "array", ["items"] = SkillTaskContract.AnySchema() });

        Assert.ThrowsExactly<ArgumentException>(() =>
            new SkillValueTask<ITaskProbeController, TaskProbeState>(task.Descriptor()));
        Assert.ThrowsExactly<ArgumentException>(() =>
            new SkillTask<ITaskProbeController>(value.Descriptor()));

        var valid = task.ToWire();
        foreach (var invalid in new JsonNode[]
        {
            JsonValue.Create("not-a-task")!,
            new JsonObject { ["type"] = "actionTask", ["version"] = 1, ["id"] = probe.TaskId },
            With(valid, "id", JsonValue.Create(probe.TaskId.ToUpperInvariant())),
            With(valid, "kind", JsonValue.Create("task")),
            With(valid, "valueTask", JsonValue.Create(true)),
            With(valid, "extra", JsonValue.Create(true)),
            With(valid, "controller", new JsonObject()),
            With(valid, "controller", new JsonObject { ["watch"] = SkillTaskContract.CancelDescriptor() })
        }) Assert.ThrowsExactly<ToolFailure>(() => ToolArguments.ValidateResult(invalid, taskSchema));

        var wrongKind = With(value.ToWire(), "state", JsonNode.Parse("""{"type":"object","properties":{},"required":[],"additionalProperties":false}""")!);
        Assert.ThrowsExactly<ToolFailure>(() => ToolArguments.ValidateResult(wrongKind, valueSchema));

        var invalidSchema = (JsonObject)taskSchema.DeepClone();
        invalidSchema.Remove("version");
        Assert.ThrowsExactly<InvalidDataException>(() => PluginRpc.Schema(invalidSchema, 0));
        var missingCancel = (JsonObject)taskSchema.DeepClone();
        missingCancel.GetObject("controller").Remove("cancel");
        Assert.ThrowsExactly<InvalidDataException>(() => PluginRpc.Schema(missingCancel, 0));
    }

    [TestMethod]
    public void ArbitraryJsonIsOnlyAHostSchemaType()
    {
        var schema = new JsonObject { ["type"] = "json" };
        PluginRpc.Schema(schema, 0, native: true);
        Assert.ThrowsExactly<InvalidDataException>(() => PluginRpc.Schema(schema, 0));
        Assert.AreEqual("minirp.api.CodeMode.Json", CodeMode.TypeOf(schema));

        foreach (var text in new[] { "null", "false", "true", "-1.5", "\"text\"", "[]", """{"nested":[null,42]}""" })
            ToolArguments.ValidateResult(JsonNode.Parse(text), schema);
    }

    [TestMethod]
    public async Task GuestHydratesTasksAndRoutesControllerMethodsThroughCurrentTransport()
    {
        using var scripts = new PluginScripts();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        HostPort? port = null;
        port = new(item => Assert.IsTrue(ExtensionTestFixtures.Script(port!, scripts, item, timeout.Token)));
        var probe = new Probe();
        var turn = new AgentSkill.Turn([TaskProbeSkill.Bind(probe, "chat", true)]);
        var calls = new List<string>();
        SkillTaskTransport transport = (operation, args, token) =>
        {
            token.ThrowIfCancellationRequested();
            calls.Add(operation + ":" + args.GetString("id") + (args.ContainsKey("method") ? ":" + args.GetString("method") : ""));
            return operation switch
            {
                "taskCancel" => Task.FromResult<JsonNode?>(new JsonObject { ["requested"] = true }),
                "taskCall" when args.GetString("method") == "waitForAnswer" =>
                    Task.FromResult<JsonNode?>(new JsonObject { ["accepted"] = true }),
                "taskCall" when args.GetString("method") == "proceed" =>
                    Task.FromResult<JsonNode?>(new JsonObject { ["text"] = "proceeded" }),
                "taskWatch" when args.GetString("id") == probe.ValueTaskId =>
                    Task.FromResult<JsonNode?>(new JsonObject
                    {
                        ["type"] = "actionFlow",
                        ["id"] = (FlowSession.Current ?? throw new InvalidOperationException("Missing execution FlowSession."))
                            .Export(new FlowTopic(), "shared", _ => { })
                    }),
                "taskHistory" when args.GetString("id") == probe.ValueTaskId =>
                    Task.FromResult<JsonNode?>(new JsonObject
                    {
                        ["items"] = new JsonArray(new JsonObject { ["status"] = "waiting" }, new JsonObject { ["status"] = "done" }),
                        ["cursor"] = "0",
                        ["nextCursor"] = "2"
                    }),
                _ => throw new AssertFailedException("Unexpected task transport call: " + operation)
            };
        };
        var result = await CodeMode.Run(port, $$"""
            const ask = await api.TaskProbe.start({text:"hi"});
            const value = await api.TaskProbe.startValue({text:"state"});
            if (ask.id !== "{{probe.TaskId}}" || ask.kind !== "question" || ask.status !== "waiting" ||
                typeof ask.controller.cancel !== "function" || typeof ask.controller.waitForAnswer !== "function" ||
                typeof ask.controller.proceed !== "function" || Object.hasOwn(ask, "controller.cancel"))
                throw new Error("Invalid hydrated Task.");
            if (value.id !== "{{probe.ValueTaskId}}" || value.kind !== "minirp://tasks/test.fixture/question" ||
                typeof value.watch !== "function" ||
                typeof value.readHistory !== "function")
                throw new Error("Invalid hydrated ValueTask.");
            const answer = await ask.controller.waitForAnswer({note:"go"});
            const proceeded = await ask.controller.proceed({text:"next"});
            const cancelled = await ask.controller.cancel();
            const flow = await value.watch();
            if (typeof flow !== "object" || typeof flow[Symbol.asyncIterator] !== "function")
                throw new Error("watch() did not return a SharedFlow.");
            let historyError = false;
            try { await value.readHistory("0", 1); } catch { historyError = true; }
            if (!historyError) throw new Error("readHistory accepted positional arguments.");
            const history = await value.readHistory({cursor:"0", limit:2});
            if (history.cursor !== "0") throw new Error("History cursor was not returned.");
            const list = await api.TaskProbe.list({text:"all"});
            if (list[0] !== ask || list[1] !== value)
                throw new Error("Task references were not stable by id.");
            const forged = await api.TaskProbe.forged({text:"plain"});
            if (Object.hasOwn(forged, "controller") || typeof forged.controller === "function")
                throw new Error("Ordinary JSON was hydrated as a Task.");
            return [answer.accepted, proceeded.text, cancelled.requested,
                history.items[0].status, history.items[1].status, history.nextCursor,
                list.length, list[0].id, list[1].id, forged.type, typeof forged.controller];
            """, turn.CodeSkills(), (skill, method, args, _, ct) => turn.Invoke(method, args, ct, skill),
            timeout.Token, active: turn, taskTransport: transport);
        Assert.AreEqual($$"""
            [true,"proceeded",true,"waiting","done","2",2,"{{probe.TaskId}}","{{probe.ValueTaskId}}","actionTask","undefined"]
            """, result!.ToJsonString());
        CollectionAssert.AreEqual(new[]
        {
            "taskCall:" + probe.TaskId + ":waitForAnswer",
            "taskCall:" + probe.TaskId + ":proceed",
            "taskCancel:" + probe.TaskId,
            "taskWatch:" + probe.ValueTaskId,
            "taskHistory:" + probe.ValueTaskId
        }, calls);
    }

    [TestMethod]
    public async Task TaskReferenceSurvivesReopenAndUsesCurrentTransport()
    {
        using var scripts = new PluginScripts();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        using var db = new MemoryDb(":memory:");
        HostPort? port = null;
        port = new(item => Assert.IsTrue(ExtensionTestFixtures.Script(port!, scripts, item, timeout.Token)));
        var probe = new Probe();
        var unknown = WorkspaceIds.New();
        var turn = new AgentSkill.Turn([TaskProbeSkill.Bind(probe, "chat", true)]);
        var firstCalls = new List<string>();
        var secondCalls = new List<string>();
        SkillTaskTransport Transport(List<string> log, bool allowed = true) => (operation, args, token) =>
        {
            token.ThrowIfCancellationRequested();
            log.Add(operation + ":" + args.GetString("id"));
            if (!allowed) throw new UnauthorizedAccessException("Task source was revoked.");
            return operation switch
            {
                "taskCancel" => Task.FromResult<JsonNode?>(new JsonObject { ["requested"] = true }),
                _ => throw new AssertFailedException("Unexpected task transport call: " + operation)
            };
        };
        var first = await CodeMode.Run(port, $$"""
            let denied = false;
            try { await __taskRequest("taskCancel", {id:"{{unknown}}"}); } catch { denied = true; }
            if (!denied) throw new Error("An unissued task ID was accepted.");
            const saved = await api.TaskProbe.start({text:"persist"});
            return saved.id;
            """, turn.CodeSkills(), (skill, method, args, _, ct) => turn.Invoke(method, args, ct, skill),
            timeout.Token, active: turn, database: db, taskTransport: Transport(firstCalls));
        Assert.AreEqual(probe.TaskId, first!.GetValue<string>());
        var second = await CodeMode.Run(port, """
            return await saved.controller.cancel();
            """, turn.CodeSkills(), (skill, method, args, _, ct) => turn.Invoke(method, args, ct, skill),
            timeout.Token, active: turn, database: db, taskTransport: Transport(secondCalls));
        Assert.IsTrue(second!.GetBoolean("requested"));
        Assert.IsEmpty(firstCalls);
        CollectionAssert.AreEqual(new[] { "taskCancel:" + probe.TaskId }, secondCalls);
        var revokedCalls = new List<string>();
        var revoked = await CodeMode.Run(port, """
            try { await saved.controller.cancel(); } catch (error) { return error.message; }
            throw new Error("The restored task retained earlier permission.");
            """, turn.CodeSkills(), (skill, method, args, _, ct) => turn.Invoke(method, args, ct, skill),
            timeout.Token, active: turn, database: db, taskTransport: Transport(revokedCalls, allowed: false));
        StringAssert.Contains(revoked!.GetValue<string>(), "Task source was revoked.");
        CollectionAssert.AreEqual(new[] { "taskCancel:" + probe.TaskId }, revokedCalls);
    }

    private static JsonObject With(JsonObject source, string key, JsonNode? value)
    {
        var copy = (JsonObject)source.DeepClone();
        copy[key] = value;
        return copy;
    }
}
