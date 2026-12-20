namespace MiniRP.Core;

internal sealed record CommunicationEmpty();
internal sealed record OutboxQuery(string? Id);
internal sealed record CommunicationId(string Id);
internal sealed record PendingNotification(string Id, string Type);
internal sealed record InboxSnapshot(string Session, string Run, PendingNotification[] Pending,
    FlowSubscriptionStatus[] Subscriptions);
internal sealed record FlowSubscriptionRequest(FlowArgument Flow);
internal sealed record OutboxCall(string Id, string Run, string Batch, string ToolCallId, string Name,
    string Status, string? Result, bool? Plain, bool? Deferred, string? Interaction, string? ParentToolCallId,
    string? Execution);
internal sealed record CancelReceipt(bool Requested);

[Skill("Communications", "Manage the current session's inbox, outbox, and event subscriptions.", SkillAccess.Private,
    "chat", "env", "preset", "search", "fetch", "plugin", "temporary", "copilot", "model-help", "media-description", "plugin-generation")]
internal interface ICommunications
{
    [Action("Inspect the current session and run IDs, pending notification IDs and types, and Flow subscriptions. This reads metadata without consuming notifications.")]
    Task<InboxSnapshot> InboxStatus(CommunicationEmpty input, CancellationToken token);
    [Action("List in-flight calls when id is omitted, or read a recorded call by ID. Returns run, batch, tool name, status and available result metadata. An unknown ID fails.")]
    Task<OutboxCall[]> OutboxStatus(OutboxQuery input, CancellationToken token);
    [Action("Request cancellation of an in-flight call by ID. Returns requested indicating whether a running call was found. Cancellation does not undo committed effects.")]
    Task<CancelReceipt> CancelCall(CommunicationId input, CancellationToken token);
    [Action("Subscribe this session's Inbox to a registered, authorized Flow from the current execution. Ordinary JavaScript iterables and non-restorable Action streams are rejected. The subscription survives reopening the session and requests a wake when new values arrive.")]
    Task<FlowReceipt> SubscribeFlow(FlowSubscriptionRequest input, CancellationToken token);
    [Action("Remove a Flow subscription by its ID. Repeating the request is safe.")]
    Task UnsubscribeFlow(CommunicationId input, CancellationToken token);
}
