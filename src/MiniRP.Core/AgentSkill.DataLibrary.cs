using System.Text.Json.Nodes;

namespace MiniRP.Core;

public sealed partial class AgentSkill
{
    internal Func<string, JsonObject, CancellationToken, Task<AgentLibraryBridge.Resource?>>? DataLibrary { get; init; }
    internal Task<JsonNode?> InvokeDataOperation(string name, JsonObject args, CancellationToken ct) => execute(name, args, ct);

    internal sealed partial class Turn
    {
        internal async Task<AgentLibraryBridge.Resource?> TryGetDataLibrary(string kind, JsonObject scope, CancellationToken ct)
        {
            foreach (var owner in catalog.Values)
            {
                if (!CanUse(owner.Name) || owner.DataLibrary is not { } get) continue;
                var resource = await get(kind, scope, ct);
                if (resource is not null) return resource;
            }
            return null;
        }
    }
}
