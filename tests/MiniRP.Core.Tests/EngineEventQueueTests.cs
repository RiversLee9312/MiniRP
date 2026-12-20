using System.Text.Json.Nodes;

namespace MiniRP.Core.Tests;

[TestClass]
public sealed class EngineEventQueueTests
{
    [TestMethod]
    public async Task AReaderDrainsMoreThanOnePollBatchWithoutAnotherEnqueue()
    {
        var queue = new EngineEventQueue();
        for (var index = 0; index < 253; index++) queue.Enqueue(new() { ["index"] = index });
        var reader = Task.Factory.StartNew(() =>
        {
            var indexes = new List<int>();
            for (var batch = 0; batch < 3; batch++)
            {
                Assert.IsTrue(queue.Wait());
                for (var count = 0; count < 100 && queue.TryDequeue(out var item); count++)
                    indexes.Add(item!.GetInt32("index"));
            }
            return indexes;
        }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        try { CollectionAssert.AreEqual(Enumerable.Range(0, 253).ToArray(), await reader.WaitAsync(TimeSpan.FromSeconds(5))); }
        finally { queue.StopWaiting(); }
    }

    [TestMethod]
    public async Task ConcurrentProducersWakeTheReaderAndDeliverEachEvent()
    {
        var queue = new EngineEventQueue();
        const int total = 1000;
        var readerStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var reader = Task.Factory.StartNew(() =>
        {
            var indexes = new List<int>();
            readerStarted.SetResult();
            while (indexes.Count < total && queue.Wait())
            {
                while (queue.TryDequeue(out var item)) indexes.Add(item!.GetInt32("index"));
            }
            return indexes;
        }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        try
        {
            await readerStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Parallel.For(0, total, index => queue.Enqueue(new JsonObject { ["index"] = index }));
            var received = await reader.WaitAsync(TimeSpan.FromSeconds(5));
            CollectionAssert.AreEqual(Enumerable.Range(0, total).ToArray(), received.Order().ToArray());
        }
        finally { queue.StopWaiting(); }
    }

    [TestMethod]
    public async Task StopWaitingWakesAndLatchesForFutureWaits()
    {
        var queue = new EngineEventQueue();
        var readerStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var reader = Task.Factory.StartNew(() =>
        {
            readerStarted.SetResult();
            return queue.Wait();
        }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        try
        {
            await readerStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
            queue.StopWaiting();
            Assert.IsFalse(await reader.WaitAsync(TimeSpan.FromSeconds(5)));
            queue.Enqueue(new() { ["index"] = 1 });
            Assert.IsFalse(queue.Wait());
            Assert.IsTrue(queue.TryDequeue(out var item));
            Assert.AreEqual(1, item!.GetInt32("index"));
        }
        finally { queue.StopWaiting(); }
    }
}
