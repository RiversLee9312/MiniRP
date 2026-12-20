using System.Buffers;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace MiniRP.Core;

/// <summary>One foreground-owned execution of a session. The journal survives its service worker.</summary>
internal sealed class AgentRun : ICommunications
{
    internal enum TerminalStatus { Completed, Failed, Interrupted, Cancelled }

    internal const string Prefix = "_context/execution/";
    internal const string Calls = Prefix + "calls/";
    internal const string Batch = Prefix + "batch";
    internal const string UncertainOutcome = "The tool did not report an outcome. Check its effects before repeating it.";
    internal const string Active = Prefix + "active";
    internal const string Input = Prefix + "input";
    internal const string Measurements = Prefix + "measurements/";
    private const string WatchPrefix = Prefix + "watches/";
    internal const string ExternalPrefix = Prefix + "subscriptions/";
    internal const string HookPrefix = "minirp://hooks/minirp.app/";
    private readonly AgentSession session;
    private readonly MemoryDb db;
    private readonly object gate = new();
    private readonly Dictionary<string, CancellationTokenSource> executing = new(StringComparer.Ordinal);
    private CodeMode.RunVm? codeVm;
    public string Id { get; }
    public string SessionId { get; }
    internal HarnessExecution Execution { get; }
    internal AgentSkill.Turn? CurrentSkills { get; set; }
    private string batch = "";
    private readonly long started = Stopwatch.GetTimestamp();
    private int requestCount;
    private int toolBatchCount;
    private long? firstTextMs;

    internal CodeMode.RunVm? CodeVm(HostPort port) =>
        port.SupportsRunVm ? codeVm ??= new(port) : null;

    internal void WarmCodeVm(HostPort port, AgentSkill.Turn skills, CancellationToken ct)
    {
        if (port.SupportsRunVmPreparation) CodeVm(port)?.TryWarm(db, skills, ct);
    }

    internal Task ResetCodeVm() => codeVm?.Reset() ?? Task.CompletedTask;

    internal Task CommitCodeVm() => codeVm?.CommitStaged() ?? Task.CompletedTask;

    internal void CloseCodeVm() => codeVm?.Close();

    internal AgentRun(AgentSession session, string? requestedId,
        Func<(JsonObject? Input, string? Delivery)>? selectInput = null)
    {
        this.session = session;
        db = session.Db;
        SessionId = db.Get(Prefix + "session") ?? WorkspaceIds.New();
        Execution = HarnessExecution.Agent(SessionId, session.Name) with
        {
            Group = session.CreatorGroup(), Upstream = HarnessExecution.Current ?? HarnessExecution.Host()
        };
        Id = requestedId ?? Execution.Id;
        if (db.Get(Active) is { } prior) Recover(prior, TerminalStatus.Interrupted);
        // A paused fork retains the batch but deliberately has no active parent
        // worker. Restore its deliveries without finishing calls or firing hooks.
        else session.RecoverToolBatch(Calls);
        // Recover may acknowledge an input or complete a tool batch. Only select
        // the next delivery after those durable acknowledgements are visible.
        var (input, delivery) = selectInput?.Invoke() ?? default;
        if (input is not null) input[AgentSession.RunInputId] = Id;
        var staged = input is null ? null : new JsonObject { ["message"] = input.DeepClone(), ["delivery"] = delivery };
        db.WriteInternal((Prefix + "session", SessionId), (Active, Id), (Prefix + "runs/" + Id, Record(Id, "running")),
            (Input, staged?.ToJsonString()));
    }

    private void Recover(string run, TerminalStatus outcome)
    {
        foreach (var row in db.Query("SELECT content FROM entries WHERE key GLOB ? AND json_extract(content, '$.run')=? AND json_extract(content, '$.status')='running'",
            Calls + "*", run))
        {
            var call = JsonValues.ParseObject(row["content"]);
            Finish(call, TerminalStatus.Interrupted, "The host stopped before the tool reported its outcome. Check its effects before repeating it.");
        }
        session.RecoverToolBatch(Calls);
        if (db.Get(Input) is { } staged) session.RecoverRunInput(JsonValues.ParseObject(staged));
        db.WriteInternal((Input, null), (Active, null), (Prefix + "runs/" + run, Record(run, StatusName(outcome))));
    }

    internal static string StatusName(TerminalStatus status) => status.ToString().ToLowerInvariant();

    private string Record(string id, string status)
    {
        var record = new JsonObject { ["id"] = id, ["session"] = SessionId, ["status"] = status };
        if (id == Id) record["execution"] = Execution.Id;
        else if (db.Get(Prefix + "runs/" + id) is { } prior &&
            JsonValues.ParseObject(prior)["execution"] is JsonValue execution)
            record["execution"] = execution.DeepClone();
        if (id == Id && status != "running")
        {
            record["elapsed_ms"] = (long)Stopwatch.GetElapsedTime(started).TotalMilliseconds;
            record["model_requests"] = requestCount;
            record["tool_batches"] = toolBatchCount;
            record["first_text_ms"] = firstTextMs;
        }
        return record.ToJsonString();
    }

    internal JsonObject? LastMeasurement { get; private set; }

    internal void RecordModelRequest(string block, JsonObject measurement)
    {
        measurement["id"] = block;
        measurement["finished_at_ms"] = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        LastMeasurement = measurement;
        if (measurement["dispatch_wait_ms"] is not null) requestCount++;
        db.WriteInternal((Measurements + Id + "/" + block, measurement.ToJsonString()));
    }

    internal void MarkVisibleText() => firstTextMs ??= (long)Stopwatch.GetElapsedTime(started).TotalMilliseconds;

    internal void BeginBatch(JsonArray history, string summary, JsonObject instructions, IEnumerable<string> deliveries)
    {
        toolBatchCount++;
        batch = WorkspaceIds.New();
        // The checkpoint is serialized synchronously. Write the owned trees in
        // place, avoiding a second full history solely to reparent it in a frame.
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteString("id", batch);
            writer.WritePropertyName("history");
            history.WriteTo(writer);
            writer.WriteString("summary", summary);
            writer.WritePropertyName("instructions");
            instructions.WriteTo(writer);
            writer.WriteStartArray("deliveries");
            foreach (var delivery in deliveries) writer.WriteStringValue(delivery);
            writer.WriteEndArray();
            writer.WriteEndObject();
        }
        db.WriteInternal((Batch, Encoding.UTF8.GetString(buffer.WrittenSpan)));
    }

    internal void End(TerminalStatus status)
    {
        lock (gate)
        {
            if (db.Get(Active) != Id) return;
            if (status != TerminalStatus.Completed)
            {
                Recover(Id, status);
                return;
            }
            db.WriteInternal((Batch, null), (Input, null), (Active, null), (Prefix + "runs/" + Id, Record(Id, StatusName(status))));
        }
    }

    internal JsonObject Start(string callId, string name, CancellationTokenSource cancellation, string? interaction = null,
        string? parent = null, HarnessExecution? execution = null)
    {
        var key = WorkspaceIds.New();
        var record = new JsonObject { ["id"] = key, ["run"] = Id, ["batch"] = batch, ["tool_call_id"] = callId, ["name"] = name,
            ["status"] = "running" };
        if (execution is not null) record["execution"] = execution.Id;
        if (interaction is not null) record["interaction"] = interaction;
        if (parent is not null) record["parent_tool_call_id"] = parent;
        lock (gate)
        {
            db.WriteInternal((Calls + key, record.ToJsonString()));
            executing.Add(key, cancellation);
        }
        return record;
    }

    internal void Finish(JsonObject record, TerminalStatus status, string result, bool plain = false)
    {
        lock (gate)
        {
            var id = record.GetString("id");
            var key = Calls + id;
            if (db.Get(key) is not { } journal) return;
            var saved = JsonValues.ParseObject(journal);
            if (saved.GetString("status") != "running" || saved.GetString("run") != record.GetString("run")) return;
            record = saved;
            record["status"] = StatusName(status);
            record["result"] = result;
            record["plain"] = plain;
            db.WriteInternal((key, record.ToJsonString()));
            executing.Remove(id);
        }
    }

    internal static string PreviewResult(string result) => ContextBudget.Text(result) <= 1024
        ? result
        : CompactionPlan.FitText(result, 1024,
            "\n[Result shortened. Read the full result with api.Communications.outboxStatus inside exec.]\n");


    internal static void RegisterChild(MemoryDb db, string run) =>
        db.WriteInternal((Prefix + "children/" + run, "{}"));

    internal static void CompleteChild(MemoryDb db, string run, JsonObject input)
    {
        var id = "run-" + run;
        input["hook"] = HookPrefix + id;
        var data = input.ToJsonString();
        db.WriteInternal((Prefix + "children/" + run, data),
            (SessionNotifications.NotificationPrefix + id, db.Get("_inbox/" + id) is null ? data : null));
    }

    internal static void RetireLegacyObserverRecords(MemoryDb db)
    {
        var retired = db.Query("SELECT key FROM entries WHERE key GLOB ? OR key GLOB ? OR key IN (?,?)",
            WatchPrefix + "*", ExternalPrefix + "*", "_context/asset-watches", "_context/db-watches");
        if (retired.Count != 0) db.WriteInternal(retired.Select(row => (row["key"], (string?)null)).ToArray());
    }

    internal AgentSkill Communications() => CommunicationsSkill.Bind(this, session.Template.Role, required: true,
        allowsAction: session.HookBus is null ? static name => name is not ("subscribeFlow" or "unsubscribeFlow") : null);

    public Task<InboxSnapshot> InboxStatus(CommunicationEmpty input, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        lock (gate)
        {
            var pending = session.PendingSteers().Select(item =>
                new PendingNotification(item.Id, item.Input.GetString("_notification_type"))).ToArray();
            return Task.FromResult(new InboxSnapshot(SessionId, Id, pending,
                session.HookBus?.FlowSubscriptions(session, session.HookPreset()) ?? []));
        }
    }

    public Task<OutboxCall[]> OutboxStatus(OutboxQuery input, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        lock (gate)
        {
            OutboxCall Read(string id)
            {
                token.ThrowIfCancellationRequested();
                var row = JsonValues.ParseObject(db.Get(Calls + id) ?? throw new ArgumentException("Unknown call ID."));
                return new(row.GetString("id"), row.GetString("run"), row.GetString("batch"),
                    row.GetString("tool_call_id"), row.GetString("name"), row.GetString("status"),
                    row["result"]?.GetValue<string>(), row["plain"]?.GetValue<bool>(), row["deferred"]?.GetValue<bool>(),
                    row["interaction"]?.GetValue<string>(), row["parent_tool_call_id"]?.GetValue<string>(),
                    row["execution"]?.GetValue<string>());
            }
            return Task.FromResult<OutboxCall[]>(string.IsNullOrEmpty(input.Id)
                ? executing.Keys.Select(Read).ToArray() : [Read(input.Id)]);
        }
    }

    public Task<CancelReceipt> CancelCall(CommunicationId input, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        lock (gate)
        {
            if (executing.TryGetValue(input.Id, out var cancellation)) _ = cancellation.CancelAsync();
            return Task.FromResult(new CancelReceipt(cancellation is not null));
        }
    }


    public Task<FlowReceipt> SubscribeFlow(FlowSubscriptionRequest input, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var binding = input.Flow.Resolve();
        var bus = session.HookBus ?? throw new UnauthorizedAccessException("Flow subscriptions are unavailable.");
        return Task.FromResult(bus.SubscribeFlow(session, session.HookPreset(), binding.Origin, binding.Mode));
    }

    public Task UnsubscribeFlow(CommunicationId input, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var bus = session.HookBus ?? throw new UnauthorizedAccessException("Flow subscriptions are unavailable.");
        bus.UnsubscribeFlow(session, input.Id);
        return Task.CompletedTask;
    }

}
