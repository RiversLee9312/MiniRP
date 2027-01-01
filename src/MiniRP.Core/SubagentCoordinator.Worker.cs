using System.Text.Json.Nodes;

namespace MiniRP.Core;

internal sealed partial class SubagentCoordinator
{
    private sealed record Worker(string Database, ParentInfo Parent, string Run, string Name, string Id, string Label,
        OutboxTaskHandle Outbox, TurnInbox Inbox)
    {
        public CancellationTokenSource Cancellation => Outbox.Cancellation;
        private readonly TaskCompletionSource completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal Task Completion => completion.Task;

        // Register the completion handle before notifying observers. Archiving
        // from a status callback can then safely await this worker.
        internal void Start(Func<Task> body)
        {
            async Task Execute()
            {
                try
                {
                    using (Outbox) await body();
                    completion.SetResult();
                }
                catch (Exception error) { completion.SetException(error); }
            }
            if (ExecutionContext.IsFlowSuppressed()) _ = Task.Run(Execute);
            else
            {
                using var suppressed = ExecutionContext.SuppressFlow();
                _ = Task.Run(Execute);
            }
        }
    }

    private readonly record struct WorkerOutcome(AgentRun.TerminalStatus Status, string Result)
    {
        internal string WireStatus => Status == AgentRun.TerminalStatus.Completed ? "finished" : AgentRun.StatusName(Status);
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
        var worker = new Worker(database, parent with { Owner = owner, Session = session }, run, name, id,
            state.GetString("template_name", "TemporaryAgent"), handle, new TurnInbox("", effectiveRole, _ => null));
        var self = new JsonObject
        {
            ["id"] = id, ["preset"] = parent.Preset, ["depth"] = depth, ["role"] = effectiveRole,
            ["parent_database"] = parent.Database, ["parent_address"] = parent.Address,
            ["parent_session"] = session, ["parent_owner"] = owner,
            ["parent_preset_root"] = parent.PresetRoot, ["legacy"] = legacy
        };
        using (var selfDb = new MemoryDb(database))
            selfDb.WriteInternal((WorkerSelfKey, self.ToJsonString()));
        ChangeProfile(state, ProfileMode.TrackRun);
        state["task"] = instruction;
        state["_run"] = run;
        state.Remove("result");
        Write(store, id, state);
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
        var templateUrl = AssetUrlValue.Read(state["template"]);
        running.Add((parent.Database, id), worker);
        worker.Start(() => Run(worker, store, templateUrl, instruction, locale, Trace, emit));
    }

    private static JsonObject Status(string agent, string status, string error = "") => new()
    {
        ["kind"] = "plugin_agent_status", ["agent"] = agent, ["status"] = status, ["text"] = error
    };

    private async Task Run(Worker worker, WorkerStore store, string templateUrl, string instruction,
        string? locale, Action<JsonObject> trace, Action<JsonObject> childTrace)
    {
        var outcome = await RunSession(worker, templateUrl, instruction, locale, trace, childTrace);
        lock (gate)
        {
            running.Remove((worker.Parent.Database, worker.Id));
            CompleteWorker(worker, store, outcome, trace);
        }
    }

    private async Task<WorkerOutcome> RunSession(Worker worker, string templateUrl, string instruction,
        string? locale, Action<JsonObject> trace, Action<JsonObject> childTrace)
    {
        var preset = worker.Parent.Preset;
        var id = worker.Id;
        var run = worker.Run;
        var name = worker.Name;
        try
        {
            // Treat the initial status like any other worker event. A faulty
            // observer must not strand a registered job without a completion.
            trace(Status(worker.Label, "running"));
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
                var result = (await session.Run(instructions, instruction, token)).GetString("content");
                if (string.IsNullOrWhiteSpace(result)) throw new IOException("The model finished without a task report.");
                return new(AgentRun.TerminalStatus.Completed, result);
            }
            finally { session.CompleteInbox(); }
        }
        catch (OperationCanceledException) { return new(AgentRun.TerminalStatus.Cancelled, "Agent run was cancelled."); }
        catch (ModelEvents.Interrupted error) { return new(AgentRun.TerminalStatus.Interrupted, error.Message); }
        catch (Exception error) { return new(AgentRun.TerminalStatus.Failed, error.Message); }
        finally { worker.Inbox.Complete(); }
    }

    private void CompleteWorker(Worker worker, WorkerStore store, WorkerOutcome outcome, Action<JsonObject> trace)
    {
        var parent = worker.Parent;
        var preset = parent.Preset;
        var id = worker.Id;
        var run = worker.Run;
        var name = worker.Name;
        var state = ReadState(store, id);
        var desired = DisplayStatus(Profile(state), outcome.WireStatus);
        var result = outcome.Result;
        OutboxTerminalResult completed;
        using (var parentDb = new MemoryDb(parent.Database))
        {
            var (owner, session) = AgentOutbox.EnsureSessionIdentity(parentDb);
            var terminalState = SubagentTerminalState(id, run, name, desired, result);
            completed = AgentOutbox.Complete(parentDb, run, owner, session, desired, result,
                metadata: new JsonObject { ["phase"] = desired }, state: terminalState);
        }
        var report = completed.Record?.SubagentReport() ?? new SubagentRunUpdate(id, run, name, desired, result);
        PublishRun(parent.Database, preset, report);
        try { trace(Status(worker.Label, report.Status, report.Status is "failed" or "interrupted" ? report.Result : "")); }
        finally
        {
            SignalRunningLocked(parent.Database);
            notificationQueued(preset);
        }
    }

    private void SignalRunningLocked(string database)
    {
        var key = Canonical(database);
        foreach (var worker in running.Values)
            if (Canonical(worker.Database) == key) worker.Inbox.SignalInput();
    }
}
