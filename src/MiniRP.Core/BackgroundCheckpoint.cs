using System.Text.Json;
using System.Text.Json.Nodes;

namespace MiniRP.Core;

internal sealed class CheckpointKey(string route, string baseline, JsonArray history)
{
    internal const int FormatVersion = 4;
    private readonly string full = JsonValues.Serialize(history);

    public string Route => route;

    public bool Matches(JsonObject edit)
    {
        var count = edit.GetInt32("count", -1);
        if (edit.GetInt32("version") != FormatVersion || count < 0 || count > history.Count ||
            edit.GetString("route") != route || edit.GetString("baseline") != baseline)
            return false;
        var prefix = count == history.Count ? full : JsonValues.Serialize(CompactionPlan.CopyPrefix(history, count));
        return ContextUsage.Fingerprint(prefix) == edit.GetString("prefix");
    }

    public JsonObject Snapshot() => new()
    {
        ["version"] = FormatVersion,
        ["count"] = history.Count,
        ["prefix"] = ContextUsage.Fingerprint(full),
        ["route"] = route,
        ["baseline"] = baseline
    };
}

// A background request is pending until it produces a matching checkpoint, fails or is cancelled.
internal sealed class BackgroundCheckpoint(MemoryDb db) : IDisposable
{
    private const string PreparedKey = "_context/prepared-compaction";
    private readonly object gate = new();
    private JsonObject? prepared = ReadPrepared(db);
    private JsonObject? failedPreparation;
    private bool failureReported;
    private (JsonObject Edit, CancellationTokenSource Cancellation, Task<JsonObject?> Task)? pending;

    public (JsonObject? Ready, Task<JsonObject?>? Pending, bool Failed, bool ReportFailure) Match(CheckpointKey key, bool enabled)
    {
        lock (gate)
        {
            var ready = enabled && prepared is not null && key.Matches(prepared) ? prepared : null;
            if (pending is { } job && (!enabled || !key.Matches(job.Edit))) CancelPending();
            var failed = enabled && failedPreparation is not null && key.Matches(failedPreparation);
            var reportFailure = failed && !failureReported;
            failureReported |= reportFailure;
            return (ready, pending?.Task, failed, reportFailure);
        }
    }

    public void Start(JsonObject edit, JsonArray snapshot,
        Func<JsonArray, Action<string>?, CancellationToken, Task<string>> fork, CancellationToken cancellationToken)
    {
        var source = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var token = source.Token;
        lock (gate)
        {
            var task = Task.Run(async () =>
            {
                try
                {
                    var result = await fork(snapshot, null, token);
                    lock (gate)
                    {
                        if (token.IsCancellationRequested || !ReferenceEquals(pending?.Edit, edit)) return null;
                        var completed = (JsonObject)edit.DeepClone();
                        completed["summary"] = result;
                        db.Write(PreparedKey, JsonValues.Serialize(completed), internalWrite: true);
                        return prepared = completed;
                    }
                }
                catch (Exception error) when (error is not OutOfMemoryException)
                {
                    // The foreground path can retry using the latest complete history.
                    lock (gate)
                        if (!token.IsCancellationRequested && ReferenceEquals(pending?.Edit, edit))
                        {
                            failedPreparation = edit;
                            failureReported = false;
                        }
                    return null;
                }
                finally
                {
                    lock (gate)
                        if (ReferenceEquals(pending?.Edit, edit))
                        {
                            pending = null;
                            source.Dispose();
                        }
                }
            });
            pending = (edit, source, task);
        }
    }

    private static JsonObject? ReadPrepared(MemoryDb db)
    {
        try
        {
            var edit = JsonNode.Parse(db.Get(PreparedKey) ?? "null") as JsonObject;
            return edit.GetInt32("version") == CheckpointKey.FormatVersion &&
                ContextCheckpoint.IsValid(edit.GetString("summary")) ? edit : null;
        }
        catch (JsonException) { return null; }
    }

    public void Reject(JsonObject edit)
    {
        lock (gate)
        {
            if (!ReferenceEquals(prepared, edit)) return;
            db.Write(PreparedKey, "{}", internalWrite: true);
            prepared = null;
            failedPreparation = edit;
            failureReported = true;
        }
    }

    public void Invalidate()
    {
        lock (gate)
        {
            CancelPending();
            if (prepared is not null) db.Write(PreparedKey, "{}", internalWrite: true);
            prepared = null;
            failedPreparation = null;
            failureReported = false;
        }
    }

    private void CancelPending()
    {
        if (pending is not { } job) return;
        pending = null;
        job.Cancellation.Cancel();
        job.Cancellation.Dispose();
    }

    public void Dispose()
    {
        lock (gate) CancelPending();
    }
}
