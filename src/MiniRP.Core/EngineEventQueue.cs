using System.Collections.Concurrent;
using System.Text.Json.Nodes;

namespace MiniRP.Core;

/// <summary>Preserves the nonblocking poll API and allows a desktop reader to sleep until work arrives.</summary>
internal sealed class EngineEventQueue
{
    private readonly ConcurrentQueue<JsonObject> queue = new();
    private readonly object signal = new();
    private bool stopped;

    internal void Enqueue(JsonObject item)
    {
        lock (signal)
        {
            queue.Enqueue(item);
            Monitor.Pulse(signal);
        }
    }

    internal bool TryDequeue(out JsonObject? item) => queue.TryDequeue(out item);

    internal bool Wait()
    {
        lock (signal)
        {
            while (queue.IsEmpty && !stopped) Monitor.Wait(signal);
            return !stopped;
        }
    }

    internal void StopWaiting()
    {
        lock (signal)
        {
            stopped = true;
            Monitor.PulseAll(signal);
        }
    }
}
