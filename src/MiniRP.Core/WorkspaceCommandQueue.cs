using System.Text.Json.Nodes;
using System.Threading.Channels;

namespace MiniRP.Core;

internal sealed class WorkspaceCommandQueue(CancellationToken stopping)
{
    private readonly Channel<JsonObject> pending = Channel.CreateUnbounded<JsonObject>(new() { SingleReader = true });
    private Operation? active;
    private Operation? idle;
    private readonly JsonObject maintenance = new();

    internal void RequestMaintenance() => Enqueue(maintenance);

    public Operation? Active => Volatile.Read(ref active);

    public void Enqueue(JsonObject command)
    {
        if (!TryEnqueue(command)) throw new ObjectDisposedException(nameof(Engine));
    }

    public bool TryEnqueue(JsonObject command)
    {
        if (!pending.Writer.TryWrite(command)) return false;
        if (!ReferenceEquals(command, maintenance)) Volatile.Read(ref idle)?.RequestCancellation();
        return true;
    }

    public async Task Run(Func<JsonObject, Operation, Task> execute, Func<CancellationToken, Task>? maintain = null)
    {
        var requested = false;
        await foreach (var command in pending.Reader.ReadAllAsync())
        {
            if (stopping.IsCancellationRequested) break;
            if (ReferenceEquals(command, maintenance)) requested = true;
            else
            {
                using var operation = new Operation(stopping);
                try { await execute(command, operation); }
                finally { FinishExecution(); }
            }

            // Keep GC serialized with mutations. Publish the interruptible operation before
            // checking the channel so a writer arriving during handoff cannot be missed.
            if (!requested || maintain is null || pending.Reader.TryPeek(out _)) continue;
            using var pass = new Operation(stopping);
            Volatile.Write(ref idle, pass);
            try
            {
                if (pending.Reader.TryPeek(out _) || pending.Reader.Completion.IsCompleted) continue;
                await Task.Delay(TimeSpan.FromSeconds(1), pass.Token);
                await maintain(pass.Token);
                requested = false;
            }
            catch (OperationCanceledException) when (pass.Token.IsCancellationRequested)
            {
                // The next idle period resumes from published manifests. No user turn was cancelled.
            }
            finally { Volatile.Write(ref idle, null); }
        }
    }

    public void BeginExecution(Operation operation) => Volatile.Write(ref active, operation);

    // Saving and indexing still run in the queue after interactive cancellation closes.
    public void FinishExecution() => Volatile.Write(ref active, null);

    public void Close()
    {
        Active?.RequestCancellation();
        pending.Writer.TryComplete();
        Volatile.Read(ref idle)?.RequestCancellation();
    }

    internal sealed class Operation(CancellationToken stopping) : IDisposable
    {
        internal string Id { get; } = WorkspaceIds.New();
        private readonly CancellationTokenSource cancellation = CancellationTokenSource.CreateLinkedTokenSource(stopping);

        public CancellationToken Token => cancellation.Token;
        public bool TranscriptSaved { get; private set; }

        public void MarkTranscriptSaved() => TranscriptSaved = true;

        public void RequestCancellation()
        {
            try { cancellation.Cancel(); }
            catch (ObjectDisposedException) { }
        }

        public void Dispose() => cancellation.Dispose();
    }
}
