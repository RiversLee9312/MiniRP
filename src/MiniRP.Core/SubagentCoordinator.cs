using System.Text.Json.Nodes;

namespace MiniRP.Core;

internal sealed partial class SubagentCoordinator(string root, AgentSession.Factory sessions, PluginRuntime runtime,
    Func<string, Provider> provider, Action<string> notificationQueued, CancellationToken lifetime)
{
    private readonly object gate = new();
    private readonly Dictionary<(string Database, string Id), Worker> running = new();
    private const int MaxDelegationDepth = 2;
    private const int WorkerProfileVersion = 2;
    private const int WorkerOwnershipVersion = 2;
    private const string RepairDatabase = "repair-v1.sqlite";
    internal const string WorkerSelfKey = AgentRun.Prefix + "subagents/self";

    internal static bool SupportsAgent(string role) =>
        role is "chat" or "env" or "preset" or "copilot" or "temporary";

    internal static string WorkerLanguageGuidance(string locale) =>
        "Report language: Use the user-facing language specified in the delegation for progress updates and the final report. " +
        $"Otherwise use the application language ({locale}). Keep code identifiers, API fields and quoted source text unchanged.";

    private static string WorkerEffectiveRole(AgentTemplate template)
    {
        if (template.Role == "preset")
            throw new UnauthorizedAccessException("A subagent template cannot reuse the preset role.");
        return "temporary";
    }

    public async Task<JsonNode?> Execute(JsonObject context, JsonObject args, Action<JsonObject> emit,
        CancellationToken ct)
    {
        var caller = ResolveCaller(context, ct);
        var action = args.GetString("action");
        var locale = AgentLanguage.Normalize(context.GetString("locale"));
        switch (action)
        {
            case "subagentSpawn":
                if (caller.Depth >= MaxDelegationDepth)
                    throw new UnauthorizedAccessException("The subagent delegation limit was reached.");
                var parentWorkspace = new Workspace(root, seedDefaultPreset: false);
                parentWorkspace.UsePreset(caller.Preset);
                var resolved = await AgentTemplate.Resolve(AssetUrlValue.Read(args["template"]), parentWorkspace,
                    parentWorkspace.Config, runtime, ct);
                var effectiveRole = WorkerEffectiveRole(resolved);
                lock (gate)
                {
                    var name = args.GetString("name").Trim();
                    if (name.Length is < 1 or > 120 || name.Any(char.IsControl))
                        throw new ArgumentException("Provide a short subagent name.");
                    var id = WorkspaceIds.New();
                    var task = Instruction(args);
                    var state = new JsonObject
                    {
                        ["id"] = id, ["name"] = name, ["status"] = "idle", ["template"] = AssetUrlValue.Write(resolved.Url),
                        ["role"] = effectiveRole, ["template_role"] = resolved.Role, ["template_name"] = resolved.Name,
                        ["depth"] = caller.Depth + 1, ["preset"] = caller.Preset,
                        ["parent_database"] = caller.Database, ["parent_address"] = caller.Address,
                        ["parent_session"] = caller.Session, ["parent_owner"] = caller.Owner,
                        ["parent_preset_root"] = caller.PresetRoot, ["subagent_version"] = WorkerOwnershipVersion,
                        ["profile_version"] = WorkerProfileVersion
                    };
                    var store = StoreFor(caller);
                    var database = WorkerDatabase(store, id);
                    Start(ParentFor(caller), store, id, state, task, locale, emit, ct, database);
                    return SubagentTaskWire(state.GetString("_run"));
                }
            case "subagentList":
                lock (gate)
                {
                    var store = StoreFor(caller);
                    if (!Directory.Exists(store.Directory)) return new JsonArray();
                    var found = new JsonArray();
                    foreach (var directory in Directory.EnumerateDirectories(store.Directory).Order(StringComparer.Ordinal))
                    {
                        if (!File.Exists(Path.Combine(directory, "worker.json"))) continue;
                        var id = Path.GetFileName(directory);
                        if (!IsStoredWorkerId(id)) continue;
                        found.AddNode(ToolState(Read(store, id)));
                    }
                    return found;
                }
            case "subagentArchive":
            case "subagentResume":
                var archive = action == "subagentArchive";
                var workerId = args.GetString("id");
                if (!IsStoredWorkerId(workerId)) throw new ArgumentException("There is no subagent with that ID in this session.");
                Worker? worker;
                var callerStore = StoreFor(caller);
                lock (gate)
                {
                    var state = Read(callerStore, workerId);
                    if (IsReadOnlyWorker(state))
                        throw new UnauthorizedAccessException("Legacy plugin workers are read-only history.");
                    if (archive && state.GetString("status") != "archived")
                    {
                        ChangeProfile(state, ProfileMode.Archived);
                        Write(callerStore, workerId, state);
                    }
                    if (state.GetString("status") != "archived") return ToolState(state);
                    worker = running.GetValueOrDefault((caller.Database, workerId));
                    if (archive && worker is not null)
                    {
                        using var db = new MemoryDb(callerStore.Database);
                        var (owner, session) = AgentOutbox.EnsureSessionIdentity(db);
                        var cancelled = AgentOutbox.Cancel(db, owner, session, worker.Run);
                        if (!cancelled.Requested && !worker.Cancellation.IsCancellationRequested)
                            _ = worker.Cancellation.CancelAsync();
                    }
                }
                if (worker is not null) await worker.Completion.WaitAsync(ct);
                lock (gate)
                {
                    var state = Read(callerStore, workerId);
                    if (!archive && state.GetString("status") == "archived")
                    {
                        ChangeProfile(state, ProfileMode.Idle);
                        Write(callerStore, workerId, state);
                    }
                    return ToolState(state);
                }
            default:
                throw new UnauthorizedAccessException("Unknown subagent operation.");
        }
    }

    public async Task Drain()
    {
        Task[] tasks;
        lock (gate) tasks = running.Values.Select(worker => worker.Completion).ToArray();
        await Task.WhenAll(tasks);
    }

    public async Task StopPreset(string preset)
    {
        Task[] tasks;
        lock (gate)
        {
            var workers = running.Values.Where(worker => worker.Parent.Preset == preset).ToArray();
            foreach (var worker in workers) worker.Cancellation.Cancel();
            tasks = workers.Select(worker => worker.Completion).ToArray();
        }
        await Task.WhenAll(tasks);
    }

    private static string Instruction(JsonObject args) => args.GetString("message").Trim() is { Length: > 0 and <= 32000 } value
        ? value : throw new ArgumentException("Provide a task or follow-up message up to 32,000 characters.");
}
