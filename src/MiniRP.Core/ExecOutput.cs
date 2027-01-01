using System.Text;
using System.Text.Json.Nodes;

namespace MiniRP.Core;

/// <summary>
/// Ordered JSONL output of one exec. Each block is one line with one of four
/// kinds: log.verbose, log.err, err, or result. A successful exec can include
/// a nonterminal err summarizing caught throws immediately before its result.
/// A later Outbox lease can keep this handle and read from its cursor while the
/// exec is still producing console blocks, or read the complete JSONL snapshot.
/// </summary>
internal sealed class ExecOutput
{
    internal const string LogVerbose = "log.verbose";
    internal const string LogError = "log.err";
    internal const string ErrorKind = "err";
    internal const string ResultKind = "result";

    private readonly object gate = new();
    private readonly MemoryDb? database;
    private readonly List<string> lines = [];
    private TaskCompletionSource changed = new(TaskCreationOptions.RunContinuationsAsynchronously);
    // A terminal outcome is published once. A persistence failure must never
    // be observable as a successful completion or as a resumable writer.
    private abstract record Completion
    {
        internal sealed record Published : Completion;
        internal sealed record Cancelled : Completion;
        internal sealed record Failed(Exception Cause) : Completion;
    }
    private Completion? completion;
    private JsonArray? thrown;

    internal ExecOutput(string id, MemoryDb? database = null)
    {
        if (string.IsNullOrWhiteSpace(id)) throw new ArgumentException("An exec output needs an identity.", nameof(id));
        Id = id;
        this.database = database;
    }

    internal string Id { get; }
    internal long Count { get { lock (gate) return lines.Count; } }
    internal bool IsCompleted { get { lock (gate) return completion is not null; } }
    internal Exception? PersistenceFailure { get { lock (gate) return (completion as Completion.Failed)?.Cause; } }

    internal void AppendLog(bool stderr, string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var block = new JsonObject
        {
            ["type"] = stderr ? LogError : LogVerbose,
            ["text"] = text
        };
        Append(JsonValues.Serialize(block), terminalBlock: false);
    }

    // Only the interpreter's execution response supplies this list. Keep
    // diagnostics out of the JS result and the action's success/failure path.
    internal void RecordThrows(JsonArray errors)
    {
        lock (gate)
        {
            if (completion is not null) return;
            thrown ??= [];
            foreach (var error in errors) thrown.AddNode(error?.DeepClone());
        }
    }

    internal void AppendError(string message, string? code = null, JsonNode? diagnostic = null)
    {
        lock (gate) AppendErrorBlock(message, code, diagnostic, terminalBlock: true);
    }

    private void AppendErrorBlock(string message, string? code, JsonNode? diagnostic, bool terminalBlock)
    {
        ArgumentNullException.ThrowIfNull(message);
        var block = new JsonObject
        {
            ["type"] = ErrorKind,
            ["error"] = message
        };
        if (!string.IsNullOrEmpty(code)) block["code"] = code;
        var details = diagnostic?.DeepClone();
        if (thrown is not null)
        {
            if (details is null) details = new JsonObject();
            else if (details is not JsonObject) details = new JsonObject { ["details"] = details };
            details["errors"] = thrown.DeepClone();
        }
        if (details is not null) block["diagnostic"] = details;
        Append(JsonValues.Serialize(block), terminalBlock);
        thrown = null;
    }

    /// <summary>
    /// Emits the one result block. Explicit null/false/0/"" keep a value key;
    /// no return or undefined is marked with "undefined":true and no value key.
    /// </summary>
    internal void AppendResult(JsonNode? value, bool undefined)
    {
        var line = undefined
            ? "{\"type\":\"" + ResultKind + "\",\"undefined\":true}"
            : "{\"type\":\"" + ResultKind + "\",\"value\":" + JsonValues.Serialize(value) + "}";
        lock (gate)
        {
            if (thrown is { Count: > 0 } errors)
                AppendErrorBlock(errors.Count == 1 ? "Caught one error during exec." : $"Caught {errors.Count} errors during exec.",
                    "caught", null, terminalBlock: false);
            Append(line, terminalBlock: true);
        }
    }

    internal ExecOutputPage Read(long cursor = 0, int maxBlocks = 1024)
    {
        if (maxBlocks < 0) throw new ArgumentOutOfRangeException(nameof(maxBlocks));
        List<string> selected = [];
        bool finished;
        lock (gate)
        {
            if (cursor < 0 || cursor > lines.Count) throw new ArgumentOutOfRangeException(nameof(cursor));
            var take = (int)Math.Min(maxBlocks, lines.Count - cursor);
            for (var index = 0; index < take; index++) selected.Add(lines[(int)cursor + index]);
            finished = completion is not null && cursor + take == lines.Count;
        }
        var blocks = selected.Select(line => JsonNode.Parse(line)!.AsObject()).ToList();
        return new(blocks, cursor + selected.Count, finished);
    }

    internal async Task<ExecOutputPage> ReadAsync(long cursor = 0, int maxBlocks = 1024, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        if (maxBlocks < 0) throw new ArgumentOutOfRangeException(nameof(maxBlocks));
        while (true)
        {
            Task wait;
            lock (gate)
            {
                if (cursor < 0 || cursor > lines.Count) throw new ArgumentOutOfRangeException(nameof(cursor));
                if (cursor < lines.Count || completion is not null)
                {
                    var take = (int)Math.Min(maxBlocks, lines.Count - cursor);
                    var selected = lines.GetRange((int)cursor, take);
                    var finished = completion is not null && cursor + take == lines.Count;
                    var blocks = selected.Select(line => JsonNode.Parse(line)!.AsObject()).ToList();
                    return new(blocks, cursor + selected.Count, finished);
                }
                wait = changed.Task;
            }
            await wait.WaitAsync(ct).ConfigureAwait(false);
        }
    }

    /// <summary>JSONL text for blocks after the cursor, each line ending in LF.</summary>
    internal string ReadJsonl(long cursor = 0)
    {
        string[] selected;
        lock (gate)
        {
            if (cursor < 0 || cursor > lines.Count) throw new ArgumentOutOfRangeException(nameof(cursor));
            selected = lines.GetRange((int)cursor, lines.Count - (int)cursor).ToArray();
        }
        if (selected.Length == 0) return "";
        var text = new StringBuilder();
        foreach (var line in selected)
        {
            text.Append(line).Append('\n');
        }
        return text.ToString();
    }

    internal string Jsonl => ReadJsonl();

    /// <summary>
    /// Marks cancellation at the outer lifecycle without adding a synthetic
    /// error block. Existing committed logs stay readable.
    /// </summary>
    internal void MarkCancelled()
    {
        TaskCompletionSource? wake = null;
        lock (gate)
        {
            if (completion is not null) return;
            if (database is not null)
            {
                try { ExecOutputStore.MarkTerminal(database, Id, "cancelled"); }
                catch (Exception error) when (error is not OutOfMemoryException)
                {
                    completion = new Completion.Failed(error);
                }
            }
            completion ??= new Completion.Cancelled();
            wake = changed;
            changed = new(TaskCreationOptions.RunContinuationsAsynchronously);
        }
        wake?.TrySetResult();
    }

    private void Append(string line, bool terminalBlock)
    {
        TaskCompletionSource? wake = null;
        lock (gate)
        {
            if (completion is Completion.Failed) return;
            if (completion is not null)
            {
                if (terminalBlock) throw new InvalidOperationException("The exec output is already complete.");
                return;
            }
            if (database is not null)
            {
                try { ExecOutputStore.Append(database, Id, lines.Count, line, terminalBlock); }
                catch (Exception error) when (error is not OutOfMemoryException)
                {
                    // Persistence failure is an explicit terminal condition. No
                    // uncommitted block is exposed as committed output.
                    completion = new Completion.Failed(error);
                }
            }
            wake = changed;
            changed = new(TaskCreationOptions.RunContinuationsAsynchronously);
            if (completion is null)
            {
                var index = lines.Count;
                lines.Add(line);
                if (terminalBlock) completion = new Completion.Published();
                if (database is not null)
                    AgentOutbox.PublishExecState(database, Id, line, index);
            }
        }
        wake?.TrySetResult();
    }
}

internal sealed record ExecOutputPage(IReadOnlyList<JsonObject> Blocks, long NextCursor, bool Finished);
