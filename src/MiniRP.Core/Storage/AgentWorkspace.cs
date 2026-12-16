using System.Text.Json.Nodes;

namespace MiniRP.Core;

// The invocation supplies the workspace capability. A URL alone cannot select a session or launch a guest.
internal sealed class AgentWorkspace(Func<ShellInput, CancellationToken, Task<ShellResult>> run,
    Func<JsonObject, string?, CancellationToken, Task<JsonObject>>? access = null, string? identity = null,
    Func<FlowSession.Binding>? shellJobs = null)
{
    internal string Url { get; } = "minirp://containers/" + WorkspaceIds.New();

    internal string LeasePath(string path) => Path.Combine(Path.GetTempPath(), "minirp-workspace-locks",
        AgentContainer.Hash(System.Text.Encoding.UTF8.GetBytes((identity ?? Url) + "\0" + path)));

    internal Task<JsonObject> Access(JsonObject request, string? staging, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return (access ?? throw new InvalidOperationException("This workspace does not support file access."))(request, staging, ct);
    }

    // Both entry points use the generated argument and result codecs. Only the host
    // invocation selects this capability; a caller cannot supply a container URL.
    internal SkillAction Shell { get; } = WorkspaceSkill.MethodShell.Bind((input, ct) =>
    {
        ct.ThrowIfCancellationRequested();
        if (input.Command.Length is 0 or > 12000)
            throw new ArgumentException("Provide a Bash command up to 12,000 characters.");
        if (input.Seconds is < 0) throw new ArgumentOutOfRangeException(nameof(input.Seconds));
        return run(input, ct);
    });

    internal bool HasShellJobs => shellJobs is not null;

    internal FlowSession.Binding OpenShellJobs() =>
        (shellJobs ?? throw new UnauthorizedAccessException("This workspace cannot observe Shell jobs."))();
}
