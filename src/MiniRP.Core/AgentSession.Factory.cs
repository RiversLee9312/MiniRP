using System.Text.Json.Nodes;

namespace MiniRP.Core;

public sealed partial class AgentSession
{
    private enum PluginAccess { Scoped, None }

    private sealed record Profile(string Name, PluginAccess Plugins = PluginAccess.Scoped,
        bool Cards = false, bool InteractiveUi = false, bool Memory = true, bool FollowUp = true, bool BackgroundMessages = false,
        Func<string, string>? LanguageGuidance = null, bool InlineMedia = false, bool DeferCheckpoint = false);

    // Host privileges are determined by the validated role. A template name
    // or an instruction string can never grant additional permissions.
    private static Profile RolePolicy(AgentTemplate template) => template.Role switch
    {
        "chat" => new Profile("ChatAgent", Cards: true, InteractiveUi: true),
        "copilot" => new Profile("CopilotAgent", Cards: true, InteractiveUi: true, DeferCheckpoint: true),
        "env" => new Profile("EnvAgent", Cards: true),
        "preset" => new Profile("PresetAgent", Cards: true, BackgroundMessages: true, LanguageGuidance: PresetAgent.LanguageGuidance),
        "temporary" => new Profile("TemporaryAgent", LanguageGuidance: SubagentCoordinator.WorkerLanguageGuidance),
        "model-help" => new Profile("TemporaryAgent", PluginAccess.None, Memory: false, FollowUp: false),
        "media-description" => new Profile("MediaDescriptionAgent", PluginAccess.None, Memory: false, FollowUp: false, InlineMedia: true),
        "plugin-generation" => new Profile("PluginGeneration", PluginAccess.None, Memory: false, FollowUp: false),
        _ => throw new ArgumentException("Unknown agent role.", nameof(template))
    };

    private sealed record Bindings(Func<Provider, Action<JsonObject>, string, MediaDescriptions?, IEnumerable<AgentSkill>> Skills,
        AgentAssets? Assets, Func<string> OpenUi, Func<string> Locale,
        string? CheckpointRoot = null, Func<Provider, string, MediaDescriptions?>? DescribeMedia = null);

    private AgentSession OpenCheckpointBranch(string database, ModelClient model, JsonArray history, string guide,
        string locale, Action<string>? reasoning) =>
        new AgentSession(Template,
            database, model, (item, _) =>
            {
                if (item.GetString("kind") == "delta" && item.GetString("type") == "reasoning")
                    reasoning?.Invoke(item.GetString("text"));
            }, null, _ => new((_, _, _, _) => [], null, () => "", () => locale), checkpoint: true)
        {
            history = history,
            ForegroundToken = ForegroundToken,
            // The parent's previous checkpoint, if any, stays in the historical data messages.
            instructionState = new() { ["base"] = guide },
            Summary = ""
        };

    /// <summary>Resolves role permissions and attaches every session to the same runtime.</summary>
    internal sealed class Factory(HostPort port, PluginRuntime? plugins, string? attachmentRoot, Func<string> openUi,
        Func<Workspace>? workspace = null, AgentContainer.Rooms? containers = null, Func<bool>? curlAvailable = null,
        AgentContainer.Rooms? presetContainers = null, Func<string?>? requestedLocale = null, Func<bool>? mediaAvailable = null,
        Func<(Provider? Image, Provider? Audio)>? descriptionModels = null)
    {
        private readonly object foregroundGate = new();
        private CancellationTokenSource foreground = new();
        private bool visible = true;
        internal CancellationToken ForegroundToken()
        {
            lock (foregroundGate) return visible ? foreground.Token : new CancellationToken(canceled: true);
        }

        internal void SetForeground(bool visible, bool keepActiveRuns = false)
        {
            CancellationTokenSource? expired = null;
            lock (foregroundGate)
            {
                this.visible = visible;
                if (visible && foreground.IsCancellationRequested)
                {
                    expired = foreground;
                    foreground = new();
                }
                else if (!visible && !keepActiveRuns) _ = foreground.CancelAsync();
            }
            expired?.Dispose();
        }

        // These two roles are created directly by a package. Neither the current
        // workspace nor an upstream Harness execution is their authority.
        internal AgentSession OpenForPlugin(PluginPackage package, string role, Func<Provider> provider, JsonObject context)
        {
            if (plugins is null || role is not ("temporary" or "plugin-generation"))
                throw new UnauthorizedAccessException("This role cannot be created by a plugin.");
            plugins.RequireScope(package, context.GetString("preset"));
            var group = PrincipalGroup.Plugin(package);
            var session = Open(AgentTemplate.BuiltIn(role), ":memory:", provider, () => context, _ => { });
            session.CreatorGroup = () => group;
            return session;
        }

        public AgentSession Open(AgentTemplate template, string database, Func<Provider> provider, Func<JsonObject> context,
            Action<JsonObject> emit, Func<IEnumerable<AgentSkill>>? skills = null, Func<string, bool>? canReadChat = null,
            TurnInbox? inbox = null, Workspace? presetWorkspace = null, MemoryDb? sharedAssets = null, string? delegatedLocale = null,
            Workspace? conversationWorkspace = null, bool followAssignment = true) =>
            Open(template, database, provider, context, (item, _) => emit(item), skills, canReadChat, inbox, presetWorkspace,
                sharedAssets, delegatedLocale, conversationWorkspace, followAssignment);

        public AgentSession Open(AgentTemplate template, string database, Func<Provider> provider, Func<JsonObject> context,
            Action<JsonObject, SessionModelInfo?> emit, Func<IEnumerable<AgentSkill>>? skills = null, Func<string, bool>? canReadChat = null,
            TurnInbox? inbox = null, Workspace? presetWorkspace = null, MemoryDb? sharedAssets = null, string? delegatedLocale = null,
            Workspace? conversationWorkspace = null, bool followAssignment = true, Func<JsonObject, string>? characterInstructions = null)
        {
            var role = template.Role;
            var policy = RolePolicy(template);
            var repairing = role == "preset" && presetWorkspace?.UpgradeRequired == true;
            var model = new ModelClient(port, provider, attachmentRoot);
            var result = new AgentSession(template, database, model, emit, inbox, session =>
            {
                if ((role is "chat" or "copilot" or "preset") && database != ":memory:") AgentContainer.RecoverJobs(session.Db);
                var scoped = !repairing && policy.Plugins == PluginAccess.Scoped;
                var assetDb = sharedAssets ?? session.Db;
                var presetResearch = presetWorkspace is null ? null : new PresetResearch(presetWorkspace, assetDb,
                    () => plugins?.WakeLocalFlows(presetWorkspace.PresetId));
                // Legacy plugin workers keep their own grants and files as read-only
                // history; opening the preset session must not inherit old plugin access.
                var assetWorkspace = conversationWorkspace is null ? workspace : () => conversationWorkspace;
                var assets = plugins is not null && attachmentRoot is not null
                    ? new AgentAssets(plugins, assetDb, attachmentRoot, context, role == "preset" ? null : assetWorkspace,
                        presetResearch, protectDraftAssets: role == "preset", role: role,
                        templateWorkspace: presetWorkspace ?? conversationWorkspace, sessionDb: session.Db) : null;
                MediaDescriptions? DescribeMedia(Provider selected, string locale)
                {
                    if (assets is null || policy.Plugins == PluginAccess.None || descriptionModels is null) return null;
                    var (image, audio) = descriptionModels();
                    return image is null && audio is null ? null : new(port, attachmentRoot!, selected, image, audio, locale,
                        model => Open(AgentTemplate.BuiltIn("media-description"), ":memory:", () => model, () => new(), _ => { }, delegatedLocale: locale));
                }
                IEnumerable<AgentSkill> ResolveSkills(Provider selected, Action<JsonObject> attach, string locale,
                    MediaDescriptions? descriptions)
                {
                    AgentSkill? manual = null;
                    var persistent = database != ":memory:";
                    if (assets is not null && policy.Plugins != PluginAccess.None)
                    {
                        var commands = new AgentAssetCommand(port, assets, Path.GetDirectoryName(attachmentRoot!)!);
                        if (persistent && curlAvailable?.Invoke() == true) yield return commands.Curl(role);
                        if (mediaAvailable?.Invoke() == true)
                        {
                            yield return commands.Media("ffmpeg", persistent, role);
                            yield return commands.Media("ffprobe", persistent, role);
                        }
                    }
                    AgentContainer? linuxWorkspace = null;
                    var container = role switch { "chat" or "copilot" => containers, "preset" => presetContainers, _ => null };
                    if (container is not null && assets is not null && database != ":memory:")
                    {
                        var owner = context();
                        var preset = owner.GetString("preset");
                        var room = role == "preset" ? preset : owner.GetString("room", owner.GetString("chat"));
                        if (!owner.GetBoolean("_private_ensemble_dm") && WorkspaceIds.IsValid(preset) && WorkspaceIds.IsValid(room))
                            linuxWorkspace = new AgentContainer(container, assets, session.Db, preset, room,
                                presetWorkspace is null ? null : assetDb.Path, () =>
                                {
                                    session.Inbox?.SignalInput();
                                    plugins?.WakeLocalFlows(preset);
                                });
                    }
                    if (plugins is not null && policy.Plugins != PluginAccess.None)
                    {
                        var environment = (JsonObject)context().DeepClone();
                        environment["locale"] = locale;
                        foreach (var skill in plugins.Skills(role, environment, builtInOnly: !scoped,
                                     assets: assets, showCard: policy.Cards ? session.ShowCard : null, provider: selected, attach: attach,
                                     sessionInfo: () => session.sessionInfo, manageAssets: persistent, descriptions: descriptions,
                                      workspace: linuxWorkspace?.Workspace.ForPlugin(session), agentDatabase: persistent ? session.Db : null))
                            if (skill.Name == AgentLibrary.Name) manual = skill;
                            else yield return skill;
                    }
                    if (plugins is not null && assets is not null)
                        yield return new AgentLibrary(plugins, role).Skill(manual, dataLibrary: assets.DirectFactsLibrary);
                    if (linuxWorkspace is not null) yield return linuxWorkspace.Skill(role);
                    if (skills is not null)
                        foreach (var skill in skills()) yield return skill;
                }
                return new(ResolveSkills,
                    assets, () => policy.InteractiveUi ? openUi() : "",
                    () => AgentLanguage.Normalize(delegatedLocale) ?? AgentLanguage.Normalize(requestedLocale?.Invoke()) ??
                        AgentLanguage.Normalize(session.Db.Get(LocaleKey)) ?? AgentLanguage.Normalize(context().GetString("locale")) ?? AgentLanguage.Default,
                    attachmentRoot is null ? null : Path.Combine(Path.GetDirectoryName(attachmentRoot)!, "checkpoint-runs"), DescribeMedia);
            });
            if (!repairing && followAssignment && (presetWorkspace ?? conversationWorkspace) is { } templateOwner)
                result.AssignedTemplate = async token =>
                {
                    // Publication swaps the active workspace config. Bind the role and
                    // the template assignment from the same runnable snapshot for the turn.
                    var config = templateOwner.Config;
                    var character = characterInstructions?.Invoke(config);
                    return (await AgentTemplate.Assigned(role, templateOwner, config, plugins, token), character);
                };
            if (database != ":memory:" && (presetWorkspace ?? conversationWorkspace ?? workspace?.Invoke()) is { } traceOwner)
            {
                var relative = Path.GetRelativePath(traceOwner.Root, database);
                if (!Path.IsPathRooted(relative) && !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal))
                    result.traceDatabase = relative.Replace(Path.DirectorySeparatorChar, '/');
            }
            if ((presetWorkspace ?? conversationWorkspace ?? workspace?.Invoke()) is { } creator &&
                WorkspaceIds.IsValid(creator.PresetId))
            {
                var owner = creator.PresetId;
                result.CreatorGroup = () =>
                {
                    if (creator.PresetId != owner || context().GetString("preset", owner) != owner) return null;
                    try { return PrincipalGroup.FromPreset(owner, creator.Config); }
                    catch (InvalidDataException) { return null; } // An invalid legacy declaration must remain repairable.
                };
            }
            result.ForegroundToken = ForegroundToken;
            if (!repairing && policy.Plugins != PluginAccess.None)
            {
                result.HookBus = plugins;
                result.HookPreset = conversationWorkspace is null ? () => context().GetString("preset") : () => conversationWorkspace.PresetId;
                // A room session has a fixed participant identity. Subscription
                // authorization must not acquire its room gate under PackageGate.
                if (conversationWorkspace is not null && role is "chat" or "copilot")
                    result.HookParticipant = context().GetString("participant");
                result.HookRoom = conversationWorkspace;
            }
            if (role is "chat" or "copilot" or "env")
                result.Pacing = conversationWorkspace?.Pacing;
            result.PacingRole = role;
            result.RunsWhileRoomPaused = role == "env";
            return result;
        }
    }
}
