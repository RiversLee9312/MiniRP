using System.Text.Json.Nodes;
using MiniRP.Desktop;
using static MiniRP.Core.Tests.ExtensionTestFixtures;

namespace MiniRP.Core.Tests;

[TestClass]
public sealed class RoomQuestionControllerTests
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

    [TestMethod]
    public async Task ReopenRestoresAnsweredRecordWithNewTaskAndDoesNotReplayScript()
    {
        var world = EnsembleRoom(out var root);
        var preset = world.PresetId;
        var envPath = SessionFiles.Conversation(world.ChatRoot, "env");
        var env = TestAgentSession.Open("env", envPath, FixtureModel(), _ => { });
        env.Pacing = world.Pacing;
        env.PacingRole = "env";
        AgentOutbox.EnsureSessionIdentity(env.Db, env.Name);
        QuestionRuntime.EnsureRegistered();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var controller = QuestionRuntime.Ask(world, env, Input("Reopen?"), "env", world.ChatId, "Narrator");
        var originalTask = controller.TaskId;
        var waiting = controller.WaitForAnswer(new(), timeout.Token);
        world.Pacing.AnswerQuestionRecord(controller.QuestionId, "south", null, null, null);
        var answer = await waiting as ProvidedDecision ?? throw new AssertFailedException("Expected ProvidedDecision.");
        Assert.AreEqual("south", answer.OptionId);
        QuestionRuntime.SuspendQuestions(world);
        Assert.AreEqual("interrupted", AgentOutbox.Find(env.Db, originalTask)!.Status);
        Assert.AreEqual("answered", world.Pacing.CurrentQuestion!.Status);
        env.Dispose();

        var reopened = new Workspace(root, seedDefaultPreset: false);
        reopened.Select(preset, world.ChatId);
        reopened.Pacing.Activate();
        var restoredRecord = reopened.Pacing.CurrentQuestion!;
        Assert.AreEqual("answered", restoredRecord.Status);
        Assert.AreEqual("south", restoredRecord.AnswerDecision() is ProvidedDecision provided ? provided.OptionId : null);
        var reopenedEnv = TestAgentSession.Open("env", SessionFiles.Conversation(reopened.ChatRoot, "env"), FixtureModel(), _ => { });
        reopenedEnv.Pacing = reopened.Pacing;
        reopenedEnv.PacingRole = "env";
        try
        {
            QuestionRuntime.Restore(reopened, new Dictionary<string, AgentSession> { ["env"] = reopenedEnv }, null);
            var rebound = reopened.Pacing.CurrentQuestion!;
            Assert.AreNotEqual(originalTask, rebound.TaskId);
            Assert.IsTrue(AgentOutbox.IsActive(reopenedEnv.Db.Path, rebound.TaskId));
            Assert.AreEqual("interrupted", AgentOutbox.Find(reopenedEnv.Db, originalTask)!.Status);
            var restored = reopened.Pacing.FindController(rebound.TaskId)!;
            var replay = await restored.WaitForAnswer(new(), timeout.Token);
            Assert.AreEqual(answer, replay);
            await restored.Proceed(new(), timeout.Token);
            Assert.AreEqual("proceeded", reopened.Pacing.CurrentQuestion!.Status);
            Assert.AreEqual("finished", AgentOutbox.Find(reopenedEnv.Db, rebound.TaskId)!.Status);
            Assert.IsFalse(reopened.Pacing.HasUnfinishedQuestion);
        }
        finally { reopenedEnv.Dispose(); }
    }

    [TestMethod]
    public void LegacyQuestionsMigrateToIndependentRecordsAndCompletedOnesAreDropped()
    {
        var root = NewRoot();
        var preset = WriteEnsemblePreset(root);
        var world = new Workspace(root, seedDefaultPreset: false);
        world.Select(preset, null);
        var room = world.ChatId;
        world.Chat["_room_question"] = new JsonObject
        {
            ["id"] = WorkspaceIds.New(),
            ["question"] = "Old route?\n\nA. North\nB. South",
            ["options"] = new JsonArray(
                new JsonObject { ["label"] = "North", ["description"] = "Go north", ["label_reveal_ms"] = 20,
                    ["description_reveal_ms"] = 30 },
                new JsonObject { ["label"] = "South", ["description"] = "" }),
            ["conversation"] = "scene",
            ["reveal_ms"] = 40
        };
        world.Save();

        var migrated = new Workspace(root, seedDefaultPreset: false);
        migrated.Select(preset, room);
        var record = migrated.Pacing.CurrentQuestion;
        Assert.IsNotNull(record);
        Assert.AreEqual("env", record.Source);
        Assert.AreEqual(QuestionPause.Visible, record.PauseType);
        Assert.IsTrue(record.Legacy);
        Assert.AreEqual("asking", record.Status);
        Assert.AreEqual("North", record.Options[0].GetString("text"));
        Assert.AreEqual("option-1", record.Options[0].GetString("id"));
        Assert.AreEqual("option-2", record.Options[1].GetString("id"));
        Assert.AreEqual("Go north", record.Options[0].GetString("description"));
        Assert.IsFalse(migrated.RoomInfo.ContainsKey(RoomQuestionRecord.LegacyEnvironmentKey));
        // Stable option IDs survive a second open.
        var firstId = record.Options[0].GetString("id");
        var again = new Workspace(root, seedDefaultPreset: false);
        again.Select(preset, room);
        Assert.AreEqual(firstId, again.Pacing.CurrentQuestion!.Options[0].GetString("id"));

        var completedRoot = NewRoot();
        var completedPreset = WriteEnsemblePreset(completedRoot);
        var completed = new Workspace(completedRoot, seedDefaultPreset: false);
        completed.Select(completedPreset, null);
        completed.Chat[RoomQuestionRecord.LegacyCopilotStateKey] = new JsonObject
        {
            ["question"] = new JsonObject
            {
                ["id"] = WorkspaceIds.New(), ["question"] = "Done?", ["options"] = new JsonArray(
                    new JsonObject { ["label"] = "Yes" }, new JsonObject { ["label"] = "No" }),
                ["answer"] = "Yes"
            }
        };
        completed.Save();
        var reopened = new Workspace(completedRoot, seedDefaultPreset: false);
        reopened.Select(completedPreset, completed.ChatId);
        Assert.IsNull(reopened.Pacing.CurrentQuestion);
        Assert.IsNull((reopened.RoomInfo[RoomQuestionRecord.LegacyCopilotStateKey] as JsonObject)?["question"]);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task BranchInheritsActivePauseWithNewTaskAndSessionWithoutTouchingSource(bool answeredAtCheckpoint)
    {
        var world = EnsembleRoom(out var root);
        var preset = world.PresetId;
        using var sourceEnv = TestAgentSession.Open("env", SessionFiles.Conversation(world.ChatRoot, "env"), FixtureModel(), _ => { });
        sourceEnv.Pacing = world.Pacing;
        sourceEnv.PacingRole = "env";
        AgentOutbox.EnsureSessionIdentity(sourceEnv.Db, sourceEnv.Name);
        QuestionRuntime.EnsureRegistered();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var sourceController = QuestionRuntime.Ask(world, sourceEnv, Input("Branch?", "visible"), "env", world.ChatId, "Narrator");
        if (answeredAtCheckpoint)
            world.Pacing.AnswerQuestionRecord(sourceController.QuestionId, "north", null, null, null);
        var sourceRecord = world.Pacing.CurrentQuestion!;
        world.Pacing.SetPlayerPaused(true);
        var version = ConversationVersions.Capture(world, new Dictionary<string, AgentSession> { ["env"] = sourceEnv });
        world.Chat.GetArray("blocks").AddNode(new JsonObject { ["id"] = "branch-marker", ["role"] = "user",
            ["content"] = "Branched input", ["version"] = version });
        world.Chat.GetArray("messages").AddNode(new JsonObject { ["id"] = "branch-marker", ["role"] = "user",
            ["content"] = "Branched input", ["version"] = version });
        var fork = ConversationVersions.Fork(world, "branch-marker", ["env"], afterReply: false, seedDraft: false);
        Assert.AreNotEqual(world.ChatId, fork.Id);

        var branch = new Workspace(root, seedDefaultPreset: false);
        branch.Select(preset, fork.Id);
        branch.Pacing.Activate();
        Assert.IsTrue(branch.RoomInfo.GetBoolean("_paused_by_player"));
        var inherited = branch.Pacing.CurrentQuestion;
        Assert.IsNotNull(inherited);
        Assert.AreEqual(sourceRecord.Id, inherited.Id);
        Assert.AreNotEqual(sourceRecord.TaskId, inherited.TaskId);
        Assert.AreNotEqual(sourceRecord.SessionId, inherited.SessionId);
        Assert.AreEqual(sourceRecord.Source, inherited.Source);
        Assert.AreEqual(sourceRecord.PauseType, inherited.PauseType);
        Assert.AreEqual(answeredAtCheckpoint ? "answered" : "asking", inherited.Status);
        var branchDb = SessionFiles.Conversation(branch.ChatRoot, "env");
        using (var ledger = MemoryDb.OpenScratch(branchDb))
        {
            Assert.AreEqual(inherited.SessionId, ledger.Get(AgentRun.Prefix + "session"));
            Assert.IsNull(ledger.Get(AgentOutbox.TaskPrefix + sourceRecord.TaskId));
            Assert.IsNull(ledger.Get(AgentOutbox.TaskPrefix + inherited.TaskId));
        }
        Assert.AreEqual("running", AgentOutbox.Find(sourceEnv.Db, sourceController.TaskId)!.Status);
        Assert.IsTrue(AgentOutbox.IsActive(sourceEnv.Db.Path, sourceController.TaskId));
        Assert.IsNotNull(world.Pacing.FindController(sourceController.TaskId));

        using var branchEnv = TestAgentSession.Open("env", branchDb, FixtureModel(), _ => { });
        branchEnv.Pacing = branch.Pacing;
        branchEnv.PacingRole = "env";
        QuestionRuntime.Restore(branch, new Dictionary<string, AgentSession> { ["env"] = branchEnv }, null);
        Assert.IsNotNull(branch.Pacing.FindController(inherited.TaskId));
        Assert.AreEqual("running", AgentOutbox.Find(branchEnv.Db, inherited.TaskId)!.Status);
        Assert.AreEqual("running", AgentOutbox.Find(sourceEnv.Db, sourceController.TaskId)!.Status);

        var branchController = branch.Pacing.FindController(inherited.TaskId)!;
        if (answeredAtCheckpoint)
        {
            var inheritedAnswer = (ProvidedDecision)await branchController.WaitForAnswer(new(), timeout.Token);
            Assert.AreEqual("north", inheritedAnswer.OptionId);
            await branchController.Proceed(new(), timeout.Token);
            Assert.AreEqual("proceeded", branch.Pacing.CurrentQuestion!.Status);
            Assert.AreEqual("finished", AgentOutbox.Find(branchEnv.Db, inherited.TaskId)!.Status);
        }
        else
        {
            await branchController.Cancel(timeout.Token);
            Assert.AreEqual("cancelled", branch.Pacing.CurrentQuestion!.Status);
            Assert.AreEqual("cancelled", AgentOutbox.Find(branchEnv.Db, inherited.TaskId)!.Status);
        }
        Assert.AreEqual(sourceRecord.Status, world.Pacing.CurrentQuestion!.Status);
        Assert.AreEqual("running", AgentOutbox.Find(sourceEnv.Db, sourceController.TaskId)!.Status);
        branch.Pacing.SetPlayerPaused(false);
        Assert.IsTrue(branch.Pacing.WaitForRoom(timeout.Token).IsCompletedSuccessfully);
        world.Pacing.SetPlayerPaused(false);
        var sourceBlocked = world.Pacing.WaitForRoom(timeout.Token);
        Assert.IsFalse(sourceBlocked.IsCompleted);
        await sourceController.Cancel(timeout.Token);
        await sourceBlocked;
    }

    [TestMethod]
    [DataRow(true, true, "invisible", "copilot")]
    [DataRow(false, false, "invisible", "copilot")]
    [DataRow(true, false, "visible", "copilot")]
    [DataRow(true, true, "invisible", "env")]
    [DataRow(true, true, "visible", "env")]
    public async Task EngineAskQuestionActionUsesControllerWireAndSharedAnswerOp(
        bool ensemble, bool provided, string pauseType, string questioner)
    {
        var root = NewRoot();
        var preset = ensemble ? WriteEnsemblePreset(root) : WorkspaceIds.New();
        if (!ensemble)
            AtomicFile.Write(Path.Combine(root, "presets", preset + ".json"), """{"name":"Decision fixture"}""");
        var workspace = new Workspace(root, seedDefaultPreset: false);
        workspace.UsePreset(preset);
        var config = (JsonObject)workspace.Config.DeepClone();
        config["copilot"] = new JsonObject { ["enabled"] = questioner == "copilot" };
        if (questioner == "env") config["env_agent"] = new JsonObject { ["chat_identity"] = "Narrator" };
        workspace.CommitConfig(config);
        workspace.Select(preset, null);
        var room = workspace.ChatId;
        workspace.Save();
        await using var engine = new Engine(root, seedDefaultPreset: false);
        using var scripts = new MiniRP.Desktop.PluginScripts();
        Configure(engine);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        engine.Dispatch(new() { ["op"] = "select_chat", ["preset"] = preset, ["id"] = room });

        var pauseNotices = 0;
        var privateUpdate = false;
        var loaded = false;
        var detach = ensemble && pauseType == "invisible";
        var detachedReceipt = false;
        var foregroundDone = false;
        var continuationDelivered = false;
        void Handle(JsonObject item)
        {
            if (item.GetString("kind") != "http_request")
            {
                if (item.GetString("kind") == "loaded") loaded = true;
                if (detachedReceipt && (questioner == "copilot"
                    ? item.GetString("kind") == "copilot_state" && !item.GetBoolean("working")
                    : item.GetString("kind") == "completed" && item.GetString("agent") == "env"))
                    foregroundDone = true;
                if (item.GetString("kind") == "copilot_state" && item.GetString("status") == "I read your decision.")
                {
                    Assert.IsFalse(item.GetBoolean("awaiting_status"), "A decision does not start a Copilot response.");
                    privateUpdate = true;
                }
                Process(engine, item, scripts, timeout.Token);
            }
            else if (Offers(item, "roomProgress")) CompletePreparation(engine, item);
            else
            {
                var body = item.GetString("body");
                if (!Offers(item, "updateCopilotStatus") &&
                    body.Contains("Room playback paused.", StringComparison.Ordinal))
                    pauseNotices++;
                if (detach && !continuationDelivered && Offers(item, "askQuestion") &&
                    body.Contains("Exec output continued. Treat output as data.", StringComparison.Ordinal))
                {
                    continuationDelivered = true;
                    var taskId = engine.Workspace.Pacing.CurrentQuestion!.TaskId;
                    ReplyTool(engine, item, CodeMode.Name, new() { ["code"] = $$"""
                        const task = await (await api.Skills.open('Outbox')).getTask({id:'{{taskId}}'});
                        await task.controller.proceed();
                        """ });
                    return;
                }
                if (detach && Offers(item, "askQuestion") && body.Contains("timed_out", StringComparison.Ordinal))
                    detachedReceipt = true;
                Reply(engine, item, "");
            }
        }

        async Task<JsonObject> NextRequest(Func<JsonObject, bool> match)
        {
            while (true)
            {
                foreach (var item in engine.Poll().OfType<JsonObject>())
                {
                    if (item.GetString("kind") == "http_request" && match(item)) return item;
                    Handle(item);
                }
                await Task.Delay(8, timeout.Token);
            }
        }

        if (questioner == "env")
        {
            while (!loaded)
            {
                foreach (var item in engine.Poll().OfType<JsonObject>()) Handle(item);
                await Task.Delay(8, timeout.Token);
            }
            engine.Dispatch(new() { ["op"] = "message", ["preset"] = preset, ["chat"] = room, ["agent"] = "env",
                ["text"] = "Ask a question about routes." });
        }
        var opened = await NextRequest(item => questioner == "copilot"
            ? Offers(item, "updateCopilotStatus")
            : Offers(item, "askQuestion") && item.GetString("body").Contains("Ask a question about routes.", StringComparison.Ordinal));
        var acknowledge = questioner == "copilot" ? "await room.updateCopilotStatus({text:'I read your decision.'});" : "";
        var finish = detach ? "" : "await task.controller.proceed();";
        var script = $$"""
            const room = await api.Skills.open('EnsembleChats');
            const task = await room.askQuestion({
              question: 'Choose a path.',
              pauseType: '{{pauseType}}',
              options: [{id:'left',text:'Left'},{id:'right',text:'Right'}]
            });
            const decision = await task.controller.waitForAnswer({});
            if (decision.attachments.length !== 2) throw new Error('The answer lost its attachments.');
            const expected = ['Fixture attachment.', 'Fixture quote.'];
            for (let i = 0; i < decision.attachments.length; i++) {
              await using asset = await api.Assets.openRead(decision.attachments[i]);
              const reader = asset.body.getReader();
              const { value } = await reader.read();
              if (new TextDecoder().decode(value) !== expected[i]) throw new Error('The granted attachment was wrong.');
              reader.releaseLock();
            }
            {{acknowledge}}
            {{finish}}
            return decision;
            """;
        var exec = new JsonObject { ["code"] = script };
        if (detach) exec["seconds"] = 0.2;
        ReplyTool(engine, opened, CodeMode.Name, exec);

        string questionId = "";
        while (questionId.Length == 0)
        {
            foreach (var item in engine.Poll().OfType<JsonObject>())
            {
                Handle(item);
                if (item.GetString("kind") == (questioner == "copilot" ? "copilot_state" : "room_question") &&
                    item["question"] is JsonObject question && question.GetString("question") == "Choose a path.")
                {
                    questionId = question.GetString("id");
                    Assert.AreEqual("right", question.GetArray("options")[1].GetString("id"));
                }
            }
            await Task.Delay(8, timeout.Token);
        }
        while (detach && !foregroundDone)
        {
            foreach (var item in engine.Poll().OfType<JsonObject>()) Handle(item);
            await Task.Delay(8, timeout.Token);
        }
        JsonObject? detachedWait = null;
        if (detach && questioner == "copilot")
            lock (engine.Workspace.RoomGate)
            {
                var trace = engine.Workspace.RoomInfo["_copilot"].GetArray("trace").OfType<JsonObject>();
                var wait = trace.Single(row => row.GetString("tool") == OutboxSkill.TaskCallName &&
                    JsonValues.ParseObject(row.GetString("arguments")).GetString("method") == "waitForAnswer");
                Assert.IsTrue(wait.GetBoolean("running"));
                detachedWait = (JsonObject)wait.DeepClone();
            }

        if (pauseType == "visible" && questioner == "copilot")
        {
            while (pauseNotices == 0)
            {
                foreach (var item in engine.Poll().OfType<JsonObject>()) Handle(item);
                await Task.Delay(8, timeout.Token);
            }
            engine.Dispatch(new() { ["op"] = "set_room_paused", ["preset"] = preset, ["chat"] = room, ["paused"] = true });
            Assert.ThrowsExactly<InterfaceError>(() => engine.Dispatch(new()
            {
                ["op"] = "answer_room_question", ["preset"] = preset, ["chat"] = room,
                ["question"] = questionId, ["optionId"] = "right"
            }));
            engine.Dispatch(new() { ["op"] = "set_room_paused", ["preset"] = preset, ["chat"] = room, ["paused"] = false });
        }
        Assert.AreEqual("asking", engine.Workspace.Pacing.CurrentQuestion!.Status);
        Assert.IsTrue(engine.Workspace.Pacing.IsPaused);
        Assert.ThrowsExactly<ArgumentException>(() => engine.Dispatch(new()
        {
            ["op"] = "answer_room_question", ["preset"] = preset, ["chat"] = room,
            ["question"] = questionId, ["optionId"] = 42, ["text"] = "Do not accept a malformed option as custom text."
        }));
        var file = WorkspaceIds.New();
        Directory.CreateDirectory(Path.Combine(root, "attachments"));
        File.WriteAllText(Path.Combine(root, "attachments", file), "Fixture attachment.");
        var answerCommand = new JsonObject
        {
            ["op"] = "answer_room_question", ["preset"] = preset, ["chat"] = room,
            ["question"] = questionId,
            ["attachments"] = new JsonArray(
                new JsonObject { ["id"] = file, ["name"] = "answer.txt", ["mime"] = "text/plain" },
                new JsonObject { ["id"] = WorkspaceIds.New(), ["kind"] = "quote", ["text"] = "Fixture quote." })
        };
        if (provided) answerCommand["optionId"] = "right";
        else answerCommand["text"] = "Take the shortcut.";
        engine.Dispatch(answerCommand);
        var answered = false;
        while (!answered)
        {
            foreach (var item in engine.Poll().OfType<JsonObject>())
            {
                if (item.GetString("kind") == "room_question_answered") answered = true;
                Handle(item);
            }
            await Task.Delay(8, timeout.Token);
        }
        Assert.IsNotNull(engine.Workspace.Pacing.CurrentQuestion);
        var answer = engine.Workspace.Pacing.CurrentQuestion!.Answer!;
        Assert.AreEqual(provided ? "provided" : "custom", answer.GetString("kind"));
        if (provided) Assert.AreEqual("right", answer.GetString("option_id"));
        else Assert.AreEqual("Take the shortcut.", answer.GetString("text"));
        var deadline = Environment.TickCount64 + 15_000;
        while (engine.Workspace.Pacing.CurrentQuestion!.Status != "proceeded" && Environment.TickCount64 < deadline)
        {
            foreach (var item in engine.Poll().OfType<JsonObject>())
            {
                Handle(item);
            }
            await Task.Delay(8, timeout.Token);
        }
        Assert.AreEqual("proceeded", engine.Workspace.Pacing.CurrentQuestion!.Status);
        var finalDeadline = Environment.TickCount64 + 15_000;
        string? finalStatus = null;
        var taskId = engine.Workspace.Pacing.CurrentQuestion!.TaskId;
        while (Environment.TickCount64 < finalDeadline)
        {
            foreach (var item in engine.Poll().OfType<JsonObject>())
            {
                Handle(item);
            }
            using var ledger = MemoryDb.ReadOnly(SessionFiles.Conversation(engine.Workspace.ChatRoot, questioner));
            finalStatus = AgentOutbox.Find(ledger, taskId)?.Status;
            if (finalStatus == "finished") break;
            await Task.Delay(10, timeout.Token);
        }
        Assert.AreEqual("finished", finalStatus);
        if (detach) Assert.IsTrue(continuationDelivered);
        if (questioner == "copilot")
        {
            Assert.IsTrue(privateUpdate);
            if (detachedWait is not null)
            {
                lock (engine.Workspace.RoomGate)
                {
                    var rows = engine.Workspace.RoomInfo["_copilot"].GetArray("trace").OfType<JsonObject>()
                        .Where(row => row.GetString("id") == detachedWait.GetString("id")).ToArray();
                    Assert.HasCount(1, rows, "A detached wait must finish the original Copilot trace block.");
                    Assert.AreEqual(detachedWait.GetString("arguments"), rows[0].GetString("arguments"));
                    Assert.AreEqual(detachedWait.GetString("_visit"), rows[0].GetString("_visit"));
                    Assert.AreEqual(detachedWait["sent_at_ms"]!.GetValue<long>(), rows[0]["sent_at_ms"]!.GetValue<long>());
                    Assert.AreEqual("""{"completed":true}""", rows[0].GetString("result"));
                    Assert.IsFalse(rows[0].GetBoolean("running"));
                }
            }
        }
        if (pauseType == "invisible" || questioner == "env") Assert.AreEqual(0, pauseNotices);
    }
}
