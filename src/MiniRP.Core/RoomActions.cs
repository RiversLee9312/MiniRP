using System.Text.Json.Nodes;

namespace MiniRP.Core;

internal sealed record RoomPost(string Chat, string Text, AssetURL[]? Attachments);
internal sealed record PlayerPost(string Text, string Audience, string? Chat, string? To, AssetURL[]? Attachments);
internal sealed record AgentMail(string To, string Text, AssetURL[]? Attachments);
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
internal sealed record MailReceipt(bool Accepted, string Id, string To, string? Run = null)
{
    internal static MailReceipt From(JsonObject result) => new(result.GetBoolean("accepted"), result.GetString("id"),
        result.GetString("to"), result["run"] is JsonValue run && run.TryGetValue<string>(out var id) ? id : null);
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
internal sealed record LifecycleRequestReceipt(string Request, string Participant, bool Accepted, string Lifecycle, string Requested,
    string Status, string? Error = null);
internal sealed record LifecycleRequest(string Request);

[Skill("EnsembleChats", "Read your chats and send messages as your character.", SkillAccess.Private, "chat", "env", "copilot")]
internal interface IEnsembleChats
{
    [Action("Show the player a consequential story question with two to five options. Both pause types show it to the player. Set pauseType to visible to notify other agents or invisible to pause without notifying them. Use the returned controller to waitForAnswer, then proceed to release this pause, or cancel the question.", Effect = RoomPacing.Effect.Question, Attachments = false)]
    Task<SkillTask<QuestionController>> AskQuestion(AskQuestionInput input, CancellationToken token);

    [Action("Post your character's text to an authorized chat ID. Include authorized Asset URLs in attachments to share them. Returns sent and available chat or message IDs. Room pacing and membership can reject the post.", Effect = RoomPacing.Effect.Post, Communication = true, Attachments = true)]
    Task<PostReceipt> ChatSend(RoomPost input, CancellationToken token);

    [Action("Send private text to an authorized agent address in to. Optional attachments grant read access to the recipient. Returns accepted, id and to when the inbox accepts the message; delivery may be processed later.", Effect = RoomPacing.Effect.Story, Communication = true, Attachments = true)]
    Task<MailReceipt> SendMessage(AgentMail input, CancellationToken token);

    [Action("Join the specified chat in a single-threaded group, leaving the previous chat in that group. Optional note describes the move. Returns changed, chat and an available event ID. Invalid membership changes fail.", Effect = RoomPacing.Effect.Story)]
    Task<MoveReceipt> ChatJoin(ChatMovement input, CancellationToken token);

    [Action("Leave the specified single-threaded chat you currently occupy. Optional note describes the departure. Returns changed, chat and an available event ID.", Effect = RoomPacing.Effect.Story)]
    Task<MoveReceipt> ChatLeave(ChatMovement input, CancellationToken token);
}

[Skill("PlayerChats", "Play the player character and ask for important decisions.", SkillAccess.Private, "copilot")]
internal interface IPlayerChats
{
    [Action("Speak as the player. Set audience to scene and chat to a shared chat ID, or private and to to one character ID. Optional attachments are shared with that audience. Returns sent and available IDs. If no private route exists, keep the message private to the player.", Effect = RoomPacing.Effect.Post, Communication = true, Attachments = true)]
    Task<PostReceipt> ChatSend(PlayerPost input, CancellationToken token);

    [Action("Show a shared chat where the player is present. Returns shown and chat. This changes the camera only; membership is unchanged.", Effect = RoomPacing.Effect.Story)]
    Task<CameraReceipt> ShowChat(ChatTarget input, CancellationToken token);

    [Action("Show a private update of up to 1,200 characters. Include responseId when handling input. Temporary style can be replaced immediately. Detailed style gives the player reading time. Outside a response, empty text clears the status. Returns updated.", Effect = RoomPacing.Effect.Status)]
    Task<StatusReceipt> UpdateCopilotStatus(CopilotUpdate input, CancellationToken token);

    [Action("Finish handling player input with its responseId after any updates and optional post. Returns resumed and waitingForCharacters. The room resumes after reading time and enabled characters confirm readiness. Call before waiting or asking another question.", Effect = RoomPacing.Effect.Resume, Terminal = true)]
    Task<ResumeReceipt> ResumeRoom(CopilotResume input, CancellationToken token);
}

[Skill("EnsembleManagement", "Enable or disable a character. Use the request ID to observe the change. A paused room can defer the change.", SkillAccess.Private, "env")]
internal interface IEnsembleManagement
{
    [Action("Request that the participant finish or set aside pending replies and stop. Returns a request ID.")]
    Task<LifecycleRequestReceipt> DisableChatAgent(StopCharacter input, CancellationToken token);

    [Action("Request that the stopped participant become enabled. Optional guidance is delivered after confirmation.")]
    Task<LifecycleRequestReceipt> EnableChatAgent(StartCharacter input, CancellationToken token);

    [Action("Observe one lifecycle request by ID through its final state.", StateFlow = true)]
    IAsyncEnumerable<LifecycleRequestReceipt> WatchLifecycle(LifecycleRequest input, CancellationToken token);

    [Action("Wait for a lifecycle request to finish or be deferred. Cancelling the wait leaves the request intact.")]
    Task<LifecycleRequestReceipt> WaitLifecycle(LifecycleRequest input, CancellationToken token);

    [Action("Request cancellation before a character has confirmed its lifecycle change.")]
    Task<CancelReceipt> CancelLifecycle(LifecycleRequest input, CancellationToken token);
}

[Skill("CopilotReadiness", "Confirm your character is ready for the player character to continue.", SkillAccess.Private, "chat")]
internal interface ICopilotReadiness
{
    [Action("Confirm readiness for the active barrierId after optional in-story actions, even if the character chose silence. Returns ready. Use the barrier ID supplied by the room.")]
    Task<ReadinessReceipt> ReadyForCopilot(ReadinessConfirmation input, CancellationToken token);
}

[Skill("ChatAgentLifecycle", "Confirm a room request to change your availability.", SkillAccess.Private, "chat")]
internal interface IChatAgentLifecycle
{
    [Action("Confirm the pending stop request after finishing or setting aside your work. Returns confirmed and ends this lifecycle turn.", Terminal = true)]
    Task<LifecycleReceipt> ConfirmChatAgentStopped(LifecycleConfirmation input, CancellationToken token);

    [Action("Confirm the pending enable request when ready with an empty reply queue. Returns confirmed and ends this lifecycle turn.", Terminal = true)]
    Task<LifecycleReceipt> ConfirmChatAgentEnabled(LifecycleConfirmation input, CancellationToken token);
}
