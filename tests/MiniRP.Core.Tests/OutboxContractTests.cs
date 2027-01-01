using System.Text.Json.Nodes;
using MiniRP.Desktop;

namespace MiniRP.Core.Tests;

[TestClass]
public sealed class OutboxContractTests
{
    private static Provider FixtureProvider() =>
        new("fixture", "Fixture", "openai", ProviderEndpoint.Parse("http://fixture.invalid")!, "", "fixture");

    private static (AgentSession Session, AgentRun Run, OutboxCallContext Context, string Root) Open()
    {
        var root = Directory.CreateTempSubdirectory("minirp-outbox-contract-").FullName;
        var session = TestAgentSession.Open("preset", Path.Combine(root, "session.sqlite"),
            new ModelClient(new HostPort(_ => { }), FixtureProvider), _ => { });
        var run = new AgentRun(session, null);
        return (session, run, run.OutboxContext(), root);
    }

    private static JsonObject ObjectSchema(params string[] required) => new()
    {
        ["type"] = "object",
        ["properties"] = new JsonObject(),
        ["required"] = new JsonArray(required.Select(item => (JsonNode)JsonValue.Create(item)!).ToArray()),
        ["additionalProperties"] = false
    };

    [TestMethod]
    public void ListTasksHardGateRejectsForeignAndDefaultUnauthorizedRecords()
    {
        var (session, run, context, root) = Open();
        try
        {
            var source = "probe" + WorkspaceIds.New().Replace("-", "")[..10];
            AgentOutbox.RegisterSource(new OutboxSourceDefinition(source, Kind: source));
            var foreignId = WorkspaceIds.New();
            var foreignOwner = HarnessExecution.Agent(WorkspaceIds.New(), "PresetAgent").Subject;
            var foreignSession = WorkspaceIds.New();
            using var cancellation = new CancellationTokenSource();
            using var foreign = AgentOutbox.Begin(session.Db, foreignId, source, foreignOwner, foreignSession,
                "foreign", null, null, default, cancellation);
            var terminalForeign = WorkspaceIds.New();
            var raw = new JsonObject
            {
                ["version"] = 1, ["task"] = terminalForeign, ["run"] = terminalForeign,
                ["id"] = terminalForeign, ["source"] = source, ["owner"] = foreignOwner,
                ["session"] = foreignSession, ["name"] = "terminal-foreign", ["status"] = "finished",
                ["result"] = "secret", ["mirror"] = false
            };
            session.Db.WriteInternal((AgentOutbox.HistoryPrefix + terminalForeign, raw.ToJsonString()));
            Assert.IsEmpty(AgentOutbox.ListTasks(context));
            Assert.ThrowsExactly<UnauthorizedAccessException>(() => AgentOutbox.GetTask(context, foreignId));
            Assert.ThrowsExactly<UnauthorizedAccessException>(() => AgentOutbox.GetTask(context, terminalForeign));
            Assert.IsFalse(AgentOutbox.CancelTask(context, foreignId).Requested);
        }
        finally
        {
            session.Dispose();
            Directory.Delete(root, true);
        }
    }

    [TestMethod]
    public async Task RegisteredSyntheticSourceSupportsNonObjectStateWatchHistoryAndTerminalState()
    {
        var (session, run, context, root) = Open();
        try
        {
            var source = "probe" + WorkspaceIds.New().Replace("-", "")[..10];
            var kind = "minirp://tasks/fixture/" + source;
            var stringSchema = new JsonObject { ["type"] = "string" };
            AgentOutbox.RegisterSource(new OutboxSourceDefinition(source, ValueTask: true, StateSchema: stringSchema,
                Kind: kind));
            var id = WorkspaceIds.New();
            using var handle = AgentOutbox.Begin(session.Db, id, source, context.Owner, context.SessionId,
                "synthetic", null, null, default);
            var topic = new FlowTopic();
            using var subscription = AgentOutbox.SubscribeValues(context, id, topic);
            using var reader = topic.Open("shared", () => { }, _ => { });
            Assert.IsNotNull(AgentOutbox.PublishState(session.Db, id, context.Owner, context.SessionId,
                JsonValue.Create("one")));
            Assert.IsTrue(reader.Read(out var first));
            Assert.AreEqual("one", first!.Value!.GetValue<string>());
            Assert.IsTrue(AgentOutbox.PublishState(session.Db, id, context.Owner, context.SessionId,
                JsonValue.Create("two")) is not null);
            var completed = AgentOutbox.Complete(session.Db, id, context.Owner, context.SessionId, "finished", "",
                notify: false, state: JsonValue.Create("three"));
            Assert.IsTrue(completed.Changed);
            Assert.IsTrue(reader.Read(out var second));
            Assert.AreEqual("two", second!.Value!.GetValue<string>());
            Assert.IsTrue(reader.Read(out var third));
            Assert.AreEqual("three", third!.Value!.GetValue<string>());
            Assert.IsFalse(reader.Read(out _));
            Assert.IsTrue(reader.Completed);
            var listed = AgentOutbox.ListTasks(context);
            Assert.HasCount(1, listed);
            var wire = listed[0].ToWire();
            Assert.IsTrue(SkillTaskContract.Validate(wire, null, true, out _, out var error), error);
            Assert.AreEqual("actionTask", wire.GetString("type"));
            Assert.AreEqual(1, wire.GetInt32("version"));
            Assert.AreEqual(kind, wire.GetString("kind"));
            Assert.IsTrue(wire.GetBoolean("valueTask"));
            Assert.AreEqual("string", wire.GetObject("state").GetString("type"));
            Assert.IsTrue(wire.GetObject("controller").ContainsKey("cancel"));
            var history = await AgentOutbox.ReadHistory(context, id, 0, 16, default);
            CollectionAssert.AreEqual(new[] { "one", "two", "three" },
                history.Items.Select(item => item!.GetValue<string>()).ToArray());
            var pageWire = history.ToWire();
            Assert.AreEqual("0", pageWire.GetString("cursor"));
            Assert.IsFalse(pageWire.ContainsKey("finished"));
            var cancelled = AgentOutbox.CancelTask(context, id);
            Assert.IsFalse(cancelled.Requested);
        }
        finally
        {
            session.Dispose();
            Directory.Delete(root, true);
        }
    }

    [TestMethod]
    public async Task HistoryDistinguishesJsonNullFromMissingOrCorruptedStates()
    {
        var (session, run, context, root) = Open();
        try
        {
            var source = "null" + WorkspaceIds.New().Replace("-", "")[..10];
            AgentOutbox.RegisterSource(new OutboxSourceDefinition(source, ValueTask: true,
                StateSchema: new JsonObject { ["type"] = "null" }, Kind: source));
            var id = WorkspaceIds.New();
            using var handle = AgentOutbox.Begin(session.Db, id, source, context.Owner, context.SessionId,
                "nullable", null, null, default);
            var topic = new FlowTopic();
            using var subscription = AgentOutbox.SubscribeValues(context, id, topic);
            using var reader = topic.Open("shared", () => { }, _ => AgentOutbox.RequireWatchAuthorized(context, id));
            Assert.IsNotNull(AgentOutbox.PublishState(session.Db, id, context.Owner, context.SessionId, null));
            Assert.IsTrue(AgentOutbox.Complete(session.Db, id, context.Owner, context.SessionId,
                "finished", "", state: null, notify: false).Changed);
            var page = await AgentOutbox.ReadHistory(context, id, 0, 16, default);
            Assert.HasCount(2, page.Items);
            Assert.IsNull(page.Items[0]);
            Assert.IsNull(page.Items[1]);
            Assert.IsTrue(page.Finished);
            for (var index = 0; index < page.Items.Count; index++)
            {
                Assert.IsTrue(reader.Read(out var value));
                Assert.IsNotNull(value);
                Assert.IsNull(value.Value);
            }
            Assert.IsTrue(reader.Completed);
            // A valid JSON null is a State, while a missing committed item is corrupt storage.
            var missing = AgentOutbox.ValueKey(id, 0);
            session.Db.WriteInternal((missing, null));
            await Assert.ThrowsExactlyAsync<IOException>(() => AgentOutbox.ReadHistory(context, id, 0, 16, default));
        }
        finally
        {
            session.Dispose();
            Directory.Delete(root, true);
        }
    }

    [TestMethod]
    public async Task WatchClosesWhenTaskCompletesDuringSourceAuthorization()
    {
        var (session, _, context, root) = Open();
        using var authorizationEntered = new ManualResetEventSlim();
        using var releaseAuthorization = new ManualResetEventSlim();
        try
        {
            var source = "watchRace" + WorkspaceIds.New().Replace("-", "")[..10];
            AgentOutbox.RegisterSource(new OutboxSourceDefinition(source, ValueTask: true,
                Authorize: (_, _) =>
                {
                    authorizationEntered.Set();
                    return releaseAuthorization.Wait(TimeSpan.FromSeconds(10));
                }, StateSchema: new JsonObject { ["type"] = "string" }));
            var id = WorkspaceIds.New();
            using var handle = AgentOutbox.Begin(session.Db, id, source, context.Owner, context.SessionId,
                "racing watch", null, null, default);
            var topic = new FlowTopic();
            var subscribing = Task.Run(() => AgentOutbox.SubscribeValues(context, id, topic));
            try
            {
                Assert.IsTrue(authorizationEntered.Wait(TimeSpan.FromSeconds(5)));
                var completion = await Task.Run(() => AgentOutbox.Complete(session.Db, id, context.Owner, context.SessionId,
                    "finished", "", state: JsonValue.Create("terminal"), notify: false)).WaitAsync(TimeSpan.FromSeconds(5));
                Assert.IsTrue(completion.Changed);
            }
            finally { releaseAuthorization.Set(); }
            using var subscription = await subscribing.WaitAsync(TimeSpan.FromSeconds(5));
            using var reader = topic.Open("shared", () => { }, _ => { });
            Assert.IsFalse(reader.Read(out _));
            Assert.IsTrue(reader.Completed);
            Assert.AreEqual("terminal", (await AgentOutbox.ReadHistory(context, id)).Items.Single()!.GetValue<string>());
        }
        finally
        {
            session.Dispose();
            Directory.Delete(root, true);
        }
    }

    [TestMethod]
    public async Task RevokedRegisteredSourceHidesAndDeniesAllTaskPaths()
    {
        var (session, run, context, root) = Open();
        try
        {
            var allowed = true;
            var source = "revoke" + WorkspaceIds.New().Replace("-", "")[..10];
            AgentOutbox.RegisterSource(new OutboxSourceDefinition(source, ValueTask: true,
                Authorize: (_, _) => allowed, StateSchema: new JsonObject { ["type"] = "string" }, Kind: source));
            var id = WorkspaceIds.New();
            using var handle = AgentOutbox.Begin(session.Db, id, source, context.Owner, context.SessionId,
                "revocable", null, null, default);
            using var flows = new FlowSession(_ => throw new InvalidOperationException("Unexpected test Flow."));
            var watch = await OutboxSkill.Invoke(run, session, OutboxSkill.TaskWatchName,
                new() { ["id"] = id }, controlMode: false, default);
            var topic = new FlowTopic();
            using var subscription = AgentOutbox.SubscribeValues(context, id, topic);
            using var reader = topic.Open("shared", () => { }, _ => AgentOutbox.RequireWatchAuthorized(context, id));
            Assert.IsNotNull(AgentOutbox.PublishState(session.Db, id, context.Owner, context.SessionId,
                JsonValue.Create("visible")));
            Assert.HasCount(1, AgentOutbox.ListTasks(context));
            allowed = false;
            Assert.IsEmpty(AgentOutbox.ListTasks(context));
            Assert.ThrowsExactly<UnauthorizedAccessException>(() => AgentOutbox.GetTask(context, id));
            Assert.IsFalse(AgentOutbox.CancelTask(context, id).Requested);
            Assert.ThrowsExactly<UnauthorizedAccessException>(() => reader.Read(out _));
            Assert.ThrowsExactly<UnauthorizedAccessException>(() => AgentOutbox.SubscribeValues(context, id, new FlowTopic()));
            var flowReply = await flows.Register(new JsonArray(new JsonObject
            {
                ["id"] = 1, ["reader"] = 1, ["mode"] = "shared", ["source"] = watch
            }));
            StringAssert.Contains(flowReply.Single()!.GetString("error"), "unavailable");
            await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(() =>
                AgentOutbox.ReadHistory(context, id, 0, 16, default));
            await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(() =>
                AgentOutbox.CallController(context, id, "probe", new(), false, default));
            allowed = true;
            Assert.HasCount(1, AgentOutbox.ListTasks(context));
            Assert.IsTrue(AgentOutbox.CancelTask(context, id).Requested);
        }
        finally
        {
            session.Dispose();
            Directory.Delete(root, true);
        }
    }

    [TestMethod]
    public async Task UnregisteredCustomSourceIsNotExposedOrControllable()
    {
        var (session, run, context, root) = Open();
        try
        {
            var id = WorkspaceIds.New();
            var raw = new JsonObject
            {
                ["version"] = 1, ["task"] = id, ["run"] = id, ["id"] = id,
                ["source"] = "unregistered" + WorkspaceIds.New().Replace("-", "")[..8],
                ["owner"] = context.Owner, ["session"] = context.SessionId, ["name"] = "hidden",
                ["status"] = "finished", ["result"] = "hidden-result", ["mirror"] = false
            };
            session.Db.WriteInternal((AgentOutbox.HistoryPrefix + id, raw.ToJsonString()));
            Assert.IsEmpty(AgentOutbox.ListTasks(context));
            Assert.ThrowsExactly<UnauthorizedAccessException>(() => AgentOutbox.GetTask(context, id));
            Assert.IsFalse(AgentOutbox.CancelTask(context, id).Requested);
            await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(() =>
                AgentOutbox.ReadHistory(context, id, 0, 16, default));
            await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(() =>
                AgentOutbox.CallController(context, id, "proceed", new(), controlMode: false, default));
        }
        finally
        {
            session.Dispose();
            Directory.Delete(root, true);
        }
    }

    [TestMethod]
    public async Task ControllerMembersValidateInputsOwnershipControlModeAndNeverHoldTheOutboxLock()
    {
        var (session, run, context, root) = Open();
        try
        {
            var source = "ctrl" + WorkspaceIds.New().Replace("-", "")[..10];
            var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var calls = 0;
            var input = new JsonObject
            {
                ["type"] = "object",
                ["properties"] = new JsonObject { ["value"] = new JsonObject { ["type"] = "string" } },
                ["required"] = new JsonArray("value"),
                ["additionalProperties"] = false
            };
            var returns = new JsonObject
            {
                ["type"] = "object",
                ["properties"] = new JsonObject { ["value"] = new JsonObject { ["type"] = "string" } },
                ["required"] = new JsonArray("value"),
                ["additionalProperties"] = false
            };
            AgentOutbox.RegisterSource(new OutboxSourceDefinition(source, Kind: source,
                ControllerMembers:
                [
                    new OutboxControllerMember("probe", input, returns,
                        async (_, _, args, token) =>
                        {
                            Interlocked.Increment(ref calls);
                            entered.TrySetResult();
                            await release.Task.WaitAsync(token);
                            return new JsonObject { ["value"] = args.GetString("value") };
                        })
                ]));
            var id = WorkspaceIds.New();
            using var handle = AgentOutbox.Begin(session.Db, id, source, context.Owner, context.SessionId,
                "controller", null, null, default);
            await Assert.ThrowsExactlyAsync<ToolFailure>(() =>
                AgentOutbox.CallController(context, id, "probe", new(), controlMode: false, default));
            await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(() =>
                AgentOutbox.CallController(context, id, "probe", new() { ["value"] = "x" }, controlMode: true, default));
            await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(() =>
                AgentOutbox.CallController(context, id, "missing", new() { ["value"] = "x" }, controlMode: false, default));
            var foreignContext = context with { Owner = HarnessExecution.Agent(WorkspaceIds.New(), "PresetAgent").Subject };
            await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(() =>
                AgentOutbox.CallController(foreignContext, id, "probe", new() { ["value"] = "x" }, false, default));
            var pending = AgentOutbox.CallController(context, id, "probe", new() { ["value"] = "ok" }, false, default);
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            // While the external handler is awaiting, the Outbox gate must be free.
            var listed = Task.Run(() => AgentOutbox.ListTasks(context)).WaitAsync(TimeSpan.FromSeconds(5));
            Assert.HasCount(1, await listed);
            release.TrySetResult();
            var result = await pending.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.AreEqual("ok", result!.GetString("value"));
            Assert.AreEqual(1, calls);
            var wrong = await Assert.ThrowsExactlyAsync<ToolFailure>(() =>
                AgentOutbox.CallController(context, id, "probe", new() { ["value"] = 5 }, false, default));
            Assert.AreEqual("invalid_arguments", wrong.Code);
        }
        finally
        {
            session.Dispose();
            Directory.Delete(root, true);
        }
    }

    [TestMethod]
    public void OutboxPublicCatalogHasOnlyListAndGetAndHidesTaskTransport()
    {
        var (session, run, context, root) = Open();
        try
        {
            var skill = run.Outbox();
            var turn = new AgentSkill.Turn([skill]);
            var catalog = turn.CodeSkills();
            var publicActions = catalog.GetObject("Outbox").GetArray("methods").OfType<JsonObject>().ToArray();
            var methods = publicActions.Select(item => item.GetString("name")).OrderBy(name => name, StringComparer.Ordinal).ToArray();
            CollectionAssert.AreEqual(new[] { "getTask", "listTasks" }, methods);
            var native = NativeSkillDirectory.Entries.Single(entry => entry.Id == "Outbox");
            Assert.AreEqual("private", native.Contract.Visibility);
            Assert.AreEqual(native.Contract.SkillUrl, skill.PublicUrl);
            Assert.IsEmpty(native.DescribeHooks());
            CollectionAssert.AreEquivalent(methods, native.Actions);
            var inspected = turn.InspectSkill(native.Contract.SkillUrl).GetObject("actions");
            foreach (var definition in native.Describe())
            {
                var exported = definition.GetObject("function");
                var name = exported.GetString("name");
                var bound = publicActions.Single(method => method.GetString("name") == name);
                Assert.IsTrue(JsonNode.DeepEquals(exported["parameters"], inspected.GetObject(name)["argTypes"]));
                Assert.IsTrue(JsonNode.DeepEquals(exported["returns"], bound["returns"]));
            }
            var list = publicActions.Single(method => method.GetString("name") == "listTasks").GetObject("returns");
            Assert.AreEqual("array", list.GetString("type"));
            Assert.AreEqual("action-task", list.GetObject("items").GetString("format"));
            Assert.IsFalse(list.GetObject("items").ContainsKey("valueTask"));
            var control = CodeMode.ControlSkills(catalog);
            var controlMethods = control.GetObject("Outbox").GetArray("methods").OfType<JsonObject>()
                .Select(item => item.GetString("name")).OrderBy(name => name, StringComparer.Ordinal).ToArray();
            CollectionAssert.AreEqual(new[] { "getTask", "listTasks" }, controlMethods);
            Assert.IsFalse(methods.Any(OutboxSkill.IsTransport));
            Assert.IsTrue(OutboxSkill.IsTransport("taskCall"));
            Assert.IsFalse(OutboxSkill.IsControlTransport("taskCall"));
            Assert.IsTrue(OutboxSkill.IsControlTransport("taskCancel"));
        }
        finally
        {
            session.Dispose();
            Directory.Delete(root, true);
        }
    }
}
