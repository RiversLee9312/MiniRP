using System.Text.Json.Nodes;
using static MiniRP.Core.CompactionPlan;

namespace MiniRP.Core;

internal sealed class ContextCompactor(MemoryDb db, string agent,
    Func<string, string, string> archive, Action<JsonObject> emit) : IDisposable
{
    private readonly BackgroundCheckpoint background = new(db);
    private (string Route, string Baseline, int Tokens)? failedForeground;

    public async Task<string> Compact(ModelClient selected, JsonArray history, string summary, string instructions, ContextBudget budget,
        Func<JsonArray, string, bool, int> measure, Func<JsonObject, int> messageCost,
        JsonObject input, JsonObject request, IEnumerable<JsonObject> interruptions, Func<JsonObject, bool> isCommitted,
        Action<string, bool> applied, Func<JsonArray, string, JsonArray> prompt,
        Func<JsonArray, int, Action<string>?, CancellationToken, Task<string>> fork,
        CancellationToken cancellationToken, bool prepareOnly = false, int? initialTokens = null)
    {
        var provider = selected.SelectedProvider;
        if (prepareOnly && !budget.Background) return summary;
        var used = initialTokens ?? measure(history, summary, true);
        if (used < (budget.Background ? budget.Soft : budget.Hard)) return summary;
        var key = new CheckpointKey(ContextUsage.Route(provider) + $"/{budget.Soft}/{budget.Hard}",
            ContextUsage.Fingerprint(JsonValues.Serialize(new JsonArray(summary, instructions))), history);
        var (ready, preparation, failed) = background.Match(key, budget.Background);

        var summaryLimit = Math.Min(provider.MaxOutput, Math.Clamp(budget.Hard / 8, 128, 4096));
        // Leave a gap below the next trigger even after adding the checkpoint itself.
        var minSavings = Math.Clamp(budget.Hard / 32, 96, 768);
        var fixedTokens = measure(new(), "", false);
        if (fixedTokens > budget.Capacity)
        {
            if (!prepareOnly) EnsureFits(used, budget.Capacity);
            return summary;
        }
        (JsonObject Edit, JsonObject[] Removed) MakePlan(bool mustFit)
        {
            var raw = measure(history, summary, false);
            var scale = Math.Min(1, (double)raw / Math.Max(1, used));
            var target = Math.Max(0, (int)(budget.Hard * .75 * scale) - fixedTokens - summaryLimit - 48);
            var (edit, removed) = CompactionPlan.Plan(history, input, request, interruptions, target, messageCost, mustFit);
            edit["count"] = history.Count;
            if (removed.Length == 0) return (edit, removed);
            var remaining = Preview(history, edit);
            var newCost = measure(remaining, "", false);
            // Use the projected request on both sides so an expired usage anchor
            // cannot make a summary of a few short messages look like progress.
            return mustFit || raw - newCost >= summaryLimit + minSavings ? (edit, removed) : (edit, []);
        }

        void Prepare()
        {
            if (ready is not null || preparation is not null || failed) return;
            var (edit, removed) = MakePlan(mustFit: false);
            if (removed.Length == 0) return;
            key.Stamp(edit);
            background.Start(edit, prompt(history, summary), summaryLimit, fork, cancellationToken);
        }

        var mustWait = used >= budget.BlockingThreshold;
        if (prepareOnly || used < budget.Hard || !mustWait && ready is null)
        {
            // For a latency-sensitive turn, dispatch its own model call before starting
            // another request that can compete for capacity on the same provider.
            if (prepareOnly || !budget.PrepareAfterReply) Prepare();
            return summary;
        }

        if (mustWait && ready is null && preparation is not null)
            ready = await preparation.WaitAsync(cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        if (ready is not null)
        {
            var next = ready.GetString("summary");
            var after = measure(Preview(history, ready), Checkpoint(next, "_archive/public/history/000000000000"), false);
            if (after < measure(history, summary, false))
            {
                summary = Apply(history, summary, ready, isCommitted, applied, preparedInBackground: true);
                Invalidate();
                used = after;
                if (used < budget.BlockingThreshold) return summary;
            }
        }
        if (!mustWait) return summary;

        if (used <= budget.Capacity && failedForeground is { } attempt &&
            attempt.Route == key.Route && attempt.Baseline == key.Baseline && used - attempt.Tokens < minSavings)
            return summary;

        var (foreground, dropped) = MakePlan(used > budget.Capacity);
        if (dropped.Length == 0)
        {
            EnsureFits(used, budget.Capacity);
            return summary;
        }

        var block = StartTrace();
        var status = "Context compaction did not complete. Original history retained.";
        try
        {
            foreground["summary"] = await fork(prompt(history, summary), summaryLimit,
                reasoning => emit(new() { ["kind"] = "delta", ["agent"] = agent, ["block"] = block,
                    ["type"] = "reasoning", ["text"] = reasoning }), cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            var next = foreground.GetString("summary");
            var after = measure(Preview(history, foreground), Checkpoint(next, "_archive/public/history/000000000000"), false);
            if (after >= measure(history, summary, false))
            {
                EnsureFits(used, budget.Capacity);
                failedForeground = (key.Route, key.Baseline, used);
                return summary;
            }
            EnsureFits(after, budget.Capacity);
            var result = Apply(history, summary, foreground, isCommitted, applied, false);
            Invalidate();
            status = "Full history retained at " + foreground.GetString("archive");
            return result;
        }
        catch (IOException) when (used <= budget.Capacity && !cancellationToken.IsCancellationRequested)
        {
            failedForeground = (key.Route, key.Baseline, used);
            return summary;
        }
        finally
        {
            EndTrace(block, status);
        }
    }

    private static void EnsureFits(int used, int capacity)
    {
        if (used > capacity)
            throw new InvalidOperationException($"The current prompt, tools and active input exceed the model's input budget (about {used} tokens, {capacity} available). Reduce the input or select a model with a larger context window.");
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
        var summary = Checkpoint(edit.GetString("summary"), key);
        applied(summary, committedOnly);
        if (!preparedInBackground) edit["archive"] = key;
        var block = preparedInBackground ? StartTrace() : null;
        emit(new() { ["kind"] = "compacted", ["agent"] = agent, ["key"] = key });
        if (block is not null) EndTrace(block, "Used the background checkpoint. Full history retained at " + key);
        return summary;
    }

    private static string Checkpoint(string text, string key) => text + "\nFull archive: " + key +
        ". Read previous_summary in this archive for the preceding checkpoint.";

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

    private void EndTrace(string block, string status) =>
        emit(new() { ["kind"] = "context_trace", ["agent"] = agent, ["block"] = block, ["running"] = false, ["text"] = status });



}
