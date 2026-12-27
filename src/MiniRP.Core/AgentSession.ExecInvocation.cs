using System.Collections.Concurrent;
using System.Text.Json.Nodes;

namespace MiniRP.Core;

public sealed partial class AgentSession
{
    /// <summary>
    /// One accepted exec invocation. It owns its file bridge, Library bridge,
    /// nested tool tracking and cancellation scope independently of the turn
    /// that accepted it. Once detached, old turn cancellation and terminal/post
    /// state no longer apply.
    /// </summary>
    private sealed class ExecInvocation
    {
        private readonly TurnTools tools;
        private readonly AgentSkill.Turn enabled;
        private readonly Func<AgentSkill.Turn> authority;
        private readonly ExecJob job;
        private readonly bool finalProgram;
        private readonly Func<Func<string, string, ReplyCheckpoint>?>? roomPost;
        private readonly string outerCallId;
        private readonly BatchReads reads = new();
        private readonly ConcurrentDictionary<Task<ToolCompletion>, PendingTool> runningTools = new();
        private readonly ConcurrentDictionary<string, ScopeTrace> scopeTraces = new(StringComparer.Ordinal);
        private readonly CancellationTokenSource toolLifetime;
        private readonly AgentFileBridge files;
        private readonly AgentLibraryBridge libraries;
        private readonly AgentRun run;

        internal ExecInvocation(TurnTools tools, AgentSkill.Turn enabled, ExecJob job, bool finalProgram,
            Func<Func<string, string, ReplyCheckpoint>?>? roomPost, string outerCallId, Func<AgentSkill.Turn> authority,
            AgentRun run)
        {
            this.tools = tools;
            this.enabled = enabled;
            this.authority = authority;
            this.job = job;
            this.finalProgram = finalProgram;
            this.roomPost = roomPost;
            this.outerCallId = outerCallId;
            this.run = run;
            toolLifetime = CancellationTokenSource.CreateLinkedTokenSource(job.Cancellation.Token);
            files = new AgentFileBridge(enabled, CurrentAuthority, tools.Database);
            libraries = tools.Library(CurrentAuthority, files);
        }

        // Foreground calls remain inside the accepting turn's authorization
        // snapshot. After detaching, every call resolves the host session's
        // current role, scope, directory and resource grants again.
        private AgentSkill.Turn CurrentAuthority() => job.Detached ? authority() : enabled;

        internal async Task<ExecJobResult> ExecuteAsync(string source, HarnessExecution execution, CodeMode.RunVm? vm)
        {
            var token = job.Cancellation.Token;
            JsonNode? result = null;
            var failed = false;
            string reply;
            try
            {
                using var scope = execution.Enter(token);
                try
                {
                    var startAuthority = CurrentAuthority();
                    result = await CodeMode.Run(tools.Port, source, startAuthority.CodeSkills(), Call, token,
                        startAuthority, tools.Database, () => failed = true, execution, libraries.Watch, vm,
                        deferVmCommit: true, output: job.Output, authorizeTurn: CurrentAuthority,
                        taskTransport: TraceOutboxTransport,
                        taskLookup: (id, ct) => run.OutboxInvoke(OutboxSkill.GetTaskName,
                             new() { ["id"] = id }, controlMode: false, ct),
                        traceStream: (skill, name) => tools.ObserveNative(skill, name));
                    if (job.Output.PersistenceFailure is { } persistence)
                        throw new ToolFailure("Exec output could not be persisted: " + persistence.Message,
                            "output_persistence_failed", "execution", "Check session storage availability before retrying.");
                    reply = await tools.FormatCodeResult(result, token);
                }
                catch (OperationCanceledException error) when (token.IsCancellationRequested)
                {
                    if (vm is not null) await ResetVmAsync(vm);
                    await CancelRunning();
                    return new(ExecJobStatus.Cancelled, "", null, false, error);
                }
                catch (Exception error)
                {
                    if (vm is not null) await ResetVmAsync(vm);
                    failed = true;
                    result = ToolDiagnostics.FromException(CodeMode.Name, null, error);
                    reply = JsonValues.Serialize(result);
                }
                finally
                {
                    await CancelRunning();
                }
                if (vm is not null && !failed)
                {
                    try { await vm.CommitStaged(); }
                    catch (Exception error) when (error is not OutOfMemoryException)
                    {
                        await ResetVmAsync(vm);
                    }
                }
                var plain = result is JsonValue scalar && scalar.TryGetValue<string>(out var raw) && raw == reply;
                return new(failed ? ExecJobStatus.Failed : ExecJobStatus.Completed, reply, result, plain, null);
            }
            catch (Exception error)
            {
                if (vm is not null) await ResetVmAsync(vm);
                var diagnostic = ToolDiagnostics.FromException(CodeMode.Name, null, error);
                reply = JsonValues.Serialize(diagnostic);
                return new(ExecJobStatus.Failed, reply, diagnostic, false, error);
            }
            finally
            {
                try { await files.DisposeAsync(); }
                catch (Exception error) when (error is not OutOfMemoryException) { }
                try { libraries.Dispose(); }
                catch (Exception error) when (error is not OutOfMemoryException) { }
                foreach (var pair in scopeTraces.ToArray())
                    if (scopeTraces.TryRemove(pair.Key, out var pending))
                        try { pending.End(AgentRun.TerminalStatus.Cancelled); }
                        catch (Exception error) when (error is not OutOfMemoryException) { }
                try { toolLifetime.Dispose(); }
                catch (ObjectDisposedException) { }
            }
        }

        private static async Task ResetVmAsync(CodeMode.RunVm vm)
        {
            try { await vm.Reset(); }
            catch (Exception error) when (error is not OutOfMemoryException) { }
        }

        private async Task CancelRunning()
        {
            try { await toolLifetime.CancelAsync(); }
            catch (ObjectDisposedException) { }
            foreach (var pending in runningTools.Values.ToArray())
            {
                try { await ReportTool(pending); }
                catch (Exception) when (pending.Work.IsFaulted || pending.Work.IsCanceled) { }
            }
        }

        private async Task<JsonNode?> Call(string skill, string name, JsonObject arguments, bool last, CancellationToken token)
        {
            var enabled = CurrentAuthority();
            if (skill == OutboxSkill.Name && OutboxSkill.IsTransport(name))
                return await TraceOutboxTransport(name, arguments, token);
            if (skill is "HostClient" or "ContainerFS")
            {
                var binding = PluginRuntime.ResolveHostOperation(name);
                var owner = PluginRuntime.HostSkillSymbol(binding.Skill);
                enabled.RequireClientMember(owner, binding.Method);
                GuestResourceUrls.ReadArguments(name, arguments);
                // Trace public calls once. Stream chunks and codec operations are transport details.
                var publicCall = name.StartsWith("containerFS.", StringComparison.Ordinal) ||
                    name is "assets.openRead" or "assets.open" or "assets.openWrite" or "assets.writeStart";
                if (!publicCall)
                    return GuestResourceUrls.WriteResult(name, await Dispatch(false, () => files.Call(name, arguments, token)));
                var method = binding.Method;
                var presetFile = (name is "containerFS.file" or "containerFS.stat") &&
                    enabled.OwnsManagedFile("PresetEditing", arguments.GetString("url"));
                return await Dispatch(false, async () =>
                {
                    var completed = await ObserveNative(owner, method, token,
                        ct => files.Call(name, arguments, ct),
                        presetFile && name == "containerFS.file" ? PresetContainer.TraceFilePath(arguments.GetString("path")) : null,
                        presetFile && name == "containerFS.stat" ? stat => PresetContainer.TraceFilePath(stat.GetString("path")) : null);
                    return GuestResourceUrls.WriteResult(name, completed);
                });
            }
            if (skill == "Storage")
            {
                enabled.RequireClientMember("Storage", name);
                async Task<JsonNode?> StorageCall(CancellationToken ct)
                {
                    if (name == "getContainer" && arguments.GetString("kind") is "session" or "workspace")
                        return SkillUrlValue.Write(files.Root(arguments.GetString("kind")), "container");
                    if (name == "listLibraries") return await tools.ListLibraries(enabled, ct);
                    if (name == "getLibrary")
                    {
                        if (arguments["scope"] is not null and not JsonObject) throw new ArgumentException("Expected a Library scope object.");
                        return SkillUrlValue.Write(await tools.GetLibrary(enabled, arguments.GetString("kind"), arguments["scope"] as JsonObject, ct), "asset");
                    }
                    if (arguments["scope"] is not null) throw new UnauthorizedAccessException("Cross-scope storage is unavailable.");
                    var owner = arguments.GetString("kind") switch
                    {
                        "preset" => "PresetEditing",
                        "pluginDraft" => BuiltInSkillIds.PluginDev,
                        _ => throw new ArgumentException("Unknown storage kind.")
                    };
                    if (name != "getContainer") throw new UnauthorizedAccessException();
                    return GuestResourceUrls.WriteResult("storage.getContainer", await enabled.ManagedFile("getContainer", new(), ct, owner));
                }
                return name is "listLibraries" or "getLibrary" or "getContainer"
                    ? await ObserveNative("Storage", name, token, StorageCall)
                    : await StorageCall(token);
            }
            if (skill == "Library")
            {
                var binding = PluginRuntime.ResolveHostOperation("library." + name);
                enabled.RequireClientMember(AgentLibrary.Name, binding.Method);
                if (name == "open" && arguments.GetString("scope") == "readwrite" || name == "begin" && arguments.GetString("mode") != "readonly")
                    enabled.RequireClientMember(AgentLibrary.Name, "transform");
                if (name == "embed")
                    return await ObserveNative("Library", "embed", token,
                        async ct => await enabled.EmbedText(inner => files.ReadEmbeddingText(arguments, inner), ct));
                GuestResourceUrls.ReadArguments("library." + name, arguments);
                AgentLibraryBridge.RequireGuestScope(name, arguments);
                // One scope is one public Library.read or Library.transform call. Store operations,
                // commit and rollback are its transport and may carry private record values.
                async Task<JsonNode?> Invoke(CancellationToken ct) =>
                    await Dispatch(false, () => files.IsWorkspace(arguments.GetString("url"))
                        ? files.Call("library." + name, arguments, ct) : libraries.Call(name, arguments, ct));
                if (name == "open")
                {
                    var toolName = arguments.GetString("scope") == "readwrite" ? "transform" : "read";
                    var scopeTrace = new ScopeTrace(tools.ObserveNative("Library", toolName));
                    JsonNode? opened;
                    try { opened = await Invoke(token); }
                    catch (Exception error) when (error is not OutOfMemoryException)
                    {
                        scopeTrace.End(FailureStatus(error));
                        throw;
                    }
                    var scopeId = opened.GetString("scopeId");
                    if (scopeId.Length == 0)
                        scopeTrace.End(AgentRun.TerminalStatus.Failed);
                    else
                        scopeTraces[scopeId] = scopeTrace;
                    return opened;
                }
                JsonNode? result;
                try { result = await Invoke(token); }
                catch (Exception error) when (error is not OutOfMemoryException)
                {
                    if (scopeTraces.TryGetValue(arguments.GetString("scopeId"), out var failed))
                        failed.Fail(FailureStatus(error));
                    throw;
                }
                if ((name == "close" || (name is "commit" or "abort" && result.GetBoolean("closed"))) &&
                    scopeTraces.TryRemove(arguments.GetString("scopeId"), out var finished))
                    finished.End(name == "commit" ? AgentRun.TerminalStatus.Completed : AgentRun.TerminalStatus.Cancelled);
                return result;
            }
            if (skill == "Ripgrep" && name is "search" or "replace")
            {
                enabled.RequireClientMember("Ripgrep", name);
                GuestResourceUrls.ReadArguments("Ripgrep." + name, arguments);
                var replace = name == "replace";
                var ripgrepArgs = JsonValues.Serialize(arguments);
                if (!replace)
                {
                    // An Asset or path can be edited or revoked outside this tool batch.
                    // Only coalesce outstanding reads, never reuse a finished authorization.
                    var key = "Ripgrep/search/" + ripgrepArgs;
                    var result = await reads.Read(key, () => ObserveNative("Ripgrep", name, token,
                        ct => tools.RipgrepWithPacing(enabled, files, libraries, false, arguments, ct)),
                        retain: false, token);
                    return GuestResourceUrls.WriteResult("Ripgrep.search", result);
                }
                var replaced = await ObserveNative("Ripgrep", name, token,
                    ct => Dispatch(false, () => tools.RipgrepWithPacing(enabled, files, libraries, true, arguments, ct)));
                return GuestResourceUrls.WriteResult("Ripgrep.replace", replaced);
            }
            if (!enabled.OffersCodeTool(name, skill))
                throw new ToolFailure("The tool is unavailable in that skill for this model request.",
                    "tool_unavailable", "availability", "Check the exec catalog and api.Skills.listActive() for active Skills.");
            if (skill == OutboxSkill.Name && name is OutboxSkill.ListTasksName or OutboxSkill.GetTaskName)
            {
                return await TraceOutbox(enabled, name, arguments, token,
                    ct => enabled.Invoke(name, arguments, ct, skill));
            }
            token.ThrowIfCancellationRequested();
            enabled.ObserveCodeArguments(name, skill, arguments);
            var policy = enabled.Behavior(name, skill);
            if (policy.Terminal && last && finalProgram && !job.Detached)
                await Task.WhenAll(runningTools.Keys.ToArray()).WaitAsync(token);
            var serialized = JsonValues.Serialize(arguments);
            async Task<JsonNode?> Execute()
            {
                var child = new JsonObject { ["function"] = new JsonObject { ["arguments"] = serialized } };
                var checkpoint = policy.Effect == RoomPacing.Effect.Post && !job.Detached ? roomPost?.Invoke() : null;
                var result = await RunTool(enabled, child, name, WorkspaceIds.New(), last && finalProgram && !job.Detached,
                    checkpoint, token, skill, outerCallId);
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

        private sealed class ScopeTrace(Action<AgentRun.TerminalStatus> finish)
        {
            private AgentRun.TerminalStatus? failure;
            internal void Fail(AgentRun.TerminalStatus status) => failure ??= status;
            internal void End(AgentRun.TerminalStatus status) => finish(failure ?? status);
        }

        private async Task<JsonNode?> ObserveNative(string skill, string name, CancellationToken token,
            Func<CancellationToken, Task<JsonNode?>> operation, JsonObject? arguments = null,
            Func<JsonNode?, JsonObject?>? resultDetails = null)
        {
            var finish = tools.StartNativeTrace(skill, name, arguments);
            JsonNode? result;
            try { result = await Task.Run(() => operation(token), token); }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                finish(FailureStatus(error), null);
                throw;
            }
            finish(AgentRun.TerminalStatus.Completed, resultDetails?.Invoke(result));
            return result;
        }

        private static AgentRun.TerminalStatus FailureStatus(Exception error) => error is OperationCanceledException
            ? AgentRun.TerminalStatus.Cancelled : AgentRun.TerminalStatus.Failed;

        private Task<JsonNode?> TraceOutboxTransport(string operation, JsonObject arguments, CancellationToken token)
        {
            var authority = CurrentAuthority();
            if (!OutboxSkill.Available(authority))
                throw new UnauthorizedAccessException("The Outbox skill is unavailable in this execution.");
            return TraceOutbox(authority, operation, arguments, token,
                inner => run.OutboxInvoke(operation, arguments, controlMode: false, inner));
        }

        private async Task<JsonNode?> TraceOutbox(AgentSkill.Turn authority, string name, JsonObject arguments,
            CancellationToken token, Func<CancellationToken, Task<JsonNode?>> operation)
        {
            var call = new JsonObject
            {
                ["function"] = new JsonObject { ["arguments"] = JsonValues.Serialize(OutboxSkill.TraceArguments(name, arguments)) }
            };
            var completed = await RunTool(authority, call, name, WorkspaceIds.New(), false, null, token,
                OutboxSkill.Name, outerCallId, ct => Task.Run(() => operation(ct), ct), result => OutboxSkill.TraceText(name, result));
            return completed.Unwrap();
        }

        private async Task<ToolCompletion> RunTool(AgentSkill.Turn turnEnabled, JsonNode? call, string name, string id,
            bool last, Func<string, string, ReplyCheckpoint>? roomPostCheckpoint, CancellationToken token,
            string? skill = null, string? parent = null, Func<CancellationToken, Task<JsonNode?>>? native = null,
            Func<JsonNode?, string>? traceResult = null)
        {
            token.ThrowIfCancellationRequested();
            var (tool, _, cancellation) = tools.Start(turnEnabled, call, name, id, last, roomPostCheckpoint,
                toolLifetime.Token, skill, parent, native, traceResult, executionOwned: true);
            runningTools[tool.Work] = tool;
            using var cancelWithProgram = token.UnsafeRegister(static state =>
            {
                try { ((CancellationTokenSource)state!).Cancel(); }
                catch (ObjectDisposedException) { }
            }, cancellation);
            try
            {
                var result = await tool.Work.WaitAsync(token);
                await ReportTool(tool);
                return result;
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                try { await cancellation.CancelAsync(); }
                catch (ObjectDisposedException) { }
                await ReportTool(tool);
                throw;
            }
        }

        private async Task ReportTool(PendingTool tool)
        {
            ToolCompletion result;
            try { result = await tool.Work; }
            catch (OperationCanceledException)
            {
                result = new("Tool call cancelled.", true, JsonValues.Error("Tool call cancelled.", "cancelled"), true);
            }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                var detail = ToolDiagnostics.FromException(tool.Name, null, error);
                result = new(JsonValues.Serialize(detail), false, detail, true);
            }
            if (runningTools.TryRemove(tool.Work, out _)) tool.Report(result);
        }
    }
}
