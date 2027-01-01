using System.Text.Json.Nodes;
using MiniRP.Desktop;
using static MiniRP.Core.Tests.ExtensionTestFixtures;

namespace MiniRP.Core.Tests;

public sealed partial class RoomQuestionControllerTests
{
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
}
