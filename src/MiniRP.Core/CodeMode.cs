using System.Text.Json.Nodes;

namespace MiniRP.Core;

internal static class CodeMode
{
    internal const string Skill = "CodeMode";
    internal const string Name = "exec";
    internal const string Reset = "reset";
    // Bump only when saved guest bindings cannot safely use the current host.
    private const int EnvironmentVersion = 10;
    internal const string SessionKey = "_context/code-mode/session";
    internal static JsonObject ResetDefinition()
    {
        var definition = Tools.Define(Reset,
            "Clear only this Agent's Code Mode variables and closures. Committed data, history, inbox and other branches are preserved.");
        definition.GetObject("function").GetObject("parameters")["additionalProperties"] = false;
        return definition;
    }
    internal const string CatalogLabel = "\nActive functions by skill: ";
    internal const string GuideUrl = "minirp://assets/minirp.base/codemode-guide";
    internal const string LibraryUrl = "minirp://assets/minirp.base/codemode-library";
    private static readonly Lazy<string> Interpreter = new(() => PluginCompiler.ReadBundle("MiniRP.PsychoScript.br"));
    private static readonly Lazy<string> Bootstrap = new(() => "const __minirpPatchSource = " +
        JsonValues.Serialize(JsonValue.Create(PluginRuntime.Resource("MiniRP.GuestStreams.js") + "\n" + PluginRuntime.Resource("MiniRP.StreamHelpers.js") + "\n" + PluginRuntime.Resource("MiniRP.Binary.js") + "\n" + PluginRuntime.Resource("MiniRP.Patch.js") + "\n" +
            PluginRuntime.Resource("MiniRP.SkillClient.js"))) + ";\n" +
        "const __minirpLibrarySource = " + JsonValues.Serialize(JsonValue.Create(PluginRuntime.Resource("MiniRP.Library.js"))) + ";\n" +
        PluginRuntime.Resource("MiniRP.CodeModeBootstrap.js"));
    private static readonly Lazy<(CodeModeBundle Payload, string Fingerprint)> FixedBundle = new(() =>
    {
        var bundle = CodeModeBundle.Read(LoadRequest(""));
        return (bundle, ContentHash.Hex(bundle.FingerprintInput()));
    });
    private const string Guidance = "Run JavaScript or erasable TypeScript in PsychoScript. Use top-level await. Only return sends a value back. console.log gives no result.";
    internal const string PromptMarker = "Code Mode is active by default. Skill API references are in documentation Libraries.";
    internal const string Description = """
        Run JavaScript or erasable TypeScript in PsychoScript.
        - Use the session memory Library proactively. When earlier work matters, get its AssetURL with api.Storage.getLibrary("memory") and search the notes store with api.Ripgrep.search({asset,stores:["notes"],pattern,limit:5}). When writable, use api.Library.transform and finish() to save concise notes on durable preferences, decisions, corrections, and unfinished work before replying. Update existing notes when facts change.
        - For a text, Markdown, log or raw JSON Asset URL, start with api.Ripgrep.search({asset:url,pattern:relevantKeyword,limit:5,before:2,after:2}). Choose exactly one source key: string, blob, asset or path. Use each match's start/end, line/column and surrounding context; offset/nextOffset page through matches. Text offsets count UTF-16 code units and binary offsets count bytes. Return only relevant matches.
        - Edit locally with api.Ripgrep.replace({asset,edits:[{find,replace}]}). A literal must match once unless all:true. For .library reuse the match store, key, pointer and version. Never edit SQLite bytes.
        - Read structured records with api.Library.read(url) or Ripgrep limited to stores/pointers. Use await using resource = await api.Assets.openRead(url) only when you need complete content, byte copying, transformation or sequential processing. Use media view methods for images, audio and video. The readable byte stream is resource.body. For byte output use await api.Assets.openWrite(url), a WritableStream, and pipeTo or its writer; close commits and abort discards.
        - Use top-level return await for results. Await completion instead of polling. Reuse saved variables across exec calls and close handles within each call.
        - No globalThis, Node or DOM. reset clears the code environment, not committed edits.
        """ + "\nSee Execution environment, Find a Skill and read its API, and Handle failures in " + GuideUrl + ".";

    private static readonly Lazy<string> Guide = new(() => PluginRuntime.Resource("MiniRP.BasePlugin.codemode.guide"));

    internal static AgentSkill CreateSkill() =>
        new(Skill, Description, new(Definition(), ResetDefinition()),
            (_, _, _) => throw new InvalidOperationException("Use the session's exec dispatcher."),
            Required: true, Instructions: Guide.Value);

    internal static JsonObject Definition(JsonObject? catalog = null, bool allowActivation = true) => Tools.Define(Name,
        Guidance + (allowActivation ? " Call activateSkill separately to enable more Skills." : "") +
        (catalog is null ? "" : CatalogLabel + JsonValues.Serialize(catalog)), new() { ["code"] = Tools.String() }, "code");

    internal static JsonObject DescribeTool(JsonNode? declaration)
    {
        var function = declaration.GetObject("function");
        var schema = function.GetObject("parameters");
        var result = new JsonObject
        {
            ["name"] = function.GetString("name"),
            ["description"] = function.GetString("description"),
            ["usage"] = function["usage"]?.DeepClone(),
            ["signature"] = function["returns"] is JsonObject ? ActionSignature(function) : function.GetString("signature", ActionSignature(function)),
            ["parameters"] = schema.DeepClone(), ["returns"] = function["returns"]?.DeepClone()
        };
        foreach (var key in new[] { "kind", "source", "flow" })
            if (function[key] is { } value) result[key] = value.DeepClone();
        return result;
    }

    internal static string ActionSignature(JsonObject function)
    {
        var schema = function.GetObject("parameters");
        var optional = schema.GetArray("required").Count == 0 ? "?" : "";
        var output = function.GetString("flow") switch
        {
            "state" => "StateFlow",
            "shared" => "SharedFlow",
            _ => function.GetString("kind") == "stream" ? "AsyncIterable" : "Promise"
        };
        return $"(args{optional}: {TypeOf(schema)}) => {output}<{(function["returns"]?.GetString("type") == "null" ? "void" : TypeOf(function["returns"]))}>";
    }

    internal static string TypeOf(JsonNode? schema, int depth = 0)
    {
        if (depth > 12) return "unknown";
        if (schema?["const"] is { } literal) return JsonValues.Serialize(literal);
        if (schema?["oneOf"] is JsonArray variants)
            return string.Join(" | ", variants.Select(item => TypeOf(item, depth + 1)));
        var format = schema.GetString("format") switch
        {
            "typed-url" => $"TypedURL<{JsonValues.Serialize(JsonValue.Create(schema.GetString("kind")))}>",
            "blob" => "Blob", "bytes" => "Uint8Array", "buffer" => "ArrayBuffer",
            "flow-argument" => "AsyncIterable<unknown>",
            _ => null
        };
        if (format is not null) return format;
        var values = schema.GetArray("enum");
        if (values.Count > 0) return string.Join(" | ", values.Select(JsonValues.Serialize));
        if (schema?["type"] is JsonArray alternatives)
            return string.Join(" | ", alternatives.Select(type => TypeOf(new JsonObject { ["type"] = JsonValues.Clone(type) }, depth + 1)));
        return schema.GetString("type") switch
        {
            "object" => ObjectType(schema, depth),
            "array" => $"Array<{TypeOf(schema?["items"], depth + 1)}>",
            "integer" or "number" => "number",
            "string" => "string",
            "boolean" => "boolean",
            "null" => "null",
            _ => schema is JsonObject { Count: 0 } ? "Json" : "unknown"
        };
    }

    private static string ObjectType(JsonNode? schema, int depth)
    {
        var fields = schema.GetObject("properties");
        if (fields.Count == 0) return schema.GetBoolean("additionalProperties", true) ? "JsonObject" : "Record<string, never>";
        var required = schema.GetArray("required").Select(value => JsonValues.GetText(value)).ToHashSet(StringComparer.Ordinal);
        var record = "{ " + string.Join(", ", fields.Select(pair => JsonValues.Serialize(JsonValue.Create(pair.Key)) +
            (required.Contains(pair.Key) ? "" : "?") + ": " + TypeOf(pair.Value, depth + 1))) + " }";
        return schema.GetBoolean("additionalProperties", true) ? $"(JsonObject & {record})" : record;
    }

    internal sealed class CallFailure(JsonObject detail) : Exception(detail.GetString("error"))
    {
        internal JsonObject Detail => detail;
    }

    internal sealed class RunVm(HostPort port)
    {
        // A speculative Context holds a real V8Runtime until a tool consumes it
        // or the Run ends. Limit these additional runtimes without making model
        // requests wait for a slot.
        private static readonly SemaphoreSlim warmSlots = new(2, 2);
        private sealed record WarmResult(string Run, string? Previous, string Catalog);
        private sealed record WarmAddress(string Isolate, string Context, long Epoch, string Run);
        internal readonly record struct Preparation(bool Reuse, string? PreparedRun);

        private sealed class WarmJob(CancellationTokenSource cancellation, Task<WarmResult?> completion) : IDisposable
        {
            internal Task<WarmResult?> Completion { get; } = completion;

            internal void Cancel()
            {
                try { cancellation.Cancel(); }
                catch (AggregateException) { }
            }

            // Called only after the worker completes, even when the Run did not
            // execute a tool and has already returned its reply.
            public void Dispose()
            {
                cancellation.Dispose();
                warmSlots.Release();
            }
        }

        private WarmJob? warming;
        private string? savedSnapshot;
        private string? savedCatalog;
        private (string Run, string Snapshot, string Catalog)? staged;
        private bool created;
        private bool loaded;
        private string isolate = WorkspaceIds.New();
        private string context = "";
        private long epoch;

        internal string Isolate => isolate;

        internal void TryWarm(MemoryDb database, AgentSkill.Turn active, CancellationToken token)
        {
            if (loaded || warming is not null || token.IsCancellationRequested ||
                !warmSlots.Wait(0)) return;

            CancellationTokenSource? cancellation = null;
            try
            {
                var skills = active.CodeSkills();
                var catalog = Catalog(skills, true);
                MarkLoading();
                // Reserve the guest's cell identity for the potential first
                // exec. Its actual HarnessExecution is created only on dispatch.
                var address = new WarmAddress(isolate, context, epoch, WorkspaceIds.New());
                cancellation = CancellationTokenSource.CreateLinkedTokenSource(token, port.Lifetime);
                var warmToken = cancellation.Token;
                Task<WarmResult?> Schedule() =>
                    Task.Run(() => Warm(database, address, skills, catalog, warmToken));
                Task<WarmResult?> completion;
                if (ExecutionContext.IsFlowSuppressed()) completion = Schedule();
                else
                {
                    using var suppressed = ExecutionContext.SuppressFlow();
                    completion = Schedule();
                }
                warming = new(cancellation, completion);
            }
            catch (Exception)
            {
                cancellation?.Dispose();
                // Warming is optional. The ordinary tool path will initialize a
                // fresh Context, and a tool-free Run can still complete normally.
                warmSlots.Release();
                LabTrace.Record("core.run_vm_prewarm_failed", LabTrace.Begin());
            }
        }

        private async Task<WarmResult?> Warm(MemoryDb database, WarmAddress address, JsonObject skills,
            string catalog, CancellationToken token)
        {
            var started = LabTrace.Begin();
            try
            {
                token.ThrowIfCancellationRequested();
                var previous = database.Get(SessionKey);
                var state = ReadSnapshot(previous);
                token.ThrowIfCancellationRequested();
                await SendLoad(port, address.Isolate, Send, runVm: true);

                var payload = new JsonObject
                {
                    ["skills"] = skills.DeepClone(), ["liveSkills"] = true, ["persist"] = true
                };
                if (state is not null) payload["previous"] = state;
                var reply = await Send(new() { ["action"] = "prepare", ["payload"] = JsonValues.Serialize(payload) });
                return reply.GetBoolean("prepared") ? new(address.Run, previous, catalog) : null;
            }
            catch (Exception)
            {
                LabTrace.Record("core.run_vm_prewarm_failed", LabTrace.Begin());
                return null;
            }
            finally { LabTrace.Record("core.run_vm_prewarm", started); }

            async Task<JsonObject> Send(JsonObject request)
            {
                // Use the captured address rather than mutable RunVm state. A
                // retiring Run/Context cannot redirect a delayed warm request.
                request["isolate"] = address.Isolate;
                request["run"] = address.Run;
                request["run_vm"] = true;
                request["run_vm_context"] = address.Context;
                request["run_vm_epoch"] = address.Epoch;
                var sent = LabTrace.Begin();
                if (sent != 0) request["lab_enqueued_us"] = sent;
                try { return await port.CallHost("plugin_script", request, token, TimeSpan.FromSeconds(10)); }
                finally { LabTrace.Record("core.run_vm_prewarm_" + request.GetString("action"), sent); }
            }
        }

        internal async Task<Preparation> Prepare(string? previous, string catalog, CancellationToken token)
        {
            if (loaded && warming is null && staged is null && previous is not null &&
                previous == savedSnapshot && catalog == savedCatalog)
            {
                LabTrace.Record("core.run_vm_hit", LabTrace.Begin());
                return new(true, null);
            }
            if (warming is { } job)
            {
                var waited = LabTrace.Begin();
                WarmResult? prepared;
                try { prepared = await job.Completion.WaitAsync(token); }
                finally { LabTrace.Record("core.run_vm_prewarm_wait", waited); }
                warming = null;
                job.Dispose();
                if (prepared is not null && prepared.Previous == previous && prepared.Catalog == catalog)
                {
                    LabTrace.Record("core.run_vm_prewarm_hit", LabTrace.Begin());
                    return new(false, prepared.Run);
                }
            }
            await Reset();
            LabTrace.Record("core.run_vm_cold", LabTrace.Begin());
            return new(false, null);
        }

        internal void MarkLoading()
        {
            context = WorkspaceIds.New();
            epoch++;
            created = loaded = true;
            LabTrace.Record("core.run_vm_load", LabTrace.Begin());
        }

        internal void Address(JsonObject request)
        {
            request["run_vm"] = true;
            request["run_vm_context"] = context;
            request["run_vm_epoch"] = epoch;
        }

        internal void StageCommit(string run, string snapshot, string catalog)
        {
            staged = (run, snapshot, catalog);
        }

        internal async Task CommitStaged()
        {
            if (staged is not { } commit) return;
            staged = null;
            try
            {
                var started = LabTrace.Begin();
                await Request("commit", commit.Run);
                savedSnapshot = commit.Snapshot;
                savedCatalog = commit.Catalog;
                LabTrace.Record("core.run_vm_commit", started);
            }
            catch (Exception error) when (error is IOException or InvalidOperationException or OperationCanceledException)
            {
                // Persistence already succeeded. A lost commit only invalidates
                // the optimization; it must never replay or fail the durable exec.
                await Reset();
            }
        }

        internal async Task Reset()
        {
            if (warming is { } job)
            {
                warming = null;
                job.Cancel();
                try { await job.Completion; }
                finally { job.Dispose(); }
            }
            staged = null;
            savedSnapshot = savedCatalog = null;
            if (!loaded) return;
            loaded = false;
            var started = LabTrace.Begin();
            try { await Request("reset_context", WorkspaceIds.New()); }
            catch (Exception error) when (error is IOException or InvalidOperationException or OperationCanceledException)
            {
                // An unacknowledged reset makes the entire isolate suspect.
                Close();
                isolate = WorkspaceIds.New();
            }
            finally { LabTrace.Record("core.run_vm_reset", started); }
        }

        internal void Close()
        {
            if (!created) return;
            created = loaded = false;
            staged = null;
            savedSnapshot = savedCatalog = null;
            if (warming is { } job)
            {
                warming = null;
                job.Cancel();
                // Do not delay a completed text-only turn. Close after the last
                // possible warm send so a late load cannot resurrect this ID.
                _ = CloseWarm(job, isolate);
                return;
            }
            port.CloseScriptIsolate(isolate);
            LabTrace.Record("core.run_vm_close", LabTrace.Begin());
        }

        private async Task CloseWarm(WarmJob job, string retiredIsolate)
        {
            try
            {
                await job.Completion;
                port.CloseScriptIsolate(retiredIsolate);
                LabTrace.Record("core.run_vm_close", LabTrace.Begin());
            }
            catch (Exception) { }
            finally { job.Dispose(); }
        }

        private Task<JsonObject> Request(string action, string run)
        {
            var request = new JsonObject { ["action"] = action, ["isolate"] = isolate, ["run"] = run };
            Address(request);
            return port.CallHost("plugin_script", request, CancellationToken.None, TimeSpan.FromSeconds(2));
        }
    }

    private static string Catalog(JsonObject skills, bool live) =>
        JsonValues.Serialize(skills) + (live ? "|live" : "|static");

    private static JsonObject? ReadSnapshot(string? previous)
    {
        if (previous is null) return null;
        JsonObject state;
        try { state = JsonValues.ParseObject(previous); }
        catch (Exception error) when (error is System.Text.Json.JsonException or InvalidOperationException)
        {
            throw new ToolFailure("This Code Mode snapshot cannot be opened.", "invalid_snapshot", "execution",
                "Use reset to clear this Agent's Code Mode environment.");
        }
        if (state.GetInt32("environmentVersion") != EnvironmentVersion)
            throw new ToolFailure("This Agent's Code Mode environment uses an incompatible API.", "invalid_snapshot", "execution",
                "Call reset, then inspect committed data before continuing. Do not replay completed actions.");
        return state;
    }

    private static JsonObject LoadRequest(string isolate)
    {
        var load = PluginIsolates.LoadRequest(isolate, Interpreter.Value);
        load["source"] = Bootstrap.Value;
        return load;
    }

    private static async Task SendLoad(HostPort port, string isolate, Func<JsonObject, Task<JsonObject>> send, bool runVm)
    {
        var started = LabTrace.Begin();
        if (!runVm || !port.SupportsCodeModeBundleCache)
        {
            var request = LoadRequest(isolate);
            LabTrace.Record("core.load_prepare", started);
            await send(request);
            return;
        }

        var (bundle, fingerprint) = FixedBundle.Value;
        JsonObject Request(bool full)
        {
            var request = new JsonObject { ["action"] = "load", ["isolate"] = isolate, [CodeModeBundle.Key] = fingerprint };
            if (full) bundle.Write(request);
            return request;
        }

        var compact = port.CodeModeBundleCached;
        var load = Request(!compact);
        LabTrace.Record("core.load_prepare", started);
        LabTrace.Record(compact ? "core.bundle_load_reference" : "core.bundle_load_full", LabTrace.Begin());
        var reply = await send(load);
        if (compact && reply.GetBoolean("bundle_missing"))
        {
            // A cache miss has not admitted the load or created a Context.
            // Retry only the trusted loading step with its full fixed payload.
            LabTrace.Record("core.bundle_load_miss", LabTrace.Begin());
            reply = await send(Request(full: true));
        }
        if (!reply.GetBoolean("bundle_cached"))
            throw new InvalidOperationException("The host did not acknowledge the Code Mode bundle.");
        port.MarkCodeModeBundleCached();
    }

    internal static async Task<JsonNode?> Run(HostPort port, string code, JsonObject skills,
        Func<string, string, JsonObject, bool, CancellationToken, Task<JsonNode?>> invoke, CancellationToken ct, AgentSkill.Turn? active = null, MemoryDb? database = null,
        Action? onFailure = null, HarnessExecution? execution = null,
        Func<string, CancellationToken, ValueTask<FlowSession.Binding>>? watchProjectedLibrary = null,
        RunVm? runVm = null, bool deferVmCommit = false)
    {
        var runStarted = LabTrace.Begin();
        if (string.IsNullOrWhiteSpace(code) || code.Length > 32_768)
            throw new ArgumentException("Supply a JavaScript body of up to 32,768 characters.");
        var isolate = runVm?.Isolate ?? WorkspaceIds.New();
        var run = WorkspaceIds.New();
        using var flows = new FlowSession(url => active?.ResolveFlow(url) ?? throw new UnauthorizedAccessException("Inactive flow."),
            id => active?.ResolveShellFlow(id) ?? throw new UnauthorizedAccessException("Inactive flow."),
            url => active?.ResolveLibraryFlow(url) ?? throw new UnauthorizedAccessException("Inactive flow."),
            id => active?.ResolveSubagentFlow(id) ?? throw new UnauthorizedAccessException("Inactive flow."),
            resolveLifecycle: id => active?.ResolveLifecycleFlow(id) ?? throw new UnauthorizedAccessException("Inactive flow."),
            resolveProjectedLibrary: watchProjectedLibrary is null ? null : WatchLibrary);
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var token = lifetime.Token;
        await using var actionStreams = new ActionStreams(token);
        execution ??= (HarnessExecution.Current ?? HarnessExecution.Host()).CreateChild();
        using var executionScope = execution.Enter(token);
        var pending = new List<Task<JsonNode?>>();
        var guestActive = false;
        string? committedSnapshot = null;
        string? catalog = null;
        async Task<JsonObject> Send(JsonObject request)
        {
            request["isolate"] = isolate;
            request["run"] = run;
            runVm?.Address(request);
            var started = LabTrace.Begin();
            if (started != 0) request["lab_enqueued_us"] = started;
            try { return await port.CallHost("plugin_script", request, token, TimeSpan.FromSeconds(10)); }
            finally { LabTrace.Record("core." + request.GetString("action") + "_roundtrip", started); }
        }

        try
        {
            if (runVm is null) await Load();
            // Model text is data for the interpreter. Only bundled code reaches the host V8 compiler.
            var preparePayload = LabTrace.Begin();
            var payload = new JsonObject { ["skills"] = skills.DeepClone(), ["code"] = code, ["persist"] = database is not null };
            payload["flowProof"] = WorkspaceIds.New();
            payload["liveSkills"] = active is not null;
            payload["executionInfo"] = execution.Describe();
            payload["callerInfo"] = execution.Upstream!.Describe();
            var snapshotRead = LabTrace.Begin();
            var previous = database?.Get(SessionKey);
            var previousState = ReadSnapshot(previous);
            if (previousState is not null) payload["previous"] = previousState;
            LabTrace.Record("core.snapshot_read", snapshotRead);
            if (runVm is not null)
            {
                catalog = Catalog(skills, active is not null);
                var preparation = await runVm.Prepare(previous, catalog, token);
                isolate = runVm.Isolate;
                payload["runVm"] = true;
                payload["reuse"] = preparation.Reuse;
                if (preparation.PreparedRun is { } reserved)
                {
                    run = reserved;
                    payload["prepared"] = true;
                }
                if ((preparation.Reuse || preparation.PreparedRun is not null) &&
                    previousState?["bindings"] is JsonObject previousBindings)
                {
                    payload["previous"] = new JsonObject { ["bindings"] = previousBindings.DeepClone() };
                    LabTrace.Record("core.hot_payload_bindings_only", LabTrace.Begin());
                }
                if (!preparation.Reuse && preparation.PreparedRun is null)
                {
                    runVm.MarkLoading();
                    await Load();
                }
            }
            var request = new JsonObject { ["action"] = "start", ["payload"] = JsonValues.Serialize(payload) };
            LabTrace.Record("core.payload_prepare", preparePayload);
            guestActive = true;
            while (true)
            {
                var response = await Send(request);
                if (response.GetBoolean("done"))
                {
                    guestActive = false;
                    if (response["failure"] is JsonObject failure)
                    {
                        onFailure?.Invoke();
                        return failure.DeepClone();
                    }
                    if (response.GetString("error") is { Length: > 0 } error)
                        throw new ToolFailure(error, "script_error", "execution", "Correct the JavaScript or inspect the skill before trying again.");
                    string? snapshotText = null;
                    if (database is not null)
                    {
                        var snapshotWrite = LabTrace.Begin();
                        if (response["snapshot"] is not JsonObject state || state.GetString("data").Length == 0)
                            throw new InvalidDataException("Missing Code Mode snapshot.");
                        state["environmentVersion"] = EnvironmentVersion;
                        snapshotText = state.ToJsonString();
                        database.WriteInternal((SessionKey, snapshotText));
                        LabTrace.Record("core.snapshot_write", snapshotWrite);
                    }
                    // Leave room for JSON escaping and metadata around a complete 1 MiB shell result.
                    if (System.Text.Encoding.UTF8.GetByteCount(JsonValues.Serialize(response["result"])) > 8 * 1024 * 1024)
                        throw new IOException("Code Mode result exceeded 8 MiB. Return a smaller selection.");
                    var result = JsonValues.Clone(response["result"]);
                    if (response.GetBoolean("hot_eligible")) committedSnapshot = snapshotText;
                    else if (runVm is not null) LabTrace.Record("core.run_vm_guard_cold", LabTrace.Begin());
                    return result;
                }

                var calls = response.GetArray("requests");
                var reads = response.GetArray("flows");
                var drainStarted = LabTrace.Begin();
                var batch = await flows.Register(reads, token);
                for (var index = 0; index < calls.Count; index++)
                    pending.Add(Invoke(calls[index], index == calls.Count - 1));
                await flows.Drain(batch, token, pending);
                LabTrace.Record("core.actions_and_flows", drainStarted, calls.Count + reads.Count);
                if (batch.Count == 0) throw new InvalidOperationException("The script is waiting without an outstanding tool call.");
                request = new() { ["action"] = "resume", ["replies"] = batch };

                async Task<JsonNode?> Invoke(JsonNode? call, bool last)
                {
                    token.ThrowIfCancellationRequested();
                    var skill = call.GetString("skill");
                    var name = call.GetString("name");
                    var failed = false;
                    JsonNode? result;
                    try
                    {
                        if (call?["args"] is not JsonObject arguments) throw new ArgumentException("Pass tool arguments as an object.");
                        if (skill == "ActionStreams")
                        {
                            var id = arguments.GetInt32("id");
                            result = name switch
                            {
                                "close" when arguments.Count == 1 => await actionStreams.Close(id),
                                "next" when arguments.Count == 1 => await actionStreams.Next(id, null),
                                "next" when arguments.Count == 4 && arguments["input"] is JsonObject input && active is not null =>
                                    await actionStreams.Next(id, ct => active.InvokeStream(arguments.GetString("skill"), arguments.GetString("method"), input, ct)),
                                _ => throw new ArgumentException("Invalid streaming Action request.")
                            };
                            return new JsonObject { ["id"] = call.GetInt32("id"), ["failed"] = false, ["result"] = result };
                        }
                        if (skill == "Communications" && name == "subscribeFlow")
                        {
                            if (arguments.GetString("proof") != payload.GetString("flowProof") || arguments.GetString("mode") is not ("state" or "shared"))
                                throw new UnauthorizedAccessException("Expected a Flow from this execution.");
                            var source = FlowSession.Source.Read(arguments["source"]);
                            var binding = source.Type switch
                            {
                                "shellJob" => active?.ResolveShellFlow(source.Value),
                                "library" => await WatchLibrary(source.Value, token),
                                "subagentRun" => active?.ResolveSubagentFlow(source.Value),
                                "roomLifecycle" => active?.ResolveLifecycleFlow(source.Value),
                                _ => active?.ResolveFlow(source.Value)
                            };
                            var origin = binding?.Durable ??
                                throw new UnauthorizedAccessException("This Flow cannot be restored in another execution.");
                            using var flow = new FlowArgument.Binding(origin, arguments.GetString("mode"));
                            result = await invoke(skill, name, new() { ["flow"] = flow.Handle }, last, token);
                            return new JsonObject { ["id"] = call.GetInt32("id"), ["failed"] = false, ["result"] = result };
                        }
                        result = skill == "Skills" && active is not null ? name switch
                        {
                            "list" => active.ListSkills(arguments.GetBoolean("active")),
                            "inspect" => active.InspectSkill(SkillUrl.ReadTarget(arguments["url"])),
                            _ => throw new ArgumentException("Unknown Skill query.")
                        } : await invoke(skill, name, arguments, last, token);
                    }
                    catch (Exception error) when (error is not OperationCanceledException)
                    {
                        failed = true;
                        result = error is CallFailure rejected ? rejected.Detail : ToolDiagnostics.FromException(name, skill, error);
                    }
                    return new JsonObject { ["id"] = call.GetInt32("id"), ["failed"] = failed, ["result"] = result };
                }
            }
        }
        finally
        {
            if (guestActive)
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
            var retained = false;
            try
            {
                if (pending.Count != 0)
                {
                    await lifetime.CancelAsync();
                    try { await Task.WhenAll(pending); }
                    catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
                }
                if (runVm is not null && committedSnapshot is not null && !ct.IsCancellationRequested)
                {
                    // The guest and host stream tables must be idle before
                    // transferring ownership of the reusable state.
                    await actionStreams.DisposeAsync();
                    flows.Dispose();
                    runVm.StageCommit(run, committedSnapshot, catalog!);
                    if (!deferVmCommit) await runVm.CommitStaged();
                    retained = true;
                }
            }
            finally
            {
                if (runVm is not null && !retained) await runVm.Reset();
                LabTrace.Record("core.run", runStarted);
            }
        }

        async Task Load()
        {
            await SendLoad(port, isolate, Send, runVm is not null);
        }

        async ValueTask<FlowSession.Binding> WatchLibrary(string url, CancellationToken cancellation)
        {
            active?.RequireClientMember(AgentLibrary.Name, "watch");
            try
            {
                return active?.ResolveLibraryFlow(url) ?? throw new UnauthorizedAccessException("Inactive flow.");
            }
            catch (Exception error) when (watchProjectedLibrary is not null &&
                error is UnauthorizedAccessException or InvalidOperationException)
            {
                return await watchProjectedLibrary(url, cancellation);
            }
        }
    }
}
