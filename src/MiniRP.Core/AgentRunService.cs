using System.Collections.Concurrent;

namespace MiniRP.Core;

/// <summary>Runs session continuations on the agent thread while the foreground host owns the service.</summary>
internal sealed class AgentRunService : SynchronizationContext
{
    private static readonly Lazy<AgentRunService> worker = new(() => new());
    private readonly BlockingCollection<(SendOrPostCallback Callback, object? State)> work = new();

    private AgentRunService()
    {
        using var detached = ExecutionContext.SuppressFlow();
        new Thread(() =>
        {
            SetSynchronizationContext(this);
            foreach (var item in work.GetConsumingEnumerable()) item.Callback(item.State);
        }) { IsBackground = true, Name = "MiniRP Agent" }.Start();
    }

    public override void Post(SendOrPostCallback callback, object? state) => work.Add((callback, state));

    internal static Task<T> Execute<T>(Func<Task<T>> action)
    {
        var completion = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        var context = ExecutionContext.Capture();
        worker.Value.Post(_ =>
        {
            if (context is null) Run(null);
            else ExecutionContext.Run(context, Run, null);
        }, null);
        return completion.Task;

        async void Run(object? _)
        {
            try { completion.TrySetResult(await action()); }
            catch (OperationCanceledException error) { completion.TrySetCanceled(error.CancellationToken); }
            catch (Exception error) { completion.TrySetException(error); }
        }
    }
}
