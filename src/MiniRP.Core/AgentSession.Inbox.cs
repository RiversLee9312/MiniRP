using System.Text.Json.Nodes;

namespace MiniRP.Core;

public sealed partial class AgentSession
{
    internal static void QueueSystemMessage(MemoryDb db, string id, string text) =>
        SessionNotifications.Store(db, id, SessionNotifications.SystemMessage(id, text));

    internal static bool HasPendingSystemMessages(MemoryDb db) => HasPendingSteers(db);

    internal static bool HasPendingSteers(MemoryDb db) => SessionNotifications.HasPending(db);

    internal static void StoreSteer(MemoryDb db, string id, JsonObject input) => SessionNotifications.Store(db, id, input);

    internal IEnumerable<(string Id, JsonObject Input)> PendingSteers()
    {
        foreach (var item in SessionNotifications.Pending(Db))
        {
            if (item.Input.ContainsKey("_flow_subscription") && HookBus?.CanDeliverFlow(this, item.Input) != true)
                SessionNotifications.Discard(Db, item.Id);
            else if ((item.Input.GetString("_notification_type") is "outbox" or "exec_output") &&
                     (!TryOwnedOutbox(item.Input, out _) ||
                      !AgentOutbox.OwnsTaskForSession(Db, this, ActiveRun,
                          item.Input.GetObject("_outbox_task").GetString("id"))))
                SessionNotifications.Discard(Db, item.Id);
            else yield return item;
        }
    }

    private bool TryOwnedOutbox(JsonObject input, out string sessionId)
    {
        sessionId = Db.Get(AgentRun.Prefix + "session") ?? "";
        return WorkspaceIds.IsValid(sessionId) &&
            WorkspaceIds.IsValid(input.GetObject("_outbox_task").GetString("id"));
    }

    internal void DiscardSteer(string id) => SessionNotifications.Discard(Db, id);

    internal void Insert(string text, string role) => Insert(new JsonObject { ["role"] = role, ["content"] = text });

    private void Insert(JsonObject message)
    {
        history.AddNode(message);
        Save(history, Summary, instructionState, [message.GetString("_inbox_id")]);
        RecordTranscript(message.GetString("role"), message.GetString("content"));
    }

    private void RecordTranscript(string role, string content, bool notifyHistory = true)
    {
        if (!transcript.Record(role, content, notifyHistory) || !notifyHistory || HookBus is not { } bus) return;
        var preset = HookPreset();
        if (AgentHookJournal.HasFlowSource(Db, preset, AgentSessionLibrary.HistoryUrl))
            bus.WakeLocalFlows(preset, AgentSessionLibrary.HistoryUrl);
    }

    internal void Receive(string id, string text)
    {
        var key = "_inbox/" + id;
        if (Db.Get(key) is not null) return;
        if (history.Any(message => message.GetString("_inbox_id") == id))
            Db.Write(key, "1", internalWrite: true);
        else Insert(SessionNotifications.SystemMessage(id, text));
    }

    internal void QueueSteer(string id, JsonObject input, bool signal = true)
    {
        SessionNotifications.Store(Db, id, input);
        if (signal) Inbox?.SignalInput(interrupt: input.GetBoolean("_room_interrupt"));
    }

    // Idle deliveries run before a turn exists. Only an earlier committed
    // activation may wake a session. During a turn use the current snapshot.
    internal bool HasHookSkill(string id) => ActiveRun?.CurrentSkills is { } current
        ? current.SavedActivations.Contains(id)
        : instructionState.GetArray("active").Any(item => JsonValues.GetText(item) == id);

    internal void ReadAgentHooks() => HookBus?.ReadAgentHooks(this, HookPreset());

    internal AgentSkill RepliesFrom(AgentSession child) => AgentSkill.ParentCommunication(child.Name, Name, (_, id, input) =>
    {
        QueueSteer(id, input);
        return true;
    });

    internal void CompleteInbox()
    {
        var pending = Inbox;
        Inbox = null;
        pending?.Complete();
    }
}
