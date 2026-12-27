using System.Text.Json;
using System.Text.Json.Nodes;

namespace MiniRP.Core;

/// <summary>
/// Shared Outbox producer contract. A source is identified by its stable
/// string ID (for example exec, subagentRun, question or shell) and is
/// registered by the producer itself so AgentOutbox never hard-codes a closed
/// union of task kinds.
/// </summary>
internal sealed record OutboxSourceDefinition(
    string Source,
    bool ValueTask = false,
    Func<OutboxCallContext, OutboxTaskRecord, bool>? Authorize = null,
    Func<OutboxCallContext, OutboxTaskRecord, long, int, CancellationToken, Task<OutboxHistoryPage>>? ReadHistory = null,
    IReadOnlyList<OutboxControllerMember>? ControllerMembers = null,
    JsonObject? StateSchema = null,
    string? Kind = null)
{
    internal string PublicKind => string.IsNullOrWhiteSpace(Kind) ? Source : Kind;
    internal bool IsAuthorized(OutboxCallContext context, OutboxTaskRecord record) =>
        Authorize?.Invoke(context, record) ?? true;

    internal OutboxControllerMember? Member(string name) =>
        ControllerMembers?.FirstOrDefault(member => member.Name == name);
}

internal sealed record OutboxControllerMember(
    string Name,
    JsonObject InputSchema,
    JsonObject ReturnsSchema,
    Func<OutboxCallContext, OutboxTaskRecord, JsonObject, CancellationToken, Task<JsonNode?>> Handler);

internal delegate Task<JsonNode?> SkillTaskTransport(string operation, JsonObject args, CancellationToken token);

/// <summary>
/// The trusted current session view used to locate, project, authorize and
/// cancel Outbox tasks. Owner and session are derived from the active run or
/// the session's persisted identity, never from a caller-supplied argument.
/// </summary>
internal sealed record OutboxCallContext(
    AgentSession Session,
    AgentRun? Run,
    MemoryDb Db,
    string Owner,
    string SessionId);

internal sealed record OutboxHistoryPage(JsonArray Items, long Cursor, long NextCursor, bool Finished)
{
    internal JsonObject ToWire()
    {
        var wire = new JsonObject
        {
            ["items"] = Items.DeepClone(),
            ["cursor"] = Cursor.ToString(System.Globalization.CultureInfo.InvariantCulture)
        };
        if (!Finished || NextCursor > Cursor)
            wire["nextCursor"] = NextCursor.ToString(System.Globalization.CultureInfo.InvariantCulture);
        return wire;
    }
}

internal sealed record OutboxTaskView(
    string Id,
    string Status,
    OutboxSourceDefinition Definition)
{
    internal string Source => Definition.Source;

    internal JsonObject ToWire() => SkillTaskContract.Wire(Id, Definition.PublicKind, Status, Definition.ValueTask,
        Definition.StateSchema, AgentOutbox.ControllerDescriptor(Definition));
}

internal static partial class AgentOutbox
{
    /// <summary>
    /// Trusted descriptor builder used by listTasks/getTask and producers. The
    /// fixed cancel member is always present; every other member comes from its
    /// registered source with validated parameter and return schemas.
    /// </summary>
    internal static JsonObject ControllerDescriptor(OutboxSourceDefinition definition) =>
        SkillTaskContract.Controller((definition.ControllerMembers ?? []).Select(member =>
            new SkillTaskControllerMember(member.Name, member.InputSchema, member.ReturnsSchema)));

    private static readonly Dictionary<string, OutboxSourceDefinition> Sources = new(StringComparer.Ordinal);
    private static readonly object SourceGate = new();
    /// <summary>Registers one task source owned by its producer.</summary>
    internal static void RegisterSource(OutboxSourceDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        if (string.IsNullOrWhiteSpace(definition.Source) || !SkillTaskContract.IsKind(definition.PublicKind))
            throw new ArgumentException("Provide a background task source with a valid task kind.");
        if (definition.ValueTask != (definition.StateSchema is not null) ||
            !definition.ValueTask && definition.ReadHistory is not null)
            throw new ArgumentException("Only a ValueTask source requires a State schema and can supply a history reader.");
        _ = ControllerDescriptor(definition);
        if (definition.StateSchema is { } schema) PluginRpc.Schema(schema, 0, native: true);
        lock (SourceGate)
        {
            if (!Sources.TryAdd(definition.Source, definition))
                throw new InvalidOperationException("A background task source with this ID is already registered.");
        }
    }

    internal static OutboxSourceDefinition? SourceDefinition(string source)
    {
        lock (SourceGate) return Sources.GetValueOrDefault(source);
    }

    private static OutboxSourceDefinition? DefinitionForRecord(OutboxTaskRecord record) => SourceDefinition(record.Source);

    internal static OutboxCallContext Context(AgentSession session, AgentRun? run = null)
    {
        ArgumentNullException.ThrowIfNull(session);
        SubagentCoordinator.EnsureOutboxSource();
        var sessionId = run?.SessionId ?? session.Db.Get(AgentRun.Prefix + "session") ?? "";
        if (!WorkspaceIds.IsValid(sessionId))
            throw new UnauthorizedAccessException("The current agent session is unavailable.");
        var owner = run?.Execution.Subject ?? HarnessExecution.Agent(sessionId, session.Name).Subject;
        return new(session, run, session.Db, owner, sessionId);
    }

    /// <summary>
    /// Lists all complete, currently authorized tasks owned by this session
    /// (live and terminal history). Unauthorized or revoked sources are omitted.
    /// </summary>
    internal static IReadOnlyList<OutboxTaskView> ListTasks(OutboxCallContext context)
    {
        RequireCurrentSession(context);
        var database = DatabaseKey(context.Db);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var rows = new List<OutboxTaskRecord>();
        lock (Gate)
        {
            // Match ReadRecord's precedence even when a canonical row is corrupt.
            foreach (var row in context.Db.Query(
                         "SELECT key,content FROM entries WHERE key GLOB ? OR key GLOB ? OR key GLOB ? " +
                         "ORDER BY CASE WHEN key GLOB ? THEN 0 WHEN key GLOB ? THEN 1 ELSE 2 END",
                         HistoryPrefix + "*", TaskPrefix + "*", ChildPrefix + "*", HistoryPrefix + "*", TaskPrefix + "*"))
            {
                var key = row["key"];
                var prefix = key.StartsWith(HistoryPrefix, StringComparison.Ordinal) ? HistoryPrefix :
                    key.StartsWith(TaskPrefix, StringComparison.Ordinal) ? TaskPrefix : ChildPrefix;
                var id = key[prefix.Length..];
                if (!WorkspaceIds.IsValid(id) || !seen.Add(id)) continue;
                var candidate = prefix == ChildPrefix ? ParseLegacy(id, row["content"]) : ParseOutbox(id, row["content"]);
                if (candidate is null) continue;
                var record = BindLegacyOwner(context, candidate);
                // Hard gate: migration or an optional source callback can never
                // make a foreign owner/session record visible in this session.
                if (MatchesOwner(context, record)) rows.Add(record);
            }
        }
        var result = new List<OutboxTaskView>();
        foreach (var record in rows.OrderBy(item => item.Raw["created_at"] is JsonValue time &&
                         time.TryGetValue<long>(out var timestamp) ? timestamp : 0)
                     .ThenBy(item => item.TaskId, StringComparer.Ordinal))
        {
            var definition = DefinitionForRecord(record);
            if (definition is null) continue;
            bool authorized;
            try { authorized = definition.IsAuthorized(context, record); }
            catch (Exception error) when (error is UnauthorizedAccessException or ArgumentException or
                InvalidOperationException or JsonException) { continue; }
            if (!authorized) continue;
            OutboxTaskRecord current;
            lock (Gate) current = RecoverIfOrphanedLocked(context.Db, database, record);
            result.Add(new(current.TaskId, current.Status, definition));
        }
        return result;
    }

    /// <summary>Reads one complete authorized task. Unknown or unavailable IDs fail.</summary>
    internal static OutboxTaskView GetTask(OutboxCallContext context, string taskId)
    {
        var (record, definition) = GetAuthorizedRecord(context, taskId);
        return new(record.TaskId, record.Status, definition);
    }

    private static bool MatchesOwner(OutboxCallContext context, OutboxTaskRecord record) =>
        record.Owner == context.Owner && record.Session == context.SessionId;

    private static void RequireCurrentSession(OutboxCallContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (!ReferenceEquals(context.Session.Db, context.Db) || !WorkspaceIds.IsValid(context.SessionId) ||
            context.Db.Get(AgentRun.Prefix + "session") != context.SessionId ||
            SubjectForSession(context.SessionId) != context.Owner)
            throw new UnauthorizedAccessException("The current agent session is unavailable.");
    }

    // Legacy child receipts lived only inside their owning session database.
    // Bind them to that session in memory so reading an archive needn't rewrite it.
    private static OutboxTaskRecord BindLegacyOwner(OutboxCallContext context, OutboxTaskRecord record) =>
        record.Legacy ? record with { Owner = context.Owner, Session = context.SessionId } : record;

    private static OutboxTaskRecord RecoverIfOrphanedLocked(MemoryDb db, string database, OutboxTaskRecord record)
    {
        if (!record.Running || !CanRecoverAutomatically(record) || Active.ContainsKey((database, record.TaskId)))
            return record;
        // A producer could have completed while its authorization callback was running.
        var current = ReadRecord(db, record.TaskId) ??
            throw new UnauthorizedAccessException("This task is unavailable.");
        if (!current.Running) return current;
        if (current.Legacy)
            current = MigrateLegacyLocked(db, record.TaskId, record.Owner, record.Session) ??
                throw new UnauthorizedAccessException("This task is unavailable.");
        var (status, message) = LegacySubagentRecovery(db, current);
        return FinishLocked(db, current, status, message, false, null, true, out _);
    }

    // Room questions can outlive their task execution. Only the Question
    // producer can reconcile an orphaned ledger row with the persisted pause.
    private static bool CanRecoverAutomatically(OutboxTaskRecord record) =>
        record.Source != QuestionRuntime.Source && DefinitionForRecord(record) is not null;

    private static (OutboxTaskRecord Record, OutboxSourceDefinition Definition) GetAuthorizedRecord(
        OutboxCallContext context, string taskId, bool recover = true)
    {
        RequireCurrentSession(context);
        if (!WorkspaceIds.IsValid(taskId)) throw new ArgumentException("Unknown task ID.");
        OutboxTaskRecord record;
        lock (Gate)
        {
            record = ReadRecord(context.Db, taskId) ?? throw new ArgumentException("Unknown task ID.");
            record = BindLegacyOwner(context, record);
            if (!MatchesOwner(context, record))
                throw new UnauthorizedAccessException("This task is unavailable.");
        }
        var definition = DefinitionForRecord(record) ??
            throw new UnauthorizedAccessException("This task source is unavailable.");
        if (!definition.IsAuthorized(context, record))
            throw new UnauthorizedAccessException("This task is unavailable.");
        if (recover)
            lock (Gate) record = RecoverIfOrphanedLocked(context.Db, DatabaseKey(context.Db), record);
        return (record, definition);
    }

    internal static OutboxCancelResult CancelTask(OutboxCallContext context, string taskId)
    {
        ArgumentNullException.ThrowIfNull(context);
        try
        {
            var (record, _) = GetAuthorizedRecord(context, taskId, recover: false);
            if (!record.Running) return new(false, false, false, record);
        }
        catch (Exception error) when (error is ArgumentException or UnauthorizedAccessException)
        { return new(false, false, false, null); }
        return Cancel(context.Db, context.Owner, context.SessionId, taskId);
    }

    internal static async Task<OutboxHistoryPage> ReadHistory(OutboxCallContext context, string taskId, long cursor = 0,
        int limit = 1024, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (cursor < 0) throw new ArgumentOutOfRangeException(nameof(cursor));
        if (limit < 0) throw new ArgumentOutOfRangeException(nameof(limit));
        token.ThrowIfCancellationRequested();
        var (record, definition) = GetAuthorizedRecord(context, taskId);
        if (!definition.ValueTask)
            throw new UnauthorizedAccessException("This task does not expose value history.");
        OutboxHistoryPage page;
        if (definition.ReadHistory is not null)
        {
            page = await definition.ReadHistory(context, record, cursor, limit, token).ConfigureAwait(false);
        }
        else
        {
            var count = StateCount(record.Raw);
            // Old Subagent archives preserved exactly one terminal report, before
            // State history existed. Present it using the canonical State codec.
            var savedReport = count == 0 && !record.Running && record.Source == SourceSubagent;
            if (savedReport) count = 1;
            if (cursor > count) throw new ArgumentOutOfRangeException(nameof(cursor));
            var take = (int)Math.Min(limit, count - cursor);
            var items = new JsonArray();
            for (var index = 0L; index < take; index++)
            {
                token.ThrowIfCancellationRequested();
                if (savedReport)
                {
                    items.Add(SavedSubagentState(record));
                    continue;
                }
                var key = ValueKey(taskId, cursor + index);
                var line = context.Db.Get(key) ??
                    throw new IOException("A committed ValueTask history entry is missing from storage.");
                JsonNode? value;
                try { value = JsonNode.Parse(line); }
                catch (JsonException error)
                { throw new IOException("A committed ValueTask history entry is invalid.", error); }
                items.Add(value);
            }
            var next = cursor + take;
            page = new OutboxHistoryPage(items, cursor, next, !record.Running && next >= count);
        }
        if (page.Cursor != cursor || page.NextCursor < cursor || page.NextCursor - cursor != page.Items.Count ||
            page.Items.Count > limit)
            throw new InvalidDataException("The ValueTask history page is invalid.");
        foreach (var item in page.Items)
        {
            token.ThrowIfCancellationRequested();
            ValidateState(definition, item);
        }
        // Reading or validating a page can take time, including an await in a producer's reader.
        token.ThrowIfCancellationRequested();
        _ = GetAuthorizedRecord(context, taskId, recover: false);
        return page;
    }

    private static JsonNode? SavedSubagentState(OutboxTaskRecord record) =>
        SubagentRunSkill.StateSubagentSpawn.Write(new SubagentOutput(
            record.WorkerId, record.TaskId, record.Name, record.Status, record.Result));

    private static long StateCount(JsonObject record)
    {
        if (!record.TryGetPropertyValue("value_count", out var value)) return 0;
        if (value is JsonValue number && number.TryGetValue<long>(out var count) && count >= 0) return count;
        throw new InvalidDataException("The ValueTask history count is invalid.");
    }

    internal static string ValueKey(string taskId, long index) =>
        "_context/outbox-values/" + WorkspaceIds.Require(taskId) + "/" +
        index.ToString("D12", System.Globalization.CultureInfo.InvariantCulture);

    // ExecOutputStore owns these committed JSONL blocks. Only publish them to
    // live watches; history reads use the same blocks directly.
    internal static void PublishExecState(MemoryDb db, string taskId, string committedLine, long index)
    {
        lock (Gate)
        {
            var key = (DatabaseKey(db), taskId);
            if (!Watches.ContainsKey(key) || !Active.TryGetValue(key, out var task) || task.Source != SourceExec) return;
            var state = JsonNode.Parse(committedLine);
            ToolArguments.ValidateResult(state, ExecOutputStateSchema);
            PublishToWatchersLocked(db, taskId, state, index);
        }
    }

    private static void ValidateState(OutboxSourceDefinition definition, JsonNode? state)
    {
        if (definition.StateSchema is { } schema) ToolArguments.ValidateResult(state, schema);
    }

    /// <summary>
    /// Dispatches a source-registered controller member. Lookup and ownership
    /// verification finish before the handler is invoked outside the Outbox
    /// lock; input and output are validated against the registered schemas.
    /// Control mode rejects all non-standard members.
    /// </summary>
    internal static async Task<JsonNode?> CallController(OutboxCallContext context, string taskId, string member,
        JsonObject arguments, bool controlMode, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(arguments);
        if (string.IsNullOrWhiteSpace(member)) throw new ArgumentException("Provide a controller member name.");
        token.ThrowIfCancellationRequested();
        if (controlMode)
            throw new UnauthorizedAccessException("Control mode does not expose custom task controller members.");
        var (record, definition) = GetAuthorizedRecord(context, taskId, recover: false);
        var target = definition.Member(member) ??
            throw new UnauthorizedAccessException("This task controller member is unavailable.");
        ToolArguments.Validate(arguments, target.InputSchema);
        var result = await target.Handler(context, record, arguments, token).ConfigureAwait(false);
        _ = GetAuthorizedRecord(context, taskId, recover: false);
        ToolArguments.ValidateResult(result, target.ReturnsSchema);
        return result;
    }

    /// <summary>
    /// Publishes one State value for a ValueTask and appends the same value to
    /// its durable, same-source readable incremental history. Terminal tasks
    /// are never resurrected. Returns the updated task record, or null when the
    /// caller no longer owns an active task.
    /// </summary>
    internal static OutboxTaskRecord? PublishState(MemoryDb db, string taskId, string owner, string session, JsonNode? state)
    {
        if (!WorkspaceIds.IsValid(taskId)) return null;
        var database = DatabaseKey(db);
        lock (Gate)
        {
            var record = ReadRecord(db, taskId);
            if (record is null || !record.Running || record.Owner != owner || record.Session != session ||
                !Active.ContainsKey((database, taskId))) return null;
            var definition = DefinitionForRecord(record);
            if (definition is null || !definition.ValueTask) return null;
            if (definition.ReadHistory is not null)
                throw new InvalidOperationException("This ValueTask source owns its history. Commit the State and notify it through the source adapter.");
            ValidateState(definition, state);
            var raw = (JsonObject)record.Raw.DeepClone();
            var count = StateCount(raw);
            var next = checked(count + 1);
            raw["value_count"] = next;
            db.WriteInternal((ValueKey(taskId, count), JsonValues.Serialize(state)),
                (TaskKey(taskId), raw.ToJsonString()));
            PublishToWatchersLocked(db, taskId, state, count);
            return record with { Raw = raw };
        }
    }

    /// <summary>
    /// Attaches a custom cancellation controller to one active task. The
    /// returned registration removes only this controller. Existing CTS based
    /// producers remain supported through <see cref="Begin"/>.
    /// </summary>
    internal static IDisposable AttachController(MemoryDb db, string taskId, string owner, string session, Action cancel)
    {
        ArgumentNullException.ThrowIfNull(cancel);
        if (!WorkspaceIds.IsValid(taskId)) throw new ArgumentException("Unknown task ID.");
        var database = DatabaseKey(db);
        lock (Gate)
        {
            var record = ReadRecord(db, taskId);
            if (record is null || !record.Running)
                return new ControllerRegistration(database, taskId, owner, session, cancel, attached: false);
            if (record.Owner != owner || record.Session != session)
                throw new UnauthorizedAccessException("This task is unavailable.");
            if (!Active.TryGetValue((database, taskId), out var active) || active.Owner != owner || active.Session != session)
                return new ControllerRegistration(database, taskId, owner, session, cancel, attached: false);
            if (!active.CancelRequested)
            {
                (active.Controllers ??= []).Add(cancel);
                return new ControllerRegistration(database, taskId, owner, session, cancel, attached: true);
            }
        }
        InvokeCancellationController(cancel);
        return new ControllerRegistration(database, taskId, owner, session, cancel, attached: false);
    }

    private sealed class ControllerRegistration(string database, string taskId, string owner, string session, Action cancel,
        bool attached) : IDisposable
    {
        private int disposed;

        public void Dispose()
        {
            if (!attached || Interlocked.Exchange(ref disposed, 1) != 0) return;
            lock (Gate)
            {
                if (!Active.TryGetValue((database, taskId), out var active) ||
                    active.Owner != owner || active.Session != session) return;
                active.Controllers?.Remove(cancel);
            }
        }
    }

}
