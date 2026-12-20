using System.Collections.Concurrent;
using System.Text.Json.Nodes;

namespace MiniRP.Core;

/// <summary>Coordinates serialized workspace changes; platform I/O replies never wait in that queue.</summary>
public sealed partial class Engine : IAsyncDisposable
{
    private readonly EngineEventQueue events = new();
    private readonly WorkspaceCommandQueue commands;
    private readonly CancellationTokenSource lifetime = new();
    private readonly Dictionary<string, AgentSession> sessions = new(StringComparer.Ordinal);
    private readonly Dictionary<string, JsonObject> trace = new(StringComparer.Ordinal);
    private readonly object presetTraceGate = new();
    private readonly Dictionary<string, WeakReference<PresetConversation>> presetTraces = new(StringComparer.Ordinal);
    private readonly Task worker;
    private TurnInbox? inbox;
    private string operationEnsembleChat = "";
    private readonly AsyncLocal<string?> operationLocale = new();
    private readonly AsyncLocal<string?> operationWebClient = new();
    private readonly AsyncLocal<WorkspaceCommandQueue.Operation?> workspaceOperation = new();
    private string activeWebClient = "";
    private sealed record Routing(Provider Default, JsonObject Agents, JsonObject Settings)
    {
        public Provider For(string role) => Agents[role] is JsonObject value
            ? Provider.From(value)
            : role switch { "plugin" => For("preset"), "copilot" => For("chat"), _ => Default };
        public (Provider? Image, Provider? Audio) DescriptionModels => (Optional("image_description"), Optional("audio_description"));

        internal Provider? Optional(string role) =>
            Agents[role] is JsonObject value && Provider.From(value) is { Url.Length: > 0, Model.Length: > 0 } provider
                ? provider with { DescribeImages = false, DescribeAudio = false } : null;
    }

    private Task<WorkspaceCatalog> catalog;
    private readonly string attachmentRoot;
    private readonly bool seedDefaultPreset;
    private Routing routing = new(Provider.From(new()), new(), new());
    private Routing turnRouting;
    private ChatAgent? chat;
    private SearchAgent? search;
    private EnvAgent? environment;
    private PresetAgent? presets;
    private PresetConversation? presetConversation;
    private readonly AgentSession.Factory agentSessions;
    private readonly ModelHelpCoordinator modelHelp;
    private readonly PluginHostCommands pluginCommands;
    private readonly WebPresentation webPresentation = new();
    private readonly PluginEventBridge pluginEvents;
    private readonly HostAssetRequests hostAssets;
    private readonly TemporaryPluginSessions temporarySessions;
    private readonly DisplayAssetRegistry displayAssets;
    private readonly TranscriptProjection transcriptProjection;
    private readonly AgentContainer.Rooms containers;
    private readonly AgentContainer.Rooms presetContainers;
    private bool curlAvailable;
    private bool mediaAvailable;
    private readonly SubagentCoordinator subagents;

    public Workspace Workspace
    {
        get; private set;
    }
    public HostPort Port
    {
        get;
    }
    public ModelClient Model
    {
        get;
    }

    public Engine(string root, bool seedDefaultPreset = true) : this(root, seedDefaultPreset, TimeProvider.System) { }

    internal Engine(string root, bool seedDefaultPreset, TimeProvider clock, string preferredPreset = "")
    {
        this.seedDefaultPreset = seedDefaultPreset;
        WorkspaceIdMigration.Run(Path.GetFullPath(root));
        Workspace = new(root, seedDefaultPreset);
        var initialPreset = Workspace.InitialPreset(preferredPreset);
        if (initialPreset.Id.Length > 0) Workspace.UsePreset(initialPreset.Id);
        attachmentRoot = Path.Combine(Workspace.Root, "attachments");
        var initialWorkspace = Workspace;
        catalog = Task.Run(() => new WorkspaceCatalog(initialWorkspace));
        commands = new(lifetime.Token);
        Port = new(Emit, lifetime.Token)
        {
            RunStateChanged = (run, status) => Emit(new()
            {
                ["kind"] = "run_state", ["run"] = run.Id, ["session"] = run.SessionId, ["status"] = status
            })
        };
        plugins = new(Workspace.Root, Port, Emit, PluginApi, stateChanged: change =>
            Dispatch(new() { ["op"] = "_plugin_state_changed", ["change"] = change.DeepClone() }))
        {
            EmbeddingProvider = () => Volatile.Read(ref routing).Optional("embedding"),
            WorkspaceQueueBlocked = context => commands.Active is { } active && context.GetString("_workspace_command") == active.Id
        };
        Workspace.UpgradePlugins = plugins;
        displayAssets = new(plugins);
        hostAssets = new(plugins, displayAssets, () => Workspace, PluginEnvironment, Emit, lifetime.Token,
            async command => ChatAvatars.Open(await catalog, Workspace, ensemble, plugins, command));
        pluginCommands = new(plugins, () => Workspace.PresetId, PluginEnvironment, change => RefreshCards(change), Emit);
        pluginEvents = new(plugins, () => Workspace.PresetId, PluginEnvironment);
        transcriptProjection = new(() => Workspace, () => activeEnsembleChat,
            (block, conversation, fallback, scope, locale) => LoadBlock(block, conversation, fallback, scope, locale));
        plugins.AgentHookPublished += (preset, _) =>
        {
            QueuePresetNotifications(preset);
            if (Workspace.PresetId != preset) return;
            Volatile.Read(ref roomAgentMail)?.WakeAll();
            Volatile.Read(ref roomActivity)?.WakeAll(checkIdle: false);
            Volatile.Read(ref copilot)?.Wake();
        };
        turnRouting = routing;
        containers = new(Port, Workspace.Root);
        presetContainers = new(Port, Workspace.Root);
        agentSessions = new(Port, plugins, attachmentRoot, () => (roomMailTurn.Value?.Routing ?? turnRouting).Settings.GetString("android_open_ui"), () => Workspace, containers,
            () => curlAvailable, presetContainers, () => operationLocale.Value, () => mediaAvailable,
            () => Volatile.Read(ref routing).DescriptionModels);
        temporarySessions = new(plugins, agentSessions, () => Volatile.Read(ref routing).For("chat"), RequireText, PageMessages);
        modelHelp = new(agentSessions, () => Volatile.Read(ref routing).For("chat"), RequireText, Emit, lifetime.Token);
        subagents = new(Workspace.Root, agentSessions, plugins, role => Volatile.Read(ref routing).For(role),
            (world, agent, trace) => CreatePageSource(world, SessionFiles.PresetDirectory(world.Root, world.PresetId), owner: agent, workerTrace: trace, presetTask: true),
            () =>
            {
                pluginCommands.EmitPluginList();
                pluginCommands.EmitPluginSettings();
            }, SubagentCompleted,
            lifetime.Token);
        plugins.SubagentRuns = subagents;
        Model = new(Port, () => Volatile.Read(ref routing).Default);
        Dispatch(new() { ["op"] = "plugins_start" });
        commands.RequestMaintenance();
        worker = Task.Run(async () =>
        {
            try
            {
                var invalidRooms = await MigrateStorage(lifetime.Token);
                lifetime.Token.ThrowIfCancellationRequested();
                Emit(new()
                {
                    ["kind"] = "ready",
                    ["invalid_rooms"] = invalidRooms,
                    ["preset"] = initialPreset.Id,
                    ["preset_name"] = initialPreset.Name,
                    ["upgrade_required"] = Workspace.UpgradeRequired,
                    ["config"] = Workspace.Config.DeepClone(),
                    ["catalog"] = Provider.Catalog()
                });
                await commands.Run(ProcessCommand, MaintainStorage);
            }
            catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        });
    }

    private TaskCompletionSource? retryMigration;

    private async Task<int> MigrateStorage(CancellationToken token)
    {
        while (true)
        {
            var total = 0;
            void Report(int completed, int count, int failed)
            {
                total = count;
                Emit(new() { ["kind"] = "storage_migration", ["completed"] = completed,
                    ["total"] = total, ["failed"] = failed });
            }
            int failures;
            int invalidRooms = 0;
            try
            {
                failures = await ConversationStorage.MigrateAsync(Workspace.Root,
                    (completed, count) => Report(completed, count, 0), token,
                    () => Interlocked.Increment(ref invalidRooms));
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                failures = 1;
            }
            try { readyCatalog = await catalog; }
            catch (Exception) when (catalog.IsFaulted) { failures++; }
            if (failures == 0)
            {
                if (total > 0) Report(total, total, 0);
                return invalidRooms;
            }
            var retry = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            Volatile.Write(ref retryMigration, retry);
            Report(total, total, failures);
            try { await retry.Task.WaitAsync(token); }
            finally { Volatile.Write(ref retryMigration, null); }
            if (catalog.IsFaulted) catalog = Task.Run(() => new WorkspaceCatalog(Workspace));
        }
    }

    public JsonArray Poll()
    {
        var batch = new JsonArray();
        while (batch.Count < 100 && events.TryDequeue(out var item))
        {
            batch.AddNode(item);
        }
        return batch;
    }

    internal bool WaitForEvents() => events.Wait();

    internal void StopWaitingForEvents() => events.StopWaiting();

    private void Emit(JsonObject item) => Emit(item, null);

    private void Emit(JsonObject item, SessionModelInfo? sessionInfo)
    {
        var kind = item.GetString("kind");
        if (kind is "error" or "models_error" or "plugin_error") InterfaceError.Describe(item);
        else if (kind == "copilot_state") InterfaceError.Describe(item, field: "notice");
        if (WebHistory)
        {
            if (kind is "home" or "loaded" or "preset_opened" or "ensemble_chat_loaded" or "room_loading")
            {
                var client = operationWebClient.Value ?? Volatile.Read(ref activeWebClient);
                if (client.Length > 0) item["web_client"] = client;
            }
            if (kind is "generating" or "user" or "system" or "delta" or "context_trace" or "tool_start" or "tool_end" or
                "open_ui_delta" or "open_ui_end" or "open_ui_card" or "plugin_agent_status" or "reply_end" or "turn_end")
            {
                item["preset"] ??= Workspace.PresetId;
                item["chat"] ??= Workspace.ChatId;
            }
        }
        item.Remove("_request_block");
        var visibleEvent = ToolTraceEvent(item, Workspace.PresetId);
        if (WebHistory && webPresentation.HasLocales && !item.ContainsKey("web_client"))
        {
            if (kind == "plugins")
            {
                visibleEvent = (JsonObject)item.DeepClone();
                webPresentation.AddLocales(visibleEvent, locale => new() { ["items"] = plugins.List(locale) });
            }
            else if (kind == "plugin_settings")
            {
                visibleEvent = (JsonObject)item.DeepClone();
                var preset = item.GetString("preset", Workspace.PresetId);
                webPresentation.AddLocales(visibleEvent, locale => new() { ["items"] = plugins.Settings(preset, locale) });
            }
            else if (kind == "open_ui_card" && item["plugin_card"] is JsonObject reference)
            {
                visibleEvent = (JsonObject)item.DeepClone();
                AddCardLocales(visibleEvent, reference);
            }
        }
        events.Enqueue(visibleEvent);
        if (item.ContainsKey("asset_links") || item.ContainsKey(RunTraceJournal.Database))
        {
            var visible = (JsonObject)item.DeepClone();
            visible.Remove("asset_links");
            visible.Remove(RunTraceJournal.Database);
            visible.Remove(RunTraceJournal.Call);
            pluginEvents.Publish(visible, sessionInfo);
        }
        else pluginEvents.Publish(item, sessionInfo);
    }

    private void RequireChat(JsonObject command)
    {
        if (command.GetString("chat") is { Length: > 0 } target && target != Workspace.ChatId)
            throw new InvalidOperationException("The conversation has changed.");
    }

    private void RequireActiveChat(JsonObject command)
    {
        RequireChat(command);
        if (Workspace.ChatId.Length == 0) throw new InvalidOperationException("Choose a chat first.");
    }

    private void EnsurePresetSelected()
    {
        if (Workspace.PresetId.Length == 0) throw new InvalidOperationException("Select a preset first.");
    }

    private void RequirePreset(JsonObject command)
    {
        if (command.GetString("preset") is { Length: > 0 } target && target != Workspace.PresetId)
            throw new InvalidOperationException("The preset has changed.");
    }

    private void RequireAgent(JsonObject command, string role)
    {
        if (role == "preset")
        {
            RequireChat(command);
            RequirePreset(command);
            EnsurePresetSession();
        }
        else RequireActiveChat(command);
    }

    private async Task EmitConfig()
    {
        Emit(new() { ["kind"] = "preset_config", ["preset"] = Workspace.PresetId, ["upgrade_required"] = Workspace.UpgradeRequired, ["config"] = Workspace.Config.DeepClone() });
        await SyncCopilot();
    }

    private void EmitWorldChanged(string request, string agent = "") => Emit(new()
    {
        ["kind"] = "world_changed", ["request"] = request, ["agent"] = agent,
        ["calendar"] = WorldCalendar.Snapshot(Workspace.Config, Workspace.State, WorldCalendar.Today)
    });

    public async ValueTask DisposeAsync()
    {
        StopWaitingForEvents();
        agentSessions.SetForeground(false);
        lifetime.Cancel();
        commands.Close();
        await worker;
        await CloseRoomAgents();
        await Task.WhenAll(containers.Shutdown(), presetContainers.Shutdown());
        await subagents.Drain();
        await modelHelp.Drain();
        await plugins.DisposeAsync();
        await temporarySessions.Drain();
        if (!catalog.IsFaulted)
        {
            (await catalog).Dispose();
        }
        foreach (var session in sessions.Values)
        {
            session.Dispose();
        }
        lifetime.Dispose();
    }
}
