using System.Text.Json.Nodes;
using static MiniRP.Core.CompactionPlan;

namespace MiniRP.Core;

internal sealed class ContextCompactor(MemoryDb db, string agent,
    Func<string, string, string> archive, Action<JsonObject> emit) : IDisposable
{
    private readonly BackgroundCheckpoint background = new(db);
    private (string Route, int Failures, long RetryAt, bool OverCapacity)? failedForeground;

    public async Task<string> Compact(ModelClient selected, JsonArray history, string summary, string instructions, ContextBudget budget,
        Func<JsonArray, string, bool, int> measure, Func<JsonObject, int> messageCost,
        JsonObject input, JsonObject request, IEnumerable<JsonObject> interruptions, Func<JsonObject, bool> isCommitted,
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
        bool Fits(JsonObject edit, out int after)
        {
            var checkpoint = ContextCheckpoint.WithArchive(edit.GetString("summary"), ContextCheckpoint.ArchivePlaceholder);
            after = measure(Preview(history, edit), checkpoint, false);
            return after <= budget.Capacity && after < measure(history, summary, false);
        }

        (JsonObject Edit, JsonObject[] Removed) MakePlan(bool mustFit)
        {
            var raw = measure(history, summary, false);
            var scale = Math.Min(1, (double)raw / Math.Max(1, used));
            var target = Math.Max(0, (int)(budget.Hard * .75 * scale) - fixedTokens - ContextBudget.Text(summary));
            var (edit, removed) = CompactionPlan.Plan(history, input, request, interruptions, target, messageCost, mustFit);
            edit["count"] = history.Count;
            return (edit, removed);
        }

        void Prepare()
        {
            if (ready is not null || preparation is not null || failed) return;
            var (edit, removed) = MakePlan(mustFit: false);
            if (removed.Length == 0) return;
            key.Stamp(edit);
            background.Start(edit, prompt(history, summary), fork, cancellationToken);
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
            if (Fits(ready, out var after))
            {
                summary = Apply(history, summary, ready, isCommitted, applied, preparedInBackground: true);
                Invalidate();
                used = after;
            }
            else
            {
                background.Reject(ready);
                ReportBackgroundFailure();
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

        var (foreground, dropped) = MakePlan(used >= budget.SafetyThreshold);
        if (dropped.Length == 0)
        {
            budget.EnsureFits(used);
            return summary;
        }

        var block = StartTrace();
        var status = "Context compaction did not complete. Original history retained.";
        var didApply = false;
        try
        {
            try
            {
                var next = await fork(prompt(history, summary),
                    reasoning => emit(new() { ["kind"] = "delta", ["agent"] = agent, ["block"] = block,
                        ["type"] = "reasoning", ["text"] = reasoning }), cancellationToken);
                cancellationToken.ThrowIfCancellationRequested();
                foreground["summary"] = next;
                if (!Fits(foreground, out _)) throw new IOException(status);
            }
            catch (IOException) when (!cancellationToken.IsCancellationRequested)
            {
                var failures = Math.Min(6, (previousFailure?.Failures ?? 0) + 1);
                var delay = Math.Min(120000, 5000 << (failures - 1));
                failedForeground = (key.Route, failures, Environment.TickCount64 + delay, overCapacity);
                budget.EnsureFits(used);
                return summary;
            }
            var result = Apply(history, summary, foreground, isCommitted, applied, false);
            didApply = true;
            Invalidate();
            status = "Full history retained at " + foreground.GetString("archive");
            return result;
        }
        finally
        {
            EndTrace(block, status, failed: !didApply);
        }
    }

    private string Apply(JsonArray history, string previousSummary, JsonObject edit, Func<JsonObject, bool> isCommitted,
        Action<string, bool> applied, bool preparedInBackground)
    {
        var count = edit.GetInt32("count");
        var key = archive(JsonValues.Serialize(new JsonObject
        {
            ["history"] = CopyPrefix(history, count), ["previous_summary"] = previousSummary
        }), "history");
        var changes = edit.GetObject("edits");
        var committedOnly = true;
        for (var i = count - 1; i >= 0; i--)
        {
            if (!changes.TryGetPropertyValue(Index(i), out var change)) continue;
            committedOnly &= isCommitted((JsonObject)history[i]!);
            if (change is not JsonObject preview)
            {
                history.RemoveAt(i);
                continue;
            }
            var message = (JsonObject)history[i]!;
            message["content"] = JsonValues.Clone(preview["content"]);
            if (preview.ContainsKey("attachments")) message["attachments"] = JsonValues.Clone(preview["attachments"]);
        }
        var summary = ContextCheckpoint.WithArchive(edit.GetString("summary"), key);
        applied(summary, committedOnly);
        if (!preparedInBackground) edit["archive"] = key;
        var block = preparedInBackground ? StartTrace() : null;
        emit(new() { ["kind"] = "compacted", ["agent"] = agent, ["key"] = key });
        if (block is not null) EndTrace(block, "Used the background checkpoint. Full history retained at " + key);
        return summary;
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
