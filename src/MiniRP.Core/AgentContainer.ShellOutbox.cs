using System.Text.Json.Nodes;

namespace MiniRP.Core;

internal sealed partial class AgentContainer
{
    internal const string ShellTaskSource = "shell";
    internal const string ShellTaskName = "startShell";
    private static readonly bool ShellTaskSourceRegistered = RegisterShellTaskSource();

    private static bool RegisterShellTaskSource()
    {
        if (AgentOutbox.SourceDefinition(ShellTaskSource) is null)
            AgentOutbox.RegisterSource(new OutboxSourceDefinition(
                ShellTaskSource,
                ValueTask: true,
                Authorize: static (context, record) => ShellTaskAuthorized(context, record),
                StateSchema: (JsonObject)WorkspaceSkill.StateStartShell.Schema.DeepClone(),
                Kind: "shell"));
        return true;
    }

    private static bool ShellTaskAuthorized(OutboxCallContext context, OutboxTaskRecord record)
    {
        if (record.Owner != context.Owner || record.Session != context.SessionId) return false;
        if (context.Session.Template.Role is not ("chat" or "preset" or "copilot")) return false;
        var recorded = record.Raw.GetString("preset");
        var current = CurrentPreset(context.Session);
        return WorkspaceIds.IsValid(recorded) && recorded == current;
    }

    private static string CurrentPreset(AgentSession session)
    {
        var preset = session.HookPreset();
        if (preset.Length > 0) return preset;
        if (session.HookRoom is { PresetId.Length: > 0 } room) return room.PresetId;
        if (session.Db.Path is not { Length: > 0 } path || path == ":memory:") return "";
        var parts = Path.GetFullPath(path).Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar],
            StringSplitOptions.RemoveEmptyEntries);
        for (var index = 0; index + 2 < parts.Length; index++)
            if (parts[index] is "preset_sessions" or "conversations" && WorkspaceIds.IsValid(parts[index + 1]))
                return parts[index + 1];
        return "";
    }

    internal sealed class ShellTaskStart
    {
        internal required OutboxTaskHandle Handle { get; init; }
        internal required ShellInput Input { get; init; }
        internal required string OutputUrl { get; init; }
        internal required ShellOutput Initial { get; init; }
        internal required ActiveShellJob Active { get; init; }
        internal required IDisposable Controller { get; init; }
        internal Task Completion { get; set; } = Task.CompletedTask;
        internal string Id => Handle.TaskId;
    }

    private async Task<ShellTaskStart> PrepareShellTask(ShellInput input, CancellationToken ct)
    {
        _ = ShellTaskSourceRegistered;
        var execution = HarnessExecution.Current;
        if (execution is not { Kind: "agent" })
            throw new UnauthorizedAccessException("A current agent execution is required to start a Shell job.");
        var sessionId = db.Get(AgentRun.Prefix + "session") ?? "";
        if (!WorkspaceIds.IsValid(sessionId) ||
            execution.Subject != HarnessExecution.Agent(sessionId, execution.Name).Subject)
            throw new UnauthorizedAccessException("A current session execution is required to start a Shell job.");
        var output = await assets.Output.Store("", "shell-output.txt", "text/plain", null, ct);
        var url = output.GetString("asset_url");
        var id = WorkspaceIds.New();
        var initial = new ShellOutput(null, null, null, null, "running", id, new AssetURL(url), null, null, null, null);
        var initialState = EncodeShellState(initial);
        var metadata = new JsonObject
        {
            ["preset"] = preset,
            ["phase"] = "running",
            ["asset_url"] = AssetUrlValue.Write(url)
        };
        var handle = AgentOutbox.Begin(db, id, ShellTaskSource, execution.Subject, sessionId,
            ShellTaskName, null, metadata, rooms.Lifetime);
        ActiveShellJob? active = null;
        IDisposable? controller = null;
        try
        {
            active = new ActiveShellJob(handle.Token);
            controller = AgentOutbox.AttachController(db, id, execution.Subject, sessionId, () => { _ = active.Cancel(); });
            _ = AgentOutbox.PublishState(db, id, execution.Subject, sessionId, initialState);
            return new ShellTaskStart
            {
                Handle = handle,
                Input = input,
                OutputUrl = url,
                Initial = initial,
                Active = active,
                Controller = controller
            };
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            controller?.Dispose();
            active?.Cancel();
            try { active?.Dispose(); } catch (ObjectDisposedException) { }
            var failed = new ShellOutput(null, null, null, null, "failed", id, new AssetURL(url),
                error.Message, null, null, null);
            try
            {
                _ = AgentOutbox.Complete(db, id, execution.Subject, sessionId, "failed", "", notify: false,
                    state: EncodeShellState(failed));
            }
            catch (Exception completionError) when (completionError is not OutOfMemoryException)
            {
                System.Diagnostics.Trace.TraceError("Could not fail shell task {0}: {1}", id, completionError.Message);
            }
            handle.Dispose();
            throw;
        }
    }

    private ShellTaskStart LaunchShellTask(ShellTaskStart task)
    {
        using (ExecutionContext.SuppressFlow())
            task.Completion = Task.Run(() => CompleteShellTask(task), CancellationToken.None);
        return task;
    }

    internal async Task<SkillValueTask<ShellController, ShellOutput>> StartShellTask(ShellInput input, CancellationToken ct)
    {
        var task = await PrepareShellTask(input, ct);
        LaunchShellTask(task);
        var definition = AgentOutbox.SourceDefinition(ShellTaskSource) ??
            throw new InvalidOperationException("The Shell task source is unavailable.");
        return new SkillValueTask<ShellController, ShellOutput>(SkillTaskContract.Wire(
            task.Id, definition.PublicKind, "running", true,
            definition.StateSchema ?? throw new InvalidOperationException("The Shell task State schema is unavailable."),
            AgentOutbox.ControllerDescriptor(definition)));
    }

    private async Task CompleteShellTask(ShellTaskStart task)
    {
        var handle = task.Handle;
        try
        {
            ShellOutput result;
            try
            {
                result = await RunShellJob(task.Input, task.Id, task.OutputUrl, task.Active).ConfigureAwait(false);
            }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                result = new ShellOutput(null, null, null, null, "failed", task.Id, new AssetURL(task.OutputUrl),
                    error.Message, null, null, null);
            }
            var status = result.Status switch
            {
                "success" => "finished",
                "cancelled" => "cancelled",
                "interrupted" => "interrupted",
                _ => "failed"
            };
            try
            {
                _ = AgentOutbox.Complete(db, task.Id, handle.Owner, handle.Session, status,
                    result.Error ?? "", plain: false, metadata: new JsonObject { ["phase"] = result.Status },
                    notify: true, state: EncodeShellState(result));
            }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                System.Diagnostics.Trace.TraceError("Could not complete shell task {0}: {1}", task.Id, error.Message);
            }
        }
        finally
        {
            task.Controller.Dispose();
            try { await task.Active.Close().ConfigureAwait(false); }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                System.Diagnostics.Trace.TraceError("Shell cleanup failed: {0}", error.Message);
            }
            handle.Dispose();
        }
    }

    private static JsonObject EncodeShellState(ShellOutput result)
    {
        var encoded = WorkspaceSkill.StateStartShell.Write(result);
        return encoded is JsonObject state ? state : throw new InvalidOperationException("The Shell state could not be encoded.");
    }
}
