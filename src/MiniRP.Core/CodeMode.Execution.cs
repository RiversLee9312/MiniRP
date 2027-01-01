using System.Text.Json.Nodes;

namespace MiniRP.Core;

internal static partial class CodeMode
{
    private enum GuestPhase { Preparing, Running, Finished, Transferred }

    private static async Task<RunOutcome> RunCore(HostPort port, string code, JsonObject skills,
        Func<string, string, JsonObject, bool, CancellationToken, Task<JsonNode?>> invoke, CancellationToken ct, AgentSkill.Turn? active = null, MemoryDb? database = null,
        Action? onFailure = null, HarnessExecution? execution = null,
        Func<string, CancellationToken, ValueTask<FlowSession.Binding>>? watchProjectedLibrary = null,
        RunVm? runVm = null, bool deferVmCommit = false, ExecOutput? execOutput = null,
        Func<AgentSkill.Turn>? authorizeTurn = null, SkillTaskTransport? taskTransport = null,
        Func<string, CancellationToken, Task<JsonNode?>>? taskLookup = null,
        Func<string, string, Action<AgentRun.TerminalStatus>>? traceStream = null)
    {
        var isolate = runVm?.Isolate ?? WorkspaceIds.New();
        var run = WorkspaceIds.New();
        AgentSkill.Turn? Authority() => authorizeTurn is null ? active : authorizeTurn();
        await using var flows = new FlowSession(url => Authority()?.ResolveFlow(url) ?? throw new UnauthorizedAccessException("Inactive flow."),
            url => Authority()?.ResolveLibraryFlow(url) ?? throw new UnauthorizedAccessException("Inactive flow."),
            id => Authority()?.ResolveSubagentFlow(id) ?? throw new UnauthorizedAccessException("Inactive flow."),
            resolveLifecycle: id => Authority()?.ResolveLifecycleFlow(id) ?? throw new UnauthorizedAccessException("Inactive flow."),
            resolveProjectedLibrary: watchProjectedLibrary is null ? null : WatchLibrary);
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var token = lifetime.Token;
        await using var actionStreams = new ActionStreams(token);
        using var channel = new ScriptValueChannel(port,
            Path.Combine(Path.GetTempPath(), "minirp-codemode-" + WorkspaceIds.New()));
        execution ??= (HarnessExecution.Current ?? HarnessExecution.Host()).CreateChild();
        using var executionScope = execution.Enter(token);
        var dispatch = new ExecutionCalls(skills, invoke, Authority, WatchLibrary, flows, actionStreams, taskTransport,
            taskLookup, traceStream, token);
        var phase = GuestPhase.Preparing;
        RunVm.SavedContext? saved = null;
        string? catalog = null;
        async Task<JsonObject> Send(JsonObject request)
        {
            var (reply, chunk) = await channel.Send(request, async (message, ct) =>
            {
                message["isolate"] = isolate;
                message["run"] = run;
                runVm?.Address(message);
                var action = message.GetString("action");
                var started = action == "chunk" ? 0 : LabTrace.Begin();
                if (started != 0) message["lab_enqueued_us"] = started;
                // A trusted Run context must outlive the soft wait: the 10 second
                // deadline belongs to the foreground receipt, not to the platform
                // worker. Outbox cancellation still trips CallHost/cancel_io.
                var stepTimeout = runVm is null ? TimeSpan.FromSeconds(10) : (TimeSpan?)null;
                try { return await port.CallHost("plugin_script", message, ct, stepTimeout); }
                finally { if (started != 0) LabTrace.Record("core." + action + "_roundtrip", started); }
            }, () => port.CloseScriptIsolate(isolate), token);
            if (chunk is not null)
            {
                port.CloseScriptIsolate(isolate);
                throw new IOException("Unexpected binary chunk in Code Mode response.");
            }
            return reply;
        }

        try
        {
            if (runVm is null) await Load();
            // Model text is data for the interpreter. Only bundled code reaches the host V8 compiler.
            var preparePayload = LabTrace.Begin();
            var payload = new JsonObject { ["skills"] = skills.DeepClone(), ["code"] = code, ["persist"] = database is not null };
            payload["flowProof"] = dispatch.FlowProof;
            payload["liveSkills"] = active is not null;
            payload["executionInfo"] = execution.Describe();
            payload["callerInfo"] = execution.Upstream!.Describe();
            var snapshotRead = LabTrace.Begin();
            var previous = database?.Get(SessionKey);
            var previousState = ReadSnapshot(previous);
            dispatch.RestoreLocators(previousState);
            if (previousState is not null) payload["previous"] = previousState;
            LabTrace.Record("core.snapshot_read", snapshotRead);
            if (runVm is not null)
            {
                catalog = Catalog(skills, active is not null);
                var preparation = await runVm.Prepare(previous, catalog, token);
                isolate = runVm.Isolate;
                payload["runVm"] = true;
                payload["reuse"] = preparation is RunVm.Preparation.Reuse;
                if (preparation is RunVm.Preparation.Reserved reserved)
                {
                    run = reserved.Run;
                    payload["prepared"] = true;
                }
                if (preparation is not RunVm.Preparation.Cold &&
                    previousState?["bindings"] is JsonObject previousBindings)
                {
                    payload["previous"] = new JsonObject { ["bindings"] = previousBindings.DeepClone() };
                    LabTrace.Record("core.hot_payload_bindings_only", LabTrace.Begin());
                }
                if (preparation is RunVm.Preparation.Cold)
                {
                    runVm.MarkLoading();
                    await Load();
                }
            }
            using var outputRegistration = port.RegisterScriptOutput(run, isolate, execOutput!);
            var request = new JsonObject { ["action"] = "start", ["payloadValue"] = payload };
            LabTrace.Record("core.payload_prepare", preparePayload);
            phase = GuestPhase.Running;
            while (true)
            {
                var response = await Send(request);
                if (response.GetBoolean("done"))
                {
                    phase = GuestPhase.Finished;
                    if (response["thrown"] is JsonArray { Count: > 0 } thrown)
                        execOutput!.RecordThrows(thrown);
                    if (response["failure"] is JsonObject failure)
                    {
                        onFailure?.Invoke();
                        return new RunOutcome(null, false, failure);
                    }
                    if (response.GetBoolean("truncated"))
                        throw new ToolFailure("Code Mode output exceeded a runtime limit and was truncated.", "resource_exhausted", "execution",
                            "Return a smaller value or read the data through Assets or Library.");
                    if (response.GetString("error") is { Length: > 0 } error)
                        throw new ToolFailure(error, response.GetString("errorCode", "script_error"), "execution", "Correct the JavaScript or inspect the skill before trying again.");
                    string? snapshotText = null;
                    if (database is not null)
                    {
                        var snapshotWrite = LabTrace.Begin();
                        if (response["snapshot"] is not JsonObject state || state.GetString("data").Length == 0)
                            throw new InvalidDataException("Missing Code Mode snapshot.");
                        state["environmentVersion"] = EnvironmentVersion;
                        dispatch.SaveLocators(state);
                        snapshotText = state.ToJsonString();
                        database.WriteInternal((SessionKey, snapshotText));
                        LabTrace.Record("core.snapshot_write", snapshotWrite);
                    }
                    var result = JsonValues.Clone(response["result"]);
                    var resultUndefined = response.GetBoolean("resultUndefined") || !response.ContainsKey("result");
                    if (response.GetBoolean("hot_eligible") && snapshotText is not null && catalog is not null)
                        saved = new(snapshotText, catalog);
                    else if (runVm is not null) LabTrace.Record("core.run_vm_guard_cold", LabTrace.Begin());
                    return new RunOutcome(result, resultUndefined, null);
                }

                request = new() { ["action"] = "resume", ["replies"] = await dispatch.Drain(response) };
            }
        }
        finally
        {
            if (phase == GuestPhase.Running)
            {
                try
                {
                    var finish = new JsonObject
                    {
                        ["isolate"] = isolate, ["run"] = run, ["action"] = "finish", ["abort"] = true
                    };
                    runVm?.Address(finish);
                    await port.CallHost("plugin_script", finish, CancellationToken.None, TimeSpan.FromMilliseconds(300));
                }
                catch (Exception error) when (error is IOException or InvalidOperationException or OperationCanceledException) { }
            }
            if (runVm is null) port.CloseScriptIsolate(isolate);
            try
            {
                await dispatch.CancelPending(lifetime);
                if (runVm is not null && saved is not null && !ct.IsCancellationRequested)
                {
                    // The guest and host stream tables must be idle before
                    // transferring ownership of the reusable state.
                    await actionStreams.DisposeAsync();
                    flows.Dispose();
                    runVm.StageCommit(run, saved);
                    if (!deferVmCommit) await runVm.CommitStaged();
                    phase = GuestPhase.Transferred;
                }
            }
            finally
            {
                if (runVm is not null && phase != GuestPhase.Transferred) await runVm.Reset();
            }
        }

        async Task Load()
        {
            await SendLoad(port, isolate, Send, runVm is not null);
        }

        async ValueTask<FlowSession.Binding> WatchLibrary(string url, CancellationToken cancellation)
        {
            var current = Authority();
            current?.RequireClientMember(AgentLibrary.Name, "watch");
            try
            {
                return current?.ResolveLibraryFlow(url) ?? throw new UnauthorizedAccessException("Inactive flow.");
            }
            catch (Exception error) when (watchProjectedLibrary is not null &&
                error is UnauthorizedAccessException or InvalidOperationException)
            {
                return await watchProjectedLibrary(url, cancellation);
            }
        }
    }
}
