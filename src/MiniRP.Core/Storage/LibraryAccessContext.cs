using System.Text.Json.Nodes;

namespace MiniRP.Core;

internal sealed record LibraryAccessBinding(string Kind, string Id)
{
    internal static LibraryAccessBinding? Available(string kind, string id) => id.Length == 0 ? null : new(kind, id);
}

// A Library receives this data from the host invocation, never from RPC arguments.
internal sealed record LibraryAccessContext(string ActorKind, string ActorId, string? ActorRole,
    string? PackageName, string ScopeKind, string? ScopeId)
{
    internal static LibraryAccessContext Capture(LibraryAccessBinding? binding = null)
    {
        var actor = HarnessExecution.Current;
        return new(actor?.Kind ?? "host",
            actor?.Subject ?? WorkspaceIds.Named("principal/host"), actor?.Kind == "agent" ? actor.Name : null,
            actor?.Kind == "plugin" ? actor.Name : null, binding?.Kind ?? "unscoped", binding?.Id);
    }

    internal JsonObject Describe(string targetKind, string operation)
    {
        var result = new JsonObject
        {
            ["targetKind"] = targetKind, ["operation"] = operation, ["actorKind"] = ActorKind,
            ["actorId"] = ActorId, ["scopeKind"] = ScopeKind
        };
        if (ActorRole is not null) result["actorRole"] = ActorRole;
        if (PackageName is not null) result["packageName"] = PackageName;
        if (ScopeId is not null) result["scopeId"] = ScopeId;
        return result;
    }
}
