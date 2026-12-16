using System.Collections.Concurrent;
using System.Text.Json.Nodes;

namespace MiniRP.Core;

public sealed partial class AgentSession
{
    internal sealed class BatchReads
    {
        private readonly ConcurrentDictionary<string, Lazy<Task<JsonNode?>>> pending = new(StringComparer.Ordinal);

        internal void Clear() => pending.Clear();

        internal async Task<JsonNode?> Read(string key, Func<Task<JsonNode?>> operation, bool retain, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            while (true)
            {
                var candidate = new Lazy<Task<JsonNode?>>(operation);
                var entry = pending.GetOrAdd(key, candidate);
                var pair = KeyValuePair.Create(key, entry);
                var keep = false;
                try
                {
                    var task = entry.Value;
                    // A completion can race the continuation that removes it.
                    if (!retain && entry != candidate && task.IsCompleted) continue;
                    var value = await task.WaitAsync(token);
                    keep = retain;
                    return JsonValues.Clone(value);
                }
                finally
                {
                    // Do not remove a replacement installed after a write or cancellation.
                    if (!keep) pending.TryRemove(pair);
                }
            }
        }
    }

    private sealed class TurnToolQueue(TurnTools tools, AgentRun run,
        JsonArray working, CancellationToken ct) : IDisposable
    {
        private readonly CancellationTokenSource toolLifetime = CancellationTokenSource.CreateLinkedTokenSource(ct);
        private readonly ConcurrentQueue<JsonObject> samples = new();
        private readonly ConcurrentDictionary<Task<ToolCompletion>, PendingTool> runningTools = new();

        private readonly BatchReads reads = new();


        public void AddSample(JsonObject sample) => samples.Enqueue(sample);


        public async Task RunBatch(AgentSkill.Turn enabled, JsonArray calls,
            Func<string, string, int, Func<string, string, ReplyCheckpoint>?> roomPost, Action beforeOfferedTool)
        {
            reads.Clear();
            for (var index = 0; index < calls.Count; index++)
            {
                var call = calls[index];
                var name = call.GetObject("function").GetString("name");
                var id = call.GetString("id");
                string reply;
                if (name == CodeMode.Name)
                {
                    beforeOfferedTool();
                    var callIndex = index;
                    reply = await RunCode(enabled, call, id, index == calls.Count - 1,
                        () => roomPost(name, id, callIndex));
                }
                else if (name == CodeMode.Reset)
                {
                    ct.ThrowIfCancellationRequested();
                    using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    var journal = run.Start(id, name, cancellation);
                    try
                    {
                        var arguments = ToolDiagnostics.ReadArguments(call.GetObject("function").GetString("arguments"), allowNull: false);
                        ToolArguments.Validate(arguments, CodeMode.ResetDefinition().GetObject("function").GetObject("parameters"));
                        tools.Database.WriteInternal((CodeMode.SessionKey, null));
                        reply = """{"reset":true}""";
                        run.Finish(journal, "completed", reply);
                    }
                    catch (ToolFailure error)
                    {
                        reply = JsonValues.Serialize(ToolDiagnostics.FromException(name, null, error));
                        run.Finish(journal, "failed", reply);
                    }
                    catch (Exception error)
                    {
                        run.Finish(journal, "failed", error.Message);
                        throw;
                    }
                }
                else if (name == AgentSkill.Turn.Activate && enabled.CanActivateSkills)
                {
                    var activated = await RunTool(enabled, call, name, id, index == calls.Count - 1, null, ct);
                    reply = activated.Text;
                }
                else
                {
                    var error = new ToolFailure("This tool is available only inside exec or is out of scope.",
                        "tool_unavailable", "availability", "Use return await api.Skills.listActive() in exec and check the exec catalog.");
                    reply = JsonValues.Serialize(ToolDiagnostics.FromException(name, null, error));
                }
                working.AddNode(new JsonObject { ["role"] = "tool", ["tool_call_id"] = id, ["name"] = name, ["content"] = reply });
            }
        }

        private async Task<string> RunCode(AgentSkill.Turn enabled, JsonNode? call, string id, bool finalProgram,
            Func<Func<string, string, ReplyCheckpoint>?> roomPost)
        {
            using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(toolLifetime.Token);
            await using var files = new AgentFileBridge(enabled);
            using var libraries = tools.Library(enabled, files);
            var journal = run.Start(id, CodeMode.Name, lifetime);
            var failed = false;
            JsonNode? result;
            string reply;
            try
            {
                var args = ToolDiagnostics.ReadArguments(call.GetObject("function").GetString("arguments"));
                if (args["code"] is not JsonValue code || !code.TryGetValue<string>(out var source))
                    throw ToolArguments.Invalid("code", args.ContainsKey("code") ? "string" : null);
                result = await CodeMode.Run(tools.Port, source, enabled.CodeSkills(), Call, lifetime.Token, enabled, tools.Database, libraries.Complete, () => failed = true);
                reply = await tools.FormatCodeResult(result, lifetime.Token);
            }
            catch (OperationCanceledException error)
            {
                run.Finish(journal, "cancelled", "Code Mode execution cancelled.");
                if (toolLifetime.IsCancellationRequested) throw;
                return JsonValues.Serialize(ToolDiagnostics.FromException(CodeMode.Name, null, error));
            }
            catch (Exception error)
            {
                failed = true;
                result = ToolDiagnostics.FromException(CodeMode.Name, null, error);
                reply = JsonValues.Serialize(result);
            }
            run.Finish(journal, failed ? "failed" : "completed", reply);
            return reply;

            async Task<JsonNode?> Call(string skill, string name, JsonObject arguments, bool last, CancellationToken token)
            {
                if (skill == "Hooks" && name is "watch" or "unwatch")
                    return await Dispatch(false, () => Task.FromResult<JsonNode?>(enabled.Watch(name == "watch", arguments)));
                if (skill == "ContainerFS")
                {
                    // Trace public calls once. Stream chunks and codec operations are transport details.
                    if (!name.StartsWith("containerFS.", StringComparison.Ordinal))
                        return await Dispatch(false, () => files.Call(name, arguments, token));
                    var method = PluginRuntime.ResolveHostOperation(name).Method;
                    return await Dispatch(false, async () =>
                    {
                        var call = new JsonObject { ["function"] = new JsonObject { ["arguments"] = JsonValues.Serialize(arguments) } };
                        var completed = await RunTool(enabled, call, method, WorkspaceIds.New(), false, null, token,
                            "containerFS", id, ct => files.Call(name, arguments, ct));
                        return completed.Unwrap();
                    });
                }
                if (skill == "Storage" && name == "getContainer" && arguments.GetString("kind") is "session" or "workspace")
                    return files.Root(arguments.GetString("kind"));
                if (skill == "Storage")
                {
                    if (name == "getLibrary" && arguments.GetString("kind") is "world" or "chats" or "facts")
                    {
                        if (!enabled.AllowsLibrary || arguments["scope"] is not null and not JsonObject)
                            throw new UnauthorizedAccessException("This storage scope is unavailable.");
                        var kind = arguments.GetString("kind");
                        return JsonValue.Create(await tools.DataLibrary(enabled, kind, arguments.GetObject("scope"), token));
                    }
                    if (arguments["scope"] is not null) throw new UnauthorizedAccessException("Cross-scope storage is unavailable.");
                    if (name == "getLibrary" && arguments.GetString("kind") == "knowledge")
                    {
                        if (!enabled.AllowsLibrary) throw new UnauthorizedAccessException("Activate the library Skill first.");
                        return JsonValue.Create(tools.KnowledgeLibrary());
                    }
                    if (name == "getLibrary" && arguments.GetString("kind") == "manual")
                    {
                        if (!enabled.AllowsLibrary) throw new UnauthorizedAccessException("Activate the library Skill first.");
                        return JsonValue.Create(tools.ManualLibrary());
                    }
                    if (name == "getLibrary" && arguments.GetString("kind") is "memory" or "history" or "research" or "catalog")
                    {
                        if (!enabled.AllowsLibrary) throw new UnauthorizedAccessException("Activate the library Skill first.");
                        return JsonValue.Create(tools.SessionLibrary(arguments.GetString("kind")));
                    }
                    var owner = arguments.GetString("kind") switch
                    {
                        "preset" => "preset-editing",
                        "pluginDraft" => BuiltInSkillIds.PluginDev,
                        _ => throw new ArgumentException("Unknown storage kind.")
                    };
                    if (name != "getContainer") throw new UnauthorizedAccessException();
                    return await enabled.ManagedFile("getContainer", new(), token, owner);
                }
                if (skill == "Library")
                {
                    if (!enabled.AllowsLibrary) throw new UnauthorizedAccessException("Activate the library Skill first.");
                    if (name == "tick") return null;
                    if (name == "embed") return await enabled.EmbedText(arguments.GetString("text"), token);
                    return await Dispatch(false, () => files.IsWorkspace(arguments.GetString("url"))
                        ? files.Call("library." + name, arguments, token) : libraries.Call(name, arguments, token));
                }
                if (skill == "Ripgrep" && name is "search" or "replace")
                {
                    var replace = name == "replace";
                    if (!replace)
                    {
                        // An Asset or path can be edited or revoked outside this tool batch.
                        // Only coalesce outstanding reads, never reuse a finished authorization.
                        var key = "Ripgrep/search/" + JsonValues.Serialize(arguments);
                        return await reads.Read(key, () => tools.RipgrepWithPacing(enabled, files, false, arguments, token),
                            retain: false, token);
                    }
                    return await Dispatch(false, () => tools.RipgrepWithPacing(enabled, files, true, arguments, token));
                }
                if (!enabled.OffersCodeTool(name, skill))
                    throw new ToolFailure("The tool is unavailable in that skill for this model request.",
                        "tool_unavailable", "availability", "Check the exec catalog and api.Skills.listActive() for active Skills.");
                token.ThrowIfCancellationRequested();
                enabled.ObserveCodeArguments(name, skill, arguments);
                var policy = enabled.Behavior(name, skill);
                if (policy.Terminal && last && finalProgram)
                    await Task.WhenAll(runningTools.Keys.ToArray()).WaitAsync(token);
                var serialized = JsonValues.Serialize(arguments);
                async Task<JsonNode?> Execute()
                {
                    var child = new JsonObject { ["function"] = new JsonObject { ["arguments"] = serialized } };
                    var result = await RunTool(enabled, child, name, WorkspaceIds.New(), last && finalProgram,
                        policy.Effect == RoomPacing.Effect.Post ? roomPost() : null, token, skill, id);
                    return result.Unwrap();
                }

                return await Dispatch(policy.CacheWithinBatch, Execute);

                async Task<JsonNode?> Dispatch(bool cache, Func<Task<JsonNode?>> operation)
                {
                    if (cache)
                    {
                        var key = skill + "/" + name + "/" + JsonValues.Serialize(arguments);
                        return await reads.Read(key, operation, retain: true, token);
                    }
                    // A read started concurrently with a write must not survive its completion.
                    reads.Clear();
                    try { return JsonValues.Clone(await operation()); }
                    finally { reads.Clear(); }
                }
            }
        }

        private async Task<ToolCompletion> RunTool(AgentSkill.Turn enabled, JsonNode? call, string name, string id,
            bool last, Func<string, string, ReplyCheckpoint>? roomPost, CancellationToken token, string? skill = null, string? parent = null,
            Func<CancellationToken, Task<JsonNode?>>? native = null)
        {
            token.ThrowIfCancellationRequested();
            var (tool, _, cancellation) = tools.Start(enabled, call, name, id, last, roomPost, toolLifetime.Token, skill, parent, native);
            runningTools[tool.Work] = tool;
            using var cancelWithProgram = token.UnsafeRegister(static state =>
            {
                try { ((CancellationTokenSource)state!).Cancel(); }
                catch (ObjectDisposedException) { } // The tool already completed.
            }, cancellation);
            try
            {
                var result = await tool.Work.WaitAsync(token);
                await ReportTool(tool);
                return result;
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                // Settle the child before returning cancellation to the caller.
                try { await cancellation.CancelAsync(); }
                catch (ObjectDisposedException) { }
                await ReportTool(tool);
                throw;
            }
        }

        private async Task ReportTool(PendingTool tool)
        {
            var result = await tool.Work;
            if (runningTools.TryRemove(tool.Work, out _)) tool.Report(result);
        }
        public void AppendSamples()
        {
            if (!samples.IsEmpty)
            {
                var attachments = new JsonArray();
                while (samples.TryDequeue(out var sample)) attachments.AddNode(sample);
                working.AddNode(new JsonObject { ["role"] = "user", ["_harness_asset"] = true,
                    ["content"] = "Media returned by your tools, in tool call order.", ["attachments"] = attachments });
            }
        }

        public async Task CancelRunning()
        {
            if (runningTools.Count == 0) return;
            await toolLifetime.CancelAsync();
            foreach (var tool in runningTools.Values.ToArray())
            {
                try { await ReportTool(tool); }
                catch (Exception) when (tool.Work.IsFaulted || tool.Work.IsCanceled)
                {
                    // The Outbox already contains the failure or cancellation.
                }
            }
        }

        public void Dispose() => toolLifetime.Dispose();
    }
}
