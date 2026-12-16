namespace MiniRP.Core;

internal sealed record RoomChoice(string Label, string? Description);
internal sealed record RoomDecision(string Question, RoomChoice[] Options);
internal sealed record DecisionReceipt(bool Waiting, string Id, string? Reminder = null);

[Skill("RoomDecisions", "Ask the player to decide before the story continues.", SkillAccess.Private, "env", "copilot")]
internal interface IRoomDecisions
{
    [Action("At a consequential story decision, ask the player a question with two to five options. The room pauses until the player chooses or enters an answer." + RoomPacing.QuestionGuidance, Effect = RoomPacing.Effect.Question)]
    Task<DecisionReceipt> AskQuestion(RoomDecision input, CancellationToken token);
}
