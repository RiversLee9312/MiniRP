using System.Text.Json.Nodes;

namespace MiniRP.Core;

/// <summary>Owns the pull cursors of one Execution.</summary>
internal sealed class ActionStreams(CancellationToken token) : IAsyncDisposable
{
    private enum CursorState { Ready, Reading, Closing }

    private sealed class Cursor(IAsyncEnumerator<JsonNode?> reader, CancellationTokenSource lifetime)
    {
        internal IAsyncEnumerator<JsonNode?> Reader { get; } = reader;
        internal CancellationTokenSource Lifetime { get; } = lifetime;
        internal Task<JsonNode?>? Pull { get; set; }
        internal CursorState State { get; set; }
        internal TaskCompletionSource Closed { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal Action<AgentRun.TerminalStatus>? FinishTrace { get; init; }
        internal AgentRun.TerminalStatus Status { get; set; } = AgentRun.TerminalStatus.Cancelled;
    }

    private readonly Dictionary<int, Cursor> cursors = [];
    private readonly Lock gate = new();
    private bool closed;

    internal Task<JsonNode?> Next(int id, Func<CancellationToken, IAsyncEnumerable<JsonNode?>>? open,
        Func<Action<AgentRun.TerminalStatus>>? startTrace = null)
    {
        lock (gate)
        {
            token.ThrowIfCancellationRequested();
            if (closed || id <= 0) throw new InvalidOperationException("The streaming Action is unavailable.");
            if (open is not null)
            {
                if (cursors.Count >= 32 || cursors.ContainsKey(id))
                    throw new InvalidOperationException("Too many or duplicate streaming Actions.");
                var lifetime = CancellationTokenSource.CreateLinkedTokenSource(token);
                try
                {
                    var reader = open(lifetime.Token).GetAsyncEnumerator(lifetime.Token);
                    cursors.Add(id, new(reader, lifetime) { FinishTrace = startTrace?.Invoke() });
                }
                catch { lifetime.Dispose(); throw; }
            }
            if (!cursors.TryGetValue(id, out var cursor) || cursor.State != CursorState.Ready || cursor.Pull is { IsCompleted: false })
                throw new InvalidOperationException("Await the current streaming Action read before calling next again.");
            cursor.State = CursorState.Reading;
            return cursor.Pull = Pull(id, cursor);
        }
    }

    private async Task<JsonNode?> Pull(int id, Cursor cursor)
    {
        try
        {
            if (await cursor.Reader.MoveNextAsync())
            {
                cursor.Lifetime.Token.ThrowIfCancellationRequested();
                var item = new JsonObject { ["done"] = false, ["value"] = JsonValues.Clone(cursor.Reader.Current) };
                lock (gate)
                {
                    if (cursor.State == CursorState.Reading) cursor.State = CursorState.Ready;
                }
                return item;
            }
        }
        catch (Exception error)
        {
            cursor.Status = error is OperationCanceledException
                ? AgentRun.TerminalStatus.Cancelled : AgentRun.TerminalStatus.Failed;
            await EndRead(id, cursor);
            throw;
        }
        if (!cursor.Lifetime.IsCancellationRequested) cursor.Status = AgentRun.TerminalStatus.Completed;
        await EndRead(id, cursor);
        return new JsonObject { ["done"] = true };
    }

    private ValueTask EndRead(int id, Cursor cursor)
    {
        lock (gate)
        {
            // A concurrent close owns disposal and is waiting on this pull.
            if (cursor.State == CursorState.Closing) return ValueTask.CompletedTask;
            cursor.State = CursorState.Closing;
        }
        return Release(id, cursor);
    }

    private async ValueTask Release(int id, Cursor cursor)
    {
        try { await cursor.Reader.DisposeAsync(); }
        catch (Exception error)
        {
            if (error is not OperationCanceledException) cursor.Status = AgentRun.TerminalStatus.Failed;
            cursor.Closed.TrySetException(error);
            throw;
        }
        finally
        {
            cursor.Lifetime.Dispose();
            lock (gate) cursors.Remove(id);
            cursor.Closed.TrySetResult();
            cursor.FinishTrace?.Invoke(cursor.Status);
        }
    }

    internal async Task<JsonNode?> Close(int id)
    {
        Cursor cursor;
        Task? closing = null;
        Task<JsonNode?>? read = null;
        lock (gate)
        {
            if (!cursors.TryGetValue(id, out var current)) return null;
            cursor = current;
            if (cursor.State == CursorState.Closing) closing = cursor.Closed.Task;
            else
            {
                cursor.State = CursorState.Closing;
                if (cursor.Pull is { IsCompleted: false } pending) read = pending;
            }
        }
        if (closing is not null)
        {
            await closing;
            return null;
        }
        try
        {
            if (read is not null)
            {
                await cursor.Lifetime.CancelAsync();
                try { await read; }
                catch (OperationCanceledException) when (cursor.Lifetime.IsCancellationRequested) { }
            }
        }
        finally { await Release(id, cursor); }
        return null;
    }

    public async ValueTask DisposeAsync()
    {
        int[] ids;
        lock (gate)
        {
            closed = true;
            ids = cursors.Keys.ToArray();
        }
        await Task.WhenAll(ids.Select(Close));
    }
}
