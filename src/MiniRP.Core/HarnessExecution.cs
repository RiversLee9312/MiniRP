using System.Text.Json.Nodes;

namespace MiniRP.Core;

// Only host-created identities enter this context. Never resolve an ACL from guest-supplied UUIDs.
internal sealed record HarnessExecution(string Subject, string Kind, string Name, string Id)
{
    private static readonly AsyncLocal<Scope?> current = new();
    internal static HarnessExecution? Current => current.Value?.Active;
    // Only a running Agent may use its creator's group. A nested host call
    // must not project an Agent capability from the ambient plugin identity.
    internal static PrincipalGroup? AgentGroup => Current is { Kind: "agent" } agent ? agent.Group : null;
    internal static HarnessExecution Host() => new(WorkspaceIds.Named("principal/host"), "host", "Harness", WorkspaceIds.New()) { Group = PrincipalGroup.Host };
    internal static HarnessExecution Plugin(PluginPackage package) =>
        new(WorkspaceIds.Named("principal/plugin/" + package.StorageKey), "plugin", package.PackageName, WorkspaceIds.New()) { Group = package.BuiltIn || package.Signed ? PrincipalGroup.Plugin(package) : null };
    internal static string AgentSubject(string instance) => WorkspaceIds.Named("principal/agent/" + instance);
    internal static HarnessExecution Agent(string instance, string role) =>
        new(AgentSubject(instance), "agent", role, WorkspaceIds.New());

    internal PrincipalGroup? Group { get; init; }
    internal HarnessExecution? Upstream { get; init; }

    internal HarnessExecution CreateChild() => new(Subject, Kind, Name, WorkspaceIds.New())
    {
        Group = Group,
        Upstream = this
    };

    // ExecutionContext copies flow into queued work. Invalidate the shared frame on exit
    // so a delayed callback cannot borrow the authority of an already completed execution.
    internal IDisposable Enter(CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        var scope = new Scope(this, token, current.Value);
        current.Value = scope;
        return scope;
    }

    private sealed class Scope(HarnessExecution execution, CancellationToken token, Scope? previous) : IDisposable
    {
        private HarnessExecution? active = execution;
        internal HarnessExecution? Active => token.IsCancellationRequested ? null : Volatile.Read(ref active);

        public void Dispose()
        {
            Interlocked.Exchange(ref active, null);
            if (ReferenceEquals(current.Value, this)) current.Value = previous;
        }
    }

    internal JsonObject Describe() => new() { ["uuid"] = Subject, ["kind"] = Kind, ["name"] = Name, ["execution"] = Id };
}
