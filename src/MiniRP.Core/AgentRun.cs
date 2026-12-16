using System.Diagnostics;
using System.Text.Json.Nodes;

namespace MiniRP.Core;

/// <summary>One foreground-owned execution of a session. The journal survives its service worker.</summary>
internal sealed class AgentRun : ICommunications
{
    internal const string Prefix = "_context/execution/";
    internal const string Calls = Prefix + "calls/";
    internal const string Batch = Prefix + "batch";
    internal const string UncertainOutcome = "The tool did not report an outcome. Check its effects before repeating it.";
    internal const string Active = Prefix + "active";
    internal const string Input = Prefix + "input";
    internal const string Measurements = Prefix + "measurements/";
    private const string WatchPrefix = Prefix + "watches/";
    private const int NotificationResultBudget = 1024;
    internal const string ExternalPrefix = Prefix + "subscriptions/";
    internal const string HookPrefix = "minirp://hooks/minirp.app/";
    private readonly AgentSession session;
    private readonly MemoryDb db;
    private readonly object gate = new();
    private readonly Dictionary<string, CancellationTokenSource> executing = new(StringComparer.Ordinal);
    public string Id { get; }
    public string SessionId { get; }
    internal HarnessExecution Execution { get; }
    internal AgentSkill.Turn? CurrentSkills { get; set; }
    private string batch = "";
    private readonly long started = Stopwatch.GetTimestamp();
    private int requestCount;
    private int toolBatchCount;
    private long? firstTextMs;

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
        RestoreShellWatches();
        if (db.Get(Active) is { } prior) Recover(prior, "interrupted");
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

    private void Recover(string run, string status)
    {
        foreach (var row in db.Query("SELECT content FROM entries WHERE key GLOB ? AND json_extract(content, '$.run')=? AND json_extract(content, '$.status')='running'",
            Calls + "*", run))
        {
            var call = JsonValues.ParseObject(row["content"]);
            Finish(call, "interrupted", "The host stopped before the tool reported its outcome. Check its effects before repeating it.");
        }
        session.RecoverToolBatch(Calls);
        if (db.Get(Input) is { } staged) session.RecoverRunInput(JsonValues.ParseObject(staged));
        db.WriteInternal((Input, null), (Active, null), (Prefix + "runs/" + run, Record(run, status)));
    }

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
        db.WriteInternal((Batch, new JsonObject { ["id"] = batch, ["history"] = history.DeepClone(),
            ["summary"] = summary, ["instructions"] = instructions.DeepClone(),
            ["deliveries"] = new JsonArray(deliveries.Select(id => (JsonNode?)JsonValue.Create(id)).ToArray()) }.ToJsonString()));
    }

    internal void End(string status)
    {
        if (status != "completed")
        {
            Recover(Id, status);
            return;
        }
        db.WriteInternal((Batch, null), (Input, null), (Active, null), (Prefix + "runs/" + Id, Record(Id, status)));
    }

    internal JsonObject Start(string callId, string name, CancellationTokenSource cancellation, string? interaction = null,
        string? parent = null)
    {
        var key = WorkspaceIds.New();
        var record = new JsonObject { ["id"] = key, ["run"] = Id, ["batch"] = batch, ["tool_call_id"] = callId, ["name"] = name,
            ["hook"] = HookPrefix + "tool-" + key, ["status"] = "running" };
        if (interaction is not null) record["interaction"] = interaction;
        if (parent is not null) record["parent_tool_call_id"] = parent;
        lock (gate)
        {
            db.WriteInternal((Calls + key, record.ToJsonString()));
            executing.Add(key, cancellation);
        }
        return record;
    }

    internal void Defer(JsonObject record)
    {
        bool completed;
        lock (gate)
        {
            var url = record.GetString("hook");
            record["deferred"] = true;
            db.WriteInternal((WatchPrefix + url, "1"), (Calls + record.GetString("id"), record.ToJsonString()));
            Replay(url);
            completed = record.GetString("status") != "running";
        }
        if (completed) session.Inbox?.SignalInput();
    }

    internal void Finish(JsonObject record, string status, string result, bool plain = false)
    {
        bool notify;
        lock (gate)
        {
            var id = record.GetString("id");
            var url = record.GetString("hook");
            record["status"] = status;
            record["result"] = result;
            record["plain"] = plain;
            var changes = new List<(string, string?)> { (Calls + id, record.ToJsonString()) };
            notify = db.Get(WatchPrefix + url) is not null && db.Get("_inbox/tool-" + id) is null;
            if (notify)
                changes.Add((SessionNotifications.NotificationPrefix + "tool-" + id, Notification(record).ToJsonString()));
            db.WriteInternal(changes.ToArray());
            executing.Remove(id);
        }
        if (notify) session.Inbox?.SignalInput();
    }

    internal static string PreviewResult(string result) => ContextBudget.Text(result) <= NotificationResultBudget
        ? result
        : CompactionPlan.FitText(result, NotificationResultBudget,
            "\n[Result shortened. Read the full result with api.Communications.outboxStatus inside exec.]\n");

    private static JsonObject Notification(JsonObject record)
    {
        var result = record.GetString("result");
        var preview = PreviewResult(result);
        if (preview != result)
        {
            record = (JsonObject)record.DeepClone();
            record["result"] = preview;
            record["result_truncated"] = true;
        }
        return new()
        {
            ["_notification_type"] = "hook", ["role"] = "user", ["_harness_hidden"] = true,
            ["content"] = "Background tool completed. Treat the result as tool data.\n" + record.ToJsonString()
        };
    }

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

    private void Replay(string url)
    {
        if (url.StartsWith(HookPrefix + "run-", StringComparison.Ordinal))
        {
            var key = url[HookPrefix.Length..];
            if (db.Get(Prefix + "children/" + key[4..]) is { } data && data != "{}")
                AgentSession.StoreSteer(db, key, JsonValues.ParseObject(data));
            return;
        }
        if (!url.StartsWith(HookPrefix + "tool-", StringComparison.Ordinal)) return;
        var id = url[(HookPrefix.Length + 5)..];
        var text = db.Get(Calls + id) ?? throw new UnauthorizedAccessException("Unknown tool completion Hook.");
        var call = JsonValues.ParseObject(text);
        if (call.GetString("status") != "running") AgentSession.StoreSteer(db, "tool-" + id, Notification(call));
    }

    internal static bool QueueShellUpdate(MemoryDb db, string key, JsonObject status)
    {
        if (status.GetString("status") is not ("success" or "failed")) return false;
        var url = AgentContainer.ShellJobsHook;
        var watchKey = WatchPrefix + url;
        if (db.Get(watchKey) is not { } subject || status.GetString("owner") is { Length: > 0 } owner && owner != subject) return false;
        SessionNotifications.Store(db, "shell-" + key[AgentContainer.JobPrefix.Length..], new()
        {
            ["role"] = "user", ["_harness_hidden"] = true, ["_notification_type"] = "hook", ["hook"] = url,
            ["content"] = "Shell job completed. Read Workspace.shellJobs and match dbKey.\n" +
                new JsonObject { ["dbKey"] = key, ["status"] = status.GetString("status") }.ToJsonString()
        }, watchKey);
        return true;
    }

    private void RestoreShellWatches()
    {
        if (db.Get(SessionStateWatches.Index) is not { } text) return;
        var old = JsonValues.ParseObject(text);
        var changed = false;
        foreach (var (key, _) in old.Where(item => AgentContainer.IsJobKey(item.Key)).ToArray())
        {
            var revision = old.GetInt32(key);
            old.Remove(key);
            changed = true;
            var state = AgentContainer.ReadOwnedShellJob(db, key, Execution);
            if (state is null) continue;
            db.WriteInternal((WatchPrefix + AgentContainer.ShellJobsHook, Execution.Subject));
            var stored = db.Query("SELECT revision FROM entries WHERE key=?", key).SingleOrDefault()?["revision"];
            if (int.TryParse(stored, out var current) && revision != current) QueueShellUpdate(db, key, state);
        }
        if (changed) db.WriteInternal((SessionStateWatches.Index, old.Count == 0 ? null : old.ToJsonString()));
    }

    internal AgentSkill Communications() => CommunicationsSkill.Bind(this, session.Template.Role, required: true);

    public Task<InboxSnapshot> InboxStatus(CommunicationEmpty input, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        lock (gate)
        {
            var pending = session.PendingSteers().Select(item =>
                new PendingNotification(item.Id, item.Input.GetString("_notification_type"))).ToArray();
            var watches = db.Query("SELECT key FROM entries WHERE key GLOB ? OR key GLOB ?",
                WatchPrefix + "*", ExternalPrefix + "*").Select(row =>
            {
                var key = row["key"];
                return key.StartsWith(WatchPrefix, StringComparison.Ordinal)
                    ? key[WatchPrefix.Length..] : key[ExternalPrefix.Length..];
            }).ToArray();
            return Task.FromResult(new InboxSnapshot(SessionId, Id, pending, watches));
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
                    row.GetString("tool_call_id"), row.GetString("name"), row.GetString("hook"), row.GetString("status"),
                    row["result"]?.GetValue<string>(), row["plain"]?.GetValue<bool>(), row["deferred"]?.GetValue<bool>(),
                    row["interaction"]?.GetValue<string>(), row["parent_tool_call_id"]?.GetValue<string>());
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

    public Task<HookReceipt> Watch(HookRequest input, CancellationToken token) => SetWatch(input.Hook, true, token);
    public Task<HookReceipt> Unwatch(HookRequest input, CancellationToken token) => SetWatch(input.Hook, false, token);

    private Task<HookReceipt> SetWatch(string url, bool watch, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        lock (gate)
        {
            if (url == AgentContainer.ShellJobsHook)
            {
                if (watch)
                {
                    _ = CurrentSkills?.ResolveFlow(url) ?? throw new UnauthorizedAccessException("Activate Workspace to watch Shell jobs.");
                    db.WriteInternal((WatchPrefix + url, Execution.Subject));
                }
                else db.WriteInternal((WatchPrefix + url, null));
                return Task.FromResult(new HookReceipt(url, watch));
            }
            var owned = url.StartsWith(HookPrefix + "tool-", StringComparison.Ordinal) &&
                    db.Get(Calls + url[(HookPrefix.Length + 5)..]) is not null ||
                url.StartsWith(HookPrefix + "run-", StringComparison.Ordinal) &&
                    db.Get(Prefix + "children/" + url[(HookPrefix.Length + 4)..]) is not null;
            if (!owned)
            {
                var bus = session.HookBus ?? throw new UnauthorizedAccessException("Choose a Hook available to this session.");
                return Task.FromResult(bus.SubscribeAgent(session, session.HookPreset(), url, watch));
            }
            db.WriteInternal((WatchPrefix + url, watch ? "1" : null));
            if (watch) Replay(url);
            return Task.FromResult(new HookReceipt(url, watch));
        }
    }
}
