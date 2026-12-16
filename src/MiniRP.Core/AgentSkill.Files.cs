using System.Text.Json.Nodes;

namespace MiniRP.Core;

internal sealed partial class PluginRuntime
{
    internal StorageSession FileSession() => new(storage, "agent", _ => throw new UnauthorizedAccessException());
}

public sealed partial class AgentSkill
{
    internal Func<string, JsonObject, CancellationToken, Task<JsonNode?>>? ManagedFiles { get; init; }
    internal AgentAssets? FileAssets { get; init; }
    internal bool OwnFiles { get; init; }
    internal AgentAssetWatches? FileWatches { get; init; }
    internal Func<JsonObject, JsonObject>? WatchKey { get; init; }
    internal AgentWorkspace? LinuxFiles { get; init; }

    internal sealed partial class Turn
    {
        // A managed handle can outlive one exec. Never forget a read-only or
        // closed lease when a later exec uses the same URL in this turn.
        internal System.Collections.Concurrent.ConcurrentDictionary<string, ResourceAccess> FileAccess { get; } = new(StringComparer.Ordinal);

        private AgentSkill? Mount => catalog.Values.SingleOrDefault(skill =>
            skill.ManagedFiles is not null && CanUse(skill.Name));

        internal Task<JsonNode?> ManagedFile(string method, JsonObject args, CancellationToken ct, string? owner = null)
        {
            ct.ThrowIfCancellationRequested();
            if (Mount is not { } mount || owner is not null && mount.Name != owner)
                throw new UnauthorizedAccessException("No matching file system is mounted.");
            return mount.ManagedFiles!(method, args, ct);
        }

        internal AgentSkill Files(string name) => catalog.TryGetValue(name, out var skill) && CanUse(name)
            ? skill : throw new UnauthorizedAccessException($"Activate the {name} Skill first.");

        internal JsonObject Watch(bool watch, JsonObject args) => args.ContainsKey("key")
            ? Files("library").WatchKey?.Invoke(new() { ["key"] = args.GetString("key"), ["enabled"] = watch })
                ?? throw new UnauthorizedAccessException("Session state is unavailable.")
            : Files("assets").FileWatches?.Set(watch, args)
                ?? throw new UnauthorizedAccessException("Asset subscriptions are unavailable.");
    }
}
