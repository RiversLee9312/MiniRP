using System.Text.Json.Nodes;

namespace MiniRP.Core;

internal static class CodeMode
{
    internal const string Skill = "CodeMode";
    internal const string Name = "exec";
    internal const string Reset = "reset";
    internal const string ControlMode = "control";
    internal const double DefaultTimeoutSeconds = 10;
    internal const double MinTimeoutSeconds = 0.001;
    internal const double MaxTimeoutSeconds = 4_294_967.294;
    private static readonly string TimeoutExpected =
        FormattableString.Invariant($"number from {MinTimeoutSeconds} to {MaxTimeoutSeconds}");
    // Bump only when saved guest bindings cannot safely use the current host.
    private const int EnvironmentVersion = 13;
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
    private static readonly string GuideReference = JsonValues.Serialize(AssetUrlValue.Write(GuideUrl));
    private static readonly Lazy<string> Interpreter = new(() => PluginCompiler.ReadBundle("MiniRP.PsychoScript.br"));
    private static readonly Lazy<string> Bootstrap = new(() => "const __minirpPatchSource = " +
        JsonValues.Serialize(JsonValue.Create(PluginRuntime.Resource("MiniRP.GuestStreams.js") + "\n" + PluginRuntime.Resource("MiniRP.StreamHelpers.js") + "\n" + PluginRuntime.Resource("MiniRP.Binary.js") + "\n" + PluginRuntime.Resource("MiniRP.Patch.js") + "\n" +
            PluginRuntime.Resource("MiniRP.SkillClient.js"))) + ";\n" +
        "const __minirpLibrarySource = " + JsonValues.Serialize(JsonValue.Create(PluginRuntime.Resource("MiniRP.Library.js"))) + ";\n" +
        "const __minirpTaskSource = " + JsonValues.Serialize(JsonValue.Create(PluginRuntime.Resource("MiniRP.TaskClient.js"))) + ";\n" +
        PluginRuntime.Resource("MiniRP.CodeModeBootstrap.js"));
    private static readonly Lazy<(CodeModeBundle Payload, string Fingerprint)> FixedBundle = new(() =>
    {
        var bundle = CodeModeBundle.Read(LoadRequest(""));
        return (bundle, ContentHash.Hex(bundle.FingerprintInput()));
    });
    private const string Guidance = "Run JavaScript or erasable TypeScript in PsychoScript. Use top-level await. The last expression or return supplies the result; explicit null is a value and no value emits undefined. Console calls emit ordered log blocks.";
    internal const string PromptMarker = "Code Mode is active by default. Skill API references are in documentation Libraries.";
    internal static readonly string Description = """
        Run JavaScript or erasable TypeScript in PsychoScript.
        - Use the session memory Library proactively. When earlier work matters, get its AssetURL with api.Storage.getLibrary("memory") and search the notes store with api.Ripgrep.search({asset,stores:["notes"],pattern,limit:5}). For a read-only deliverable or a request to leave records unchanged, skip memory writes and leave source records unchanged. Otherwise, when useful and authorized, save durable preferences, decisions, corrections, and unfinished work with api.Library.transform and finish(). Update existing notes when saving corrections.
        - Pass attachments and documentation as AssetURL objects ({"type":"asset","href":"minirp://assets/…"}), including when copying a reference from this prompt. For a text asset, use a relevant keyword or get its full line with api.Ripgrep.search({asset:url,regex:true,pattern:"(?:^|(?<=\\n))[^\\r\\n]*TERM[^\\r\\n]*",limit:5,before:2,after:2}). Replace TERM with an escaped search term; regex "." matches individual characters. match contains only the matched substring; before/after give neighboring lines, excluding the hit line. Choose one source (string, blob, asset or path); offset/nextOffset page through matches. Text offsets are UTF-16 code units; binary offsets are bytes.
        - Edit locally with api.Ripgrep.replace({asset,edits:[{find,replace}]}). A literal must match once unless all:true. For .library reuse the match store, key, pointer and version. Never edit SQLite bytes.
        - Read structured records with api.Library.read(url) or Ripgrep limited to stores/pointers. Flow notifications carry only locator IDs, sources and revisions or statuses; read original values from api.Storage.getLibrary("flows"). Use await using resource = await api.Assets.openRead(url) only when you need complete content, byte copying, transformation or sequential processing. Use media view methods for images, audio and video. The readable byte stream is resource.body. For byte output use await api.Assets.openWrite(url), a WritableStream, and pipeTo or its writer; close commits and abort discards.
        - Use top-level await for promises; the last expression or return supplies the result. Explicit null is a value, while no value emits undefined. Console calls emit log.verbose or log.err blocks. exec output is ordered JSONL (log.verbose, log.err, err, result); real failures emit err, while cancellation only ends the stream after committed logs. Await completion instead of polling. Reuse saved variables across exec calls and close handles within each call.
        - No globalThis, Node or DOM. reset clears the code environment, not committed edits.
        """ + "\nSee Execution environment, Find a Skill and read its API, Handle failures, and exec output rules in " + GuideReference + ".";

    private static readonly Lazy<string> Guide = new(() => PluginRuntime.Resource("MiniRP.BasePlugin.codemode.guide"));

    internal static AgentSkill CreateSkill() =>
        new(Skill, Description, new(Definition(), ResetDefinition()),
            (_, _, _) => throw new InvalidOperationException("Use the session's exec dispatcher."),
            Required: true, Instructions: Guide.Value);

    internal static JsonObject Definition(JsonObject? catalog = null, bool allowActivation = true, bool allowBackgroundExec = true) => Tools.Define(Name,
        Guidance + (allowActivation ? " Call activateSkill separately to enable more Skills." : "") +
        (allowBackgroundExec
            ? " Optional timeoutSeconds accepts 0.001 to 4294967.294 seconds (defaults to 10), includes queue time and tool I/O, and controls only a soft wait: on expiry the committed exec output prefix and exec ID return while the accepted task continues in the background. It is not a hard runtime limit." +
              " Use mode:\"control\" in an independent temporary isolate exposing only Outbox listTasks/getTask and standard observation/cancel transport for Outbox work. Flow subscriptions are Inbox notifications, not parallel task tracking."
            : " Checkpoint execution waits for the result before continuing.") +
        " See " + GuideReference + " for exec output blocks, continuation, recovery and retry rules." +
        (catalog is null ? "" : CatalogLabel + JsonValues.Serialize(catalog)),
        allowBackgroundExec ? new()
        {
            ["code"] = Tools.String(),
            ["timeoutSeconds"] = new JsonObject
            {
                ["type"] = "number", ["minimum"] = MinTimeoutSeconds, ["maximum"] = MaxTimeoutSeconds,
                ["description"] = "Soft wall-clock wait after accepting this call, including queue time and tool I/O. Positive seconds from 0.001 to 4294967.294; defaults to 10. Out-of-range values are rejected. Only this wait is bounded; the accepted task continues in the background after expiry."
            },
            ["mode"] = new JsonObject
            {
                ["type"] = "string", ["enum"] = new JsonArray(ControlMode),
                ["description"] = "Set control to inspect, observe or cancel Outbox work with Outbox listTasks/getTask and standard task transport only, in an independent temporary isolate."
            }
        } : new() { ["code"] = Tools.String() }, "code");

    internal static TimeSpan ReadTimeout(JsonObject args)
    {
        if (!args.ContainsKey("timeoutSeconds") || args["timeoutSeconds"] is null)
            return TimeSpan.FromSeconds(DefaultTimeoutSeconds);
        if (args["timeoutSeconds"] is not JsonValue value)
            throw ToolArguments.Invalid("timeoutSeconds", TimeoutExpected);
        string text;
        try { text = JsonValues.Serialize(value); }
        catch (ArgumentException) { throw ToolArguments.Invalid("timeoutSeconds", TimeoutExpected); }
        if (!double.TryParse(text, System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out var seconds) ||
            !double.IsFinite(seconds) || seconds < MinTimeoutSeconds || seconds > MaxTimeoutSeconds)
            throw ToolArguments.Invalid("timeoutSeconds", TimeoutExpected);
        return TimeSpan.FromSeconds(seconds);
    }

    internal static bool IsControlCall(JsonNode? call)
    {
        try
        {
            var arguments = ToolDiagnostics.ReadArguments(call.GetObject("function").GetString("arguments"));
            return arguments.GetString("mode") == ControlMode;
        }
        catch (Exception error) when (error is not OutOfMemoryException) { return false; }
    }

    /// <summary>
    /// Control mode exposes only the two public Outbox methods needed to locate
    /// tasks. Private task transport (cancel/watch/history) is injected by the
    /// host transport callback; custom taskCall members are rejected there.
    /// </summary>
    internal static JsonObject ControlSkills(JsonObject catalog)
    {
        var filtered = new JsonObject();
        if (catalog[OutboxSkill.Name] is not JsonObject outbox) return filtered;
        var copy = (JsonObject)outbox.DeepClone();
        var methods = new JsonArray();
        foreach (var method in copy.GetArray("methods"))
        {
            if (method is not JsonObject item) continue;
            if (item.GetString("name") is not (OutboxSkill.ListTasksName or OutboxSkill.GetTaskName)) continue;
            methods.AddNode(item.DeepClone());
        }
        copy["methods"] = methods;
        copy.Remove("hooks");
        copy.Remove("clientMethods");
        filtered[OutboxSkill.Name] = copy;
        return filtered;
    }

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
        foreach (var key in new[] { "kind", "source", "flow", "resultFlow" })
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
            "action-flow" => (schema.GetString("flow") == "shared" ? "SharedFlow" : "StateFlow") +
                "<" + TypeOf(schema?["item"], depth + 1) + ">",
            "action-task" => TaskType(schema is JsonObject taskSchema ? taskSchema : throw new ArgumentException("Expected a task schema."), depth + 1),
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
            "json" => "Json",
            _ => schema is JsonObject { Count: 0 } ? "Json" : "unknown"
        };
    }

    private static string TaskType(JsonObject schema, int depth)
    {
        if (!schema.ContainsKey("controller") && !schema.ContainsKey("valueTask"))
            return "Task | ValueTask";
        var controller = schema["controller"] is JsonObject members
            ? "{" + string.Join(" ", members.Select(pair =>
            {
                var descriptor = pair.Value!.AsObject();
                var parameters = descriptor.GetObject("parameters");
                var input = parameters.GetObject("properties").Count == 0 ? ""
                    : "input: " + TypeOf(parameters, depth + 1);
                return $"{pair.Key}({input}): Promise<{TypeOf(descriptor["returns"], depth + 1)}>;";
            })) + "}"
            : "TaskController";
        return schema.GetBoolean("valueTask")
            ? $"ValueTask<{controller}, {TypeOf(schema["state"], depth + 1)}>"
            : $"Task<{controller}>";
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
                try { return await port.CallHost("plugin_script", request, token, TimeSpan.FromSeconds(30)); }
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
            return port.CallHost("plugin_script", request, CancellationToken.None, TimeSpan.FromSeconds(30));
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

    internal sealed record RunOutcome(JsonNode? Value, bool Undefined, JsonObject? Failure);

    internal static async Task<JsonNode?> Run(HostPort port, string code, JsonObject skills,
        Func<string, string, JsonObject, bool, CancellationToken, Task<JsonNode?>> invoke, CancellationToken ct, AgentSkill.Turn? active = null, MemoryDb? database = null,
        Action? onFailure = null, HarnessExecution? execution = null,
        Func<string, CancellationToken, ValueTask<FlowSession.Binding>>? watchProjectedLibrary = null,
        RunVm? runVm = null, bool deferVmCommit = false, ExecOutput? output = null,
        Func<AgentSkill.Turn>? authorizeTurn = null, SkillTaskTransport? taskTransport = null,
        Func<string, CancellationToken, Task<JsonNode?>>? taskLookup = null,
        Func<string, string, Action<AgentRun.TerminalStatus>>? traceStream = null)
    {
        var runStarted = LabTrace.Begin();
        if (string.IsNullOrWhiteSpace(code) || code.Length > 32_768)
            throw new ArgumentException("Supply a JavaScript body of up to 32,768 characters.");
        var execOutput = output ?? new ExecOutput(WorkspaceIds.New());
        RunOutcome? outcome = null;
        Exception? failure = null;
        try
        {
            outcome = await RunCore(port, code, skills, invoke, ct, active, database, onFailure, execution,
                watchProjectedLibrary, runVm, deferVmCommit, execOutput, authorizeTurn, taskTransport, taskLookup, traceStream);
        }
        catch (Exception error) { failure = error; }
        if (failure is not null)
        {
            // Cancellation is an outer terminal status, not a script error block.
            if (failure is not OperationCanceledException)
            {
                var (message, errorCode) = DescribeRunFailure(failure);
                try { execOutput.AppendError(message, errorCode); }
                catch (Exception appendError) when (appendError is not OutOfMemoryException) { }
            }
            LabTrace.Record("core.run", runStarted);
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
            throw new InvalidOperationException("Unreachable.");
        }
        if (outcome!.Failure is { } failed)
        {
            var message = failed.GetString("error", JsonValues.Serialize(failed));
            try
            {
                execOutput.AppendError(message, "script_error",
                    failed["diagnostic"] is JsonNode diagnostic ? diagnostic.DeepClone() : null);
            }
            catch (Exception appendError) when (appendError is not OutOfMemoryException) { }
            LabTrace.Record("core.run", runStarted);
            return failed.DeepClone();
        }
        try
        {
            execOutput.AppendResult(outcome.Value, outcome.Undefined);
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            var message = "Code Mode output could not be serialized: " + error.Message;
            try { execOutput.AppendError(message, "serialization_error"); }
            catch (Exception appendError) when (appendError is not OutOfMemoryException) { }
            LabTrace.Record("core.run", runStarted);
            throw new ToolFailure(message, "serialization_error", "execution", "Return a smaller or simpler value.");
        }
        catch (OutOfMemoryException)
        {
            const string message = "Code Mode output exceeded available memory.";
            try { execOutput.AppendError(message, "resource_exhausted"); }
            catch (OutOfMemoryException) { }
            LabTrace.Record("core.run", runStarted);
            throw new ToolFailure(message, "resource_exhausted", "execution", "Return a smaller value or read data through Assets or Library.");
        }
        LabTrace.Record("core.run", runStarted);
        return outcome.Value;
    }

    private static (string Message, string Code) DescribeRunFailure(Exception error) => error switch
    {
        OperationCanceledException => ("Execution cancelled.", "cancelled"),
        ToolFailure failure => (failure.Message, failure.Code),
        HostPort.PlatformError { TimedOut: true } platform => (platform.Message, "timeout"),
        HostPort.PlatformError platform when IsResourceFailure(platform.Message) =>
            (platform.Message, "resource_exhausted"),
        OutOfMemoryException => ("Code Mode output exceeded available memory.", "resource_exhausted"),
        _ => (string.IsNullOrWhiteSpace(error.Message) ? error.GetType().Name : error.Message, "execution_failed"),
    };

    private static bool IsResourceFailure(string message) =>
        message.Contains("out of memory", StringComparison.OrdinalIgnoreCase) ||
        message.Contains("allocation failed", StringComparison.OrdinalIgnoreCase) ||
        message.Contains("invalid string length", StringComparison.OrdinalIgnoreCase) ||
        message.Contains("exceeded", StringComparison.OrdinalIgnoreCase) ||
        message.Contains("too large", StringComparison.OrdinalIgnoreCase);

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
        var pending = new List<Task<JsonNode?>>();
        // These are previously issued locators, not grants. Every RPC still goes
        // through the current Outbox context, including after a snapshot restore.
        var taskIds = new System.Collections.Concurrent.ConcurrentDictionary<string, byte>(StringComparer.Ordinal);
        var taskResults = new Dictionary<(string Skill, string Method), JsonObject>();
        foreach (var (skill, definition) in skills)
            foreach (var method in (definition?["methods"] as JsonArray ?? definition.GetArray("tools")).OfType<JsonObject>())
                if (method["returns"] is JsonObject returns && SkillTaskContract.HasReferences(returns))
                    taskResults.Add((skill, method.GetString("name")), returns);
        var guestActive = false;
        string? committedSnapshot = null;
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
            payload["flowProof"] = WorkspaceIds.New();
            payload["liveSkills"] = active is not null;
            payload["executionInfo"] = execution.Describe();
            payload["callerInfo"] = execution.Upstream!.Describe();
            var snapshotRead = LabTrace.Begin();
            var previous = database?.Get(SessionKey);
            var previousState = ReadSnapshot(previous);
            foreach (var locator in previousState.GetArray("taskLocators"))
                if (JsonValues.GetText(locator) is { } id && WorkspaceIds.IsValid(id))
                    taskIds.TryAdd(id, 0);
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
            using var outputRegistration = port.RegisterScriptOutput(run, isolate, execOutput!);
            var request = new JsonObject { ["action"] = "start", ["payloadValue"] = payload };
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
                        if (!taskIds.IsEmpty)
                            state["taskLocators"] = new JsonArray(taskIds.Keys.Order(StringComparer.Ordinal)
                                .Select(id => (JsonNode?)JsonValue.Create(id)).ToArray());
                        snapshotText = state.ToJsonString();
                        database.WriteInternal((SessionKey, snapshotText));
                        LabTrace.Record("core.snapshot_write", snapshotWrite);
                    }
                    var result = JsonValues.Clone(response["result"]);
                    var resultUndefined = response.GetBoolean("resultUndefined") || !response.ContainsKey("result");
                    if (response.GetBoolean("hot_eligible")) committedSnapshot = snapshotText;
                    else if (runVm is not null) LabTrace.Record("core.run_vm_guard_cold", LabTrace.Begin());
                    return new RunOutcome(result, resultUndefined, null);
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
                                "next" when arguments.Count == 4 && arguments["input"] is JsonObject input && Authority() is { } streamAuthority =>
                                     await OpenActionStream(id, streamAuthority, arguments, input),
                                _ => throw new ArgumentException("Invalid streaming Action request.")
                            };
                            return new JsonObject { ["id"] = call.GetInt32("id"), ["failed"] = false, ["result"] = result };
                        }
                        if (skill == OutboxSkill.Name && OutboxSkill.IsTransport(name))
                        {
                            if (taskTransport is null || !taskIds.ContainsKey(arguments.GetString("id")))
                                throw new UnauthorizedAccessException("This task transport is unavailable in the current execution.");
                            result = await taskTransport(name, arguments, token);
                            return new JsonObject { ["id"] = call.GetInt32("id"), ["failed"] = false, ["result"] = result };
                        }
                        if (skill == "Communications" && name == "subscribeFlow")
                        {
                            if (arguments.GetString("proof") != payload.GetString("flowProof") || arguments.GetString("mode") is not ("state" or "shared"))
                                throw new UnauthorizedAccessException("Expected a Flow from this execution.");
                            var source = FlowSession.Source.Read(arguments["source"]);
                            var current = Authority();
                            var binding = source.Type switch
                            {
                                "actionFlow" => throw new UnauthorizedAccessException("This Flow cannot be restored in another execution."),
                                "library" => await WatchLibrary(source.Value, token),
                                "subagentRun" => current?.ResolveSubagentFlow(source.Value),
                                "roomLifecycle" => current?.ResolveLifecycleFlow(source.Value),
                                _ => current?.ResolveFlow(source.Value)
                            };
                            var origin = binding?.Durable ??
                                throw new UnauthorizedAccessException("This Flow cannot be restored in another execution.");
                            using var flow = new FlowArgument.Binding(origin, arguments.GetString("mode"));
                            result = await invoke(skill, name, new() { ["flow"] = flow.Handle }, last, token);
                            return new JsonObject { ["id"] = call.GetInt32("id"), ["failed"] = false, ["result"] = result };
                        }
                        result = skill == "Skills" && Authority() is { } skillsAuthority ? name switch
                        {
                            "list" => skillsAuthority.ListSkills(arguments.GetBoolean("active")),
                            "inspect" => skillsAuthority.InspectSkill(SkillUrl.ReadTarget(arguments["url"])),
                            _ => throw new ArgumentException("Unknown Skill query.")
                        } : await invoke(skill, name, arguments, last, token);
                        if (taskResults.TryGetValue((skill, name), out var taskResult))
                        {
                            var references = SkillTaskContract.References(result, taskResult).ToArray();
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
                    }
                    catch (Exception error) when (error is not OperationCanceledException)
                    {
                        failed = true;
                        result = error is CallFailure rejected ? rejected.Detail : ToolDiagnostics.FromException(name, skill, error);
                    }
                    return new JsonObject { ["id"] = call.GetInt32("id"), ["failed"] = failed, ["result"] = result };
                }

                Task<JsonNode?> OpenActionStream(int id, AgentSkill.Turn authority, JsonObject arguments, JsonObject input)
                {
                    var skill = arguments.GetString("skill");
                    var method = arguments.GetString("method");
                    return actionStreams.Next(id, ct => authority.InvokeStream(skill, method, input, ct),
                        traceStream is null ? null : () => traceStream(skill, method));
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
