namespace MiniRP.Core;

internal sealed record CommunicationEmpty();
internal sealed record OutboxQuery(string? Id);
internal sealed record CommunicationId(string Id);
internal sealed record HookRequest(string Hook);
internal sealed record PendingNotification(string Id, string Type);
internal sealed record InboxSnapshot(string Session, string Run, PendingNotification[] Pending, string[] Watches);
internal sealed record OutboxCall(string Id, string Run, string Batch, string ToolCallId, string Name, string Hook,
    string Status, string? Result, bool? Plain, bool? Deferred, string? Interaction, string? ParentToolCallId);
internal sealed record CancelReceipt(bool Requested);
internal sealed record HookReceipt(string Hook, bool Watching);

[Skill("Communications", "Manage the current session's inbox, outbox, and event subscriptions.", SkillAccess.Private,
    "chat", "env", "preset", "search", "fetch", "plugin", "temporary", "copilot", "model-help", "title", "media-description", "plugin-generation")]
internal interface ICommunications
{
    [Action("Inspect the current session ID and run, pending notification IDs and types, and watched Hook URLs. This reads metadata without consuming notifications.")]
    Task<InboxSnapshot> InboxStatus(CommunicationEmpty input, CancellationToken token);
    [Action("List in-flight calls when id is omitted, or read a recorded call by ID. Returns run, batch, tool name, status and available result metadata. An unknown ID fails.")]
    Task<OutboxCall[]> OutboxStatus(OutboxQuery input, CancellationToken token);
    [Action("Request cancellation of an in-flight call by ID. Returns requested indicating whether a running call was found. Cancellation does not undo committed effects.")]
    Task<CancelReceipt> CancelCall(CommunicationId input, CancellationToken token);
    [Action("Subscribe to an authorized Hook URL. Returns the Hook and watching state. Completed calls can be replayed once; access is rechecked on delivery.")]
    Task<HookReceipt> Watch(HookRequest input, CancellationToken token);
    [Action("Remove the subscription for a Hook URL. Returns the Hook and watching state. This does not cancel the underlying call.")]
    Task<HookReceipt> Unwatch(HookRequest input, CancellationToken token);
}
