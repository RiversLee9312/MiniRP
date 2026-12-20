using System.Text.Json.Nodes;

namespace MiniRP.Core;

internal sealed record LibraryChange(long Sequence, string Revision);

internal sealed record LibraryChangeFeed(string Epoch, LibraryChange[] Events)
{
    internal long Latest => Events.LastOrDefault()?.Sequence ?? 0;

    internal static LibraryChangeFeed Read(string epoch, JsonNode? stored)
    {
        WorkspaceIds.Require(epoch);
        var values = stored switch
        {
            null => new JsonArray(),
            JsonArray rows when rows.Count <= 64 => rows,
            _ => throw new InvalidDataException("Invalid Library observation journal.")
        };
        var events = new LibraryChange[values.Count];
        long previous = 0;
        for (var index = 0; index < events.Length; index++)
        {
            var item = values[index] as JsonObject ?? throw new InvalidDataException("Invalid Library observation journal.");
            var revision = item.GetString("revision");
            if (item["sequence"] is not JsonValue count || !count.TryGetValue<long>(out var sequence) ||
                sequence <= previous || !WorkspaceIds.IsValid(revision))
                throw new InvalidDataException("Invalid Library observation journal.");
            events[index] = new(sequence, revision);
            previous = sequence;
        }
        return new(epoch, events);
    }

    internal JsonArray Append(string revision) => new(Events.TakeLast(63).Append(new(checked(Latest + 1), revision))
        .Select(change => (JsonNode)new JsonObject
        {
            ["sequence"] = change.Sequence, ["revision"] = change.Revision
        }).ToArray());
}

internal static class LibraryChanges
{
    private static readonly Lock Gate = new();
    private static readonly Dictionary<string, WeakReference<FlowTopic>> Observers = new(
        OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);

    internal static FlowSession.Binding Watch(string address, string path, Action authorize)
    {
        authorize();
        path = HostFilePath.Key(path);
        FlowTopic topic;
        lock (Gate)
        {
            if (!Observers.TryGetValue(path, out var reference) || !reference.TryGetTarget(out topic!))
            {
                foreach (var stale in Observers.Where(entry => !entry.Value.TryGetTarget(out _)).Select(entry => entry.Key).ToArray())
                    Observers.Remove(stale);
                topic = new FlowTopic();
                Observers[path] = new(topic);
            }
        }
        return new(topic, _ => authorize(), mode =>
        {
            if (mode != "shared") throw new ArgumentException("Library changes use SharedFlow.");
            authorize();
        }, Project: value => PluginRuntime.LibraryChange(address, value?.Revision));
    }

    internal static void Publish(string? path, string? revision = null)
    {
        if (path is null) return;
        lock (Gate)
            if (Observers.TryGetValue(HostFilePath.Key(path), out var reference) && reference.TryGetTarget(out var source))
                source.Emit(null, null, revision ?? WorkspaceIds.New());
    }
}
