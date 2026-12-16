using System.Text.Json.Nodes;

namespace MiniRP.Core.Tests;

[TestClass]
public sealed class WorkspaceCommandQueueTests
{
    [TestMethod]
    public async Task NavigationInterruptsMaintenanceAndResumesOnlyAfterQueuedWork()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var queue = new WorkspaceCommandQueue(timeout.Token);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var finished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var actions = new List<string>();
        queue.RequestMaintenance();
        queue.RequestMaintenance();
        queue.Enqueue(new() { ["op"] = "settings" });
        var worker = queue.Run((input, op) =>
        {
            op.Token.ThrowIfCancellationRequested();
            actions.Add(input.GetString("op"));
            return Task.CompletedTask;
        }, async token =>
        {
            Assert.IsNull(queue.Active);
            if (started.TrySetResult())
            {
                actions.Add("started");
                try { await Task.Delay(Timeout.InfiniteTimeSpan, token); }
                finally { actions.Add("interrupted"); }
            }
            actions.Add("resumed");
            finished.SetResult();
        });
        try
        {
            await started.Task.WaitAsync(timeout.Token);
            queue.Enqueue(new() { ["op"] = "open_preset" });
            queue.Enqueue(new() { ["op"] = "settings" });
            await finished.Task.WaitAsync(timeout.Token);
        }
        finally
        {
            queue.Close();
            await worker.WaitAsync(TimeSpan.FromSeconds(5));
        }
        CollectionAssert.AreEqual(new[] { "settings", "started", "interrupted", "open_preset", "settings", "resumed" }, actions);
        Assert.IsFalse(queue.TryEnqueue(new JsonObject()));
    }

    [TestMethod]
    public async Task ClosingTheQueueInterruptsAnIdlePassWithoutCancellingUserWork()
    {
        var queue = new WorkspaceCommandQueue(default);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        queue.RequestMaintenance();
        var worker = queue.Run((_, _) => throw new InvalidOperationException(), async token =>
        {
            started.SetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, token);
        });
        await started.Task.WaitAsync(TimeSpan.FromSeconds(10));
        queue.Close();
        await worker.WaitAsync(TimeSpan.FromSeconds(5));
    }
}
