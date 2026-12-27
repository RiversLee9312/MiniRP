using System.Text.Json.Nodes;

namespace MiniRP.Core;

internal sealed partial class AgentHookJournal
{
    private static JsonObject LifecycleSource(string request) => new() { ["type"] = "roomLifecycle", ["id"] = request };

    private static LifecycleRequestReceipt? AuthorizedLifecycle(AgentSession session, Registration entry, string sessionId) =>
        WorkspaceIds.IsValid(sessionId) && entry.Preset == session.HookPreset() && session.Template.Role == "env" &&
        session.HasHookSkill("EnsembleManagement") && HarnessExecution.Agent(sessionId, session.Name).Subject == entry.Owner
            ? session.RoomLifecycle?.Invoke(entry.RoomLifecycleId!) : null;

    private static FlowReceipt SubscribeLifecycleFlow(AgentSession session, string preset, FlowOrigin source, string mode, string sessionId)
    {
        var request = WorkspaceIds.Require(source.RoomLifecycleId!);
        if (source != FlowOrigin.RoomLifecycle(source.Owner, request) || mode != "state")
            throw new UnauthorizedAccessException("Expected a room lifecycle StateFlow.");
        var registrations = Registrations(session.Db).ToArray();
        var entry = registrations.FirstOrDefault(item => item.RoomLifecycleId == request && item.Owner == source.Owner && item.Preset == preset);
        if (entry is not null && AuthorizedLifecycle(session, entry, sessionId) is not null) return new(entry.Id);
        RequireSubscriptionCapacity(session.Db, registrations);
        entry = new(Subscriptions + WorkspaceIds.New(), new()
        {
            ["version"] = 3, ["owner"] = source.Owner, ["source"] = LifecycleSource(request), ["preset"] = preset,
            ["contract"] = source.Contract, ["mode"] = mode
        }, "", RoomLifecycleId: request);
        session.Db.UpdateInternal(entry.Key, _ =>
        {
            var receipt = AuthorizedLifecycle(session, entry, sessionId) ??
                throw new UnauthorizedAccessException("This lifecycle request is unavailable.");
            QueueLifecycleValue(session.Db, entry, receipt, checkRegistration: false);
            return entry.Cursor.ToJsonString();
        });
        session.Inbox?.SignalInput();
        return new(entry.Id);
    }

    internal static bool QueueLifecycleFlows(AgentSession session, LifecycleRequestReceipt? changed = null)
    {
        var sessionId = session.Db.Get(AgentRun.Prefix + "session") ?? "";
        var delivered = false;
        foreach (var entry in Registrations(session.Db))
        {
            if (entry.RoomLifecycleId is null || changed is not null && changed.Request != entry.RoomLifecycleId ||
                AuthorizedLifecycle(session, entry, sessionId) is not { } receipt) continue;
            QueueLifecycleValue(session.Db, entry, receipt, checkRegistration: true);
            delivered = true;
        }
        return delivered && SessionNotifications.HasPending(session.Db);
    }

    private static void QueueLifecycleValue(MemoryDb db, Registration entry, LifecycleRequestReceipt receipt, bool checkRegistration)
    {
        var notificationId = $"flow-{entry.Id}-{receipt.Status}";
        var source = LifecycleSource(receipt.Request);
        var terminal = EnsembleConversation.IsLifecycleTerminal(receipt.Status);
        var metadata = FlowDelivery(entry, notificationId, source, FlowSessionId(db), "roomLifecycle",
            delivery: receipt.Status, request: receipt.Request, status: receipt.Status, terminal: terminal);
        SessionNotifications.Store(db, notificationId, new()
        {
            ["role"] = "user", ["_harness_hidden"] = true, ["_notification_type"] = "flow", ["_flow_subscription"] = entry.Id,
            ["_flow_terminal"] = terminal,
            ["_flow_delivery"] = metadata,
            ["content"] = FlowPrefix + FlowLocator(notificationId, source, entry.Mode, status: receipt.Status).ToJsonString()
        }, checkRegistration ? entry.Key : null);
    }
}
