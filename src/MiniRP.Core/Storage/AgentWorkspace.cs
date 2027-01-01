using System.Text.Json.Nodes;

namespace MiniRP.Core;

// The invocation supplies the workspace capability. A URL alone cannot select a session or launch a guest.
internal sealed class AgentWorkspace(Func<ShellInput, CancellationToken, Task<ShellOutput>> run,
    Func<JsonObject, string?, CancellationToken, Task<JsonObject>>? access = null, string? identity = null,
    Func<ShellInput, CancellationToken, Task<SkillValueTask<ShellController, ShellOutput>>>? start = null,
    AgentSession? taskSession = null)
{
    internal string Url { get; } = "minirp://containers/" + WorkspaceIds.New();
    internal LibraryAccessBinding? LibraryAccessBinding => taskSession is null ? null : new("session", AgentOutbox.Context(taskSession).SessionId);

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

    internal SkillAction? StartShell { get; } = start is null ? null : WorkspaceSkill.MethodStartShell.Bind(async (input, ct) =>
    {
        ValidateCommand(input.Command, input.Seconds, ct);
        return (SkillTask)await start!(input, ct);
    });

    internal SkillAction ShellAction(string name) => name switch
    {
        "shell" => Shell,
        "startShell" when StartShell is not null => StartShell,
        _ => throw new UnauthorizedAccessException("This Workspace action is unavailable.")
    };

    internal bool CanStartShell => StartShell is not null;

    internal AgentWorkspace ForPlugin(AgentSession session) => new(run, access, identity, start, session);

    internal async Task<JsonNode?> StartPluginShell(JsonObject args, CancellationToken token)
    {
        if (taskSession is null)
            throw new UnauthorizedAccessException("This workspace has no plugin task context.");
        var context = AgentOutbox.Context(taskSession);
        // The granted workspace owns the job. Only the native producer runs as
        // its session; the plugin and its other calls keep their own identity.
        using var scope = HarnessExecution.Agent(context.SessionId, taskSession.Name).Enter(token);
        var result = await ShellAction("startShell").Execute(args, token);
        var reference = (JsonObject)result!;
        SkillTaskContract.RequireRegistered(reference, ReadPluginTask(reference.GetString("id")));
        return result;
    }

    internal JsonObject ReadPluginTask(string id) =>
        AgentOutbox.GetTask(AgentOutbox.Context(taskSession ??
            throw new UnauthorizedAccessException("No workspace task context.")), id).ToWire();

    internal SkillTaskTransport PluginTasks() =>
        OutboxSkill.Transport(null, taskSession ?? throw new UnauthorizedAccessException("No workspace task context."),
            controlMode: false);
}
