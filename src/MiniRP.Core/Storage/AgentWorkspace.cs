using System.Text.Json.Nodes;

namespace MiniRP.Core;

// The invocation supplies the workspace capability. A URL alone cannot select a session or launch a guest.
internal sealed class AgentWorkspace(Func<JsonObject, CancellationToken, Task<JsonNode?>> run,
    Func<JsonObject, string?, CancellationToken, Task<JsonObject>>? access = null, string? identity = null)
{
    internal string Url { get; } = "minirp://containers/" + WorkspaceIds.New();

    internal string LeasePath(string path) => Path.Combine(Path.GetTempPath(), "minirp-workspace-locks",
        AgentContainer.Hash(System.Text.Encoding.UTF8.GetBytes((identity ?? Url) + "\0" + path)));

    internal Task<JsonObject> Access(JsonObject request, string? staging, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return (access ?? throw new InvalidOperationException("This workspace does not support file access."))(request, staging, ct);
    }

    internal Task<JsonNode?> Shell(JsonObject args, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (args.GetString("container") != Url) throw new UnauthorizedAccessException("Choose the active Linux workspace.");
        return run(new JsonObject
        {
            ["command"] = args.GetString("command"), ["seconds"] = args.GetInt32("seconds"),
            ["memory_mib"] = args.GetInt32("memory_mib", 2048)
        }, ct);
    }
}
