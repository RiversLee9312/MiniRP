using System.Text.Json.Nodes;

namespace MiniRP.Core;

internal static partial class CodeMode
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
    private const int EnvironmentVersion = 15;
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
    private const string Guidance = "Run JavaScript or erasable TypeScript in PsychoScript. Use top-level await. The last expression or return supplies the result; explicit null is a value and no value emits undefined. Console calls emit ordered log blocks.";
    internal const string PromptMarker = "Code Mode is active by default. Skill API references are in documentation Libraries.";
    internal static readonly string Description = """
        Run JavaScript or erasable TypeScript in PsychoScript.
        - For shared SDK types such as minirp.api.CodeMode.TypedURL, open (await api.Skills.inspect("CodeMode")).documentation with api.Library.read and look up the full Type Identifier in exportedTypes. Follow metadata/root.guide for the execution guide.
        - Use the session memory Library proactively. When earlier work matters, get its AssetURL with api.Storage.getLibraryAssetURL("memory", {}) and search the notes store with api.Ripgrep.search({asset,stores:["notes"],pattern,limit:5}). For a read-only deliverable or a request to leave records unchanged, skip memory writes and leave source records unchanged. Otherwise, when useful and authorized, save durable preferences, decisions, corrections, and unfinished work with api.Library.modify and finish(). Update existing notes when saving corrections.
        - Pass attachments and documentation as AssetURL objects ({"type":"asset","href":"minirp://assets/…"}), including when copying a reference from this prompt. For a text asset, use a relevant keyword or get its full line with api.Ripgrep.search({asset:url,regex:true,pattern:"(?:^|(?<=\\n))[^\\r\\n]*TERM[^\\r\\n]*",limit:5,before:2,after:2}). Replace TERM with an escaped search term; regex "." matches individual characters. match contains only the matched substring; before/after give neighboring lines, excluding the hit line. Choose one source (string, blob, asset or path); offset/nextOffset page through matches. Text offsets are UTF-16 code units; binary offsets are bytes.
        - Edit locally with api.Ripgrep.replace({asset,edits:[{find,replace}]}). A literal must match once unless all:true. For .library reuse the match store, key, pointer and version. Never edit SQLite bytes.
        - Read structured records with api.Library.read(url) or Ripgrep limited to stores/pointers. Flow notifications carry only locator IDs, sources and revisions or statuses; read original values from api.Storage.getLibraryAssetURL("flows", {}). Use await using resource = await api.Assets.openRead(url) only when you need complete content, byte copying, transformation or sequential processing. Use media view methods for images, audio and video. The readable byte stream is resource.body. For byte output use await api.Assets.openWrite(url), a WritableStream, and pipeTo or its writer; close commits and abort discards.
        - Use top-level await for promises. The last expression or return supplies the result. Explicit null is a value, while no value emits undefined. Console calls emit log.verbose or log.err blocks. exec output is ordered JSONL (log.verbose, log.err, err, result). The err block lists throws and rejections in diagnostic.errors, including caught errors. A caught err precedes a successful result. An uncaught error ends with err. Cancellation ends the stream after committed logs. Await completion instead of polling. Reuse saved variables across exec calls and close handles within each call.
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

    internal sealed class CallFailure(JsonObject detail) : Exception(detail.GetString("error"))
    {
        internal JsonObject Detail => detail;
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
}
