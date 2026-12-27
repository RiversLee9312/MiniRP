using System.Text.Json.Nodes;

namespace MiniRP.Core;

internal static class QuestionRuntime
{
    internal const string Source = "question";
    internal const string RecoveryNoticePrefix = "room-question-recovery-";

    private static readonly object RegisterGate = new();

    internal static void EnsureRegistered()
    {
        lock (RegisterGate)
        {
            if (AgentOutbox.SourceDefinition(Source) is not null) return;
            AgentOutbox.RegisterSource(new OutboxSourceDefinition(
                Source,
                ValueTask: false,
                Authorize: Authorize,
                ControllerMembers:
                [
                    new("waitForAnswer", QuestionWire.EmptyInputSchema(), QuestionWire.DecisionSchema(), WaitForAnswerMember),
                    new("proceed", QuestionWire.EmptyInputSchema(), new JsonObject { ["type"] = "null" }, ProceedMember)
                ],
                Kind: Source));
        }
    }

    internal static JsonObject BuildRaw(Workspace world, AskQuestionInput input, string source, string sessionId,
        string owner, string taskId, string conversation, string speaker)
    {
        var text = input.Question.Trim();
        if (text.Length is 0 or > 600 || input.Options is null || input.Options.Length is < 2 or > 5)
            throw new ArgumentException("Provide a question of up to 600 characters with two to five choices.");
        if (source is not ("env" or "copilot"))
            throw new ArgumentException("Only Copilot and an enabled EnvAgent can ask the player.");
        var pauseType = QuestionPause.Require(input.PauseType);
        var choices = new JsonArray();
        var ids = new HashSet<string>(StringComparer.Ordinal);
        var labels = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var reveal = world.Pacing.IsEnsemble && world.Pacing.ReadingAnimationEnabled;
        foreach (var option in input.Options)
        {
            var id = option.Id.Trim();
            var label = option.Text.Trim();
            if (id.Length is 0 or > 64 || id.Any(char.IsControl) || !ids.Add(id))
                throw new ArgumentException("Provide distinct option IDs and concise option text.");
            if (label.Length is 0 or > 160 || !labels.Add(label))
                throw new ArgumentException("Provide distinct option IDs and concise option text.");
            var labelReveal = reveal ? world.Pacing.RevealDuration(label) : 0;
            choices.AddNode(new JsonObject
            {
                ["id"] = id,
                ["text"] = label,
                ["label"] = label,
                ["text_reveal_ms"] = labelReveal,
                ["label_reveal_ms"] = labelReveal
            });
        }
        text = RoomPacing.QuestionPrompt(text, choices);
        var raw = new JsonObject
        {
            ["version"] = 1,
            ["id"] = WorkspaceIds.New(),
            ["task"] = taskId,
            ["owner"] = owner,
            ["session"] = sessionId,
            ["source"] = source,
            ["role"] = source,
            ["conversation"] = conversation,
            ["speaker"] = speaker,
            ["question"] = text,
            ["pause_type"] = pauseType,
            ["options"] = choices,
            ["status"] = "asking",
            ["created_at"] = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
        };
        if (reveal)
        {
            var revealMs = world.Pacing.RevealDuration(text);
            if (revealMs > 0)
            {
                raw["reveal_ms"] = revealMs;
                raw["_reveal_started_ms"] = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            }
        }
        return raw;
    }

    internal static QuestionControllerHandle Ask(Workspace world, AgentSession session, AskQuestionInput input,
        string source, string conversation, string speaker)
    {
        EnsureRegistered();
        lock (world.RoomGate)
        {
            if (world.Pacing.QuestionsSuspended)
                throw new OperationCanceledException("The room has closed.");
            if (world.Pacing.HasUnfinishedQuestion)
                throw new InvalidOperationException("There is already a question waiting for the player.");
            var context = AgentOutbox.Context(session, session.ActiveRun);
            var raw = BuildRaw(world, input, source, context.SessionId, context.Owner, WorkspaceIds.New(),
                conversation, speaker);
            QuestionChange? change = null;
            var controller = Start(world, session, new(raw), () => change = world.Pacing.CreateQuestionRecord(raw));
            world.Pacing.Changed();
            world.Pacing.PublishQuestionChange(change!);
            return controller;
        }
    }

    internal static SkillTask<QuestionController> Wire(QuestionControllerHandle controller)
    {
        EnsureRegistered();
        var definition = AgentOutbox.SourceDefinition(Source)
            ?? throw new InvalidOperationException("The question task source is unavailable.");
        return new SkillTask<QuestionController>(controller.TaskId, definition.PublicKind, "running",
            AgentOutbox.ControllerDescriptor(definition));
    }

    internal static void FinishLegacyAnswer(Workspace world, QuestionAnswerOutcome outcome)
    {
        lock (world.RoomGate)
            world.Pacing.FindController(outcome.Record.TaskId)?.Complete(outcome.Record);
    }

    internal static void Restore(Workspace world, IReadOnlyDictionary<string, AgentSession> sessions,
        AgentSession? copilotSession)
    {
        EnsureRegistered();
        lock (world.RoomGate)
        {
            if (world.Pacing.QuestionsSuspended || world.Pacing.CurrentQuestion is not { } snapshot) return;
            var session = snapshot.Role == "copilot" ? copilotSession : sessions.GetValueOrDefault("env");
            if (session is null) return;
            if (world.Pacing.FindController(snapshot.TaskId) is not null) return;
            var (owner, sessionId) = AgentOutbox.EnsureSessionIdentity(session.Db, session.Name);
            var existing = AgentOutbox.Find(session.Db, snapshot.TaskId);
            if (existing is { Running: true, Source: Source } && existing.Owner == owner && existing.Session == sessionId)
                RecoverLedger(session.Db, snapshot, existing);
            if (!snapshot.Active)
                return;
            var rebound = snapshot.Clone();
            rebound.Raw["task"] = existing is null && WorkspaceIds.IsValid(snapshot.TaskId)
                ? snapshot.TaskId : WorkspaceIds.New();
            rebound.Owner = owner;
            rebound.SessionId = sessionId;
            var controller = Start(world, session, rebound, () =>
            {
                var previous = world.RoomInfo[RoomQuestionRecord.Key];
                world.RoomInfo[RoomQuestionRecord.Key] = rebound.Raw;
                try { world.Save(); }
                catch
                {
                    world.RoomInfo[RoomQuestionRecord.Key] = previous;
                    throw;
                }
            });
            if (!rebound.Legacy)
            {
                controller.GrantAttachments(rebound.Answer.GetArray("attachments"));
                if (existing is not null) session.DiscardSteer(RecoveryNoticePrefix + existing.TaskId);
                session.QueueSteer(controller.RecoveryNoticeId, new()
                {
                    ["role"] = "system", ["_harness_hidden"] = true,
                    ["content"] = $"A player decision was restored. Use Outbox.getTask with id {rebound.TaskId} " +
                        "to retrieve the question controller. Read the answer with waitForAnswer, then call proceed, " +
                        "or cancel the question if it is no longer needed."
                }, signal: false);
            }
        }
    }

    private static QuestionControllerHandle Start(Workspace world, AgentSession session, RoomQuestionRecord record, Action commit)
    {
        var controller = new QuestionControllerHandle(world, session, record);
        controller.Start();
        try
        {
            commit();
            return controller;
        }
        catch
        {
            controller.FailStart();
            throw;
        }
    }

    private static void RecoverLedger(MemoryDb db, RoomQuestionRecord snapshot, OutboxTaskRecord existing)
    {
        var (status, result) = snapshot.Status switch
        {
            "proceeded" => ("finished", snapshot.AnswerDecision() is { } decision
                ? QuestionWire.WriteDecision(decision).ToJsonString() : ""),
            "cancelled" => ("cancelled", "The question was cancelled."),
            _ => ("interrupted", "The host restarted before the question finished.")
        };
        AgentOutbox.Recover(db, existing.TaskId, existing.Owner, existing.Session, status, result, notify: false);
    }

    internal static void CancelDisabledCopilot(Workspace world)
    {
        lock (world.RoomGate)
        {
            if (world.Pacing.CurrentQuestion is not { Source: "copilot", Active: true } snapshot) return;
            if (world.Pacing.FindController(snapshot.TaskId) is { } controller)
            {
                _ = controller.Cancel(CancellationToken.None);
                return;
            }
            var terminal = world.Pacing.CancelQuestion(snapshot.TaskId).Record;
            var database = SessionFiles.Conversation(world.ChatRoot, "copilot");
            if (!File.Exists(database)) return;
            using var db = MemoryDb.OpenScratch(database);
            if (AgentOutbox.Find(db, snapshot.TaskId) is { Source: Source, Running: true } existing &&
                existing.Owner == snapshot.Owner && existing.Session == snapshot.SessionId)
                RecoverLedger(db, terminal, existing);
        }
    }

    internal static void SuspendQuestions(Workspace world)
    {
        lock (world.RoomGate)
        {
            world.Pacing.SuspendQuestionWaiters();
            foreach (var controller in world.Pacing.Controllers()) controller.Suspend();
        }
    }

    private static bool Authorize(OutboxCallContext context, OutboxTaskRecord record)
    {
        if (record.Source != Source || WorkspaceFor(context) is not { } world) return false;
        lock (world.RoomGate)
            return !world.Pacing.QuestionsSuspended && Matches(record, world) &&
                (!record.Running || world.Pacing.FindQuestion("", record.TaskId) is not null);
    }

    private static bool Matches(OutboxTaskRecord record, Workspace world) =>
        record.Raw.GetString("room") == world.ChatId && record.Raw.GetString("preset") == world.PresetId;

    private static Workspace? WorkspaceFor(OutboxCallContext context) =>
        context.Session.Pacing?.Workspace ?? context.Session.HookRoom;

    private static Workspace RequireWorld(OutboxCallContext context, OutboxTaskRecord record)
    {
        var world = WorkspaceFor(context);
        if (world is null || !Matches(record, world))
            throw new UnauthorizedAccessException("This question task is unavailable in the current room.");
        return world;
    }

    private static async Task<JsonNode?> WaitForAnswerMember(OutboxCallContext context, OutboxTaskRecord record,
        JsonObject args, CancellationToken token)
    {
        var world = RequireWorld(context, record);
        try
        {
            var decision = await world.Pacing.WaitForAnswer(record.TaskId, token).ConfigureAwait(false);
            return QuestionWire.WriteDecision(decision);
        }
        catch (InvalidOperationException) when (!record.Running && record.Status == "finished" &&
                                               !string.IsNullOrWhiteSpace(record.Result))
        {
            var parsed = JsonNode.Parse(record.Result);
            if (parsed is JsonObject value) return value;
            throw;
        }
    }

    private static async Task<JsonNode?> ProceedMember(OutboxCallContext context, OutboxTaskRecord record,
        JsonObject args, CancellationToken token)
    {
        var world = RequireWorld(context, record);
        if (world.Pacing.FindController(record.TaskId) is { } controller)
        {
            await controller.Proceed(new(), token).ConfigureAwait(false);
            return null;
        }
        if (record.Status == "finished") return null;
        throw new InvalidOperationException("The room question is no longer available.");
    }
}
