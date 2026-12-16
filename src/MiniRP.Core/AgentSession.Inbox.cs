using System.Text.Json.Nodes;

namespace MiniRP.Core;

public sealed partial class AgentSession
{
    internal static void QueueSystemMessage(MemoryDb db, string id, string text) =>
        SessionNotifications.Store(db, id, SessionNotifications.SystemMessage(id, text));

    internal static bool HasPendingSystemMessages(MemoryDb db) => HasPendingSteers(db);

    internal static bool HasPendingSteers(MemoryDb db) => SessionNotifications.HasPending(db);

    internal static void StoreSteer(MemoryDb db, string id, JsonObject input) => SessionNotifications.Store(db, id, input);

    internal IEnumerable<(string Id, JsonObject Input)> PendingSteers() => SessionNotifications.Pending(Db);

    internal void DiscardSteer(string id) => SessionNotifications.Discard(Db, id);

    internal void Insert(string text, string role) => Insert(new JsonObject { ["role"] = role, ["content"] = text });

    private void Insert(JsonObject message)
    {
        history.AddNode(message);
        Save(history, Summary, instructionState, [message.GetString("_inbox_id")]);
        transcript.Record(message.GetString("role"), message.GetString("content"));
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
    internal bool HasHookSkill(string id) => ActiveRun is { } run
        ? run.CurrentSkills?.SavedActivations.Contains(id) == true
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
