using System.Text.Json.Nodes;

namespace MiniRP.Core;

internal static class QuestionPause
{
    internal const string Visible = "visible";
    internal const string Invisible = "invisible";

    internal static string Require(string value) => value switch
    {
        Visible or Invisible => value,
        _ => throw new ArgumentException("Choose visible or invisible for pauseType.")
    };
}

internal sealed record QuestionOptionInput(string Id, string Text);
internal sealed record AskQuestionInput(string Question, string PauseType, QuestionOptionInput[] Options);

[Variant(typeof(CustomDecision), "kind", "custom"), Variant(typeof(ProvidedDecision), "kind", "provided")]
internal abstract record QuestionDecision;

internal sealed record CustomDecision(string Text, AssetURL[] Attachments) : QuestionDecision;
internal sealed record ProvidedDecision(string OptionId, string Text, AssetURL[] Attachments) : QuestionDecision;

internal static class QuestionWire
{
    internal static JsonObject EmptyInputSchema() => new()
    {
        ["type"] = "object", ["properties"] = new JsonObject(), ["required"] = new JsonArray(),
        ["additionalProperties"] = false
    };

    internal static JsonObject AssetSchema() => new()
    {
        ["type"] = "object", ["format"] = "typed-url", ["kind"] = "asset"
    };

    internal static JsonObject DecisionSchema() => new()
    {
        ["type"] = "object",
        ["oneOf"] = new JsonArray(
            new JsonObject
            {
                ["type"] = "object",
                ["properties"] = new JsonObject
                {
                    ["kind"] = new JsonObject { ["type"] = "string", ["const"] = "custom" },
                    ["text"] = new JsonObject { ["type"] = "string" },
                    ["attachments"] = AttachmentsSchema()
                },
                ["required"] = new JsonArray("kind", "text", "attachments"),
                ["additionalProperties"] = false
            },
            new JsonObject
            {
                ["type"] = "object",
                ["properties"] = new JsonObject
                {
                    ["kind"] = new JsonObject { ["type"] = "string", ["const"] = "provided" },
                    ["optionId"] = new JsonObject { ["type"] = "string" },
                    ["text"] = new JsonObject { ["type"] = "string" },
                    ["attachments"] = AttachmentsSchema()
                },
                ["required"] = new JsonArray("kind", "optionId", "text", "attachments"),
                ["additionalProperties"] = false
            })
    };

    private static JsonObject AttachmentsSchema() => new()
    {
        ["type"] = "array", ["items"] = AssetSchema()
    };

    internal static JsonObject WriteDecision(QuestionDecision decision)
    {
        var attachments = new JsonArray();
        var files = decision switch
        {
            CustomDecision custom => custom.Attachments,
            ProvidedDecision provided => provided.Attachments,
            _ => throw new ArgumentException("Unknown question decision.")
        };
        foreach (var attachment in files) attachments.AddNode(AssetUrlValue.Write(attachment.Value));
        return decision switch
        {
            CustomDecision custom => new JsonObject
            {
                ["kind"] = "custom", ["text"] = custom.Text, ["attachments"] = attachments
            },
            ProvidedDecision provided => new JsonObject
            {
                ["kind"] = "provided", ["optionId"] = provided.OptionId, ["text"] = provided.Text,
                ["attachments"] = attachments
            },
            _ => throw new ArgumentException("Unknown question decision.")
        };
    }
}

internal sealed class RoomQuestionRecord
{
    internal const string Key = "_room_decision";
    internal const string LegacyEnvironmentKey = "_room_question";
    internal const string LegacyCopilotStateKey = "_copilot";
    internal const string LegacyCopilotQuestionKey = "question";

    internal JsonObject Raw { get; }

    internal RoomQuestionRecord(JsonObject raw) => Raw = raw;

    internal string Id => Raw.GetString("id");
    internal string TaskId => Raw.GetString("task");
    internal string Source => Raw.GetString("source");
    internal string Role => Raw.GetString("role", Source);
    internal string SessionId
    {
        get => Raw.GetString("session");
        set => Raw["session"] = value;
    }
    internal string Owner
    {
        get => Raw.GetString("owner");
        set => Raw["owner"] = value;
    }
    internal string Conversation => Raw.GetString("conversation");
    internal string Speaker => Raw.GetString("speaker");
    internal string Question => Raw.GetString("question");
    internal string PauseType => Raw.GetString("pause_type", QuestionPause.Visible);
    internal string Status
    {
        get => Raw.GetString("status", "asking");
        set => Raw["status"] = value;
    }
    internal bool Legacy => Raw.GetBoolean("legacy");
    internal JsonArray Options => Raw.GetArray("options");
    internal JsonObject? Answer => Raw["answer"] as JsonObject;
    internal bool Active => Status is "asking" or "answered";
    internal bool AwaitingAnswer => Status == "asking";
    internal bool IsVisible => PauseType == QuestionPause.Visible;

    internal JsonObject CloneRaw() => (JsonObject)Raw.DeepClone();
    internal RoomQuestionRecord Clone() => new(CloneRaw());

    internal JsonObject Body()
    {
        var body = new JsonObject
        {
            ["id"] = Id,
            ["question"] = Question,
            ["options"] = Options.DeepClone(),
            ["conversation"] = Conversation
        };
        if (Raw["reveal_ms"] is { } reveal) body["reveal_ms"] = reveal.DeepClone();
        if (Raw["_reveal_started_ms"] is { } started) body["_reveal_started_ms"] = started.DeepClone();
        return body;
    }

    internal QuestionDecision? AnswerDecision()
    {
        if (Answer is not { } answer) return null;
        var attachments = DecisionAttachments(answer.GetArray("attachments"));
        return answer.GetString("kind") switch
        {
            "provided" => new ProvidedDecision(answer.GetString("option_id"), answer.GetString("text"), attachments),
            "custom" => new CustomDecision(answer.GetString("text"), attachments),
            _ => null
        };
    }

    internal static AssetURL[] DecisionAttachments(JsonArray? files)
    {
        if (files is null || files.Count == 0) return [];
        var result = new List<AssetURL>();
        foreach (var item in files.OfType<JsonObject>())
        {
            if (item.GetString("id") is not { Length: > 0 } id) continue;
            try { result.Add(new(MessageAttachments.AssetUrl(item))); }
            catch (ArgumentException) { }
        }
        return [.. result];
    }
}

internal sealed record QuestionAnswerOutcome(RoomQuestionRecord Previous, RoomQuestionRecord Record, QuestionDecision Decision);

internal sealed record QuestionTerminalOutcome(RoomQuestionRecord Record, QuestionDecision? Decision, bool Changed, string Status);

internal sealed record QuestionChange(RoomQuestionRecord? Previous, RoomQuestionRecord Current);

internal sealed record QuestionControllerInput();

internal interface QuestionController
{
    Task<QuestionDecision> WaitForAnswer(QuestionControllerInput input, CancellationToken token);
    Task Proceed(QuestionControllerInput input, CancellationToken token);
}

internal sealed class QuestionControllerHandle(Workspace world, AgentSession session, RoomQuestionRecord record)
    : QuestionController
{
    private OutboxTaskHandle? outbox;
    private RoomPacing Pacing => world.Pacing;
    public string QuestionId => record.Id;
    public string TaskId => record.TaskId;
    internal string RecoveryNoticeId => QuestionRuntime.RecoveryNoticePrefix + TaskId;

    internal void Start()
    {
        outbox = AgentOutbox.Begin(session.Db, TaskId, QuestionRuntime.Source, record.Owner, record.SessionId,
            "question", null, new() { ["room"] = world.ChatId, ["preset"] = world.PresetId },
            CancellationToken.None, cancel: CancelFromOutbox);
        Pacing.RegisterController(TaskId, this);
    }

    public Task<QuestionDecision> WaitForAnswer(QuestionControllerInput input, CancellationToken token) =>
        Pacing.WaitForAnswer(TaskId, token);

    public Task Proceed(QuestionControllerInput input, CancellationToken token)
    {
        lock (world.RoomGate)
        {
            token.ThrowIfCancellationRequested();
            Complete(Pacing.ProceedQuestion(TaskId).Record);
        }
        return Task.CompletedTask;
    }

    internal Task Cancel(CancellationToken token)
    {
        lock (world.RoomGate)
        {
            token.ThrowIfCancellationRequested();
            if (outbox is not null)
                Complete(Pacing.CancelQuestion(TaskId).Record);
        }
        return Task.CompletedTask;
    }

    private void CancelFromOutbox() => _ = Cancel(CancellationToken.None);

    internal void GrantAttachments(JsonArray attachments)
    {
        if (!record.Legacy && session.Assets is { } assets)
            foreach (var file in attachments.OfType<JsonObject>())
                assets.StoreFile(file);
    }

    internal void Complete(RoomQuestionRecord terminal)
    {
        if (terminal.Status == "proceeded")
            Finish("finished", terminal.AnswerDecision() is { } decision
                ? QuestionWire.WriteDecision(decision).ToJsonString() : "");
        else
            Finish("cancelled", "The question was cancelled.");
    }

    // Call under RoomGate so closing, cancelling, and proceeding cannot give the same task different outcomes.
    internal void Suspend()
    {
        if (Pacing.FindQuestion(QuestionId, TaskId) is { Active: false } terminal) Complete(terminal);
        else Finish("interrupted", "The room closed before the question finished.");
    }

    internal void FailStart() => Finish("failed", "The question could not be started.");

    private void Finish(string status, string result)
    {
        if (outbox is not { } handle) return;
        AgentOutbox.Complete(session.Db, TaskId, record.Owner, record.SessionId, status, result, notify: false);
        Pacing.RemoveController(TaskId);
        outbox = null;
        handle.Dispose();
        if (!record.Legacy) session.DiscardSteer(RecoveryNoticeId);
    }
}
