using System.Collections.Concurrent;
using System.Text.Json.Nodes;

namespace MiniRP.Core;

internal static partial class CodeMode
{
    // Each execution has its own in-flight calls, stream handles and subscription
    // proof. Only validated Outbox locators cross the snapshot boundary.
    private sealed class ExecutionCalls(JsonObject skills,
        Func<string, string, JsonObject, bool, CancellationToken, Task<JsonNode?>> invoke,
        Func<AgentSkill.Turn?> authority,
        Func<string, CancellationToken, ValueTask<FlowSession.Binding>> watchLibrary,
        FlowSession flows, ActionStreams streams, SkillTaskTransport? taskTransport,
        Func<string, CancellationToken, Task<JsonNode?>>? taskLookup,
        Func<string, string, Action<AgentRun.TerminalStatus>>? traceStream, CancellationToken token)
    {
        private readonly List<Task<JsonNode?>> pending = [];
        private readonly ConcurrentDictionary<string, byte> taskIds = new(StringComparer.Ordinal);
        private readonly Dictionary<(string Skill, string Method), JsonObject> taskResults = TaskSchemas(skills);
        internal string FlowProof { get; } = WorkspaceIds.New();

        private static Dictionary<(string Skill, string Method), JsonObject> TaskSchemas(JsonObject catalog)
        {
            var schemas = new Dictionary<(string, string), JsonObject>();
            foreach (var (skill, definition) in catalog)
                foreach (var method in (definition?["methods"] as JsonArray ?? definition.GetArray("tools")).OfType<JsonObject>())
                    if (method["returns"] is JsonObject returns && SkillTaskContract.HasReferences(returns))
                        schemas.Add((skill, method.GetString("name")), returns);
            return schemas;
        }

        internal void RestoreLocators(JsonObject? previous)
        {
            foreach (var locator in previous.GetArray("taskLocators"))
                if (JsonValues.GetText(locator) is { } id && WorkspaceIds.IsValid(id))
                    taskIds.TryAdd(id, 0);
        }

        internal void SaveLocators(JsonObject state)
        {
            if (!taskIds.IsEmpty)
                state["taskLocators"] = new JsonArray(taskIds.Keys.Order(StringComparer.Ordinal)
                    .Select(id => (JsonNode?)JsonValue.Create(id)).ToArray());
        }

        internal async Task<JsonArray> Drain(JsonObject response)
        {
            var calls = response.GetArray("requests");
            var reads = response.GetArray("flows");
            var started = LabTrace.Begin();
            var batch = await flows.Register(reads, token);
            for (var index = 0; index < calls.Count; index++)
                pending.Add(Reply(calls[index], index == calls.Count - 1));
            await flows.Drain(batch, token, pending);
            LabTrace.Record("core.actions_and_flows", started, calls.Count + reads.Count);
            if (batch.Count == 0) throw new InvalidOperationException("The script is waiting without an outstanding tool call.");
            return batch;
        }

        internal async Task CancelPending(CancellationTokenSource lifetime)
        {
            if (pending.Count == 0) return;
            await lifetime.CancelAsync();
            try { await Task.WhenAll(pending); }
            catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        }

        private async Task<JsonNode?> Reply(JsonNode? call, bool last)
        {
            token.ThrowIfCancellationRequested();
            var skill = call.GetString("skill");
            var name = call.GetString("name");
            var reply = new JsonObject { ["id"] = call.GetInt32("id") };
            try
            {
                if (call?["args"] is not JsonObject args) throw new ArgumentException("Pass tool arguments as an object.");
                reply["result"] = await Dispatch(skill, name, args, last);
                reply["failed"] = false;
            }
            catch (Exception error) when (error is not OperationCanceledException)
            {
                reply["failed"] = true;
                reply["result"] = error is CallFailure rejected ? rejected.Detail : ToolDiagnostics.FromException(name, skill, error);
            }
            return reply;
        }

        private async Task<JsonNode?> Dispatch(string skill, string name, JsonObject arguments, bool last)
        {
            if (skill == "ActionStreams") return await Stream(name, arguments);
            if (skill == OutboxSkill.Name && OutboxSkill.IsTransport(name))
            {
                if (taskTransport is null || !taskIds.ContainsKey(arguments.GetString("id")))
                    throw new UnauthorizedAccessException("This task transport is unavailable in the current execution.");
                return await taskTransport(name, arguments, token);
            }
            if (skill == "Communications" && name == "subscribeFlow") return await Subscribe(arguments, last);
            var result = skill == "Skills" && authority() is { } current ? name switch
            {
                "list" => current.ListSkills(arguments.GetBoolean("active")),
                "inspect" => current.InspectSkill(SkillUrl.ReadTarget(arguments["url"])),
                _ => throw new ArgumentException("Unknown Skill query.")
            } : await invoke(skill, name, arguments, last, token);
            if (taskResults.TryGetValue((skill, name), out var schema))
            {
                var references = SkillTaskContract.References(result, schema).ToArray();
                // The Outbox already projected these records through its registry.
                if (taskLookup is not null && skill != OutboxSkill.Name)
                    foreach (var reference in references)
                    {
                        var registered = await taskLookup(reference.GetString("id"), token) as JsonObject ??
                            throw new UnauthorizedAccessException("This task has no registered source.");
                        SkillTaskContract.RequireRegistered(reference, registered);
                    }
                foreach (var reference in references) taskIds.TryAdd(reference.GetString("id"), 0);
            }
            return result;
        }

        private Task<JsonNode?> Stream(string name, JsonObject arguments)
        {
            var id = arguments.GetInt32("id");
            if (name == "close" && arguments.Count == 1) return streams.Close(id);
            if (name == "next" && arguments.Count == 1) return streams.Next(id, null);
            if (name != "next" || arguments.Count != 4 || arguments["input"] is not JsonObject input ||
                authority() is not { } current)
                throw new ArgumentException("Invalid streaming Action request.");
            var skill = arguments.GetString("skill");
            var method = arguments.GetString("method");
            return streams.Next(id, ct => current.InvokeStream(skill, method, input, ct),
                traceStream is null ? null : () => traceStream(skill, method));
        }

        private async Task<JsonNode?> Subscribe(JsonObject arguments, bool last)
        {
            if (arguments.GetString("proof") != FlowProof || arguments.GetString("mode") is not ("state" or "shared"))
                throw new UnauthorizedAccessException("Expected a Flow from this execution.");
            var source = FlowSession.Source.Read(arguments["source"]);
            var current = authority();
            var binding = source.Type switch
            {
                "actionFlow" => throw new UnauthorizedAccessException("This Flow cannot be restored in another execution."),
                "library" => await watchLibrary(source.Value, token),
                "subagentRun" => current?.ResolveSubagentFlow(source.Value),
                "roomLifecycle" => current?.ResolveLifecycleFlow(source.Value),
                _ => current?.ResolveFlow(source.Value)
            };
            var origin = binding?.Durable ??
                throw new UnauthorizedAccessException("This Flow cannot be restored in another execution.");
            using var flow = new FlowArgument.Binding(origin, arguments.GetString("mode"));
            return await invoke("Communications", "subscribeFlow", new() { ["flow"] = flow.Handle }, last, token);
        }
    }
}
