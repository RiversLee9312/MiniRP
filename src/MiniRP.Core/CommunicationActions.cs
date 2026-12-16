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
    [Action("Inspect pending notifications and watched Hook URLs.")]
    Task<InboxSnapshot> InboxStatus(CommunicationEmpty input, CancellationToken token);
    [Action("List in-flight calls, or find a recorded call by ID.")]
    Task<OutboxCall[]> OutboxStatus(OutboxQuery input, CancellationToken token);
    [Action("Request cancellation of an in-flight tool call.")]
    Task<CancelReceipt> CancelCall(CommunicationId input, CancellationToken token);
    [Action("Subscribe to an authorized Hook; completed calls are replayed once.")]
    Task<HookReceipt> Watch(HookRequest input, CancellationToken token);
    [Action("Remove an authorized Hook subscription.")]
    Task<HookReceipt> Unwatch(HookRequest input, CancellationToken token);
}
