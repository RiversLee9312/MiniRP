using System.Text.Json.Nodes;

namespace MiniRP.Core;

internal sealed partial class SubagentCoordinator
{
    private static readonly bool SubagentOutboxSourceRegistered = RegisterSubagentOutboxSource();

    internal static void EnsureOutboxSource() => _ = SubagentOutboxSourceRegistered;

    private static bool RegisterSubagentOutboxSource()
    {
        if (AgentOutbox.SourceDefinition(AgentOutbox.SourceSubagent) is null)
            AgentOutbox.RegisterSource(new OutboxSourceDefinition(
                AgentOutbox.SourceSubagent,
                ValueTask: true,
                Authorize: static (context, record) => SubagentTaskAuthorized(context, record),
                StateSchema: (JsonObject)SubagentRunSkill.StateSubagentSpawn.Schema.DeepClone(),
                Kind: "subagent"));
        return true;
    }

    private static bool SubagentTaskAuthorized(OutboxCallContext context, OutboxTaskRecord record)
    {
        if (record.Owner != context.Owner || record.Session != context.SessionId) return false;
        if (!SupportsAgent(context.Session.Template.Role)) return false;
        var currentPreset = CurrentPreset(context.Session);
        var recordedPreset = record.Raw.GetString("preset");
        if (!WorkspaceIds.IsValid(currentPreset)) return false;
        if (recordedPreset.Length > 0) return recordedPreset == currentPreset;
        return (record.Legacy || record.Raw.GetBoolean("legacy_migrated")) &&
            LegacyWorkerProfileExists(context.Db.Path, currentPreset, record.WorkerId);
    }

    private static string CurrentPreset(AgentSession session)
    {
        var preset = session.HookPreset();
        if (preset.Length > 0) return preset;
        if (session.HookRoom is { PresetId.Length: > 0 } room) return room.PresetId;
        if (session.Db.Path is not { Length: > 0 } path || path == ":memory:") return "";
        var parts = Path.GetFullPath(path).Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar],
            StringSplitOptions.RemoveEmptyEntries);
        for (var index = 0; index + 2 < parts.Length; index++)
            if (parts[index] is "preset_sessions" or "conversations" && WorkspaceIds.IsValid(parts[index + 1]))
                return parts[index + 1];
        return "";
    }

    private static JsonObject EncodeSubagentState(SubagentOutput output)
    {
        var encoded = SubagentRunSkill.StateSubagentSpawn.Write(output);
        return encoded is JsonObject state ? state : throw new InvalidOperationException("The Subagent state could not be encoded.");
    }

    private static JsonObject SubagentInitialState(string id, string run, string name) =>
        EncodeSubagentState(new SubagentOutput(id, run, name, "running", ""));

    private static JsonObject SubagentTerminalState(string id, string run, string name, string status, string result) =>
        EncodeSubagentState(new SubagentOutput(id, run, name, status, result));

    private JsonObject SubagentTaskWire(string run)
    {
        var definition = AgentOutbox.SourceDefinition(AgentOutbox.SourceSubagent) ??
            throw new InvalidOperationException("The subagent task source is unavailable.");
        var task = new SkillValueTask<SubagentController, SubagentOutput>(SkillTaskContract.Wire(
            run, definition.PublicKind, "running", true,
            definition.StateSchema ?? throw new InvalidOperationException("The subagent task State schema is unavailable."),
            AgentOutbox.ControllerDescriptor(definition)));
        return task.ToWire();
    }
}
