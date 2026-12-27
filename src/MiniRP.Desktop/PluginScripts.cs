using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.ClearScript;
using Microsoft.ClearScript.JavaScript;
using Microsoft.ClearScript.V8;
using MiniRP.Protocol;

namespace MiniRP.Desktop;

internal sealed class PluginScripts : IDisposable
{
    private readonly ConcurrentDictionary<string, Runner> isolates = new();
    private readonly CodeModeCompilationCache codeModeCache = new();
    private readonly Action<JsonObject>? output;
    private sealed record BundleEntry(string Fingerprint, CodeModeBundle Payload);
    private BundleEntry? codeModeBundle;

    internal PluginScripts(Action<JsonObject>? output = null) => this.output = output;

    public Func<CancellationToken, Task<JsonObject>> Prepare(JsonObject request, Func<string, byte[]?>? read = null,
        Action<string, byte[]>? write = null)
    {
        var id = request.GetString("isolate");
        var action = request.GetString("action");
        var runVm = request.GetBoolean("run_vm");
        var fixedLoad = request.ContainsKey(CodeModeBundle.Key);
        if (fixedLoad)
        {
            try
            {
                if (!runVm || action != "load" || request["modules"] is not null)
                    throw new InvalidOperationException("Unexpected Code Mode bundle reference.");
                var fingerprint = request.GetString(CodeModeBundle.Key);
                if (fingerprint.Length != 64 || fingerprint.Any(character =>
                    character is not (>= '0' and <= '9' or >= 'a' and <= 'f')))
                    throw new InvalidOperationException("Invalid Code Mode bundle fingerprint.");
                var entry = Volatile.Read(ref codeModeBundle);
                if (CodeModeBundle.HasPayload(request))
                {
                    var payload = CodeModeBundle.Read(request);
                    var actual = Convert.ToHexStringLower(SHA256.HashData(payload.FingerprintInput()));
                    if (fingerprint != actual || !payload.Source.StartsWith("const __minirpPatchSource = ", StringComparison.Ordinal))
                        throw new InvalidOperationException("Invalid Code Mode bundle.");
                    var candidate = new BundleEntry(fingerprint, payload);
                    entry = Interlocked.CompareExchange(ref codeModeBundle, candidate, null) ?? candidate;
                    if (entry.Fingerprint != fingerprint || entry.Payload != payload)
                        throw new InvalidOperationException("The Code Mode bundle has changed.");
                }
                else if (entry is null || entry.Fingerprint != fingerprint)
                {
                    // No isolate/epoch was admitted. The core can retry only this
                    // trusted load, using the complete bundle at the same address.
                    return _ => Task.FromResult(new JsonObject { ["bundle_missing"] = true });
                }
                entry.Payload.Write(request);
            }
            catch (InvalidOperationException error)
            {
                return _ => Task.FromException<JsonObject>(error);
            }
        }
        var isolate = action == "load"
            ? isolates.GetOrAdd(id, _ => new Runner(codeModeCache, runVm, output))
            : isolates.GetValueOrDefault(id);
        return async token =>
        {
            if (isolate is null)
            {
                if (runVm && action == "reset_context") return new();
                throw new InvalidOperationException("Plugin isolate is closed.");
            }
            if (isolate.RunVm != runVm) throw new InvalidOperationException("Mismatched script isolate lifetime.");
            try
            {
                var result = await isolate.Step(request, token, read, write);
                if (fixedLoad) result["bundle_cached"] = true;
                return result;
            }
            catch
            {
                if (isolate.IsClosed && isolates.TryRemove(new KeyValuePair<string, Runner>(id, isolate))) isolate.Dispose();
                throw;
            }
        };
    }

    public JsonObject Step(JsonObject request, CancellationToken token, Func<string, byte[]?>? read = null,
        Action<string, byte[]>? write = null) => Prepare(request, read, write)(token).GetAwaiter().GetResult();

    public IDisposable? Detach(string id)
    {
        if (!isolates.TryRemove(id, out var runner)) return null;
        runner.Retire();
        return runner;
    }

    public void Close(string id) => Detach(id)?.Dispose();

    public void Dispose()
    {
        foreach (var id in isolates.Keys) Close(id);
    }

    private sealed class Runner(CodeModeCompilationCache codeModeCache, bool runVm, Action<JsonObject>? output) : IDisposable
    {
        private static readonly TimeSpan TrustedExecutionLimit = TimeSpan.FromSeconds(15);
        private readonly SemaphoreSlim gate = new(1);
        private readonly CancellationTokenSource retiring = new();
        private readonly HashSet<string>? startedRuns = runVm ? new(StringComparer.Ordinal) : null;
        private long contextEpoch;
        private string? contextId;
        private string? loadRun;
        private string? preparedRun;
        private string? activeRun;
        private V8Runtime? runRuntime;
        private V8ScriptEngine? engine;
        private IScriptObject? codeModeBridge;
        private IScriptObject? crypto;
        private string provider = "";
        private PluginWebCryptoProcess? cryptoProcess;
        private volatile bool retired;
        private bool consoleSinkInstalled;
        private bool codeModeScript;
        private string? outputRun;
        private string? outputIsolate;
        private IOException? outputFailure;
        public bool IsClosed { get; private set; }
        public bool RunVm => runVm;

        public void Retire() => retired = true;

        public async Task<JsonObject> Step(JsonObject args, CancellationToken token, Func<string, byte[]?>? read, Action<string, byte[]>? write)
        {
            var action = args.GetString("action");
            var guestOutput = action is "start" or "resume";
            var trace = args.ContainsKey("lab_enqueued_us") && action is ("load" or "prepare" or "start" or "resume");
            var gateStarted = trace ? LabTrace.Begin() : 0;
            await gate.WaitAsync(token);
            if (gateStarted != 0) LabTrace.Record("desktop." + action + "_isolate_gate", gateStarted);
            if (guestOutput && output is not null)
            {
                outputRun = args.GetString("run");
                outputIsolate = args.GetString("isolate");
                outputFailure = null;
            }
            try
            {
                if (IsClosed || retired) throw new InvalidOperationException("Plugin isolate is closed.");
                token.ThrowIfCancellationRequested();
                // Reject obsolete requests before the error handler that retires a Context.
                if (runVm && !AdmitRunRequest(args, action)) return new();
                if (action == "load") codeModeScript = IsCodeModeLoad(args);
                try
                {
                    if (runVm && action == "reset_context")
                    {
                        DiscardContext();
                        return new();
                    }
                    if (runVm && action == "load" && engine is not null) DiscardContext();
                    var loaded = engine is not null;
                    var flags = V8ScriptEngineFlags.DisableGlobalMembers;
                    if (args["modules"] is JsonObject)
                        flags |= V8ScriptEngineFlags.EnableTaskPromiseConversion;
                    var runtimeStarted = trace && !loaded ? LabTrace.Begin() : 0;
                    var runtime = engine ??= CreateEngine(flags, trace);
                    if (runtimeStarted != 0) LabTrace.Record("desktop.isolate_create", runtimeStarted);
                    using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(token, retiring.Token);
                    var active = cancellation.Token;
                    T WithRuntime<T>(Func<T> work)
                    {
                        // Ordinary plugin isolates keep the short 2 second guard.
                        // Trusted Code Mode Run contexts use a separate long guard
                        // plus real cancellation/memory protection, so a finite
                        // synchronous script can outlive the 10 second soft wait.
                        var limit = runVm ? TrustedExecutionLimit : TimeSpan.FromSeconds(2);
                        using var timeout = new CancellationTokenSource(limit);
                        using var interrupt = active.Register(runtime.Interrupt);
                        using var watchdog = timeout.Token.Register(runtime.Interrupt);
                        active.ThrowIfCancellationRequested();
                        T result;
                        try { result = work(); }
                        catch (Exception error) when (timeout.IsCancellationRequested && !active.IsCancellationRequested)
                        {
                            throw new TimeoutException(runVm
                                ? "The Code Mode execution exceeded the trusted execution time limit."
                                : "The plugin script exceeded its execution time limit.", error);
                        }
                        active.ThrowIfCancellationRequested();
                        if (timeout.IsCancellationRequested)
                            throw new TimeoutException(runVm
                                ? "The Code Mode execution exceeded the trusted execution time limit."
                                : "The plugin script exceeded its execution time limit.");
                        return result;
                    }
                    var executeStarted = trace ? LabTrace.Begin() : 0;
                    JsonObject? direct = null;
                    try
                    {
                        WithRuntime(() =>
                        {
                            if (!consoleSinkInstalled && codeModeScript && output is not null)
                            {
                                InstallConsoleSink(runtime);
                                consoleSinkInstalled = true;
                            }
                            if (!loaded && args.GetString("web_crypto") is { Length: > 0 } bootstrap)
                            {
                                using var install = (IScriptObject)runtime.Evaluate(bootstrap);
                                crypto = (IScriptObject)install.InvokeAsFunction(new Func<int, string>(Entropy));
                                provider = args.GetString("web_crypto_provider");
                            }
                            return direct = Execute(runtime, loaded, args, read, write, active);
                        });
                    }
                    finally
                    {
                        if (executeStarted != 0) LabTrace.Record("desktop." + action + "_execute", executeStarted);
                    }
                    ThrowIfOutputFailed();
                    if (direct is not null) return direct;
                    if (runVm && action == "prepare")
                    {
                        // Speculative restoration must not dispatch any host operations.
                        if (crypto is { } preparationBridge &&
                            WithRuntime(() => (string)preparationBridge.InvokeMethod("take")).Length != 0)
                            throw new InvalidOperationException("Code Mode preparation requested a host operation.");
                        return new() { ["prepared"] = true };
                    }
                    if (crypto is { } bridge)
                    {
                        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(active);
                        deadline.CancelAfter(TimeSpan.FromSeconds(60));
                        while (WithRuntime(() => (string)bridge.InvokeMethod("take")) is { Length: > 0 } request)
                        {
                            cryptoProcess ??= new(provider);
                            var reply = await cryptoProcess.Run(request, deadline.Token);
                            WithRuntime(() => bridge.InvokeMethod("reply", reply));
                        }
                    }
                    if (runVm && action is ("commit" or "finish")) activeRun = null;
                    if (action is "load" or "finish" || runVm && action == "commit") return new();
                    var pollStarted = trace ? LabTrace.Begin() : 0;
                    JsonObject result;
                    try { result = WithRuntime(() => Poll(runtime, args, write)); }
                    finally
                    {
                        if (pollStarted != 0) LabTrace.Record("desktop." + action + "_guest_poll", pollStarted);
                    }
                    ThrowIfOutputFailed();
                    return result;
                }
                catch
                {
                    if (runVm)
                    {
                        try { DiscardContext(); }
                        catch { IsClosed = true; throw; }
                    }
                    else IsClosed = true;
                    throw;
                }
            }
            finally
            {
                if (guestOutput && output is not null)
                {
                    outputRun = null;
                    outputIsolate = null;
                    outputFailure = null;
                }
                gate.Release();
            }
        }

        private void InstallConsoleSink(V8ScriptEngine runtime)
        {
            using var install = (IScriptObject)runtime.Evaluate(
                "(sink) => { globalThis.__minirpConsoleSink = (stderr, text) => { sink(stderr, text); }; return true; }");
            install.InvokeAsFunction(new Action<bool, string>(RecordConsole));
        }

        private void RecordConsole(bool stderr, string text)
        {
            var run = outputRun;
            var isolate = outputIsolate;
            if (output is null || run is null || isolate is null) return;
            try
            {
                output(new JsonObject
                {
                    ["op"] = "plugin_script_output",
                    ["isolate"] = isolate,
                    ["run"] = run,
                    ["stderr"] = stderr,
                    ["text"] = text
                });
            }
            catch (Exception error)
            {
                outputFailure ??= new IOException("Code Mode console output failed: " + error.Message, error);
            }
        }

        private void ThrowIfOutputFailed()
        {
            if (outputFailure is not { } failure) return;
            outputFailure = null;
            throw failure;
        }

        private bool AdmitRunRequest(JsonObject args, string action)
        {
            var context = args.GetString("run_vm_context");
            var run = args.GetString("run");
            if (!Guid.TryParseExact(context, "D", out var contextGuid) || context != contextGuid.ToString("D") ||
                !Guid.TryParseExact(run, "D", out var runGuid) || run != runGuid.ToString("D") ||
                args["run_vm_epoch"] is not JsonValue epochValue || !epochValue.TryGetValue<long>(out var epoch) || epoch <= 0)
                throw new InvalidOperationException("Invalid Code Mode context identity.");

            if (action == "load")
            {
                if (!IsCodeModeLoad(args)) throw new InvalidOperationException("Expected a bundled Code Mode bootstrap.");
                if (epoch <= contextEpoch) throw new InvalidOperationException("Obsolete Code Mode context.");
                contextEpoch = epoch;
                contextId = context;
                loadRun = run;
                preparedRun = null;
                activeRun = null;
                startedRuns!.Clear();
                return true;
            }

            if (epoch != contextEpoch || context != contextId)
            {
                if (action == "reset_context")
                {
                    // A reset for a newer load can overtake its worker. Retire that
                    // epoch now so the delayed load cannot resurrect the Context.
                    if (epoch <= contextEpoch) return false;
                    contextEpoch = epoch;
                    contextId = context;
                    return true;
                }
                throw new InvalidOperationException("Obsolete Code Mode context.");
            }
            if (action == "reset_context") return true;
            if (engine is null) throw new InvalidOperationException("Code Mode context has not loaded.");
            if (action == "prepare")
            {
                if (run != loadRun || preparedRun is not null || startedRuns!.Count != 0)
                    throw new InvalidOperationException("Obsolete Code Mode preparation.");
                preparedRun = run;
                return true;
            }
            if (action == "start")
            {
                if (activeRun is not null || preparedRun is not null && preparedRun != run || !startedRuns!.Add(run))
                    throw new InvalidOperationException("Code Mode execution is already started or retired.");
                preparedRun = null;
                activeRun = run;
                return true;
            }
            if (action is not ("resume" or "finish" or "commit" or "chunk") || activeRun != run)
                throw new InvalidOperationException("Obsolete Code Mode execution.");
            return true;
        }

        private V8ScriptEngine CreateEngine(V8ScriptEngineFlags flags, bool trace)
        {
            if (!runVm)
                return new(flags)
                {
                    MaxRuntimeHeapSize = new UIntPtr(48 * 1024 * 1024),
                    RuntimeHeapSizeSampleInterval = TimeSpan.FromMilliseconds(50),
                    MaxRuntimeStackUsage = new UIntPtr(512 * 1024),
                };

            if (runRuntime is null)
            {
                var started = trace ? LabTrace.Begin() : 0;
                runRuntime = new()
                {
                    MaxHeapSize = new UIntPtr(48 * 1024 * 1024),
                    HeapSizeSampleInterval = TimeSpan.FromMilliseconds(50),
                    MaxStackUsage = new UIntPtr(512 * 1024),
                };
                if (started != 0) LabTrace.Record("desktop.run_runtime_create", started);
            }
            var contextStarted = trace ? LabTrace.Begin() : 0;
            var context = runRuntime.CreateScriptEngine(flags);
            if (contextStarted != 0) LabTrace.Record("desktop.run_context_create", contextStarted);
            return context;
        }

        private static bool IsCodeModeLoad(JsonObject args) =>
            args.GetString("run").Length > 0 && args["modules"] is null &&
            args.GetString("source").StartsWith("const __minirpPatchSource = ", StringComparison.Ordinal);

        private static string Entropy(int length) => length is >= 0 and <= 65536
            ? Convert.ToHexString(RandomNumberGenerator.GetBytes(length)) : throw new ArgumentOutOfRangeException(nameof(length));

        private JsonObject? Execute(V8ScriptEngine engine, bool loaded, JsonObject args, Func<string, byte[]?>? read,
            Action<string, byte[]>? write, CancellationToken token)
        {
            var action = args.GetString("action");
            if (action == "load")
            {
                if (!loaded)
                {
                    var bootstrap = args.GetString("bootstrap");
                    var source = args.GetString("source");
                    // Only the core CodeMode.Run load carries both its run ID and
                    // this bundled bootstrap. Plugin sources always use their normal loader.
                    if (IsCodeModeLoad(args))
                    {
                        var trace = args.ContainsKey("lab_enqueued_us");
                        codeModeCache.ExecuteRuntime(engine, bootstrap, trace);
                        codeModeCache.ExecuteBootstrap(engine, source, trace);
                        codeModeBridge = (IScriptObject)engine.Evaluate("__minirp");
                    }
                    else
                    {
                        engine.Execute(bootstrap);
                        if (args["modules"] is JsonObject modules) PluginModules.Load(engine, args.GetString("entry"), modules);
                        else engine.Execute("plugin.js", source);
                    }
                }
                return null;
            }
            if (!loaded) throw new InvalidOperationException("Plugin isolate has not loaded.");
            var rawRun = args.GetString("run");
            var run = codeModeBridge is null ? Quoted(rawRun) : "";
            if (runVm && action == "prepare")
            {
                if (args.ContainsKey("payloadTransfer"))
                {
                    if (codeModeBridge is not { } bridge) throw new InvalidOperationException("Code Mode context has not loaded.");
                    FeedCodeModeTransfer(bridge, rawRun, "prepare", args.GetString("payloadTransfer"),
                        GetLength(args, "payloadBytes"), null, read, token);
                }
                else if (codeModeBridge!.InvokeMethod("prepare", rawRun, args.GetString("payload")) is not true)
                    throw new InvalidOperationException("Code Mode preparation failed.");
                return null;
            }
            if (action == "finish")
            {
                if (codeModeBridge is { } bridge) bridge.InvokeMethod("finish", rawRun, args.GetBoolean("abort"));
                else engine.Execute("__minirp.finish(" + run + "," + (args.GetBoolean("abort") ? "true" : "false") + ")");
                return null;
            }
            if (runVm && action == "commit")
            {
                codeModeBridge!.InvokeMethod("commit", rawRun);
                return null;
            }
            if (action == "chunk")
            {
                var bridge = codeModeBridge ?? (IScriptObject)engine.Evaluate("__minirp");
                try
                {
                    token.ThrowIfCancellationRequested();
                    var packed = (string?)bridge.InvokeMethod("takeOutputChunk", rawRun, 16384) ?? throw new IOException("Missing plugin output chunk.");
                    if (packed.Length == 0 || packed[0] is not ('0' or '1')) throw new IOException("Invalid plugin output chunk.");
                    var bytes = Encoding.UTF8.GetBytes(packed, 1, packed.Length - 1);
                    if (bytes.Length is 0 or > 65536) throw new IOException("Invalid plugin output chunk.");
                    if (write is null) throw new IOException("Missing plugin output channel.");
                    token.ThrowIfCancellationRequested();
                    write(args.GetString("upload"), bytes);
                    return new JsonObject { ["chunk"] = true, ["chunkDone"] = packed[0] == '1' };
                }
                finally
                {
                    if (codeModeBridge is null) bridge.Dispose();
                }
            }
            if (action == "start")
            {
                if (args.ContainsKey("payloadTransfer"))
                {
                    var transfer = args.GetString("payloadTransfer");
                    var expected = GetLength(args, "payloadBytes");
                    if (codeModeBridge is { } bridge)
                        FeedCodeModeTransfer(bridge, rawRun, "start", transfer, expected, null, read, token);
                    else
                        FeedTransfer(engine, rawRun, "start", transfer, expected, null, read, token);
                }
                else if (codeModeBridge is { } bridge) bridge.InvokeMethod("start", rawRun, args.GetString("payload"));
                else engine.Execute("__minirp.start(" + run + "," + Quoted(args.GetString("payload")) + ")");
            }
            else if (action == "pull")
            {
                if (codeModeBridge is { } bridge) bridge.InvokeMethod("pull", rawRun);
                else engine.Execute("__minirp.pull(" + run + ")");
            }
            else
            {
                foreach (var reply in args.GetArray("replies"))
                {
                    token.ThrowIfCancellationRequested();
                    if (reply is not JsonObject item) throw new InvalidDataException("Invalid plugin reply.");
                    if (item.ContainsKey("__minirpReplyTransfer"))
                    {
                        var binaryId = item.GetString("transfer");
                        byte[]? bytes = null;
                        if (binaryId.Length != 0)
                        {
                            if (codeModeBridge is not null) throw new InvalidOperationException("Code Mode replies cannot carry binary frames.");
                            bytes = read?.Invoke(binaryId) ?? throw new IOException("Missing incoming binary chunk.");
                            if (bytes.Length is 0 or > 65536) throw new IOException("Invalid incoming binary chunk.");
                        }
                        var bytesTransfer = item.GetString("__minirpReplyTransfer");
                        var expected = GetLength(item, "__minirpReplyBytes");
                        if (codeModeBridge is { } modeBridge)
                            FeedCodeModeTransfer(modeBridge, rawRun, "reply", bytesTransfer, expected, bytes, read, token);
                        else
                            FeedTransfer(engine, rawRun, "reply", bytesTransfer, expected, bytes, read, token);
                        continue;
                    }
                    var json = JsonValues.Serialize(item);
                    var binary = item.GetString("transfer");
                    if (binary.Length == 0)
                    {
                        if (codeModeBridge is { } codeMode) codeMode.InvokeMethod("reply", rawRun, json);
                        else engine.Execute("__minirp.reply(" + run + "," + Quoted(json) + ")");
                    }
                    else
                    {
                        var bytes = read?.Invoke(binary) ?? throw new IOException("Missing incoming binary chunk.");
                        token.ThrowIfCancellationRequested();
                        using var array = (ITypedArray<byte>)engine.Evaluate($"new Uint8Array({bytes.Length})");
                        array.WriteBytes(bytes, 0, (ulong)bytes.Length, 0);
                        if (codeModeBridge is { } codeMode) codeMode.InvokeMethod("reply", rawRun, json, array);
                        else
                        {
                            using var bridge = (IScriptObject)engine.Evaluate("__minirp");
                            bridge.InvokeMethod("reply", rawRun, json, array);
                        }
                    }
                }
            }
            return null;
        }

        private static long GetLength(JsonObject value, string key) =>
            value[key] is JsonValue scalar && scalar.TryGetValue<long>(out var length) ? length : 0;

        private static void FeedTransfer(V8ScriptEngine engine, string rawRun, string kind, string transferId, long expected,
            byte[]? bytes, Func<string, byte[]?>? read, CancellationToken token)
        {
            using var bridge = (IScriptObject)engine.Evaluate("__minirp");
            FeedBridgeChunks(bridge, rawRun, kind, transferId, expected, read, token);
            if (bytes is null)
            {
                bridge.InvokeMethod("endInput", rawRun, kind);
                return;
            }
            if (bytes.Length is 0 or > 65536) throw new IOException("Invalid incoming binary chunk.");
            using var array = (ITypedArray<byte>)engine.Evaluate($"new Uint8Array({bytes.Length})");
            array.WriteBytes(bytes, 0, (ulong)bytes.Length, 0);
            bridge.InvokeMethod("endInput", rawRun, kind, array);
        }

        private static void FeedCodeModeTransfer(IScriptObject bridge, string rawRun, string kind, string transferId,
            long expected, byte[]? bytes, Func<string, byte[]?>? read, CancellationToken token)
        {
            if (bytes is not null) throw new InvalidOperationException("Code Mode replies cannot carry binary frames.");
            FeedBridgeChunks(bridge, rawRun, kind, transferId, expected, read, token);
            bridge.InvokeMethod("endInput", rawRun, kind);
        }

        private static void FeedBridgeChunks(IScriptObject bridge, string rawRun, string kind, string transferId,
            long expected, Func<string, byte[]?>? read, CancellationToken token)
        {
            if (read is null || transferId.Length == 0 || expected <= 0)
                throw new IOException("Missing incoming plugin transfer.");
            bridge.InvokeMethod("beginInput", rawRun, kind);
            var decoder = new UTF8Encoding(false, true).GetDecoder();
            var chars = new char[Encoding.UTF8.GetMaxCharCount(65536) + 1];
            long total = 0;
            while (total < expected)
            {
                token.ThrowIfCancellationRequested();
                var chunk = read(transferId) ?? throw new IOException("Plugin transfer ended before its declared length.");
                if (chunk.Length is 0 or > 65536) throw new IOException("Invalid plugin transfer chunk.");
                total += chunk.Length;
                if (total > expected) throw new IOException("Plugin transfer exceeded its declared length.");
                var count = decoder.GetChars(chunk, 0, chunk.Length, chars, 0, flush: total == expected);
                if (count > 0) bridge.InvokeMethod("chunkInput", rawRun, new string(chars, 0, count));
            }
            token.ThrowIfCancellationRequested();
        }

        private JsonObject Poll(V8ScriptEngine engine, JsonObject args, Action<string, byte[]>? write)
        {
            var rawRun = args.GetString("run");
            var run = codeModeBridge is null ? Quoted(rawRun) : "";
            var response = codeModeBridge is { } bridge
                ? bridge.InvokeMethod("poll", rawRun)
                : engine.Evaluate("__minirp.poll(" + run + ")");
            var result = JsonValues.ParseObject((string)response);
            if (result.GetBoolean("binary"))
            {
                using var data = (ITypedArray<byte>)(codeModeBridge is { } codeMode
                    ? codeMode.InvokeMethod("takeBytes", rawRun)
                    : engine.Evaluate("__minirp.takeBytes(" + run + ")"));
                if (data.Length is 0 or > 65536 || write is null) throw new IOException("Invalid outgoing asset chunk.");
                write(args.GetString("upload"), data.GetBytes());
            }
            return result;
        }

        private static string Quoted(string text) => JsonValues.Serialize(JsonValue.Create(text)).Replace("\u2028", "\\u2028").Replace("\u2029", "\\u2029");

        private void DiscardContext()
        {
            var process = cryptoProcess;
            var context = engine;
            var bridge = crypto;
            var codeMode = codeModeBridge;
            var started = runVm && context is not null ? LabTrace.Begin() : 0;
            activeRun = null;
            preparedRun = null;
            startedRuns?.Clear();
            consoleSinkInstalled = false;
            codeModeScript = false;
            cryptoProcess = null;
            crypto = null;
            codeModeBridge = null;
            provider = "";
            engine = null;
            try { process?.Dispose(); }
            finally
            {
                try { bridge?.Dispose(); }
                finally
                {
                    try { codeMode?.Dispose(); }
                    finally
                    {
                        context?.Dispose();
                        if (started != 0) LabTrace.Record("desktop.run_context_dispose", started);
                    }
                }
            }
        }

        public void Dispose()
        {
            retiring.Cancel();
            gate.Wait();
            try
            {
                IsClosed = true;
                try { DiscardContext(); }
                finally
                {
                    try
                    {
                        var started = runRuntime is not null ? LabTrace.Begin() : 0;
                        runRuntime?.Dispose();
                        if (started != 0) LabTrace.Record("desktop.run_runtime_dispose", started);
                    }
                    finally { retiring.Dispose(); }
                }
            }
            finally { gate.Release(); }
        }
    }
}
