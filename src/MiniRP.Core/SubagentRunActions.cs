namespace MiniRP.Core;

internal sealed record SubagentOutput(string Id, string Run, string Name, string Status, string Result);
internal interface SubagentController { }
internal sealed record SubagentSpawnRequest(AssetURL Template, string Name, string Message);

// Internal compatibility shapes for legacy child receipts and old Flow records.
// New task history and public task State use SubagentOutput.
internal sealed record SubagentRunUpdate(string Id, string Run, string Name, string Status, string Result);
internal sealed record SubagentRunRequest(string Run);

[Skill("SubagentRun", "Internal typed delegated-run state contract.", SkillAccess.Private, "preset", "chat", "env", "copilot", "temporary")]
internal interface ISubagentRun
{
    [Action("Start a session-private delegated run and return its ValueTask controller and SubagentOutput State.")]
    Task<SkillValueTask<SubagentController, SubagentOutput>> SubagentSpawn(SubagentSpawnRequest input, CancellationToken token);

    [Action("Request cancellation of a delegated run. A completed report stays available by ID.")]
    Task<CancelReceipt> CancelRun(SubagentRunRequest input, CancellationToken token);

    [Action("Observe one delegated run through its terminal report.", StateFlow = true)]
    IAsyncEnumerable<SubagentRunUpdate> WatchRun(SubagentRunRequest input, CancellationToken token);
}
