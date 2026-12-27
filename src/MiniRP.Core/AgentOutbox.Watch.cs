using System.Globalization;
using System.Text.Json.Nodes;

namespace MiniRP.Core;

internal static partial class AgentOutbox
{
    private sealed class WatchSubscription((string Database, string Task) key, FlowTopic topic) : IDisposable
    {
        internal FlowTopic Topic { get; } = topic;

        public void Dispose()
        {
            lock (Gate)
            {
                if (!Watches.TryGetValue(key, out var list)) return;
                list.Remove(this);
                if (list.Count == 0) Watches.Remove(key);
            }
        }
    }

    private static readonly Dictionary<(string Database, string Task), List<WatchSubscription>> Watches = new();

    /// <summary>Registers the watch atomically with State publication and completion.</summary>
    internal static IDisposable SubscribeValues(OutboxCallContext context, string taskId, FlowTopic topic)
    {
        ArgumentNullException.ThrowIfNull(topic);
        RequireWatchAuthorized(context, taskId);
        var key = (DatabaseKey(context.Db), taskId);
        var subscription = new WatchSubscription(key, topic);
        lock (Gate)
        {
            // Authorization can call the producer, so it runs before acquiring Gate.
            // Re-read under Gate: the task may have completed during authorization.
            var record = ReadRecord(context.Db, taskId);
            if (record is null || !MatchesOwner(context, BindLegacyOwner(context, record)))
                throw new UnauthorizedAccessException("This task is unavailable.");
            if (!record.Running)
            {
                topic.Complete();
                return subscription;
            }
            if (!Watches.TryGetValue(key, out var list)) Watches[key] = list = [];
            list.Add(subscription);
            return subscription;
        }
    }

    internal static void RequireWatchAuthorized(OutboxCallContext context, string taskId)
    {
        var (_, definition) = GetAuthorizedRecord(context, taskId);
        if (!definition.ValueTask)
            throw new UnauthorizedAccessException("This task does not expose a ValueTask watch Flow.");
    }

    // Only committed State is offered, under Gate and in commit order. Flow
    // admission and reads recheck authorization outside Gate before exposing it.
    private static void PublishToWatchersLocked(MemoryDb db, string taskId, JsonNode? state, long index)
    {
        if (!Watches.TryGetValue((DatabaseKey(db), taskId), out var subscribers)) return;
        var revision = index.ToString(CultureInfo.InvariantCulture);
        foreach (var subscription in subscribers)
            subscription.Topic.Emit(state, null, revision);
    }

    private static void CompleteWatchersLocked(MemoryDb db, string taskId)
    {
        if (!Watches.Remove((DatabaseKey(db), taskId), out var subscribers)) return;
        foreach (var subscription in subscribers)
            subscription.Topic.Complete();
    }
}
