using System.Text.Json.Nodes;

namespace MiniRP.Core;

internal sealed partial class SubagentCoordinator
{
    private readonly Dictionary<string, (string Id, PluginProjectAssets Draft, PluginDevelopmentProject Development)> presetProjects = new(StringComparer.Ordinal);

    internal void BindPresetProject(string preset, string id, PluginProjectAssets draft, PluginDevelopmentProject development)
    {
        lock (gate) presetProjects[preset] = (id, draft, development);
    }

    internal void ClearPresetProject(string preset)
    {
        lock (gate) presetProjects.Remove(preset);
    }

    internal void ClearPresetProjects()
    {
        lock (gate) presetProjects.Clear();
    }

    internal string RequireDevelopmentCaller(JsonObject context, CancellationToken token)
    {
        if (context.GetString("agent") != "preset")
            throw new UnauthorizedAccessException("Plugin development requires the preset agent.");
        var preset = WorkspaceIds.Require(context.GetString("preset"));
        var database = context.GetString("_agent_database");
        if (database.Length > 0)
        {
            var caller = ResolveCaller(context, token);
            if (caller.Role != "preset" || !caller.PresetRoot || caller.Depth != 0 ||
                caller.Preset != preset)
                throw new UnauthorizedAccessException("Plugin development requires the preset agent.");
        }
        else
        {
            var session = context.GetString("session");
            if (session.Length > 0 && session != "preset-" + preset)
                throw new UnauthorizedAccessException("Plugin development requires the preset agent.");
        }
        return preset;
    }

    internal Task<JsonNode?> Develop(JsonObject context, JsonObject args, CancellationToken token)
    {
        var preset = RequireDevelopmentCaller(context, token);
        var database = context.GetString("_agent_database");
        string projectId;
        PluginProjectAssets projectDraft;
        PluginDevelopmentProject projectDevelopment;
        lock (gate)
        {
            if (!presetProjects.TryGetValue(preset, out var project))
                throw new InvalidOperationException("Open or create a project with PluginDev.");
            (projectId, projectDraft, projectDevelopment) = project;
        }
        var selectionPath = database.Length > 0 ? database : PresetDatabase(preset);
        if (File.Exists(selectionPath))
        {
            using var db = MemoryDb.ReadOnly(selectionPath);
            if (PluginProjects.Selected(root, preset, db) != projectId)
                throw new InvalidOperationException("The active plugin project changed. Open the intended project before retrying.");
        }
        if (args.GetString("projectId") is { Length: > 0 } expected && expected != projectId)
            throw new InvalidOperationException("Open the intended plugin project before running this operation.");
        return projectDevelopment.Execute(projectDraft, args.GetString("action"), args, token,
            context.GetString(PluginRuntime.CardPreviewOutput));
    }
}
