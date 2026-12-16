using System.Text.Json.Nodes;

namespace MiniRP.Core;

internal static class CodeMode
{
    internal const string Skill = "codemode";
    internal const string Name = "exec";
    internal const string Reset = "reset";
    // Bump only when saved guest bindings cannot safely use the current host.
    private const int EnvironmentVersion = 1;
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
        JsonValues.Serialize(JsonValue.Create(PluginRuntime.Resource("MiniRP.Binary.js") + "\n" + PluginRuntime.Resource("MiniRP.Patch.js") + "\n" +
            PluginRuntime.Resource("MiniRP.SkillClient.js"))) + ";\n" +
        "const __minirpLibrarySource = " + JsonValues.Serialize(JsonValue.Create(PluginRuntime.Resource("MiniRP.Library.js"))) + ";\n" +
        // Only generator-validated identifiers become source. A plugin name, URL or
        // localized string can never add a property to this trusted namespace.
        PluginRuntime.Resource("MiniRP.CodeModeBootstrap.js").Replace("/* native skill bindings */",
            string.Join("\n", NativeSkillDirectory.Entries
                .Select(entry => $"get {entry.Id}() {{ return __clients.{entry.Id}; }},")), StringComparison.Ordinal));
    private const string Guidance = "Run JavaScript or erasable TypeScript in PsychoScript. Use top-level await. Only return sends a value back. console.log gives no result.";
    internal const string PromptMarker = "Code Mode is active by default. Skill API references are in documentation Libraries.";
    internal const string Description = """
        Run JavaScript or erasable TypeScript in PsychoScript.
        - Use the session memory Library proactively. When earlier work matters, get its AssetURL with api.Storage.getLibrary("memory") and search the notes store with api.Ripgrep.search({asset,stores:["notes"],pattern,limit:5}). When writable, use api.Library.openDB to save concise notes on durable preferences, decisions, corrections, and unfinished work before replying. Update existing notes when facts change.
        - Search first with api.Ripgrep.search({asset,pattern,limit:5}). Choose exactly one source key: string, blob, asset or path. Return only relevant matches.
        - Edit locally with api.Ripgrep.replace({asset,edits:[{find,replace}]}). A literal must match once unless all:true. For .library reuse the match store, key, pointer and version. Never edit SQLite bytes.
        - Plugin SDK examples can use Text.read and Assets.read. In exec use Ripgrep for text or api.Assets.open(url) for a byte stream. Close it in finally.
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
        return new()
        {
            ["name"] = function.GetString("name"),
            ["description"] = function.GetString("description"),
            ["usage"] = function["usage"]?.DeepClone(),
            ["signature"] = function.GetString("signature", $"(args: {TypeOf(schema)}) => Promise<{TypeOf(function["returns"])}>"),
            ["parameters"] = schema.DeepClone(), ["returns"] = function["returns"]?.DeepClone()
        };
    }

    private static string TypeOf(JsonNode? schema, int depth = 0)
    {
        if (depth > 12) return "unknown";
        if (schema?["const"] is { } literal) return JsonValues.Serialize(literal);
        if (schema?["oneOf"] is JsonArray variants)
            return string.Join(" | ", variants.Select(item => TypeOf(item, depth + 1)));
        var format = schema.GetString("format") switch
        {
            "blob" => "Blob", "bytes" => "Uint8Array", "buffer" => "ArrayBuffer",
            "asset-url" => "AssetURL", "container-url" => "ContainerURL", "path-url" => "PathURL",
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
            _ => "unknown"
        };
    }

    private static string ObjectType(JsonNode? schema, int depth)
    {
        var fields = schema.GetObject("properties");
        if (fields.Count == 0) return "Record<string, unknown>";
        var required = schema.GetArray("required").Select(value => JsonValues.GetText(value)).ToHashSet(StringComparer.Ordinal);
        return "{ " + string.Join(", ", fields.Select(pair => JsonValues.Serialize(JsonValue.Create(pair.Key)) +
            (required.Contains(pair.Key) ? "" : "?") + ": " + TypeOf(pair.Value, depth + 1))) + " }";
    }

    internal sealed class CallFailure(JsonObject detail) : Exception(detail.GetString("error"))
    {
        internal JsonObject Detail => detail;
    }

    internal static async Task<JsonNode?> Run(HostPort port, string code, JsonObject skills,
        Func<string, string, JsonObject, bool, CancellationToken, Task<JsonNode?>> invoke, CancellationToken ct, AgentSkill.Turn? active = null, MemoryDb? database = null,
        Func<CancellationToken, Task>? settleLibraries = null, Action? onFailure = null)
    {
        if (string.IsNullOrWhiteSpace(code) || code.Length > 32_768)
            throw new ArgumentException("Supply a JavaScript body of up to 32,768 characters.");
        var isolate = WorkspaceIds.New();
        var run = WorkspaceIds.New();
        using var flows = new FlowSession(url => active?.ResolveFlow(url) ?? throw new UnauthorizedAccessException("Inactive flow."));
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var token = lifetime.Token;
        var pending = new List<Task<JsonNode?>>();
        Task<JsonObject> Send(JsonObject request)
        {
            request["isolate"] = isolate;
            request["run"] = run;
            return port.CallHost("plugin_script", request, token, TimeSpan.FromSeconds(10));
        }

        try
        {
            var load = PluginIsolates.LoadRequest(isolate, Interpreter.Value);
            load["source"] = Bootstrap.Value;
            await Send(load);
            // Model text is data for the interpreter. Only bundled code reaches the host V8 compiler.
            var payload = new JsonObject { ["skills"] = skills.DeepClone(), ["code"] = code, ["persist"] = database is not null };
            var execution = HarnessExecution.Current ?? HarnessExecution.Host();
            payload["liveSkills"] = active is not null;
            payload["executionInfo"] = execution.Describe();
            payload["callerInfo"] = (execution.Upstream ?? HarnessExecution.Host()).Describe();
            if (database?.Get(SessionKey) is { } previous)
            {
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
                payload["previous"] = state;
            }
            var request = new JsonObject { ["action"] = "start", ["payload"] = JsonValues.Serialize(payload) };
            while (true)
            {
                var response = await Send(request);
                if (response.GetBoolean("done"))
                {
                    // A completed guest task reaches the IDB idle boundary, even if it threw.
                    // Cancellation, a lost isolate or a transport failure must instead let
                    // connection disposal abort unfinished transactions.
                    if (settleLibraries is not null) await settleLibraries(token);
                    if (response["failure"] is JsonObject failure)
                    {
                        onFailure?.Invoke();
                        return failure.DeepClone();
                    }
                    if (response.GetString("error") is { Length: > 0 } error)
                        throw new ToolFailure(error, "script_error", "execution", "Correct the JavaScript or inspect the skill before trying again.");
                    if (database is not null)
                    {
                        if (response["snapshot"] is not JsonObject state || state.GetString("data").Length == 0)
                            throw new InvalidDataException("Missing Code Mode snapshot.");
                        state["environmentVersion"] = EnvironmentVersion;
                        database.WriteInternal((SessionKey, state.ToJsonString()));
                    }
                    // Leave room for JSON escaping and metadata around a complete 1 MiB shell result.
                    if (System.Text.Encoding.UTF8.GetByteCount(JsonValues.Serialize(response["result"])) > 8 * 1024 * 1024)
                        throw new IOException("Code Mode result exceeded 8 MiB. Return a smaller selection.");
                    return JsonValues.Clone(response["result"]);
                }

                var calls = response.GetArray("requests");
                var reads = response.GetArray("flows");
                var batch = flows.Register(reads);
                for (var index = 0; index < calls.Count; index++)
                    pending.Add(Invoke(calls[index], index == calls.Count - 1));
                await flows.Drain(batch, token, pending);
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
                        result = skill == "Skills" && active is not null ? name switch
                        {
                            "list" => active.ListSkills(arguments.GetBoolean("active")),
                            "inspect" => active.InspectSkill(arguments.GetString("url")),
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
            port.CloseScriptIsolate(isolate);
            if (pending.Count != 0)
            {
                await lifetime.CancelAsync();
                try { await Task.WhenAll(pending); }
                catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
            }
        }
    }
}
