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
    internal string Superseded => plan.GetString("supersedes");
    internal const string MessageKey = "_harness_interaction";
    private string StageKey => Pending + "/stage/" + Id;
    private string FinalKey => Pending + "/final/" + Id;
    internal Func<JsonObject>? CaptureStage { private get; set; }

    internal static bool IsPending(AgentSession session) => session.Db.Get(Pending) is not null;

    internal static InteractiveRun? Read(AgentSession session) => session.Db.Get(Pending) is { } value
        ? new(session, JsonValues.ParseObject(value), resuming: true) : null;

    internal static InteractiveRun Create(AgentSession session, string input, string modelInput, string role,
        JsonArray attachments, bool advance, bool editorTurn, JsonObject? openUiAction) => new(session, new()
    {
        ["id"] = WorkspaceIds.New(), ["reply"] = WorkspaceIds.New(),
        ["text"] = input, ["model_input"] = modelInput, ["role"] = role,
        ["attachments"] = attachments.DeepClone(), ["advance"] = advance, ["editor_turn"] = editorTurn,
        ["open_ui_action"] = openUiAction?.DeepClone()
    }, resuming: false);

    internal void Begin()
    {
        if (Read(session) is { } earlier && earlier.Id != Id && earlier.ReadFinal() is null)
        {
            plan["supersedes"] = earlier.Id;
            plan["superseded_input"] = earlier.Plan.GetString("model_input");
            plan["superseded_delivered"] = earlier.InputDelivered;
        }
        session.Db.WriteInternal((Pending, plan.ToJsonString()));
    }
    internal void Complete() => session.Db.WriteInternal((Pending, null), (StageKey, null), (FinalKey, null));
    internal bool InputDelivered => session.Db.Get("_inbox/" + Delivery) is not null;
    internal JsonObject? ReadStage() => session.Db.Get(StageKey) is { } value ? JsonValues.ParseObject(value) : null;
    internal JsonObject? ReadFinal() => session.Db.Get(FinalKey) is { } value ? JsonValues.ParseObject(value) : null;
    internal (string, string?)? Stage() => CaptureStage is { } capture ? (StageKey, capture().ToJsonString()) : null;
    internal (string, string?) Final(JsonObject response) => (FinalKey, response.ToJsonString());

    internal async Task<T> Execute<T>(Func<Task<T>> work)
    {
        var previous = Scope.Value;
        Scope.Value = this;
        try { return await work(); }
        finally { Scope.Value = previous; }
    }

    internal static JsonObject Merge(JsonObject current, JsonObject initial, JsonObject staged)
    {
        var result = (JsonObject)current.DeepClone();
        foreach (var key in initial.Select(item => item.Key).Union(staged.Select(item => item.Key)))
        {
            if (JsonNode.DeepEquals(initial[key], staged[key]) && initial.ContainsKey(key) == staged.ContainsKey(key)) continue;
            if (staged.TryGetPropertyValue(key, out var value)) result[key] = JsonValues.Clone(value);
            else result.Remove(key);
        }
        return result;
    }
}
