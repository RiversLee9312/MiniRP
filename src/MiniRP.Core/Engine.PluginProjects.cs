using System.Text.Json.Nodes;

namespace MiniRP.Core;

public sealed partial class Engine
{
    private readonly SemaphoreSlim pluginDevelopmentGate = new(1);

    private async Task<JsonNode?> DevelopPresetPlugin(JsonObject context, JsonObject args, CancellationToken ct)
    {
        var preset = subagents.RequireDevelopmentCaller(context, ct);
        await pluginDevelopmentGate.WaitAsync(ct);
        try
        {
            var workspace = Workspace;
            if (workspace.PresetId != preset || !sessions.TryGetValue("preset", out var session) || session.Assets is not { } assets)
                throw new InvalidOperationException("The preset project session is unavailable.");
            var action = args.GetString("action");
            if (action == "projectList")
            {
                var selected = PluginProjects.Selected(workspace.Root, preset, session.Db);
                return new JsonArray(PluginProjects.List(workspace.Root, preset).Select(info =>
                    (JsonNode?)DescribeDevelopmentProject(workspace.Root, preset, info, info.Id == selected)).ToArray());
            }
            if (action is "projectOpen" or "projectCreate")
            {
                if (assets.Project?.HasOpenFiles == true)
                    throw new InvalidOperationException("Close every open file in the current plugin project before opening another.");
                var id = action == "projectCreate"
                    ? PluginProjects.Create(workspace.Root, preset, args.GetString("name"))
                    : args.GetString("id");
                var info = PluginProjects.Read(workspace.Root, preset, id)
                    ?? throw new ArgumentException("There is no plugin project with that ID in this preset.");
                PluginProjects.Select(workspace.Root, preset, session.Db, info.Id);
                BindPresetPluginProject(workspace, session, createIfMissing: true);
                return DescribeDevelopmentProject(workspace.Root, preset, info, selected: true);
            }
            EnsureActivePresetProject(context);
            return await subagents.Develop(context, args, ct);
        }
        finally { pluginDevelopmentGate.Release(); }
    }

    private JsonObject DescribeDevelopmentProject(string root, string preset, PluginProjectInfo info, bool selected)
    {
        var description = PluginProjects.Describe(root, preset, info, selected);
        description["installation"] = plugins.DevelopmentStatus("draft-" + info.Id, info.Signer, preset);
        return description;
    }

    private void BindPresetPluginProject(Workspace workspace, AgentSession session, bool createIfMissing)
    {
        var assets = session.Assets;
        if (assets is null) return;
        var preset = workspace.PresetId;
        if (!WorkspaceIds.IsValid(preset)) return;
        assets.EnsureDevelopment = () => EnsurePresetDevelopmentProject(workspace, session);
        PluginProjects.EnsureLegacyRegistered(workspace.Root, preset);
        var stored = PluginProjects.StoredSelection(session.Db);
        if (stored is null)
        {
            if (!createIfMissing) return;
            stored = PluginProjects.Create(workspace.Root, preset, "Plugin project");
            PluginProjects.Select(workspace.Root, preset, session.Db, stored);
        }
        else if (!PluginProjects.IsProjectId(stored))
        {
            if (createIfMissing)
                throw new InvalidDataException("The active plugin project is invalid. Open another project with PluginDev.");
            return;
        }
        var info = PluginProjects.Read(workspace.Root, preset, stored);
        if (info is null)
        {
            if (createIfMissing)
                throw new InvalidDataException("The active plugin project is unavailable. Open another project with PluginDev.");
            return;
        }
        stored = info.Id;
        if (assets.Project is not null && assets.DevelopmentId == stored) return;
        assets.UnbindProject();
        subagents.ClearPresetProject(preset);
        try
        {
            var directory = PluginProjects.ProjectDirectory(workspace.Root, preset, stored);
            var development = new PluginDevelopmentProject(directory, stored, preset, plugins, OnPluginsChanged);
            var draft = assets.BindProject(directory, stored, preset, info.Name, development);
            subagents.BindPresetProject(preset, stored, draft, development);
        }
        catch (Exception error) when (!createIfMissing && error is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            // A damaged or busy project must not block the preset editor or
            // other presets from opening. The project action reports the error.
        }
    }

    private PluginProjectAssets EnsurePresetDevelopmentProject(Workspace workspace, AgentSession session)
    {
        if (!ReferenceEquals(sessions.GetValueOrDefault("preset"), session) || Workspace.PresetId != workspace.PresetId)
            throw new InvalidOperationException("The preset project session is unavailable.");
        BindPresetPluginProject(workspace, session, createIfMissing: true);
        return session.Assets?.Project ??
            throw new InvalidOperationException("The preset session cannot bind a plugin project.");
    }

    private void EnsureActivePresetProject(JsonObject context)
    {
        var preset = context.GetString("preset");
        if (preset.Length == 0 || preset != Workspace.PresetId) return;
        if (!sessions.TryGetValue("preset", out var session) || session.Assets is null) return;
        if (session.Assets.Project is not null && session.Assets.DevelopmentId is { } bound &&
            PluginProjects.Selected(Workspace.Root, preset, session.Db) == bound) return;
        BindPresetPluginProject(Workspace, session, createIfMissing: true);
    }

    private bool TryExecutePluginProjects(JsonObject command)
    {
        var op = command.GetString("op");
        if (op is not ("plugin_projects" or "plugin_project_list" or "plugin_project_create" or "plugin_project_select"
            or "plugin_project_open" or "open_plugin_project")) return false;
        var request = command.GetString("request");
        var preset = command.GetString("preset");
        if (preset.Length == 0) preset = Workspace.PresetId;
        WorkspaceIds.Require(preset);
        if (preset != Workspace.PresetId && !PresetLibrary.Ids(Workspace.Root).Contains(preset, StringComparer.Ordinal))
            throw new ArgumentException("Unknown preset.");
        PluginProjects.EnsureLegacyRegistered(Workspace.Root, preset);
        var create = op == "plugin_project_create";
        var select = op is "plugin_project_select" or "plugin_project_open" or "open_plugin_project";
        AgentSession? session = null;
        var active = preset == Workspace.PresetId && sessions.TryGetValue("preset", out session) && session.Assets is not null;
        string? selected;
        using (var owned = active ? null : new MemoryDb(SessionFiles.PresetDatabase(SessionFiles.PresetDirectory(Workspace.Root, preset))))
        {
            var database = active ? session!.Db : owned!;
            if (create)
            {
                var id = PluginProjects.Create(Workspace.Root, preset, command.GetString("name"));
                PluginProjects.Select(Workspace.Root, preset, database, id);
                selected = id;
                if (active) BindPresetPluginProject(Workspace, session!, false);
            }
            else if (select)
            {
                var id = command.GetString("id");
                if (PluginProjects.Read(Workspace.Root, preset, id) is null)
                    throw new ArgumentException("There is no plugin project with that ID in this preset.");
                PluginProjects.Select(Workspace.Root, preset, database, id);
                selected = PluginProjects.StoredSelection(database);
                if (active) BindPresetPluginProject(Workspace, session!, false);
            }
            else selected = PluginProjects.Selected(Workspace.Root, preset, database);
        }
        EmitPluginProjects(request, preset, selected, create);
        return true;
    }

    private void EmitPluginProjects(string request, string preset, string? selected, bool created = false)
    {
        var items = new JsonArray(PluginProjects.List(Workspace.Root, preset)
            .Select(info => (JsonNode?)PluginProjects.Describe(Workspace.Root, preset, info, info.Id == selected)).ToArray());
        Emit(new()
        {
            ["kind"] = "plugin_projects", ["request"] = request, ["preset"] = preset,
            ["selected"] = selected ?? "", ["created"] = created, ["items"] = items
        });
    }
}
