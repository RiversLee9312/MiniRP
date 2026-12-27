using System.Text.Json.Nodes;

namespace MiniRP.Core;

internal sealed partial class RoomPacing
{
    private readonly Dictionary<string, TaskCompletionSource<QuestionDecision>> questionWaiters = new(StringComparer.Ordinal);
    private readonly Dictionary<string, QuestionControllerHandle> questionControllers = new(StringComparer.Ordinal);
    private Action<QuestionChange>? questionObserver;
    internal bool QuestionsSuspended { get; private set; }

    internal Workspace Workspace => world;

    internal void ObserveQuestion(Action<QuestionChange> observer)
    {
        lock (world.RoomGate) questionObserver = observer;
    }

    internal void PublishQuestionChange(QuestionChange change)
    {
        Action<QuestionChange>? observer;
        lock (world.RoomGate) observer = questionObserver;
        observer?.Invoke(change);
    }

    internal void RegisterController(string taskId, QuestionControllerHandle controller)
    {
        lock (world.RoomGate) questionControllers.Add(taskId, controller);
    }

    internal QuestionControllerHandle? FindController(string taskId)
    {
        lock (world.RoomGate) return questionControllers.GetValueOrDefault(taskId);
    }

    internal void RemoveController(string taskId)
    {
        lock (world.RoomGate) questionControllers.Remove(taskId);
    }

    internal IReadOnlyList<QuestionControllerHandle> Controllers()
    {
        lock (world.RoomGate) return questionControllers.Values.ToArray();
    }

    internal void SuspendQuestionWaiters()
    {
        lock (world.RoomGate)
        {
            QuestionsSuspended = true;
            questionObserver = null;
            foreach (var waiter in questionWaiters.Values)
                waiter.TrySetCanceled();
            questionWaiters.Clear();
        }
    }

    private RoomQuestionRecord? CurrentRecordLocked() =>
        world.RoomInfo[RoomQuestionRecord.Key] is JsonObject raw ? new(raw) : null;

    private RoomQuestionRecord? ActiveRecordLocked() =>
        CurrentRecordLocked() is { Active: true } record ? record : null;

    private JsonObject? LegacyEnvironmentQuestionLocked => world.RoomInfo[RoomQuestionRecord.LegacyEnvironmentKey] as JsonObject;
    private JsonObject? LegacyCopilotQuestionLocked => world.RoomInfo[RoomQuestionRecord.LegacyCopilotStateKey]?[RoomQuestionRecord.LegacyCopilotQuestionKey] as JsonObject;

    private bool HasLegacyQuestionLocked =>
        LegacyEnvironmentQuestionLocked is not null || LegacyCopilotQuestionLocked is not null;

    internal bool HasUnfinishedQuestion
    {
        get
        {
            lock (world.RoomGate) return ActiveRecordLocked() is not null || HasLegacyQuestionLocked;
        }
    }

    internal RoomQuestionRecord? CurrentQuestion
    {
        get { lock (world.RoomGate) return CurrentRecordLocked()?.Clone(); }
    }

    internal RoomQuestionRecord? FindQuestion(string questionId, string? taskId = null)
    {
        lock (world.RoomGate)
        {
            var record = CurrentRecordLocked();
            if (record is null) return null;
            if (taskId is { Length: > 0 } task && record.TaskId != task) return null;
            if (questionId.Length > 0 && record.Id != questionId) return null;
            return record.Clone();
        }
    }

    internal JsonObject? PlayerQuestionBody(string source)
    {
        lock (world.RoomGate)
        {
            var record = ActiveRecordLocked();
            if (record is not null && record.Source == source && record.AwaitingAnswer)
                return record.Body();
            if (record is not null) return null;
            return source switch
            {
                "env" => LegacyEnvironmentQuestionLocked,
                "copilot" => LegacyCopilotQuestionLocked,
                _ => null
            };
        }
    }

    internal JsonObject? LegacyEnvironmentQuestion => LegacyEnvironmentQuestionLocked;

    internal bool QuestionBlocks(string role, string session, bool includeInvisible = true)
    {
        lock (world.RoomGate)
        {
            if (ActiveRecordLocked() is { } record && (includeInvisible || record.IsVisible))
                return record.Legacy || record.Role != role || session.Length == 0 || record.SessionId != session;
            return HasLegacyQuestionLocked;
        }
    }

    internal void ClearQuestionRevealTimingLocked()
    {
        if (CurrentRecordLocked() is { } record)
        {
            record.Raw.Remove("reveal_ms");
            record.Raw.Remove("_reveal_started_ms");
            foreach (var option in record.Options.OfType<JsonObject>())
            {
                option.Remove("label_reveal_ms");
                option.Remove("description_reveal_ms");
                option.Remove("text_reveal_ms");
            }
        }
    }

    internal JsonObject? CaptureActiveQuestionRaw()
    {
        lock (world.RoomGate)
        {
            var question = ActiveRecordLocked()?.CloneRaw() ?? LegacyQuestionRawLocked();
            question?.Remove("task");
            question?.Remove("session");
            question?.Remove("owner");
            return question;
        }
    }

    private JsonObject? LegacyQuestionRawLocked()
    {
        JsonObject? legacy = null;
        string source;
        var speaker = "";
        if (LegacyEnvironmentQuestionLocked is { } env)
        {
            legacy = env;
            source = "env";
            speaker = world.EnvironmentChatIdentity;
        }
        else if (LegacyCopilotQuestionLocked is { } copilotQuestion)
        {
            legacy = copilotQuestion;
            source = "copilot";
        }
        else return null;
        if (legacy.GetString("status") is "answered" or "proceeded" or "cancelled" || legacy.ContainsKey("answer"))
            return null;
        var raw = (JsonObject)legacy.DeepClone();
        var id = raw.GetString("id");
        if (!WorkspaceIds.IsValid(id)) raw["id"] = WorkspaceIds.New();
        var options = raw["options"] as JsonArray ?? new JsonArray();
        var migrated = new JsonArray();
        for (var index = 0; index < options.Count; index++)
        {
            if (options[index] is not JsonObject option) continue;
            var next = (JsonObject)option.DeepClone();
            var optionId = next.GetString("id").Trim();
            if (optionId.Length == 0) next["id"] = optionId = "option-" + (index + 1).ToString(System.Globalization.CultureInfo.InvariantCulture);
            var text = next.GetString("text");
            if (text.Length == 0) text = next.GetString("label");
            if (text.Length == 0) text = next.GetString("description");
            next["text"] = text;
            if (next.GetString("label").Length == 0) next["label"] = text;
            if (!next.ContainsKey("description")) next["description"] = "";
            var reveal = next.GetInt32("text_reveal_ms", next.GetInt32("label_reveal_ms"));
            next["text_reveal_ms"] = reveal;
            next["label_reveal_ms"] = reveal;
            next["description_reveal_ms"] = next.GetInt32("description_reveal_ms");
            migrated.AddNode(next);
        }
        raw["options"] = migrated;
        raw["question"] = raw.GetString("question");
        raw["conversation"] ??= "";
        raw["version"] = 1;
        raw["task"] = WorkspaceIds.New();
        raw["owner"] = "";
        raw["session"] = "";
        raw["source"] = source;
        raw["role"] = source;
        raw["speaker"] = speaker;
        raw["pause_type"] = QuestionPause.Visible;
        raw["status"] = "asking";
        raw["legacy"] = true;
        raw["created_at"] ??= DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        return raw;
    }

    internal bool MigrateLegacyQuestion()
    {
        lock (world.RoomGate)
        {
            var changed = false;
            var hasRecord = CurrentRecordLocked() is not null;
            if (hasRecord)
            {
                if (world.RoomInfo.Remove(RoomQuestionRecord.LegacyEnvironmentKey)) changed = true;
                if (world.RoomInfo[RoomQuestionRecord.LegacyCopilotStateKey] is JsonObject copilot &&
                    copilot.Remove(RoomQuestionRecord.LegacyCopilotQuestionKey)) changed = true;
                return changed;
            }
            var legacy = LegacyQuestionRawLocked();
            if (legacy is null)
            {
                if (LegacyEnvironmentQuestionLocked is null && LegacyCopilotQuestionLocked is null) return false;
                world.RoomInfo.Remove(RoomQuestionRecord.LegacyEnvironmentKey);
                if (world.RoomInfo[RoomQuestionRecord.LegacyCopilotStateKey] is JsonObject stale)
                    stale.Remove(RoomQuestionRecord.LegacyCopilotQuestionKey);
                return true;
            }
            world.RoomInfo[RoomQuestionRecord.Key] = legacy;
            world.RoomInfo.Remove(RoomQuestionRecord.LegacyEnvironmentKey);
            if (world.RoomInfo[RoomQuestionRecord.LegacyCopilotStateKey] is JsonObject copilotState)
                copilotState.Remove(RoomQuestionRecord.LegacyCopilotQuestionKey);
            return true;
        }
    }

    internal QuestionChange CreateQuestionRecord(JsonObject raw)
    {
        lock (world.RoomGate)
        {
            RequireQuestionSession();
            if (ActiveRecordLocked() is not null || HasLegacyQuestionLocked)
                throw new InvalidOperationException("There is already a question waiting for the player.");
            var previousRaw = world.RoomInfo[RoomQuestionRecord.Key] as JsonObject;
            var previous = previousRaw is null ? null : new RoomQuestionRecord(previousRaw).Clone();
            var next = (JsonObject)raw.DeepClone();
            world.RoomInfo[RoomQuestionRecord.Key] = next;
            try { world.Save(); }
            catch
            {
                if (previousRaw is null) world.RoomInfo.Remove(RoomQuestionRecord.Key);
                else world.RoomInfo[RoomQuestionRecord.Key] = previousRaw;
                throw;
            }
            return new(previous, new RoomQuestionRecord(next).Clone());
        }
    }

    internal QuestionAnswerOutcome AnswerQuestionRecord(string questionId, string? optionId, int? optionIndex,
        string? text, JsonArray? files, Action? validate = null)
    {
        QuestionAnswerOutcome outcome;
        QuestionChange change;
        lock (world.RoomGate)
        {
            RequireQuestionSession();
            validate?.Invoke();
            var raw = world.RoomInfo[RoomQuestionRecord.Key] as JsonObject;
            if (raw is null) throw new InvalidOperationException("There is no room question to answer.");
            var previous = new RoomQuestionRecord(raw).Clone();
            if (questionId.Length == 0 || previous.Id != questionId)
                throw new InvalidOperationException("The room question has changed.");
            if (previous.Status is "cancelled" or "proceeded")
                throw new InvalidOperationException("The room question is no longer active.");
            if (previous.Status == "answered")
                throw new InvalidOperationException("The room question has already been answered.");
            if (previous.Status != "asking")
                throw new InvalidOperationException("The room question is no longer waiting for an answer.");

            string kind;
            string selectedId = "";
            string answerText;
            var attachments = files?.DeepClone() as JsonArray ?? new JsonArray();
            if (!string.IsNullOrEmpty(optionId))
            {
                var option = previous.Options.OfType<JsonObject>()
                    .FirstOrDefault(item => item.GetString("id") == optionId)
                    ?? throw new ArgumentException("Choose an option from this question.");
                kind = "provided";
                selectedId = option.GetString("id");
                answerText = option.GetString("text");
            }
            else if (optionIndex.HasValue)
            {
                var options = previous.Options;
                if (optionIndex < 0 || optionIndex >= options.Count)
                    throw new ArgumentException("Choose an option from this question.");
                var option = options[optionIndex.Value] as JsonObject
                    ?? throw new ArgumentException("Choose an option from this question.");
                kind = "provided";
                selectedId = option.GetString("id");
                answerText = option.GetString("text").Length > 0 ? option.GetString("text") : option.GetString("label");
            }
            else
            {
                answerText = (text ?? "").Trim();
                if (answerText.Length > 16000 || answerText.Length == 0 && attachments.Count == 0)
                    throw new ArgumentException("Enter an answer of up to 16,000 characters or attach a file.");
                kind = "custom";
            }

            if (!previous.Legacy)
                foreach (var quote in attachments.OfType<JsonObject>().Where(MessageAttachments.IsQuote))
                    quote["id"] = WorkspaceIds.New();

            var answer = new JsonObject
            {
                ["kind"] = kind,
                ["text"] = answerText,
                ["attachments"] = attachments,
                ["answered_at"] = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
            };
            if (kind == "provided") answer["option_id"] = selectedId;
            var next = (JsonObject)raw.DeepClone();
            if (FindController(previous.TaskId) is { } controller)
                controller.GrantAttachments(attachments);
            next["answer"] = answer.DeepClone();
            next["answered_at"] = answer["answered_at"]!.DeepClone();
            next["status"] = previous.Legacy ? "proceeded" : "answered";
            if (previous.Legacy) next["completed_at"] = answer["answered_at"]!.DeepClone();
            world.RoomInfo[RoomQuestionRecord.Key] = next;
            try { world.Save(); }
            catch
            {
                world.RoomInfo[RoomQuestionRecord.Key] = raw;
                throw;
            }
            var record = new RoomQuestionRecord((JsonObject)next.DeepClone());
            var decision = record.AnswerDecision()
                ?? throw new InvalidOperationException("The room answer could not be read.");
            questionWaiters.Remove(previous.TaskId, out var waiter);
            waiter?.TrySetResult(decision);
            Changed();
            outcome = new QuestionAnswerOutcome(previous, record, decision);
            change = new QuestionChange(previous, record);
        }
        PublishQuestionChange(change);
        return outcome;
    }

    internal QuestionTerminalOutcome ProceedQuestion(string taskId)
    {
        QuestionTerminalOutcome outcome;
        QuestionChange? change = null;
        lock (world.RoomGate)
        {
            RequireQuestionSession();
            var raw = FindByTaskLocked(taskId)
                ?? throw new InvalidOperationException("The room question is no longer available.");
            var record = new RoomQuestionRecord(raw);
            if (record.Status == "cancelled")
                throw new InvalidOperationException("The question was cancelled.");
            if (record.Status == "proceeded")
                return new(record.Clone(), record.AnswerDecision(), false, "proceeded");
            if (record.Status == "asking")
                throw new InvalidOperationException("Wait for the player's answer before proceeding.");
            if (record.Status != "answered")
                throw new InvalidOperationException("The question cannot proceed.");
            var next = (JsonObject)raw.DeepClone();
            next["status"] = "proceeded";
            next["completed_at"] = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            world.RoomInfo[RoomQuestionRecord.Key] = next;
            try { world.Save(); }
            catch
            {
                world.RoomInfo[RoomQuestionRecord.Key] = raw;
                throw;
            }
            var updated = new RoomQuestionRecord((JsonObject)next.DeepClone());
            Changed();
            outcome = new(updated, updated.AnswerDecision(), true, "proceeded");
            change = new QuestionChange(record.Clone(), updated.Clone());
        }
        if (change is not null) PublishQuestionChange(change);
        return outcome;
    }

    internal QuestionTerminalOutcome CancelQuestion(string taskId)
    {
        QuestionTerminalOutcome outcome;
        QuestionChange? change = null;
        lock (world.RoomGate)
        {
            RequireQuestionSession();
            var raw = FindByTaskLocked(taskId);
            if (raw is null) return new(new RoomQuestionRecord(new JsonObject { ["task"] = taskId, ["status"] = "cancelled" }), null, false, "cancelled");
            var record = new RoomQuestionRecord(raw);
            if (record.Status is "cancelled" or "proceeded")
                return new(record.Clone(), record.AnswerDecision(), false, record.Status);
            var next = (JsonObject)raw.DeepClone();
            next["status"] = "cancelled";
            next["completed_at"] = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            world.RoomInfo[RoomQuestionRecord.Key] = next;
            try { world.Save(); }
            catch
            {
                world.RoomInfo[RoomQuestionRecord.Key] = raw;
                throw;
            }
            if (questionWaiters.Remove(taskId, out var waiter)) waiter.TrySetCanceled();
            Changed();
            var updated = new RoomQuestionRecord((JsonObject)next.DeepClone());
            outcome = new(updated, updated.AnswerDecision(), true, "cancelled");
            change = new QuestionChange(record.Clone(), updated.Clone());
        }
        if (change is not null) PublishQuestionChange(change);
        return outcome;
    }

    private JsonObject? FindByTaskLocked(string taskId)
    {
        if (taskId.Length == 0) return null;
        return CurrentRecordLocked() is { } record && record.TaskId == taskId ? record.Raw : null;
    }

    private void RequireQuestionSession()
    {
        if (QuestionsSuspended) throw new OperationCanceledException("The room has closed.");
    }

    internal Task<QuestionDecision> WaitForAnswer(string taskId, CancellationToken token)
    {
        lock (world.RoomGate)
        {
            token.ThrowIfCancellationRequested();
            RequireQuestionSession();
            var raw = FindByTaskLocked(taskId)
                ?? throw new InvalidOperationException("The room question is no longer available.");
            var record = new RoomQuestionRecord(raw);
            if (record.Status == "cancelled")
                throw new OperationCanceledException("The question was cancelled.");
            if (record.AnswerDecision() is { } decision && record.Status is "answered" or "proceeded")
                return Task.FromResult(decision);
            if (!record.AwaitingAnswer)
                throw new InvalidOperationException("The room question is no longer waiting for an answer.");
            if (!questionWaiters.TryGetValue(taskId, out var waiter))
            {
                waiter = new(TaskCreationOptions.RunContinuationsAsynchronously);
                questionWaiters.Add(taskId, waiter);
            }
            return waiter.Task.WaitAsync(token);
        }
    }
}
