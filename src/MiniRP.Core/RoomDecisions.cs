namespace MiniRP.Core;

internal sealed record RoomChoice(string Label, string? Description);
internal sealed record RoomDecision(string Question, RoomChoice[] Options);
internal sealed record DecisionReceipt(bool Waiting, string Id, string? Reminder = null);

[Skill("RoomDecisions", "Ask the player to decide before the story continues.", SkillAccess.Private, "env", "copilot")]
internal interface IRoomDecisions
{
    [Action("Ask the player a consequential story question with two to five labeled options and optional descriptions. Returns waiting and the question ID. The room pauses until the player selects an option or supplies an answer." + RoomPacing.QuestionGuidance, Effect = RoomPacing.Effect.Question)]
    Task<DecisionReceipt> AskQuestion(RoomDecision input, CancellationToken token);
}
