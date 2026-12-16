using System.Text.Json.Nodes;

namespace MiniRP.Core;

internal sealed record RoomPost(string Chat, string Text, string[]? Attachments);
internal sealed record PlayerPost(string Text, string Audience, string? Chat, string? To, string[]? Attachments);
internal sealed record AgentMail(string To, string Text, string[]? Attachments);
internal sealed record ChatMovement(string Chat, string? Note);
internal sealed record ChatTarget(string Chat);
internal sealed record CopilotUpdate(string Text, string? ResponseId, string? Style);
internal sealed record CopilotResume(string ResponseId);
internal sealed record ReadinessConfirmation(string BarrierId);
internal sealed record LifecycleConfirmation();
internal sealed record StopCharacter(string Participant);
internal sealed record StartCharacter(string Participant, string? Message);
internal sealed record PostReceipt(bool Sent, string? Chat = null, string? Id = null, string? To = null,
    bool? Resumed = null, string? NextAction = null)
{
    internal static PostReceipt From(JsonObject result) => new(result.GetBoolean("sent"), result["chat"]?.GetValue<string>(),
        result["id"]?.GetValue<string>(), result["to"]?.GetValue<string>(), result["resumed"]?.GetValue<bool>(), result["nextAction"]?.GetValue<string>());
}
internal sealed record MailReceipt(bool Accepted, string Id, string To)
{
    internal static MailReceipt From(JsonObject result) => new(result.GetBoolean("accepted"), result.GetString("id"), result.GetString("to"));
}
internal sealed record MoveReceipt(bool Changed, string Chat, string? Id)
{
    internal static MoveReceipt From(JsonObject result) => new(result.GetBoolean("changed"), result.GetString("chat"), result["id"]?.GetValue<string>());
}
internal sealed record CameraReceipt(bool Shown, string Chat);
internal sealed record StatusReceipt(bool Updated);
internal sealed record ResumeReceipt(bool Resumed, bool WaitingForCharacters);
internal sealed record ReadinessReceipt(bool Ready);
internal sealed record LifecycleReceipt(bool Confirmed);
internal sealed record LifecycleRequestReceipt(string Participant, bool Accepted, string Lifecycle, string Requested);

[Skill("EnsembleChats", "Read your chats and send messages as your character.", SkillAccess.Private, "chat", "env", "copilot")]
internal interface IEnsembleChats
{
    [Action("Post as yourself to an authorized chat. Include Asset URLs in attachments to share them.", Effect = RoomPacing.Effect.Post, Communication = true, Attachments = true)]
    Task<PostReceipt> ChatSend(RoomPost input, CancellationToken token);

    [Action("Send a private message to an authorized agent address. Attachments grant read access. The receipt confirms inbox acceptance.", Effect = RoomPacing.Effect.Story, Communication = true, Attachments = true)]
    Task<MailReceipt> SendMessage(AgentMail input, CancellationToken token);

    [Action("Join one chat in a single-threaded group, leaving the previous chat. Optionally describe the action in a note.", Effect = RoomPacing.Effect.Story)]
    Task<MoveReceipt> ChatJoin(ChatMovement input, CancellationToken token);

    [Action("Leave a single-threaded chat you are in. Optionally describe the action in a note.", Effect = RoomPacing.Effect.Story)]
    Task<MoveReceipt> ChatLeave(ChatMovement input, CancellationToken token);
}

[Skill("PlayerChats", "Play the player character and ask for important decisions.", SkillAccess.Private, "copilot")]
internal interface IPlayerChats
{
    [Action("Speak as the player. Set audience to scene for everyone in chat, or private with one character ID in to. If there is no private route, tell the player privately and keep the message out of the shared chat.", Effect = RoomPacing.Effect.Post, Communication = true, Attachments = true)]
    Task<PostReceipt> ChatSend(PlayerPost input, CancellationToken token);

    [Action("Follow a shared chat where the player is present. Changes the camera without changing membership.", Effect = RoomPacing.Effect.Story)]
    Task<CameraReceipt> ShowChat(ChatTarget input, CancellationToken token);

    [Action("Show a private update of up to 1,200 characters. Both styles use the same panel. A temporary update (default) can be replaced immediately. A detailed update finishes appearing first and gives the player reading time. Include responseId while handling input. Outside a response, empty text clears the status.", Effect = RoomPacing.Effect.Status)]
    Task<StatusReceipt> UpdateCopilotStatus(CopilotUpdate input, CancellationToken token);

    [Action("Finish handling player input after updates and an optional post. No extra reply is required. The room resumes after reading time and enabled characters confirm readiness. Call before waiting or asking another question.", Effect = RoomPacing.Effect.Resume, Terminal = true)]
    Task<ResumeReceipt> ResumeRoom(CopilotResume input, CancellationToken token);
}

[Skill("EnsembleManagement", "Manage the cast, chats and memberships.", SkillAccess.Private, "env")]
internal interface IEnsembleManagement
{
    [Action("Asynchronously ask a character to handle or set aside pending replies and confirm stopping.")]
    Task<LifecycleRequestReceipt> DisableChatAgent(StopCharacter input, CancellationToken token);

    [Action("Asynchronously ask a stopped character to confirm enabling. Optionally append an EnvAgent message to the notification.")]
    Task<LifecycleRequestReceipt> EnableChatAgent(StartCharacter input, CancellationToken token);
}

[Skill("CopilotReadiness", "Confirm your character is ready for the player character to continue.", SkillAccess.Private, "chat")]
internal interface ICopilotReadiness
{
    [Action("After optional in-story actions, confirm readiness for the active barrierId, even if your character chose silence.")]
    Task<ReadinessReceipt> ReadyForCopilot(ReadinessConfirmation input, CancellationToken token);
}

[Skill("ChatAgentLifecycle", "Confirm a room request to change your availability.", SkillAccess.Private, "chat")]
internal interface IChatAgentLifecycle
{
    [Action("Confirm you have finished or set aside your work and can stop.", Terminal = true)]
    Task<LifecycleReceipt> ConfirmChatAgentStopped(LifecycleConfirmation input, CancellationToken token);

    [Action("Confirm you are ready to be enabled with an empty reply queue.", Terminal = true)]
    Task<LifecycleReceipt> ConfirmChatAgentEnabled(LifecycleConfirmation input, CancellationToken token);
}
