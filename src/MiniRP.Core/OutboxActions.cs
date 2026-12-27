namespace MiniRP.Core.OutboxContracts;

internal sealed record OutboxListInput();
internal sealed record OutboxTaskInput(string Id);

[Skill(global::MiniRP.Core.OutboxSkill.Name, "Inspect background tasks and task controllers.", SkillAccess.Private,
    "chat", "env", "preset", "copilot", "temporary", "model-help", "media-description", "plugin-generation")]
internal interface IOutbox
{
    [Action("List complete Outbox tasks currently authorized for this session, including live and terminal history.")]
    Task<SkillTask[]> ListTasks(OutboxListInput input, CancellationToken token);

    [Action("Read one complete Outbox task by ID from the current authorized session.")]
    Task<SkillTask> GetTask(OutboxTaskInput input, CancellationToken token);
}
