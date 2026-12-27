using System.Globalization;
using System.Text.Json.Nodes;
using MiniRP.Core.OutboxContracts;
using OutboxContract = MiniRP.Core.OutboxContracts.OutboxSkill;

namespace MiniRP.Core;

/// <summary>
/// Session binding and private transport for the generated Outbox Skill.
/// </summary>
internal static class OutboxSkill
{
    internal const string Name = "Outbox";
    internal const string ListTasksName = "listTasks";
    internal const string GetTaskName = "getTask";
    internal const string TaskCancelName = "taskCancel";
    internal const string TaskWatchName = "taskWatch";
    internal const string TaskHistoryName = "taskHistory";
    internal const string TaskCallName = "taskCall";

    internal static bool IsTransport(string name) => name is
        TaskCancelName or TaskWatchName or TaskHistoryName or TaskCallName;

    internal static bool IsControlTransport(string name) =>
        name is TaskCancelName or TaskWatchName or TaskHistoryName;

    internal static SkillTaskTransport Transport(AgentRun? run, AgentSession session, bool controlMode) =>
        (operation, args, token) => Invoke(run, session, operation, args, controlMode, token);

    // Private task transport calls share the normal Agent tool trace, but
    // trace diagnostics only carry locator/operation metadata and a small
    // summary; controller inputs, attachments, secrets and full State history
    // are never copied into arguments or result diagnostics.
    internal static JsonObject TraceArguments(string operation, JsonObject args)
    {
        var trace = new JsonObject();
        if (args["id"] is JsonValue id && id.TryGetValue<string>(out var taskId) && WorkspaceIds.IsValid(taskId))
            trace["id"] = taskId;
        if (operation == TaskCallName && args["method"] is JsonValue method &&
            method.TryGetValue<string>(out var name) && SkillNaming.Member(name))
            trace["method"] = name;
        if (operation == TaskHistoryName)
        {
            if (args["cursor"] is JsonValue cursor && cursor.TryGetValue<string>(out var text) &&
                long.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out _))
                trace["cursor"] = text;
            if (args["limit"] is JsonValue limit && limit.TryGetValue<int>(out var count) && count >= 0)
                trace["limit"] = count;
        }
        return trace;
    }

    internal static string TraceText(string operation, JsonNode? result)
    {
        var summary = new JsonObject();
        switch (operation)
        {
            case TaskCancelName:
                summary["requested"] = result is JsonObject cancel && cancel.GetBoolean("requested");
                break;
            case TaskWatchName:
                summary["watching"] = result is JsonObject handle && handle.GetString("type") == "actionFlow";
                break;
            case TaskHistoryName:
                summary["items"] = result is JsonObject page && page["items"] is JsonArray items ? items.Count : 0;
                if (result is JsonObject pageWithCursor && pageWithCursor["nextCursor"] is { } next)
                    summary["nextCursor"] = next.DeepClone();
                break;
            case TaskCallName:
                summary["completed"] = true;
                break;
            default:
                summary["completed"] = true;
                break;
        }
        return JsonValues.Serialize(summary);
    }

    private sealed class TaskReference(OutboxTaskView task) : SkillTask(task.ToWire());

    private sealed class Actions(AgentRun? run, AgentSession session) : IOutbox
    {
        public Task<SkillTask[]> ListTasks(OutboxListInput input, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            var context = AgentOutbox.Context(session, run);
            var tasks = AgentOutbox.ListTasks(context).Select(task => (SkillTask)new TaskReference(task)).ToArray();
            return Task.FromResult(tasks);
        }

        public Task<SkillTask> GetTask(OutboxTaskInput input, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            var context = AgentOutbox.Context(session, run);
            return Task.FromResult<SkillTask>(new TaskReference(AgentOutbox.GetTask(context, input.Id)));
        }
    }

    internal static AgentSkill Bind(AgentRun run, AgentSession session, bool required = true) =>
        OutboxContract.Bind(new Actions(run, session), session.Template.Role, required);

    internal static bool Available(AgentSkill.Turn turn) => turn.Offers(ListTasksName, Name);

    internal static Task<JsonNode?> Invoke(AgentRun? run, AgentSession session, string name, JsonObject args,
        bool controlMode, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        // Rehydrate saved Task references through the same generated Action as a public getTask.
        if (name == GetTaskName)
            return OutboxContract.MethodGetTask.Bind(new Actions(run, session).GetTask).Execute(args, token);
        return name switch
        {
            TaskCancelName => Cancel(session, run, args),
            TaskWatchName => Watch(session, run, args, token),
            TaskHistoryName => History(session, run, args, token),
            TaskCallName => Call(session, run, args, controlMode, token),
            _ => throw new UnauthorizedAccessException("This Outbox method is unavailable.")
        };
    }

    private static Task<JsonNode?> Cancel(AgentSession session, AgentRun? run, JsonObject args)
    {
        var id = RequireId(args);
        var context = AgentOutbox.Context(session, run);
        var result = AgentOutbox.CancelTask(context, id);
        return Task.FromResult<JsonNode?>(new JsonObject { ["requested"] = result.Requested });
    }

    private static Task<JsonNode?> Watch(AgentSession session, AgentRun? run, JsonObject args, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var id = RequireId(args);
        var context = AgentOutbox.Context(session, run);
        var current = FlowSession.Current ?? throw new InvalidOperationException("A ValueTask watch requires an active execution.");
        var topic = new FlowTopic();
        var subscription = AgentOutbox.SubscribeValues(context, id, topic);
        string flowId;
        try
        {
            void Authorize() => AgentOutbox.RequireWatchAuthorized(context, id);
            flowId = current.Export(topic, "shared", _ => Authorize(), Authorize);
            current.RegisterCleanup(_ =>
            {
                subscription.Dispose();
                return Task.CompletedTask;
            });
        }
        catch
        {
            subscription.Dispose();
            topic.Retire();
            throw;
        }
        return Task.FromResult<JsonNode?>(new JsonObject { ["type"] = "actionFlow", ["id"] = flowId });
    }

    private static async Task<JsonNode?> History(AgentSession session, AgentRun? run, JsonObject args, CancellationToken token)
    {
        var id = RequireId(args);
        var cursor = OptionalCursor(args, "cursor");
        var limit = OptionalLong(args, "limit", 1024);
        if (limit is < 0 or > int.MaxValue) throw ToolArguments.Invalid("limit", "a non-negative integer");
        var context = AgentOutbox.Context(session, run);
        var page = await AgentOutbox.ReadHistory(context, id, cursor, (int)limit, token).ConfigureAwait(false);
        return page.ToWire();
    }

    private static async Task<JsonNode?> Call(AgentSession session, AgentRun? run, JsonObject args, bool controlMode,
        CancellationToken token)
    {
        if (controlMode)
            throw new UnauthorizedAccessException("Control mode does not expose taskCall controller dispatch.");
        var id = RequireId(args);
        var method = RequireMethod(args);
        var input = args["input"] is null ? new JsonObject()
            : args["input"] is JsonObject objectArgs ? objectArgs
            : throw ToolArguments.Invalid("input", "an object");
        var context = AgentOutbox.Context(session, run);
        return await AgentOutbox.CallController(context, id, method, input, controlMode, token).ConfigureAwait(false);
    }

    private static string RequireId(JsonObject args)
    {
        if (args["id"] is not JsonValue value || !value.TryGetValue<string>(out var id) || !WorkspaceIds.IsValid(id))
            throw ToolArguments.Invalid("id", "a task UUID");
        return id;
    }

    private static string RequireMethod(JsonObject args)
    {
        if (args["method"] is not JsonValue value || !value.TryGetValue<string>(out var method) ||
            string.IsNullOrWhiteSpace(method) || !SkillNaming.Member(method))
            throw ToolArguments.Invalid("method", "a controller method name");
        return method;
    }

    private static long OptionalCursor(JsonObject args, string name)
    {
        if (!args.ContainsKey(name) || args[name] is null) return 0;
        if (args[name] is not JsonValue value || !value.TryGetValue<string>(out var text) ||
            !long.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var result) || result < 0)
            throw ToolArguments.Invalid(name, "a non-negative cursor string");
        return result;
    }

    private static long OptionalLong(JsonObject args, string name, long fallback)
    {
        if (!args.ContainsKey(name) || args[name] is null) return fallback;
        if (args[name] is JsonValue value)
        {
            if (value.TryGetValue<long>(out var result)) return result;
            if (value.TryGetValue<int>(out var number)) return number;
            if (long.TryParse(JsonValues.Serialize(value), NumberStyles.Integer, CultureInfo.InvariantCulture, out result))
                return result;
        }
        throw ToolArguments.Invalid(name, "an integer");
    }
}
