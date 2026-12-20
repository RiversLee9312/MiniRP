namespace MiniRP.Core;

internal sealed record SubagentRunUpdate(string Id, string Run, string Name, string Status, string Result);
internal sealed record SubagentRunRequest(string Run);

[Skill("SubagentRun", "Observe delegated agent runs.", SkillAccess.Private, "preset")]
internal interface ISubagentRun
{
    [Action("Request cancellation of a delegated run. A completed report stays available by ID.")]
    Task<CancelReceipt> CancelRun(SubagentRunRequest input, CancellationToken token);

    [Action("Observe one delegated run through its terminal report.", StateFlow = true)]
    IAsyncEnumerable<SubagentRunUpdate> WatchRun(SubagentRunRequest input, CancellationToken token);
}
