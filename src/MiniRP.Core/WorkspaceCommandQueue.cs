using System.Text.Json.Nodes;
using System.Threading.Channels;

namespace MiniRP.Core;

internal sealed class WorkspaceCommandQueue(CancellationToken stopping)
{
    private readonly Channel<JsonObject> pending = Channel.CreateUnbounded<JsonObject>(new() { SingleReader = true });
    private Operation? active;

    public Operation? Active => Volatile.Read(ref active);

    public void Enqueue(JsonObject command)
    {
        if (!TryEnqueue(command)) throw new ObjectDisposedException(nameof(Engine));
    }

    public bool TryEnqueue(JsonObject command) => pending.Writer.TryWrite(command);

    public async Task Run(Func<JsonObject, Operation, Task> execute)
    {
        await foreach (var command in pending.Reader.ReadAllAsync())
        {
            if (stopping.IsCancellationRequested) break;

            using var operation = new Operation(stopping);
            try { await execute(command, operation); }
            finally { FinishExecution(); }
        }
    }

    public void BeginExecution(Operation operation) => Volatile.Write(ref active, operation);

    // Saving and indexing still run in the queue after interactive cancellation closes.
    public void FinishExecution() => Volatile.Write(ref active, null);

    public void Close()
    {
        Active?.RequestCancellation();
        pending.Writer.TryComplete();
    }

    internal sealed class Operation(CancellationToken stopping) : IDisposable
    {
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
