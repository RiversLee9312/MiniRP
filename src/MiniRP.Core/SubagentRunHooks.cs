namespace MiniRP.Core;

internal sealed record SubagentRunUpdate(string Id, string Run, string Name, string Status, string Result, string? MessageId = null);

[Skill("SubagentRun", "Observe delegated agent runs.", SkillAccess.Private, "preset")]
internal interface ISubagentRun
{
    [Hook("Messages and status updates in the current preset. Match the run ID returned by subagentSpawn or subagentList.")]
    SkillHook<SubagentRunUpdate[]> RunUpdates { get; }
}
