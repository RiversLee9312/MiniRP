using System.Text.Json.Nodes;
using System.Runtime.CompilerServices;
using System.Threading.Channels;

namespace MiniRP.Core;

// The invocation supplies the workspace capability. A URL alone cannot select a session or launch a guest.
internal sealed class AgentWorkspace(Func<ShellInput, CancellationToken, Task<ShellResult>> run,
    Func<JsonObject, string?, CancellationToken, Task<JsonObject>>? access = null, string? identity = null,
    Func<ShellInput, CancellationToken, Task<ShellJob>>? start = null,
    Func<ShellJobRequest, CancellationToken, Task<ShellResult>>? wait = null,
    Func<ShellJobRequest, CancellationToken, Task<CancelReceipt>>? cancel = null,
    Func<string, FlowSession.Binding>? watch = null)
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
    private static void ValidateCommand(string command, int? seconds, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (command.Length is 0 or > 12000)
            throw new ArgumentException("Provide a Bash command up to 12,000 characters.");
        if (seconds is < 0) throw new ArgumentOutOfRangeException(nameof(seconds));
    }

    internal SkillAction Shell { get; } = WorkspaceSkill.MethodShell.Bind((input, ct) =>
    {
        ValidateCommand(input.Command, input.Seconds, ct);
        return run(input, ct);
    });

    internal SkillAction[] ShellControls { get; } = start is not null && wait is not null && cancel is not null
        ? [WorkspaceSkill.MethodStartShell.Bind((input, ct) =>
           {
               ValidateCommand(input.Command, input.Seconds, ct);
               return start(input, ct);
           }),
            WorkspaceSkill.MethodWaitShell.Bind(wait), WorkspaceSkill.MethodCancelShell.Bind(cancel)] : [];

    internal SkillAction ShellAction(string name) => name == Shell.Name ? Shell :
        ShellControls.FirstOrDefault(action => action.Name == name) ??
        throw new UnauthorizedAccessException("This Workspace action is unavailable.");

    internal bool CanWatchShell => watch is not null;
    internal FlowSession.Binding WatchShell(string id) =>
        (watch ?? throw new UnauthorizedAccessException("This workspace cannot observe Shell jobs."))(id);

    internal async IAsyncEnumerable<ShellResult> ReadShell(ShellJobRequest input, [EnumeratorCancellation] CancellationToken token)
    {
        var binding = WatchShell(input.Id);
        var signal = Channel.CreateBounded<bool>(1);
        using var reader = binding.Topic.Open("state", () => signal.Writer.TryWrite(true), binding.Authorize);
        while (true)
        {
            token.ThrowIfCancellationRequested();
            if (reader.Read(out var state)) yield return WorkspaceSkill.MethodWatchShell.ReadItem(state!.Value);
            else if (reader.Completed) yield break;
            else await signal.Reader.ReadAsync(token);
        }
    }

}
