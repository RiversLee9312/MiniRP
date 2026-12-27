using System.Text.Json.Nodes;

namespace MiniRP.Core;

internal sealed partial class SubagentCoordinator(string root, AgentSession.Factory sessions, PluginRuntime runtime,
    Func<string, Provider> provider, Action<string> notificationQueued, CancellationToken lifetime)
{
    private readonly object gate = new();
    private readonly Dictionary<(string Database, string Id), Worker> running = new();
    private readonly Dictionary<string, (string Id, PluginProjectAssets Draft, PluginDevelopmentProject Development)> presetProjects = new(StringComparer.Ordinal);

    private const int MaxDelegationDepth = 2;
    private const int WorkerProfileVersion = 2;
    private const int WorkerOwnershipVersion = 2;
    private const string RepairDatabase = "repair-v1.sqlite";
    internal const string WorkerSelfKey = AgentRun.Prefix + "subagents/self";

    private sealed record ParentInfo(string Database, string Preset, string Owner, string Session, string Address,
        bool PresetRoot, bool CanRepair);

    private sealed record Caller(string Preset, string Database, string Owner, string Session, string Role,
        string Address, int Depth, bool PresetRoot, bool CanRepair, bool IsWorker, string Id, ParentInfo? Parent);

    private sealed record WorkerStore(string Preset, string Database, string Directory, bool PresetRoot, bool CanRepair);

    private sealed record Worker(string Database, ParentInfo Parent, string Run, string Name, string Id,
        OutboxTaskHandle Outbox, TurnInbox Inbox, string ProfileDirectory, int Depth, bool Legacy)
    {
        public CancellationTokenSource Cancellation => Outbox.Cancellation;
        public Task<JsonObject> Task { get; set; } = null!;
    }

    internal static bool SupportsAgent(string role) =>
        role is "chat" or "env" or "preset" or "copilot" or "temporary";

    internal static string WorkerLanguageGuidance(string locale) =>
        "Report language: Use the user-facing language specified in the delegation for progress updates and the final report. " +
        $"Otherwise use the application language ({locale}). Keep code identifiers, API fields and quoted source text unchanged.";

    internal static bool IsPresetDatabase(string database, string preset)
    {
        if (!WorkspaceIds.IsValid(preset) || database.Length == 0) return false;
        try
        {
            var full = Path.GetFullPath(database);
            var directory = Path.GetDirectoryName(full);
            if (directory is null || !string.Equals(Path.GetFileName(full), "agent.sqlite", StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(Path.GetFileName(directory), preset, StringComparison.Ordinal)) return false;
            var parent = Path.GetDirectoryName(directory);
            return parent is not null && string.Equals(Path.GetFileName(parent), "preset_sessions", StringComparison.Ordinal);
        }
        catch (Exception error) when (error is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }
    }

    private static string Canonical(string path)
    {
        var full = Path.GetFullPath(path);
        return OperatingSystem.IsWindows() ? full.ToLowerInvariant() : full;
    }

    private static bool SamePath(string left, string right)
    {
        if (left.Length == 0 || right.Length == 0) return false;
        try { return Canonical(left) == Canonical(right); }
        catch (Exception error) when (error is ArgumentException or NotSupportedException or PathTooLongException) { return false; }
    }

    private static bool IsStoredWorkerId(string id) => WorkspaceIds.IsValid(id) ||
        id.Length == 12 && id.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f');

    internal static bool LegacyWorkerProfileExists(string database, string preset, string id)
    {
        if (!IsPresetDatabase(database, preset) || !IsStoredWorkerId(id)) return false;
        var directory = Path.GetDirectoryName(Path.GetFullPath(database));
        return directory is not null && File.Exists(Path.Combine(directory, "plugin_agents", id, "worker.json"));
    }

    private string PresetDatabase(string preset) => SessionFiles.PresetDatabase(SessionFiles.PresetDirectory(root, preset));

    private string DirectoryFor(string preset, string database, bool presetRoot)
    {
        if (presetRoot && IsPresetDatabase(database, preset)) return SessionFiles.PluginDirectory(root, preset);
        var full = Path.GetFullPath(database);
        var directory = Path.GetDirectoryName(full) ?? throw new UnauthorizedAccessException("The session database is unavailable.");
        var stem = Path.GetFileNameWithoutExtension(full);
        return Path.Combine(directory, stem + ".subagents");
    }

    private WorkerStore StoreFor(string preset, string database, bool presetRoot, bool canRepair) =>
        new(preset, Canonical(database), DirectoryFor(preset, database, presetRoot), presetRoot, canRepair);

    private WorkerStore StoreFor(Caller caller) =>
        StoreFor(caller.Preset, caller.Database, caller.PresetRoot, caller.CanRepair);

    private static string? RoleForProfile(string name) => name switch
    {
        "PresetAgent" => "preset",
        "ChatAgent" => "chat",
        "EnvAgent" => "env",
        "CopilotAgent" => "copilot",
        "TemporaryAgent" => "temporary",
        _ => null
    };

    private static string AddressFor(string role, JsonObject context)
    {
        if (role == "preset") return "PresetAgent";
        if (role == "env") return "EnvAgent";
        if (role == "chat" && context.GetString("participant") is { Length: > 0 } participant &&
            context.GetBoolean("_ensemble")) return participant;
        if (role == "copilot" && context.GetString("participant") is { Length: > 0 } player &&
            context.GetBoolean("_ensemble")) return player;
        return role switch
        {
            "chat" => "ChatAgent",
            "copilot" => "CopilotAgent",
            "temporary" => "TemporaryAgent",
            _ => role
        };
    }

    private Caller ResolveCaller(JsonObject context, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var preset = WorkspaceIds.Require(context.GetString("preset"));
        var database = context.GetString("_agent_database");
        if (database.Length > 0)
        {
            var full = Canonical(database);
            using var db = new MemoryDb(full);
            var (owner, session) = AgentOutbox.EnsureSessionIdentity(db);
            var execution = context["_agent_execution"] as JsonObject ??
                throw new UnauthorizedAccessException("A verified agent execution is required.");
            if (execution.GetString("kind") != "agent") throw new UnauthorizedAccessException();
            var executionName = execution.GetString("name");
            if (execution.GetString("uuid") != HarnessExecution.Agent(session, executionName).Subject)
                throw new UnauthorizedAccessException();
            var role = RoleForProfile(executionName) ?? throw new UnauthorizedAccessException("This agent cannot manage subagents.");
            if (!SupportsAgent(role)) throw new UnauthorizedAccessException("This agent cannot manage subagents.");
            var presetRoot = IsPresetDatabase(full, preset);
            if (presetRoot != (role == "preset"))
                throw new UnauthorizedAccessException("This session database does not match the agent identity.");
            var selfJson = db.Get(WorkerSelfKey);
            if (selfJson is not null)
            {
                if (presetRoot) throw new UnauthorizedAccessException("This subagent identity is unavailable.");
                var self = JsonValues.ParseObject(selfJson);
                if (self.GetString("preset") != preset) throw new UnauthorizedAccessException("This subagent belongs to another preset.");
                var selfRole = self.GetString("role");
                if (selfRole.Length > 0 && selfRole != role) throw new UnauthorizedAccessException("This subagent role is unavailable.");
                var workerId = self.GetString("id");
                if (!IsStoredWorkerId(workerId)) throw new UnauthorizedAccessException("This subagent identity is invalid.");
                var depth = self.GetInt32("depth");
                if (depth is < 1 or > MaxDelegationDepth) throw new UnauthorizedAccessException("This subagent delegation is invalid.");
                var parentDatabase = Canonical(self.GetString("parent_database"));
                var parentOwner = self.GetString("parent_owner");
                var selfParentSession = self.GetString("parent_session");
                var parentAddress = self.GetString("parent_address");
                if (parentOwner.Length == 0 || !WorkspaceIds.IsValid(selfParentSession) || parentAddress.Length == 0)
                    throw new UnauthorizedAccessException("This subagent parent is unavailable.");
                var parentRoot = self.GetBoolean("parent_preset_root");
                var parent = new ParentInfo(parentDatabase, preset, parentOwner, selfParentSession, parentAddress,
                    parentRoot, false);
                return new(preset, full, owner, session, role, workerId, depth, false, false, true, workerId, parent);
            }
            if (role is not ("preset" or "chat" or "env" or "copilot"))
                throw new UnauthorizedAccessException("Only a conversation session or its subagent can manage subagents.");
            if (presetRoot != (role == "preset"))
                throw new UnauthorizedAccessException("This session database does not match the agent identity.");
            var rootOwner = owner;
            var rootSession = session;
            return new(preset, full, rootOwner, rootSession, role, AddressFor(role, context), 0, presetRoot, false, false, "", null);
        }
        // Direct host API compatibility for the original preset coordinator surface.
        if (context.GetString("agent") != "preset")
            throw new UnauthorizedAccessException("A verified agent session is required.");
        var contextSession = context.GetString("session");
        if (contextSession.Length > 0 && contextSession != "preset-" + preset)
            throw new UnauthorizedAccessException("Only the parent session can manage its subagents.");
        var presetDatabase = Canonical(PresetDatabase(preset));
        using (var db = new MemoryDb(presetDatabase))
        {
            var (owner, session) = AgentOutbox.EnsureSessionIdentity(db);
            return new(preset, presetDatabase, owner, session, "preset", "PresetAgent", 0, true, false, false, "", null);
        }
    }

    private ParentInfo ParentFor(Caller caller) =>
        new(caller.Database, caller.Preset, caller.Owner, caller.Session, caller.Address, caller.PresetRoot, caller.CanRepair);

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
                if (resolved.Role == "preset")
                    throw new UnauthorizedAccessException("A subagent template cannot reuse the parent preset role.");
                var effectiveRole = "temporary";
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
                    var database = WorkerDatabase(store, id, state);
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
                        state["profile_status"] = "archived";
                        state["status"] = "archived";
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
                if (worker is not null) await worker.Task.WaitAsync(ct);
                lock (gate)
                {
                    var state = Read(callerStore, workerId);
                    if (!archive && state.GetString("status") == "archived")
                    {
                        state["profile_status"] = "idle";
                        state["status"] = "idle";
                        Write(callerStore, workerId, state);
                    }
                    return ToolState(state);
                }
            default:
                throw new UnauthorizedAccessException("Unknown subagent operation.");
        }
    }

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
            if (caller.Role != "preset" || !caller.PresetRoot || caller.IsWorker || caller.Depth != 0 ||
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

    internal AgentSkill Communication(string preset, Action<JsonObject> emit) =>
        SessionCommunication(PresetDatabase(preset), preset, "PresetAgent", emit);

    internal AgentSkill SessionCommunication(string database, string preset, string parentAddress, Action<JsonObject> emit) =>
        AgentSkill.MailSkill("Contact a subagent in this session.",
            "Use the worker ID from the subagent task State or subagentList as the address.",
            (mail, token) =>
            {
                token.ThrowIfCancellationRequested();
                if (!TrySendToSubagent(database, preset, parentAddress, mail.To,
                        EnsembleConversation.RequireText(mail.Text), emit, out var receipt, token))
                    throw new ArgumentException("There is no subagent with that ID in this session.");
                return receipt;
            });

    internal bool TrySendToSubagent(string parentDatabase, string preset, string parentAddress, string recipient,
        string text, Action<JsonObject>? emit, out MailReceipt receipt, CancellationToken token = default)
    {
        receipt = null!;
        token.ThrowIfCancellationRequested();
        if (!IsStoredWorkerId(recipient)) return false;
        var fullParent = Canonical(parentDatabase);
        var presetRoot = IsPresetDatabase(fullParent, preset);
        var store = StoreFor(preset, fullParent, presetRoot, false);
        var file = Path.Combine(store.Directory, recipient, "worker.json");
        if (!File.Exists(file)) return false;
        lock (gate)
        {
            token.ThrowIfCancellationRequested();
            var state = Read(store, recipient);
            if (IsReadOnlyWorker(state))
                throw new UnauthorizedAccessException("Legacy plugin workers are read-only history.");
            if (!OwnsProfile(store, state)) return false;
            if (state.GetString("status") == "archived")
                throw new InvalidOperationException("Resume this archived agent first.");
            var parent = ParentFromState(store, state);
            return Deliver(parent, store, state, recipient, text, parentAddress, emit, token, out receipt);
        }
    }

    private bool OwnsProfile(WorkerStore store, JsonObject state)
    {
        var parent = state.GetString("parent_database");
        if (parent.Length > 0 && !SamePath(parent, store.Database)) return false;
        var preset = state.GetString("preset");
        if (preset.Length > 0 && preset != store.Preset) return false;
        if (parent.Length == 0 && state.GetInt32("subagent_version") >= WorkerOwnershipVersion) return false;
        if (parent.Length == 0 && !store.PresetRoot) return false;
        return true;
    }

    private ParentInfo ParentFromState(WorkerStore store, JsonObject state)
    {
        var database = state.GetString("parent_database");
        if (database.Length == 0) database = store.Database;
        else database = Canonical(database);
        var owner = state.GetString("parent_owner");
        var session = state.GetString("parent_session");
        if (!WorkspaceIds.IsValid(session) || owner.Length == 0)
        {
            using var parent = new MemoryDb(database);
            (owner, session) = AgentOutbox.EnsureSessionIdentity(parent);
        }
        var address = state.GetString("parent_address");
        if (address.Length == 0) address = "PresetAgent";
        var presetRoot = state["parent_preset_root"] is JsonValue ? state.GetBoolean("parent_preset_root") : store.PresetRoot;
        return new(database, store.Preset, owner, session, address, presetRoot, false);
    }

    private bool Deliver(ParentInfo parent, WorkerStore store, JsonObject state, string id, string text, string sender,
        Action<JsonObject>? emit, CancellationToken token, out MailReceipt receipt)
    {
        receipt = null!;
        token.ThrowIfCancellationRequested();
        var database = WorkerDatabase(store, id, state);
        string? startedRun = null;
        JsonObject delivered;
        lock (gate)
        {
            token.ThrowIfCancellationRequested();
            running.TryGetValue((parent.Database, id), out var current);
            var workerDatabase = database;
            delivered = Engine.DeliverAgentMessage(sender, id, text, (_, delivery, input) =>
            {
                using var db = new MemoryDb(workerDatabase);
                AgentSession.StoreSteer(db, delivery, input);
                if (current is not null) current.Inbox.SignalInput();
                return true;
            });
            if (current is null)
            {
                var storeForParent = StoreFor(parent.Preset, parent.Database, parent.PresetRoot, parent.CanRepair);
                Start(parent, storeForParent, id, state, "Process the message in your inbox.", null, emit ?? (_ => { }),
                    token, database);
                startedRun = state.GetString("_run");
            }
        }
        receipt = new MailReceipt(delivered.GetBoolean("accepted"), delivered.GetString("id"), delivered.GetString("to"), startedRun);
        return true;
    }

    private void Start(ParentInfo parent, WorkerStore store, string id, JsonObject state, string instruction, string? locale,
        Action<JsonObject> emit, CancellationToken parentToken, string database)
    {
        parentToken.ThrowIfCancellationRequested();
        if (IsReadOnlyWorker(state))
            throw new UnauthorizedAccessException("Legacy plugin workers are read-only history.");
        if (state.GetString("role") == "preset")
            throw new UnauthorizedAccessException("A subagent cannot reuse the preset role.");
        var run = WorkspaceIds.New();
        var name = state.GetString("name");
        string owner;
        string session;
        OutboxTaskHandle handle;
        _ = SubagentOutboxSourceRegistered;
        using (var parentDb = new MemoryDb(parent.Database))
        {
            var (actualOwner, actualSession) = AgentOutbox.EnsureSessionIdentity(parentDb);
            if (parent.Owner.Length > 0 && parent.Owner != actualOwner ||
                WorkspaceIds.IsValid(parent.Session) && parent.Session != actualSession)
                throw new UnauthorizedAccessException("The parent subagent session is unavailable.");
            owner = actualOwner;
            session = actualSession;
            var metadata = new JsonObject
            {
                ["preset"] = parent.Preset, ["depth"] = state.GetInt32("depth", 1),
                ["parent_database"] = parent.Database,
                ["phase"] = "running"
            };
            handle = AgentOutbox.Begin(parentDb, run, AgentOutbox.SourceSubagent, owner, session,
                name, workerId: id, metadata: metadata, lifetime);
            _ = AgentOutbox.PublishState(parentDb, run, owner, session, SubagentInitialState(id, run, name));
        }
        var effectiveRole = state.GetString("role", "temporary");
        var legacy = IsLegacyState(state);
        var depth = state.GetInt32("depth", 1);
        var directory = store.Directory;
        var worker = new Worker(database, parent with { Owner = owner, Session = session }, run, name, id, handle,
            new TurnInbox("", effectiveRole, _ => null), directory, depth, legacy);
        var self = new JsonObject
        {
            ["id"] = id, ["preset"] = parent.Preset, ["depth"] = depth, ["role"] = effectiveRole,
            ["parent_database"] = parent.Database, ["parent_address"] = parent.Address,
            ["parent_session"] = session, ["parent_owner"] = owner,
            ["parent_preset_root"] = parent.PresetRoot, ["legacy"] = legacy
        };
        using (var selfDb = new MemoryDb(database))
            selfDb.WriteInternal((WorkerSelfKey, self.ToJsonString()));
        state["status"] = "running";
        state["task"] = instruction;
        state["_run"] = run;
        state.Remove("result");
        state.Remove("profile_status");
        Write(store, id, state);
        var label = state.GetString("template_name", "TemporaryAgent");
        var sequence = 0;
        void Trace(JsonObject item)
        {
            item["preset"] = parent.Preset;
            item["plugin_agent"] = id;
            item["plugin_agent_name"] = name;
            item["plugin_run"] = run;
            item["plugin_sequence"] = ++sequence;
            if (!item.ContainsKey("parent_agent")) item["parent_agent"] = parent.Address;
            item["block"] = item.GetString("block") is { Length: > 0 } block ? run + "-" + block : run;
            emit(item);
        }
        running[(parent.Database, id)] = worker;
        Trace(Status(label, "running"));
        using (ExecutionContext.SuppressFlow())
            worker.Task = Task.Run(() => Run(worker, store, AssetUrlValue.Read(state["template"]),
                instruction, locale, Trace, emit));
    }

    private static JsonObject Status(string agent, string status, string error = "") => new()
    {
        ["kind"] = "plugin_agent_status", ["agent"] = agent, ["status"] = status, ["text"] = error
    };

    private IEnumerable<AgentSkill> WorkerSkills(Worker worker, Action<JsonObject> childTrace)
    {
        yield return AgentSkill.MailSkill("Send messages to your delegating agent or your subagents.",
            $"Your delegating agent's address is {worker.Parent.Address}. Use worker IDs for your own subagents.",
            (mail, token) =>
            {
                token.ThrowIfCancellationRequested();
                var text = EnsembleConversation.RequireText(mail.Text);
                if (mail.To == worker.Parent.Address)
                {
                    var receipt = Engine.DeliverAgentMessage(worker.Id, worker.Parent.Address, text, (_, delivery, input) =>
                    {
                        lock (gate)
                        {
                            using var db = new MemoryDb(worker.Parent.Database);
                            input["_subagent_run"] = worker.Run;
                            AgentSession.StoreSteer(db, delivery, input);
                            SignalRunningLocked(worker.Parent.Database);
                        }
                        notificationQueued(worker.Parent.Preset);
                        return true;
                    });
                    return new MailReceipt(receipt.GetBoolean("accepted"), receipt.GetString("id"),
                        receipt.GetString("to"));
                }
                if (TrySendToSubagent(worker.Database, worker.Parent.Preset, worker.Id, mail.To, text,
                        childTrace, out var sent, token))
                    return sent;
                throw new UnauthorizedAccessException("Choose your delegating agent or one of your subagents.");
            }, $"Your delegating agent's address is {worker.Parent.Address}.");
    }

    private async Task<JsonObject> Run(Worker worker, WorkerStore store, string templateUrl, string instruction,
        string? locale, Action<JsonObject> trace, Action<JsonObject> childTrace)
    {
        var parent = worker.Parent;
        var preset = parent.Preset;
        var id = worker.Id;
        var run = worker.Run;
        var name = worker.Name;
        var status = "finished";
        string result;
        try
        {
            var workspace = new Workspace(root, seedDefaultPreset: false) { UpgradePlugins = runtime };
            workspace.UsePreset(preset);
            var template = await AgentTemplate.Resolve(templateUrl, workspace, workspace.Config, runtime,
                worker.Cancellation.Token);
            var effectiveRole = WorkerEffectiveRole(template);
            var effective = effectiveRole == template.Role ? template : AgentTemplate.Parse(template.Url, new JsonObject
            {
                ["role"] = effectiveRole, ["name"] = template.Name, ["instructions"] = template.Instructions
            });
            var context = new JsonObject
            {
                ["agent"] = effective.Role, ["preset"] = preset, ["session"] = id, ["locale"] = locale
            };
            using var session = sessions.Open(effective, worker.Database,
                () => provider(effective.Role), () => context, trace, () => WorkerSkills(worker, childTrace),
                inbox: worker.Inbox, presetWorkspace: workspace,
                delegatedLocale: locale, conversationWorkspace: workspace, followAssignment: false);
            session.RequestedRunId = run;
            session.ForegroundToken = null;
            try
            {
                var token = worker.Cancellation.Token;
                var instructions = effective.Instructions
                    .Replace("{name}", name, StringComparison.Ordinal)
                    .Replace("{date}", WorldCalendar.Render(WorldCalendar.Today), StringComparison.Ordinal);
                result = (await session.Run(instructions, instruction, token)).GetString("content");
                if (string.IsNullOrWhiteSpace(result)) throw new IOException("The model finished without a task report.");
            }
            finally { session.CompleteInbox(); }
        }
        catch (OperationCanceledException) { status = "cancelled"; result = "Agent run was cancelled."; }
        catch (ModelEvents.Interrupted error) { status = "interrupted"; result = error.Message; }
        catch (Exception error) { status = "failed"; result = error.Message; }
        finally { worker.Inbox.Complete(); }
        lock (gate)
        {
            var state = ReadState(store, id);
            running.Remove((parent.Database, id));
            var archived = state.GetString("profile_status") == "archived" || state.GetString("status") == "archived";
            var desired = archived ? "archived" : status;
            OutboxTerminalResult completed;
            using (var parentDb = new MemoryDb(parent.Database))
            {
                var (owner, session) = AgentOutbox.EnsureSessionIdentity(parentDb);
                var terminalState = SubagentTerminalState(id, run, name, desired, result);
                completed = AgentOutbox.Complete(parentDb, run, owner, session, desired, result,
                    metadata: new JsonObject { ["phase"] = desired }, state: terminalState);
            }
            var outcome = completed.Record;
            if (outcome is null)
            {
                if (!archived) state["status"] = status;
                state["result"] = result;
            }
            else
            {
                state["status"] = outcome.Status;
                state["result"] = outcome.Result;
            }
            Write(store, id, state);
            var report = outcome?.SubagentReport() ??
                new SubagentRunUpdate(id, run, name, state.GetString("status"), state.GetString("result"));
            PublishRun(parent.Database, preset, report);
            try { trace(Status(state.GetString("template_name", "TemporaryAgent"), report.Status, report.Status is "failed" or "interrupted" ? report.Result : "")); }
            finally
            {
                SignalRunningLocked(parent.Database);
                notificationQueued(preset);
            }
            worker.Outbox.Dispose();
            return new JsonObject
            {
                ["id"] = id, ["run"] = run, ["name"] = name,
                ["status"] = report.Status, ["result"] = report.Result
            };
        }
    }

    private void SignalRunningLocked(string database)
    {
        var key = Canonical(database);
        foreach (var worker in running.Values)
            if (Canonical(worker.Database) == key) worker.Inbox.SignalInput();
    }

    public async Task Drain()
    {
        Task[] tasks;
        lock (gate) tasks = running.Values.Select(worker => worker.Task).ToArray();
        await Task.WhenAll(tasks);
    }

    public async Task StopPreset(string preset)
    {
        Task[] tasks;
        lock (gate)
        {
            var workers = running.Values.Where(worker => worker.Parent.Preset == preset).ToArray();
            foreach (var worker in workers) worker.Cancellation.Cancel();
            tasks = workers.Select(worker => worker.Task).ToArray();
        }
        await Task.WhenAll(tasks);
    }

    private static string Instruction(JsonObject args) => args.GetString("message").Trim() is { Length: > 0 and <= 32000 } value
        ? value : throw new ArgumentException("Provide a task or follow-up message up to 32,000 characters.");

    private static bool IsLegacyState(JsonObject state) =>
        state.GetBoolean("legacy") || state.GetInt32("subagent_version") < WorkerOwnershipVersion;

    private static bool IsRetiredWorkerRole(string role) =>
        role.Length > 0 && (AgentRoles.Retired.Contains(role, StringComparer.Ordinal) ||
            !AgentTemplate.Roles.Contains(role, StringComparer.Ordinal));

    private static bool IsReadOnlyProfile(JsonObject state, int version) =>
        IsLegacyState(state) || version < WorkerProfileVersion ||
        state["template"] is null or JsonValue ||
        IsRetiredWorkerRole(state.GetString("role")) ||
        IsRetiredWorkerRole(state.GetString("template_role"));

    private static bool IsReadOnlyWorker(JsonObject state) =>
        IsReadOnlyProfile(state, state.GetInt32("profile_version"));

    private static JsonObject ToolState(JsonObject state)
    {
        var result = (JsonObject)state.DeepClone();
        result.Remove("profile_status");
        result.Remove("profile_version");
        result.Remove("parent_database");
        result.Remove("parent_address");
        result.Remove("parent_session");
        result.Remove("parent_owner");
        result.Remove("parent_preset_root");
        result.Remove("preset");
        result.Remove("subagent_version");
        result.Remove("template_role");
        result.Remove("depth");
        var status = state.GetString("status");
        if (status is "archived" or "idle") result["archived"] = status == "archived";
        if (result.Remove("template_name", out var templateName)) result["templateName"] = templateName;
        if (result.Remove("_run", out var run) && run is not null) result["run"] = run.DeepClone();
        if (!state.GetBoolean("legacy")) result.Remove("legacy");
        return result;
    }
    private string WorkerDatabase(WorkerStore store, string id, JsonObject state)
    {
        var folder = Path.Combine(store.Directory, id);
        var repair = Path.Combine(folder, RepairDatabase);
        // Preserve the isolated database of an older read-only worker profile.
        if (File.Exists(repair)) return repair;
        return Path.Combine(folder, "session.sqlite");
    }

    private static readonly string[] WorkerProfileKeys =
        ["id", "name", "template", "role", "template_name", "template_role", "task", "_run", "profile_status",
         "subagent_version", "legacy", "depth", "parent_database", "parent_address", "parent_session",
         "parent_owner", "parent_preset_root", "preset"];
    private void Write(WorkerStore store, string id, JsonObject state)
    {
        var profile = new JsonObject { ["profile_version"] = WorkerProfileVersion };
        foreach (var key in WorkerProfileKeys)
            if (state[key] is { } value) profile[key] = value.DeepClone();
        AtomicFile.Write(Path.Combine(store.Directory, id, "worker.json"), JsonValues.Serialize(profile));
    }
    private const string WorkerArchivedMessage = "The agent was archived before the host stopped. Its saved context and tool outcomes remain available.";
    private const string WorkerInterruptedMessage = "The host stopped while the agent was working. Its saved context and tool outcomes remain available.";

    private JsonObject ReadState(WorkerStore store, string id)
    {
        var file = Path.Combine(store.Directory, id, "worker.json");
        if (!File.Exists(file)) throw new ArgumentException("There is no subagent with that ID in this session.");
        return JsonValues.ParseObject(File.ReadAllText(file));
    }

    private static OutboxTaskRecord? ReadRecordReadOnly(string database, string run)
    {
        if (!File.Exists(database)) return null;
        try
        {
            using var db = MemoryDb.ReadOnly(database);
            return db.HasEntriesTable() ? AgentOutbox.Find(db, run) : null;
        }
        catch (Exception error) when (error is InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private JsonObject ReadLegacyView(WorkerStore store, string id, JsonObject state)
    {
        var legacyStatus = state.GetString("status");
        var hadLegacyResult = state["result"] is not null;
        var legacyResult = hadLegacyResult ? JsonValues.GetText(state["result"]) : "";
        if (state["template"] is null or JsonValue)
        {
            var href = AssetUrlValue.RequireHref(state.GetString("template", AgentTemplate.BaseUrl("plugin")));
            state["template"] = AssetUrlValue.Write(href);
        }
        var archived = state.GetBoolean("archived") || legacyStatus == "archived";
        state.Remove("archived");
        state.Remove("status");
        state.Remove("result");
        state["legacy"] = true;
        state["profile_version"] = WorkerProfileVersion;
        var profileStatus = archived ? "archived" : legacyStatus == "idle" && hadLegacyResult ? "idle" : "";
        if (profileStatus.Length > 0) state["profile_status"] = profileStatus;
        else state.Remove("profile_status");
        if (running.ContainsKey((store.Database, id)))
        {
            state["status"] = profileStatus == "archived" ? "archived" : "running";
            return state;
        }
        OutboxTaskRecord? record = null;
        var run = state.GetString("_run");
        if (WorkspaceIds.IsValid(run)) record = ReadRecordReadOnly(store.Database, run);
        var legacyShouldRecover = legacyStatus == "running" ||
            legacyStatus is "archived" or "idle" && !hadLegacyResult;
        string? reportStatus = null;
        string? reportResult = null;
        if (record is { Running: false })
        {
            reportStatus = record.Status;
            reportResult = record.Result;
        }
        else if (hadLegacyResult && legacyStatus is "finished" or "failed" or "cancelled" or "interrupted" or "archived")
        {
            reportStatus = legacyStatus;
            reportResult = legacyResult;
        }
        else if (legacyShouldRecover)
        {
            reportStatus = archived ? "archived" : "interrupted";
            reportResult = archived ? WorkerArchivedMessage : WorkerInterruptedMessage;
        }
        var status = profileStatus switch
        {
            "archived" => "archived",
            "idle" => "idle",
            _ => reportStatus ?? (legacyStatus.Length > 0 ? legacyStatus : "idle")
        };
        string? result = reportResult;
        if (profileStatus == "archived" && result is null)
            result = hadLegacyResult ? legacyResult : WorkerArchivedMessage;
        else if (profileStatus == "idle" && result is null && hadLegacyResult)
            result = legacyResult;
        else if (result is null && hadLegacyResult && record is null)
            result = legacyResult;
        state["status"] = status;
        if (result is not null) state["result"] = result;
        else state.Remove("result");
        return state;
    }

    private JsonObject Read(WorkerStore store, string id)
    {
        var file = Path.Combine(store.Directory, id, "worker.json");
        if (!File.Exists(file)) throw new ArgumentException("There is no subagent with that ID in this session.");
        var state = JsonValues.ParseObject(File.ReadAllText(file));
        var version = state.GetInt32("profile_version");
        var readOnly = IsReadOnlyProfile(state, version);
        var recordedParent = state.GetString("parent_database");
        if (recordedParent.Length > 0 && !SamePath(recordedParent, store.Database))
            throw new UnauthorizedAccessException("This subagent belongs to another session.");
        var recordedPreset = state.GetString("preset");
        if (recordedPreset.Length > 0 && recordedPreset != store.Preset)
            throw new UnauthorizedAccessException("This subagent belongs to another preset.");
        if (recordedParent.Length == 0 && !readOnly && !store.PresetRoot)
            throw new UnauthorizedAccessException("This subagent belongs to another session.");
        if (readOnly && !store.PresetRoot)
            throw new UnauthorizedAccessException("Legacy plugin workers remain read-only history in their original preset.");
        if (readOnly) return ReadLegacyView(store, id, state);
        var profileStatus = state.GetString("profile_status");
        if (running.ContainsKey((store.Database, id)))
        {
            state["status"] = profileStatus == "archived" ? "archived" : "running";
            state.Remove("result");
            return state;
        }
        var notify = false;
        OutboxTaskRecord? record = null;
        var run = state.GetString("_run");
        if (WorkspaceIds.IsValid(run))
        {
            using var parentDb = new MemoryDb(store.Database);
            var (owner, session) = AgentOutbox.EnsureSessionIdentity(parentDb);
            record = AgentOutbox.MigrateLegacy(parentDb, run, owner, session) ?? AgentOutbox.Find(parentDb, run);
            if (record is { Running: true })
            {
                var (recoveredClass, _) = AgentOutbox.LegacySubagentRecovery(parentDb, record);
                var terminalStatus = profileStatus == "archived" || recoveredClass == "archived"
                    ? "archived" : "interrupted";
                var terminalMessage = terminalStatus == "archived" ? WorkerArchivedMessage : WorkerInterruptedMessage;
                var recovered = AgentOutbox.Recover(parentDb, run, owner, session, terminalStatus, terminalMessage);
                if (recovered.Record is { } terminal)
                {
                    record = terminal;
                    if (recovered.Changed)
                    {
                        notify |= recovered.Notified;
                        PublishRun(store.Database, store.Preset, terminal.SubagentReport());
                    }
                }
            }
        }
        var status = profileStatus switch
        {
            "archived" => "archived",
            "idle" => "idle",
            _ => record?.Status ?? "idle"
        };
        state["status"] = status;
        if (record is { Running: false } finished) state["result"] = finished.Result;
        else state.Remove("result");
        if (notify) notificationQueued(store.Preset);
        return state;
    }
}
