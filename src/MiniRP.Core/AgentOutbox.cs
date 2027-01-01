using System.Text.Json;
using System.Text.Json.Nodes;

namespace MiniRP.Core;

/// <summary>
/// Durable background task registration owned by one trusted Agent session.
/// Foreground tool calls keep their existing journal in <c>_context/execution/calls/</c>;
/// long-running work lives here and is never recovered as part of the parent turn.
/// </summary>
internal sealed class OutboxTaskHandle : IDisposable
{
    private readonly bool ownsCancellation;
    private int disposed;

    internal OutboxTaskHandle(string taskId, string source, string owner, string session,
        CancellationTokenSource cancellation, bool ownsCancellation)
    {
        TaskId = taskId;
        Source = source;
        Owner = owner;
        Session = session;
        Cancellation = cancellation;
        this.ownsCancellation = ownsCancellation;
    }

    internal string TaskId { get; }
    internal string Source { get; }
    internal string Owner { get; }
    internal string Session { get; }
    internal CancellationTokenSource Cancellation { get; }
    internal CancellationToken Token => Cancellation.Token;

    public void Dispose()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0) return;
        if (ownsCancellation) Cancellation.Dispose();
    }
}

internal sealed record OutboxTaskRecord(string TaskId, string Source, string Owner, string Session, string Status,
    string Result, string WorkerId, string Name, bool Legacy, bool Mirror, JsonObject Raw)
{
    internal bool Running => Status == "running";

    internal SubagentRunUpdate SubagentReport() => new(WorkerId, TaskId, Name, Status, Result);
}

internal sealed record OutboxTerminalResult(OutboxTaskRecord? Record, bool Changed, bool Notified);
internal sealed record OutboxCancelResult(bool Requested, bool TerminalChanged, bool Notified, OutboxTaskRecord? Record);

internal static partial class AgentOutbox
{
    internal const string SourceSubagent = "subagentRun";
    internal const string SourceExec = "exec";
    // Live tasks live inside the execution namespace so branch snapshots exclude
    // them. Terminal records move to a single durable history entry outside the
    // execution namespace, which branch snapshots retain read-only without
    // duplicating the full report in legacy child records.
    internal const string TaskPrefix = AgentRun.Prefix + "outbox/";
    internal const string HistoryPrefix = "_context/outbox/";
    internal const string ChildPrefix = AgentRun.Prefix + "children/";
    internal const string RollbackPrefix = AgentRun.Prefix + "outbox-rollback/";
    private static readonly string[] Statuses = ["running", "finished", "failed", "cancelled", "interrupted", "archived"];
    private static readonly object Gate = new();

    static AgentOutbox() => RegisterSource(new OutboxSourceDefinition(
        SourceExec, ValueTask: true, ReadHistory: ReadExecHistory,
        StateSchema: ExecOutputStateSchema, Kind: "exec"));

    internal static readonly JsonObject ExecOutputStateSchema = new()
    {
        ["type"] = "object",
        ["oneOf"] = new JsonArray(
            ExecBlockSchema(ExecOutput.LogVerbose, new() { ["text"] = new JsonObject { ["type"] = "string" } }, "text"),
            ExecBlockSchema(ExecOutput.LogError, new() { ["text"] = new JsonObject { ["type"] = "string" } }, "text"),
            ExecBlockSchema(ExecOutput.ErrorKind, new()
            {
                ["error"] = new JsonObject { ["type"] = "string" },
                ["code"] = new JsonObject { ["type"] = "string" },
                ["diagnostic"] = new JsonObject { ["type"] = "json" }
            }, "error"),
            ExecBlockSchema(ExecOutput.ResultKind, new()
            {
                ["undefined"] = new JsonObject { ["type"] = "boolean", ["const"] = true },
                ["value"] = new JsonObject { ["type"] = "json" }
            }))
    };

    private static JsonObject ExecBlockSchema(string kind, JsonObject fields, params string[] required)
    {
        fields["type"] = new JsonObject { ["type"] = "string", ["const"] = kind };
        var requiredFields = new JsonArray("type");
        foreach (var name in required) requiredFields.AddNode(JsonValue.Create(name));
        return new()
        {
            ["type"] = "object", ["properties"] = fields, ["required"] = requiredFields,
            ["additionalProperties"] = false
        };
    }

    private static Task<OutboxHistoryPage> ReadExecHistory(OutboxCallContext context, OutboxTaskRecord record,
        long cursor, int limit, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var page = ExecOutputStore.ReadTaskHistory(context.Db, record.TaskId, cursor, limit, !record.Running, token);
        var items = new JsonArray();
        foreach (var block in page.Blocks) items.AddNode(block);
        return Task.FromResult(new OutboxHistoryPage(items, cursor, page.NextCursor, page.Finished));
    }

    private sealed class ActiveTask(CancellationTokenSource cancellation, string source, string owner, string session)
    {
        internal CancellationTokenSource Cancellation { get; } = cancellation;
        internal string Source { get; } = source;
        internal string Owner { get; } = owner;
        internal string Session { get; } = session;
        // Gate protects enrollment and cancellation. Invoke callbacks only
        // after releasing Gate, including controllers registered too late.
        private enum CancellationPhase { AcceptingControllers, Requested }
        private CancellationPhase phase;
        private readonly List<Action> controllers = [];

        internal bool TryAttach(Action cancel)
        {
            if (phase != CancellationPhase.AcceptingControllers) return false;
            controllers.Add(cancel);
            return true;
        }

        internal void Detach(Action cancel) => controllers.Remove(cancel);

        internal bool RequestCancellation(out Action[] callbacks)
        {
            callbacks = [];
            if (phase == CancellationPhase.Requested) return false;
            phase = CancellationPhase.Requested;
            callbacks = controllers.ToArray();
            controllers.Clear();
            return true;
        }
    }

    private static readonly Dictionary<(string Database, string Task), ActiveTask> Active = new();

    private static string DatabaseKey(MemoryDb db) => DatabaseKey(db.Path);
    private static string DatabaseKey(string path)
    {
        var full = Path.GetFullPath(path);
        return OperatingSystem.IsWindows() ? full.ToLowerInvariant() : full;
    }
    private static string TaskKey(string taskId) => TaskPrefix + taskId;
    private static string HistoryKey(string taskId) => HistoryPrefix + taskId;
    private static string ChildKey(string taskId) => ChildPrefix + taskId;
    private static string RollbackKey(string taskId) => RollbackPrefix + taskId;
    private static long Now() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

    internal static string SubjectForSession(string session) =>
        HarnessExecution.AgentSubject(WorkspaceIds.Require(session));

    internal static (string Owner, string Session) EnsureSessionIdentity(MemoryDb db, string role = "PresetAgent")
    {
        var session = db.Get(AgentRun.Prefix + "session");
        if (session is null || !WorkspaceIds.IsValid(session))
        {
            session = WorkspaceIds.New();
            db.WriteInternal((AgentRun.Prefix + "session", session));
        }
        var owner = HarnessExecution.Agent(session, role).Subject;
        return (owner, session);
    }

    internal static bool IsActive(string database, string taskId)
    {
        lock (Gate) return Active.ContainsKey((DatabaseKey(database), taskId));
    }

    /// <summary>
    /// Advances the display phase of a running exec task without changing its
    /// durable outbox/terminal semantics. Terminal tasks are never resurrected.
    /// </summary>
    internal static void SetPhase(MemoryDb db, string taskId, string owner, string session, string phase)
    {
        WorkspaceIds.Require(taskId);
        var database = DatabaseKey(db);
        lock (Gate)
        {
            var record = ReadRecord(db, taskId);
            if (record is null || !record.Running || record.Owner != owner || record.Session != session ||
                !Active.ContainsKey((database, taskId))) return;
            if (record.Raw.GetString("phase") == phase) return;
            var raw = (JsonObject)record.Raw.DeepClone();
            raw["phase"] = phase;
            db.WriteInternal((TaskKey(taskId), raw.ToJsonString()));
        }
    }

    internal static void SetDetached(MemoryDb db, string taskId, string owner, string session)
    {
        WorkspaceIds.Require(taskId);
        var database = DatabaseKey(db);
        lock (Gate)
        {
            var record = ReadRecord(db, taskId);
            if (record is null || !record.Running || record.Owner != owner || record.Session != session ||
                !Active.ContainsKey((database, taskId))) return;
            if (record.Raw.GetBoolean("detached")) return;
            var raw = (JsonObject)record.Raw.DeepClone();
            raw["detached"] = true;
            db.WriteInternal((TaskKey(taskId), raw.ToJsonString()));
        }
    }

    internal static OutboxTaskHandle Begin(MemoryDb db, string taskId, string source, string owner, string session,
        string name, string? workerId, JsonObject? metadata, CancellationToken lifetime,
        CancellationTokenSource? cancellation = null, Action? cancel = null)
    {
        WorkspaceIds.Require(taskId);
        if (SourceDefinition(source) is null) throw new ArgumentException("Provide a registered background task source.");
        if (string.IsNullOrWhiteSpace(owner) || !WorkspaceIds.IsValid(session))
            throw new ArgumentException("Provide the trusted owner session for the background task.");
        var database = DatabaseKey(db);
        var key = (database, taskId);
        CancellationTokenSource cts;
        lock (Gate)
        {
            if (Active.ContainsKey(key) || db.Get(TaskKey(taskId)) is not null ||
                db.Get(HistoryKey(taskId)) is not null || db.Get(ChildKey(taskId)) is not null)
                throw new InvalidOperationException("A background task with this ID already exists.");
            cts = cancellation ?? CancellationTokenSource.CreateLinkedTokenSource(lifetime);
            var raw = metadata is null ? new JsonObject() : (JsonObject)metadata.DeepClone();
            raw["version"] = 1;
            raw["task"] = taskId;
            raw["run"] = taskId;
            raw["id"] = workerId ?? taskId;
            raw["worker"] = workerId ?? "";
            raw["source"] = source;
            raw["owner"] = owner;
            raw["session"] = session;
            raw["name"] = name;
            raw["status"] = "running";
            raw["result"] = "";
            raw["mirror"] = true;
            raw["created_at"] = Now();
            raw.Remove("value_count");
            db.WriteInternal((TaskKey(taskId), raw.ToJsonString()), (ChildKey(taskId), "{}"));
            var active = new ActiveTask(cts, source, owner, session);
            if (cancel is not null) active.TryAttach(cancel);
            Active[key] = active;
        }
        return new OutboxTaskHandle(taskId, source, owner, session, cts, cancellation is null);
    }

    internal static OutboxTerminalResult Complete(MemoryDb db, string taskId, string owner, string session,
        string status, string result, bool plain = false, JsonObject? metadata = null, bool notify = true,
        IReadOnlyList<(string Key, string? Content)>? execTerminalEntries = null) =>
        Complete(db, taskId, owner, session, status, result, plain, metadata, notify, execTerminalEntries,
            state: null, hasState: false);

    internal static OutboxTerminalResult Complete(MemoryDb db, string taskId, string owner, string session,
        string status, string result, JsonNode? state, bool plain = false, JsonObject? metadata = null, bool notify = true) =>
        Complete(db, taskId, owner, session, status, result, plain, metadata, notify, execTerminalEntries: null,
            state, hasState: true);

    private static OutboxTerminalResult Complete(MemoryDb db, string taskId, string owner, string session,
        string status, string result, bool plain, JsonObject? metadata, bool notify,
        IReadOnlyList<(string Key, string? Content)>? execTerminalEntries, JsonNode? state, bool hasState)
    {
        WorkspaceIds.Require(taskId);
        if (status is not ("finished" or "failed" or "cancelled" or "interrupted" or "archived"))
            throw new ArgumentException("Provide a terminal background task status.");
        var database = DatabaseKey(db);
        lock (Gate)
        {
            var record = ReadRecord(db, taskId);
            if (record is null || (record.Legacy && record.Running))
            {
                record = MigrateLegacyLocked(db, taskId, owner, session);
                if (record is null) return new(null, false, false);
            }
            if (record.Owner.Length > 0 && (record.Owner != owner || record.Session != session))
                return new(null, false, false);
            if (!record.Running)
            {
                ForgetActive(database, taskId);
                return new(record, false, false);
            }
            var terminal = FinishLocked(db, record, status, result, plain, metadata, notify, out var notified,
                execTerminalEntries, state, hasState);
            ForgetActive(database, taskId);
            return new(terminal, true, notified);
        }
    }

    internal static OutboxCancelResult Cancel(MemoryDb db, string owner, string session, string taskId)
    {
        if (!WorkspaceIds.IsValid(taskId)) return new(false, false, false, null);
        var database = DatabaseKey(db);
        CancellationTokenSource? cancel = null;
        Action[]? controllers = null;
        OutboxCancelResult result;
        lock (Gate)
        {

            var record = ReadRecord(db, taskId);
            if (record is null || record.Legacy)
            {
                record = MigrateLegacyLocked(db, taskId, owner, session);
                if (record is null) return new(false, false, false, null);
            }
            if (record.Owner != owner || record.Session != session)
                return new(false, false, false, null);
            if (!record.Running)
            {
                ForgetActive(database, taskId);
                return new(false, false, false, record);
            }
            if (Active.TryGetValue((database, taskId), out var active) &&
                active.Owner == owner && active.Session == session)
            {
                if (!active.RequestCancellation(out controllers)) return new(false, false, false, record);
                cancel = active.Cancellation;
                result = new(true, false, false, record);
            }
            else
            {
                if (!CanRecoverAutomatically(record)) return new(false, false, false, record);
                var (status, message) = LegacySubagentRecovery(db, record);
                var terminal = FinishLocked(db, record, status, message, false, null, true, out var notified);
                result = new(false, true, notified, terminal);
            }
        }
        if (controllers is not null)
            foreach (var controller in controllers) InvokeCancellationController(controller);
        if (cancel is not null)
        {
            try { _ = cancel.CancelAsync(); }
            catch (ObjectDisposedException) { }
        }
        return result;
    }

    private static void InvokeCancellationController(Action cancel)
    {
        try { cancel(); }
        catch (Exception error) when (error is not OutOfMemoryException) { }
    }
}
