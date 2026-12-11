using System.Text.Json.Nodes;
using static MiniRP.Core.CompactionPlan;

namespace MiniRP.Core;

internal sealed class ContextCompactor(MemoryDb db, string agent,
    Func<string, string, string> archive, Action<JsonObject> emit) : IDisposable
{
    private readonly BackgroundCheckpoint background = new(db);
    private (string Route, int Failures, long RetryAt, bool OverCapacity)? failedForeground;

    public async Task<string> Compact(ModelClient selected, JsonArray history, string summary, string instructions, ContextBudget budget,
        Func<JsonArray, string, bool, int> measure, IEnumerable<JsonObject> pending, Func<JsonObject, bool> isCommitted,
        Action<string, bool> applied, Func<JsonArray, string, JsonArray> prompt,
        Func<JsonArray, Action<string>?, CancellationToken, Task<string>> fork,
        CancellationToken cancellationToken, bool prepareOnly = false, int? initialTokens = null)
    {
        var provider = selected.SelectedProvider;
        if (prepareOnly && !budget.Background) return summary;
        var used = initialTokens ?? measure(history, summary, true);
        if (used < (budget.Background ? budget.Soft : budget.Hard)) return summary;
        var key = new CheckpointKey(ContextUsage.Route(provider) + $"/{budget.Soft}/{budget.Hard}",
            ContextUsage.Fingerprint(JsonValues.Serialize(new JsonArray(summary, instructions))), history);
        var (ready, preparation, failed, reportFailure) = background.Match(key, budget.Background);

        var fixedTokens = measure(new(), "", false);
        if (fixedTokens > budget.Capacity)
        {
            if (!prepareOnly) budget.EnsureFits(used);
            return summary;
        }
        bool Fits(int cut, string next, IReadOnlyDictionary<int, JsonObject?>? retained, out int after)
        {
            var checkpoint = ContextCheckpoint.WithArchive(next, ContextCheckpoint.ArchivePlaceholder);
            after = measure(Preview(history, cut, retained), checkpoint, false);
            return after <= budget.Capacity && after < measure(history, summary, false);
        }

        void Prepare()
        {
            if (ready is not null || preparation is not null || failed || history.Count == 0) return;
            background.Start(key.Snapshot(), prompt(history, summary), fork, cancellationToken);
        }

        var mustWait = used >= budget.BlockingThreshold;
        if (prepareOnly || used < budget.Hard || !mustWait && ready is null)
        {
            if (reportFailure) ReportBackgroundFailure();
            if (prepareOnly || !budget.PrepareAfterReply) Prepare();
            return summary;
        }

        if (mustWait && ready is null && preparation is not null)
        {
            ready = await preparation.WaitAsync(cancellationToken);
            if (ready is null) reportFailure |= background.Match(key, budget.Background).ReportFailure;
        }
        cancellationToken.ThrowIfCancellationRequested();
        if (reportFailure) ReportBackgroundFailure();
        if (ready is not null)
        {
            var cut = ready.GetInt32("count");
            var next = ContextCheckpoint.ValidateSavedIndex(ready.GetString("summary"), db);
            // An interrupted request can still have undelivered input inside the snapshot.
            // Let it reach the model, or use foreground compaction to protect it if the window is full.
            var containsPending = pending.Any(message => history.IndexOf(message) is >= 0 and var index && index < cut);
            if (!containsPending)
            {
                if (Fits(cut, next, null, out var after))
                {
                    summary = Apply(history, summary, cut, next, null, isCommitted, applied, preparedInBackground: true).Summary;
                    Invalidate();
                    used = after;
                }
                else
                {
                    background.Reject(ready);
                    ReportBackgroundFailure();
                }
            }
        }
        if (used < budget.BlockingThreshold) return summary;

        var overCapacity = used > budget.Capacity;
        var previousFailure = failedForeground is { } attempt && attempt.Route == key.Route
            ? failedForeground : null;
        if (previousFailure is { } failure && (!overCapacity || failure.OverCapacity) && Environment.TickCount64 < failure.RetryAt)
        {
            budget.EnsureFits(used);
            return summary;
        }

        var foregroundCut = history.Count;
        var inputBudget = Math.Max(0, budget.Hard - fixedTokens - ContextBudget.Text(summary));
        var retained = KeepPending(history, pending, inputBudget, used >= budget.SafetyThreshold);
        if (retained.Count == foregroundCut && retained.Values.All(value => value is null))
        {
            budget.EnsureFits(used);
            return summary;
        }

        var block = StartTrace();
        var status = "Context compaction did not complete. Original history retained.";
        var didApply = false;
        try
        {
            string next;
            try
            {
                next = await fork(prompt(history, summary),
                    reasoning => emit(new() { ["kind"] = "delta", ["agent"] = agent, ["block"] = block,
                        ["type"] = "reasoning", ["text"] = reasoning }), cancellationToken);
                cancellationToken.ThrowIfCancellationRequested();
                next = ContextCheckpoint.ValidateSavedIndex(next, db);
                if (!Fits(foregroundCut, next, retained, out _)) throw new IOException(status);
            }
            catch (IOException) when (!cancellationToken.IsCancellationRequested)
            {
                var failures = Math.Min(6, (previousFailure?.Failures ?? 0) + 1);
                var delay = Math.Min(120000, 5000 << (failures - 1));
                failedForeground = (key.Route, failures, Environment.TickCount64 + delay, overCapacity);
                budget.EnsureFits(used);
                return summary;
            }
            var result = Apply(history, summary, foregroundCut, next, retained, isCommitted, applied, false);
            didApply = true;
            Invalidate();
            status = "Full history retained at " + result.Archive;
            return result.Summary;
        }
        finally
        {
            EndTrace(block, status, failed: !didApply);
        }
    }

    private (string Summary, string Archive) Apply(JsonArray history, string previousSummary, int cut, string next,
        IReadOnlyDictionary<int, JsonObject?>? pending, Func<JsonObject, bool> isCommitted, Action<string, bool> applied,
        bool preparedInBackground)
    {
        var key = archive(JsonValues.Serialize(new JsonObject
        {
            ["history"] = CopyPrefix(history, cut), ["previous_summary"] = previousSummary
        }), "history");
        var committedOnly = true;
        for (var index = cut - 1; index >= 0; index--)
        {
            if (pending is null || !pending.TryGetValue(index, out var preview))
            {
                if (history[index] is JsonObject removed) committedOnly &= isCommitted(removed);
                history.RemoveAt(index);
            }
            else if (preview is not null)
            {
                var message = (JsonObject)history[index]!;
                committedOnly &= isCommitted(message);
                message["content"] = JsonValues.Clone(preview["content"]);
                if (preview.ContainsKey("attachments")) message["attachments"] = JsonValues.Clone(preview["attachments"]);
            }
        }
        var summary = ContextCheckpoint.WithArchive(next, key);
        applied(summary, committedOnly);
        var block = preparedInBackground ? StartTrace() : null;
        emit(new() { ["kind"] = "compacted", ["agent"] = agent, ["key"] = key });
        if (block is not null) EndTrace(block, "Used the background checkpoint. Full history retained at " + key);
        return (summary, key);
    }

    public void Invalidate()
    {
        background.Invalidate();
        failedForeground = null;
    }

    public void Dispose() => background.Dispose();

    private string StartTrace()
    {
        var block = JsonValues.NewId();
        emit(new() { ["kind"] = "context_trace", ["agent"] = agent, ["block"] = block, ["running"] = true });
        return block;
    }

    private void EndTrace(string block, string status, bool failed = false) =>
        emit(new() { ["kind"] = "context_trace", ["agent"] = agent, ["block"] = block, ["running"] = false,
            ["text"] = status, ["compaction_failed"] = failed });

    private void ReportBackgroundFailure() =>
        EndTrace(JsonValues.NewId(), "Background context compaction did not complete. Original history retained.", failed: true);
}
