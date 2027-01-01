using System.Text.Json.Nodes;
using MiniRP.Desktop;
using static MiniRP.Core.Tests.ExtensionTestFixtures;

namespace MiniRP.Core.Tests;

[TestClass]
public sealed partial class RoomQuestionControllerTests
{
    private static Provider FixtureProvider() =>
        new("fixture", "Fixture", "openai", ProviderEndpoint.Parse("http://fixture.invalid")!, "", "fixture");

    private static ModelClient FixtureModel() => new(new HostPort(_ => { }), FixtureProvider);

    private static Workspace EnsembleRoom(out string root)
    {
        root = NewRoot();
        var preset = WriteEnsemblePreset(root);
        var world = new Workspace(root, seedDefaultPreset: false);
        world.Select(preset, null);
        var config = (JsonObject)world.Config.DeepClone();
        config["copilot"] = new JsonObject { ["enabled"] = true };
        world.CommitConfig(config);
        _ = new EnsembleConversation(world);
        world.Pacing.Activate();
        return world;
    }

    private static AgentSession OpenSession(Workspace world, string role, string file = "test")
    {
        var session = TestAgentSession.Open(role, Path.Combine(world.ChatRoot, file + "-" + role + ".sqlite"), FixtureModel(), _ => { });
        session.Pacing = world.Pacing;
        session.PacingRole = role;
        AgentOutbox.EnsureSessionIdentity(session.Db, session.Name);
        return session;
    }

    private static AskQuestionInput Input(string question = "Which route?", string pause = "visible") =>
        new(question, pause, [new("north", "North"), new("south", "South")]);

    [TestMethod]
    [DataRow("saved")]
    [DataRow("journal")]
    [DataRow("both")]
    public void SplitCopilotToolTraceKeepsItsOriginalVisitAcrossPagesAndReopens(string recovery)
    {
        var world = EnsembleRoom(out var root);
        var state = new JsonObject { ["trace"] = new JsonArray() };
        world.RoomInfo["_copilot"] = state;
        CopilotHistory History(Workspace workspace, JsonObject data) =>
            new(workspace, null, data, (block, _, _) => (JsonObject)block.DeepClone());
        var history = History(world, state);
        history.RecordView("", "copilot_scene");
        var visit = state.GetArray("visits").Single().GetString("id");
        var trace = state.GetArray("trace");
        var id = WorkspaceIds.New();
        const string tool = OutboxSkill.TaskCallName;
        var arguments = """{"method":"waitForAnswer"}""";
        var result = """{"completed":true}""";
        var journal = recovery == "saved" ? null : world.TraceJournal;
        var start = new JsonObject { ["block"] = id, ["kind"] = "tool_start", ["name"] = tool, ["arguments"] = arguments };
        var end = new JsonObject { ["block"] = id, ["kind"] = "tool_end", ["name"] = tool, ["text"] = result,
            [ToolTrace.ResultPlain] = false, [ToolPresentation.ReferenceKey(ToolPresentation.Result)] = new JsonObject { ["fixture"] = true } };
        Assert.IsTrue(TranscriptTrace.Record(start, new(), trace, journal, block =>
        {
            block["_visit"] = visit;
            block["sent_at_ms"] = 1000L;
        }));
        for (var index = 0; index < 60; index++) history.RecordStatus($"Status {index}", "detailed");
        history.RecordView("", "copilot_location");
        var laterVisit = state.GetArray("visits").Last().GetString("id");
        // An old turn forgot the existing block and wrote a second row and/or a
        // journal entry with fresh placement metadata when the detached wait finished.
        if (recovery == "journal") world.Save();
        Assert.IsTrue(TranscriptTrace.Record(end, new(), trace, journal, block =>
        {
            block["_visit"] = laterVisit;
            block["sent_at_ms"] = 2000L;
        }));
        if (recovery != "journal")
        {
            var journalPath = Path.Combine(world.ChatRoot, RunTraceJournal.FileName);
            var pendingJournal = recovery == "both" ? File.ReadAllText(journalPath) : null;
            world.Save();
            if (pendingJournal is not null) File.WriteAllText(journalPath, pendingJournal);
        }

        var reopened = new Workspace(root, seedDefaultPreset: false);
        for (var attempt = 0; attempt < 2; attempt++)
        {
            reopened.Select(world.PresetId, world.ChatId);
            var paged = History(reopened, reopened.RoomInfo["_copilot"]!.AsObject());
            var page = paged.ReadPage(new() { ["trace"] = true }, "", false);
            Assert.HasCount(60, page.GetArray("items"));
            Assert.IsFalse(page.GetArray("items").Any(row => row.GetString("id") == id));
            var older = paged.ReadPage(new() { ["trace"] = true, ["before"] = page.GetInt32("before") }, "", false);
            CollectionAssert.AreEqual(new[] { visit, id, trace[1].GetString("id") },
                older.GetArray("items").Select(row => row.GetString("id")).ToArray());
            Assert.IsNull(older["before"]);
            var block = older.GetArray("items")[1].GetObject("block");
            Assert.AreEqual(1000L, block["sent_at_ms"]!.GetValue<long>());
            Assert.AreEqual(arguments, block.GetString("arguments"));
            Assert.AreEqual(result, block.GetString("result"));
            Assert.IsTrue(block.GetObject(ToolPresentation.ReferenceKey(ToolPresentation.Result)).GetBoolean("fixture"));
            Assert.IsFalse(block.GetBoolean("running"));
            reopened.Save();
        }
    }

    [TestMethod]
    public async Task PauseRulesQuestionerExemptionFirstAnswerProceedAndCancel()
    {
        var world = EnsembleRoom(out _);
        using var env = OpenSession(world, "env", "env");
        using var other = OpenSession(world, "chat", "other");
        QuestionRuntime.EnsureRegistered();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var controller = QuestionRuntime.Ask(world, env, Input(), "env", world.ChatId, "Narrator");
        var record = world.Pacing.CurrentQuestion!;
        Assert.AreEqual(QuestionPause.Visible, record.PauseType);
        Assert.AreEqual("env", record.Source);
        var body = world.Pacing.PlayerQuestionBody("env")!;
        Assert.AreEqual("Which route?", body.GetString("question"));
        Assert.AreEqual("north", body.GetArray("options")[0].GetString("id"));
        Assert.AreEqual("North", body.GetArray("options")[0].GetString("text"));
        var outbox = AgentOutbox.Find(env.Db, controller.TaskId)!;
        Assert.AreEqual("question", outbox.Source);
        Assert.AreEqual("running", outbox.Status);

        var blocked = world.Pacing.WaitForRoom(timeout.Token);
        var copilotBlocked = world.Pacing.WaitForRoom(timeout.Token, copilotResponse: true, actorRole: "copilot", actorSession: "other");
        var environment = world.Pacing.WaitForRoom(timeout.Token, environment: true);
        Assert.IsFalse(blocked.IsCompleted);
        Assert.IsFalse(copilotBlocked.IsCompleted);
        Assert.IsTrue(environment.IsCompletedSuccessfully);
        await environment;

        world.Pacing.SetPlayerPaused(true);
        Assert.ThrowsExactly<InterfaceError>(() =>
            world.Pacing.AnswerQuestionRecord(record.Id, "north", null, null, null, () => world.Pacing.RequirePlayerInput()));
        world.Pacing.SetPlayerPaused(false);

        var wait = controller.WaitForAnswer(new(), timeout.Token);
        Assert.IsFalse(wait.IsCompleted);
        Assert.ThrowsExactly<ArgumentException>(() => world.Pacing.AnswerQuestionRecord(record.Id, "missing", null, null, null));
        Assert.ThrowsExactly<ArgumentException>(() => world.Pacing.AnswerQuestionRecord(record.Id, null, null, "  ", new JsonArray()));
        var first = world.Pacing.AnswerQuestionRecord(record.Id, "north", null, null, null);
        Assert.AreEqual("answered", first.Record.Status);
        Assert.AreEqual("north", first.Record.Answer!.GetString("option_id"));
        var decision = await wait;
        var provided = decision as ProvidedDecision ?? throw new AssertFailedException("Expected ProvidedDecision.");
        Assert.AreEqual("north", provided.OptionId);
        Assert.AreEqual("North", provided.Text);
        Assert.IsEmpty(provided.Attachments);
        Assert.ThrowsExactly<InvalidOperationException>(() => world.Pacing.AnswerQuestionRecord(record.Id, "south", null, null, null));
        Assert.AreEqual("running", AgentOutbox.Find(env.Db, controller.TaskId)!.Status);
        Assert.IsFalse(world.Pacing.WaitForRoom(timeout.Token).IsCompleted, "Other agents stay blocked until proceed.");

        await controller.Proceed(new(), timeout.Token);
        Assert.AreEqual("proceeded", world.Pacing.CurrentQuestion!.Status);
        await blocked;
        Assert.IsTrue(world.Pacing.WaitForRoom(timeout.Token).IsCompletedSuccessfully);
        var finished = AgentOutbox.Find(env.Db, controller.TaskId)!;
        Assert.AreEqual("finished", finished.Status);
        StringAssert.Contains(finished.Result, "\"kind\":\"provided\"");
        var replay = await controller.WaitForAnswer(new(), timeout.Token);
        Assert.AreEqual(provided, replay);
        Assert.ThrowsExactly<InvalidOperationException>(() => world.Pacing.ProceedQuestion("not-a-task"));

        // Custom answers keep their attachments and the first valid answer remains final.
        var second = QuestionRuntime.Ask(world, env, Input("How?", "visible"), "env", world.ChatId, "Narrator");
        var file = WorkspaceIds.New();
        var files = new JsonArray(new JsonObject { ["id"] = file, ["name"] = "route.txt", ["mime"] = "text/plain" });
        var waiting = second.WaitForAnswer(new(), timeout.Token);
        world.Pacing.AnswerQuestionRecord(second.QuestionId, null, null, "  Take the high road  ", files);
        var custom = await waiting as CustomDecision ?? throw new AssertFailedException("Expected CustomDecision.");
        Assert.AreEqual("Take the high road", custom.Text);
        Assert.HasCount(1, custom.Attachments);
        Assert.AreEqual(MessageAttachments.AssetPrefix + file, custom.Attachments[0].Value);
        var secondWait = world.Pacing.WaitForRoom(timeout.Token);
        Assert.IsFalse(secondWait.IsCompleted);
        await second.Cancel(timeout.Token);
        Assert.AreEqual("cancelled", world.Pacing.CurrentQuestion!.Status);
        await secondWait;
        Assert.AreEqual("cancelled", AgentOutbox.Find(env.Db, second.TaskId)!.Status);
        Assert.IsEmpty(world.Pacing.Controllers());
    }

    [TestMethod]
    public async Task CopilotQuestionerIsExemptOnlyFromItsOwnQuestionPause()
    {
        var world = EnsembleRoom(out _);
        using var copilot = OpenSession(world, "copilot", "questioner");
        QuestionRuntime.EnsureRegistered();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var controller = QuestionRuntime.Ask(world, copilot, Input(), "copilot", world.ChatId, "");
        var sessionId = copilot.PacingSessionId;
        var own = world.Pacing.WaitForRoom(timeout.Token, copilotResponse: true, actorRole: "copilot", actorSession: sessionId);
        Assert.IsTrue(own.IsCompletedSuccessfully);
        await own;
        var peer = world.Pacing.WaitForRoom(timeout.Token);
        var otherCopilot = world.Pacing.WaitForRoom(timeout.Token, copilotResponse: true,
            actorRole: "copilot", actorSession: WorkspaceIds.New());
        Assert.IsFalse(peer.IsCompleted);
        Assert.IsFalse(otherCopilot.IsCompleted);
        world.Pacing.SetPlayerPaused(true);
        var paused = world.Pacing.WaitForRoom(timeout.Token, copilotResponse: true, actorRole: "copilot", actorSession: sessionId);
        Assert.IsFalse(paused.IsCompleted, "A manual pause still applies to the questioner.");
        world.Pacing.SetPlayerPaused(false);
        await paused;
        Assert.IsFalse(peer.IsCompleted);
        await controller.Cancel(timeout.Token);
        await Task.WhenAll(peer, otherCopilot);
    }

    [TestMethod]
    public async Task InvisibleQuestionShowsPlayerTheOptionsWithoutNotifyingOtherAgents()
    {
        var world = EnsembleRoom(out _);
        using var env = OpenSession(world, "env", "invisible");
        QuestionRuntime.EnsureRegistered();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var reports = new System.Collections.Concurrent.ConcurrentQueue<bool>();
        world.Pacing.ObservePause(paused => reports.Enqueue(paused));
        try
        {
            var controller = QuestionRuntime.Ask(world, env, Input("Secret?", "invisible"), "env", world.ChatId, "Narrator");
            Assert.AreEqual("Secret?", world.Pacing.EnvironmentQuestion!.GetString("question"));
            Assert.IsNull(world.Pacing.PlayerQuestionBody("copilot"));
            Assert.IsTrue(world.Pacing.IsPaused);
            var blocked = world.Pacing.WaitForRoom(timeout.Token);
            Assert.IsFalse(blocked.IsCompleted);
            await Task.Delay(50, timeout.Token);
            Assert.IsFalse(reports.Contains(true));
            world.Pacing.AnswerQuestionRecord(controller.QuestionId, "north", null, null, null);
            Assert.IsFalse(blocked.IsCompleted);
            await controller.Proceed(new(), timeout.Token);
            await blocked;
            Assert.IsFalse(world.Pacing.IsPaused);
            Assert.IsFalse(reports.Contains(true));
        }
        finally { world.Pacing.StopObserving(); }
    }

    [TestMethod]
    public async Task OutboxControllerMembersValidateOwnershipAndCancelWithoutOrphans()
    {
        var world = EnsembleRoom(out _);
        using var env = OpenSession(world, "env", "outbox");
        QuestionRuntime.EnsureRegistered();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var controller = QuestionRuntime.Ask(world, env, Input(), "env", world.ChatId, "Narrator");
        var session = env.Db.Get(AgentRun.Prefix + "session")!;
        var owner = HarnessExecution.Agent(session, env.Name).Subject;
        var context = new OutboxCallContext(env, null, env.Db, owner, session);
        var wire = QuestionRuntime.Wire((QuestionControllerHandle)world.Pacing.FindController(controller.TaskId)!).ToWire();
        Assert.AreEqual("actionTask", wire.GetString("type"));
        Assert.AreEqual(1, wire.GetInt32("version"));
        Assert.AreEqual(controller.TaskId, wire.GetString("id"));
        Assert.AreEqual("question", wire.GetString("kind"));
        Assert.AreEqual("running", wire.GetString("status"));
        Assert.IsFalse(wire.GetBoolean("valueTask"));
        Assert.IsTrue(wire.GetObject("controller").ContainsKey("cancel"));
        Assert.IsTrue(wire.GetObject("controller").ContainsKey("waitForAnswer"));
        Assert.IsTrue(wire.GetObject("controller").ContainsKey("proceed"));
        var declared = EnsembleChatsSkill.MethodAskQuestion.Definition().GetObject("function");
        ToolArguments.ValidateResult(wire, declared.GetObject("returns"));
        var parameters = declared.GetObject("parameters");
        CollectionAssert.AreEquivalent(new[] { "question", "pauseType", "options" },
            parameters.GetArray("required").Select(field => JsonValues.GetText(field)).ToArray());
        var optionSchema = parameters.GetObject("properties").GetObject("options").GetObject("items");
        CollectionAssert.AreEquivalent(new[] { "id", "text" }, optionSchema.GetObject("properties").Select(field => field.Key).ToArray());
        CollectionAssert.AreEquivalent(new[] { "id", "text" },
            optionSchema.GetArray("required").Select(field => JsonValues.GetText(field)).ToArray());
        var waiting = AgentOutbox.CallController(context, controller.TaskId, "waitForAnswer", new(), false, timeout.Token);
        Assert.IsFalse(waiting.IsCompleted);
        var otherOwner = HarnessExecution.Agent(WorkspaceIds.New(), env.Name).Subject;
        await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(() =>
            AgentOutbox.CallController(new(env, null, env.Db, otherOwner, session), controller.TaskId, "waitForAnswer", new(), false, timeout.Token));
        await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(() =>
            AgentOutbox.CallController(context, controller.TaskId, "waitForAnswer", new(), true, timeout.Token));
        world.Pacing.AnswerQuestionRecord(controller.QuestionId, null, null, "Custom", null);
        var value = await waiting;
        Assert.AreEqual("custom", value!.GetString("kind"));
        Assert.AreEqual("Custom", value.GetString("text"));
        Assert.AreEqual(0, value.GetArray("attachments").Count);
        var proceed = await AgentOutbox.CallController(context, controller.TaskId, "proceed", new(), false, timeout.Token);
        Assert.IsNull(proceed);
        Assert.AreEqual("finished", AgentOutbox.Find(env.Db, controller.TaskId)!.Status);

        var second = QuestionRuntime.Ask(world, env, Input("Second?"), "env", world.ChatId, "Narrator");
        var secondWait = AgentOutbox.CallController(context, second.TaskId, "waitForAnswer", new(), false, timeout.Token);
        Assert.IsFalse(secondWait.IsCompleted);
        var cancelled = AgentOutbox.CancelTask(context, second.TaskId);
        Assert.IsTrue(cancelled.Requested);
        await Assert.ThrowsAsync<OperationCanceledException>(() => secondWait);
        Assert.AreEqual("cancelled", world.Pacing.CurrentQuestion!.Status);
        Assert.AreEqual("cancelled", AgentOutbox.Find(env.Db, second.TaskId)!.Status);
        Assert.IsFalse(world.Pacing.HasUnfinishedQuestion);
    }

    [TestMethod]
    public async Task CancelledWaitCanReattachAndClosingInterruptsWaitWithoutReleasingQuestion()
    {
        var world = EnsembleRoom(out _);
        using var env = OpenSession(world, "env");
        var controller = QuestionRuntime.Ask(world, env, Input(), "env", world.ChatId, "Narrator");
        using var script = new CancellationTokenSource();
        var abandoned = controller.WaitForAnswer(new(), script.Token);
        await script.CancelAsync();
        await Assert.ThrowsAsync<OperationCanceledException>(() => abandoned);
        Assert.IsTrue(AgentOutbox.IsActive(env.Db.Path, controller.TaskId));
        Assert.AreEqual("asking", world.Pacing.CurrentQuestion!.Status);

        var reattached = controller.WaitForAnswer(new(), CancellationToken.None);
        QuestionRuntime.SuspendQuestions(world);
        await Assert.ThrowsAsync<OperationCanceledException>(() => reattached);
        Assert.IsFalse(AgentOutbox.IsActive(env.Db.Path, controller.TaskId));
        Assert.AreEqual("interrupted", AgentOutbox.Find(env.Db, controller.TaskId)!.Status);
        Assert.IsTrue(world.Pacing.HasUnfinishedQuestion);
        Assert.IsEmpty(world.Pacing.Controllers());
    }

    [TestMethod]
    public async Task ConcurrentAnswersAndTerminalCallsKeepOneDecisionAndOneOutcome()
    {
        var world = EnsembleRoom(out _);
        using var env = OpenSession(world, "env");
        var controller = QuestionRuntime.Ask(world, env, Input(), "env", world.ChatId, "Narrator");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var begin = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        async Task<bool> Answer(string option)
        {
            await begin.Task.WaitAsync(timeout.Token);
            try
            {
                world.Pacing.AnswerQuestionRecord(controller.QuestionId, option, null, null, null);
                return true;
            }
            catch (InvalidOperationException) { return false; }
        }
        var north = Answer("north");
        var south = Answer("south");
        begin.SetResult();
        var winners = await Task.WhenAll(north, south);
        Assert.AreNotEqual(winners[0], winners[1]);
        var decision = (ProvidedDecision)await controller.WaitForAnswer(new(), timeout.Token);
        Assert.AreEqual(winners[0] ? "north" : "south", decision.OptionId);

        var context = AgentOutbox.Context(env);
        var progress = Task.Run(async () =>
        {
            try { await AgentOutbox.CallController(context, controller.TaskId, "proceed", new(), false, timeout.Token); }
            catch (InvalidOperationException) when (world.Pacing.CurrentQuestion?.Status == "cancelled") { }
        }, timeout.Token);
        var cancel = Task.Run(() => AgentOutbox.CancelTask(context, controller.TaskId), timeout.Token);
        await Task.WhenAll(progress, cancel);
        var terminal = world.Pacing.CurrentQuestion!.Status;
        Assert.AreEqual(terminal == "proceeded" ? "finished" : "cancelled", AgentOutbox.Find(env.Db, controller.TaskId)!.Status);
        Assert.IsFalse(world.Pacing.HasUnfinishedQuestion);
    }
}
