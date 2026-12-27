using System.Text.Json.Nodes;

namespace MiniRP.Core;

/// <summary>The accepted user request remains recoverable until its result is in the transcript.</summary>
internal sealed class InteractiveRun(AgentSession session, JsonObject plan, bool resuming)
{
    internal const string Pending = AgentRun.Prefix + "interactive";
    private static readonly AsyncLocal<InteractiveRun?> Scope = new();
    internal static InteractiveRun? For(AgentSession owner) => Scope.Value is { } run && ReferenceEquals(run.Session, owner) ? run : null;
    private AgentSession Session => session;

    internal JsonObject Plan => plan;
    internal bool Resuming => resuming;
    internal string Id => plan.GetString("id");
    internal string Reply => plan.GetString("reply");
    internal string Delivery => "interactive-" + Id;
    internal const string MessageKey = "_harness_interaction";
    private string FinalKey => Pending + "/final/" + Id;

    // Older clients could replace the pending plan and strand unsaved edits.
    // Quarantine those bytes in the original execution log. They cannot be
    // merged into a different turn or propagated into a new branch safely.
    internal static void ArchiveAbandonedStages(MemoryDb db)
    {
        const string stages = Pending + "/stage/";
        db.Execute("""
            UPDATE OR IGNORE entries SET key = ? || substr(key, ?)
            WHERE key GLOB ? AND NOT EXISTS (
                SELECT 1 FROM entries AS plan WHERE plan.key = ? AND
                CASE WHEN json_valid(plan.content) THEN
                    coalesce(entries.key = ? || json_extract(plan.content,'$.id'), 1)
                ELSE 1 END
            )
            """, AgentRun.Prefix + "legacy-stages/", stages.Length + 1, stages + "?*", Pending, stages);
    }

    internal static bool IsPending(AgentSession session) => session.Db.Get(Pending) is not null;

    internal static InteractiveRun? Read(AgentSession session) => session.Db.Get(Pending) is { } value
        ? new(session, JsonValues.ParseObject(value), resuming: true) : null;

    internal static InteractiveRun Create(AgentSession session, string input, string modelInput, string role,
        JsonArray attachments, bool advance, bool editorTurn, JsonObject? openUiAction) =>
        new(session, CreatePlan(input, modelInput, role, attachments, advance, editorTurn, openUiAction), resuming: false);

    internal static void SeedPresetRetry(MemoryDb db, JsonObject input)
    {
        var text = input.GetString("text");
        var plan = CreatePlan(text, text, "user", input.GetArray("attachments"), false, true, input["open_ui_action"] as JsonObject);
        plan["retry_branch"] = true;
        plan["prepare_retry_attachments"] = true;
        db.WriteInternal((Pending, plan.ToJsonString()));
    }

    private static JsonObject CreatePlan(string input, string modelInput, string role,
        JsonArray attachments, bool advance, bool editorTurn, JsonObject? openUiAction) => new()
    {
        ["id"] = WorkspaceIds.New(), ["reply"] = WorkspaceIds.New(),
        ["text"] = input, ["model_input"] = modelInput, ["role"] = role,
        ["attachments"] = attachments.DeepClone(), ["advance"] = advance, ["editor_turn"] = editorTurn,
        ["open_ui_action"] = openUiAction?.DeepClone()
    };

    internal void Begin()
    {
        if (Read(session) is { } earlier && earlier.Id != Id)
            throw new InvalidOperationException("An unfinished turn is already pending.");
        session.Db.WriteInternal((Pending, plan.ToJsonString()));
    }

    internal void RecordFailure(Exception error)
    {
        if (Read(session)?.Id != Id) return;
        var diagnostic = new JsonObject { ["message"] = error.Message, ["model_turn"] = true };
        InterfaceError.Describe(diagnostic, error);
        plan["failure"] = diagnostic;
        session.Db.WriteInternal((Pending, plan.ToJsonString()));
    }

    internal void Complete() => session.Db.WriteInternal((Pending, null), (FinalKey, null));
    internal bool InputDelivered => session.Db.Get("_inbox/" + Delivery) is not null;
    internal JsonObject? ReadFinal() => session.Db.Get(FinalKey) is { } value ? JsonValues.ParseObject(value) : null;
    internal (string, string?) Final(JsonObject response) => (FinalKey, response.ToJsonString());

    internal async Task<T> Execute<T>(Func<Task<T>> work)
    {
        var previous = Scope.Value;
        Scope.Value = this;
        try { return await work(); }
        finally { Scope.Value = previous; }
    }
}
