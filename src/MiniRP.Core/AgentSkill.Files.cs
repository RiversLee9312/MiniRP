using System.Text.Json.Nodes;

namespace MiniRP.Core;

internal sealed partial class PluginRuntime
{
    internal StorageSession FileSession() => new(storage, "agent", _ => throw new UnauthorizedAccessException());
}

public sealed partial class AgentSkill
{
    internal Func<string, JsonObject, CancellationToken, Task<JsonNode?>>? ManagedFiles { get; init; }
    internal Func<JsonObject, bool>? OwnsManagedArguments { get; init; }
    internal AgentAssets? FileAssets { get; init; }
    internal bool OwnFiles { get; init; }
    internal AgentWorkspace? LinuxFiles { get; init; }

    internal sealed partial class Turn
    {
        // A managed handle can outlive one exec. Never forget a read-only or
        // closed lease when a later exec uses the same URL in this turn.
        internal System.Collections.Concurrent.ConcurrentDictionary<string, ResourceAccess> FileAccess { get; } = new(StringComparer.Ordinal);

        private AgentSkill? FileLibraryMount => catalog.Values.SingleOrDefault(skill =>
            skill.FileLibraryResource is not null && CanUse(skill.Name));
        private AgentSkill? RipgrepMount => catalog.Values.SingleOrDefault(skill =>
            skill.FileRipgrep is not null && CanUse(skill.Name));

        private AgentSkill? ManagedMount(JsonObject args, string? owner)
        {
            if (owner is not null)
                return catalog.TryGetValue(owner, out var exact) && exact.ManagedFiles is not null && CanUse(owner)
                    ? exact : null;
            var mounts = catalog.Values.Where(skill => skill.ManagedFiles is not null && CanUse(skill.Name)).ToArray();
            if (mounts.Length == 1) return mounts[0];
            if (mounts.Length > 1)
            {
                var matches = mounts.Where(skill => skill.OwnsManagedArguments?.Invoke(args) == true).Take(2).ToArray();
                if (matches.Length == 1) return matches[0];
            }
            return null;
        }

        internal Task<JsonNode?> ManagedFile(string method, JsonObject args, CancellationToken ct, string? owner = null)
        {
            ct.ThrowIfCancellationRequested();
            if (ManagedMount(args, owner) is not { } mount)
                throw new UnauthorizedAccessException("No matching file system is mounted.");
            return mount.ManagedFiles!(method, args, ct);
        }

        internal bool OwnsManagedFile(string owner, string url)
        {
            var address = new JsonObject { ["url"] = url };
            return ManagedMount(address, owner)?.OwnsManagedArguments?.Invoke(address) == true;
        }

        internal bool HasManagedFiles(string owner) => ManagedMount(new(), owner) is not null;

        internal AgentSkill? AvailableFiles(string name) => catalog.TryGetValue(name, out var skill) && CanUse(name) ? skill : null;

        internal AgentSkill Files(string name) => AvailableFiles(name) ??
            throw new UnauthorizedAccessException($"Activate the {name} Skill first.");

    }
}
