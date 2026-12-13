using System.Text.Json.Nodes;

namespace MiniRP.Core;

internal static class CodeMode
{
    internal const string Skill = "codemode";
    internal const string Name = "exec";
    internal const string CatalogLabel = "\nActive functions by skill: ";
    internal const string GuideUrl = "minirp://assets/minirp.base/codemode-guide";
    internal const string LibraryUrl = "minirp://assets/minirp.base/codemode-library";
    private static readonly Lazy<string> Interpreter = new(() => PluginCompiler.ReadBundle("MiniRP.PsychoScript.br"));
    private static readonly Lazy<string> Bootstrap = new(() => PluginRuntime.Resource("MiniRP.CodeModeBootstrap.js"));
    private const string Guidance = "Run a PsychoScript program with top-level await and return. JavaScript and erasable TypeScript are supported.";
    internal const string PromptMarker = "Code Mode is active by default. Skill API references are in documentation Libraries.";
    internal const string Instructions = PromptMarker + "\n" + """
        Call activate_skill directly with {names: ["skill-id"]} to load instructions and enable additional Skills. Pass exact IDs and batch related Skills. Their functions are available in exec on the next model request.
        Pass an async JavaScript function body as exec's code. Use await skills["skill-id"].tool_name({...}). The exec description lists the currently active Skills and function names.
        Use await inspect_skill() for active IDs. For an active Skill, const {documentation:url} = await inspect_skill("skill-id") gives its documentation Library.
        Activate library first if it is inactive. Read a method with await skills.library.transaction({url,store:"methods",operations:[{op:"get",key:"methodName"}]}). The first result contains the signature, argument schema and description. Use {op:"scan"} to browse. For a native guide get key "root" in store "documentation".
        For a service, const client = actions.stub((await inspect_skill("skill-id")).service) exposes Promise methods and read-only stream fields. await client.ready.current() peeks (undefined before first emission), await client.ready.next() waits for a new value. Iterate hooks.stateFlow(client.ready) for the latest state or hooks.sharedFlow(client.ready) for new events. Stop with break. Use hooks.watch and hooks.unwatch for cross-turn notifications.
        Tools return Promises. Use await for dependent calls and Promise.all for independent ones. Return only the results needed for your next decision.
        Handle a rejected tool with try/catch. error.toolResult contains its diagnostic when available. A pending result has a completion hook you can follow with the communications Skill.
        Each exec uses a fresh PsychoScript VM. Type annotations and interfaces are allowed. There is no ambient IO, eval, Proxy or host global object. Filter large values before returning. Oversized final results can be saved as temporary Assets.
        """ + "\nRead the complete guide at " + GuideUrl +
        " or browse the built-in Code Mode library at " + LibraryUrl + ".";

    internal static AgentSkill CreateSkill() =>
        new(Skill, "Execute JavaScript or erasable TypeScript in PsychoScript.", new(Definition()),
            (_, _, _) => throw new InvalidOperationException("Use the session's exec dispatcher."),
            Required: true, Instructions: Instructions);

    internal static JsonObject Definition(JsonObject? catalog = null, bool allowActivation = true) => Tools.Define(Name,
        Guidance + (allowActivation ? " Call activate_skill separately to enable more Skills." : "") +
        (catalog is null ? "" : CatalogLabel + JsonValues.Serialize(catalog)), new() { ["code"] = Tools.String() }, "code");

    internal static JsonObject DescribeTool(JsonNode? declaration)
    {
        var function = declaration.GetObject("function");
        var schema = function.GetObject("parameters");
        return new()
        {
            ["name"] = function.GetString("name"),
            ["description"] = function.GetString("description"),
            ["signature"] = function.GetString("signature", $"(args: {TypeOf(schema)}) => Promise<unknown>"),
            ["parameters"] = schema.DeepClone(), ["returns"] = function["returns"]?.DeepClone()
        };
    }

    private static string TypeOf(JsonNode? schema, int depth = 0)
    {
        if (depth >= 8) return "unknown";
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

    internal static async Task<JsonNode?> Run(HostPort port, string code, JsonObject skills,
        Func<string, string, JsonObject, bool, CancellationToken, Task<JsonNode?>> invoke, CancellationToken ct, AgentSkill.Turn? active = null)
    {
        if (string.IsNullOrWhiteSpace(code) || code.Length > 32_768)
            throw new ArgumentException("Supply a JavaScript body of up to 32,768 characters.");
        var isolate = WorkspaceIds.New();
        var run = WorkspaceIds.New();
        var steps = 0;
        using var flows = new FlowSession(url => active?.ResolveFlow(url) ?? throw new UnauthorizedAccessException("Inactive flow."));
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(ct);
        lifetime.CancelAfter(TimeSpan.FromMinutes(2));
        var token = lifetime.Token;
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
            var request = new JsonObject { ["action"] = "start", ["payload"] = JsonValues.Serialize(
                new JsonObject { ["skills"] = skills.DeepClone(), ["code"] = code }) };
            while (true)
            {
                var response = await Send(request);
                if (response.GetBoolean("done"))
                {
                    if (response["failure"] is JsonObject failure) return failure.DeepClone();
                    if (response.GetString("error") is { Length: > 0 } error)
                        throw new ToolFailure(error, "script_error", "execution", "Correct the JavaScript or inspect the skill before trying again.");
                    // Leave room for JSON escaping and metadata around a complete 1 MiB shell result.
                    if (System.Text.Encoding.UTF8.GetByteCount(JsonValues.Serialize(response["result"])) > 8 * 1024 * 1024)
                        throw new IOException("Code Mode result exceeded 8 MiB. Return a smaller selection.");
                    return JsonValues.Clone(response["result"]);
                }

                var calls = response.GetArray("requests");
                var reads = response.GetArray("flows");
                if ((steps += calls.Count + reads.Count) > 64) throw new InvalidOperationException("A Code Mode call can use up to 64 tool calls.");
                var batch = flows.Register(reads);
                var replies = new Task<JsonNode?>[calls.Count];
                for (var index = 0; index < calls.Count; index++)
                    replies[index] = Invoke(calls[index], index == calls.Count - 1);
                foreach (var reply in await Task.WhenAll(replies)) batch.Add(reply);
                await flows.Drain(batch, token);
                if (batch.Count == 0) throw new InvalidOperationException("The script is waiting without an outstanding tool call.");
                request = new() { ["action"] = "resume", ["replies"] = batch };

                async Task<JsonNode?> Invoke(JsonNode? call, bool last)
                {
                    token.ThrowIfCancellationRequested();
                    var skill = call.GetString("skill");
                    var name = call.GetString("name");
                    JsonNode? result;
                    try
                    {
                        if (call?["args"] is not JsonObject arguments) throw new ArgumentException("Pass tool arguments as an object.");
                        result = await invoke(skill, name, arguments, last, token);
                    }
                    catch (Exception error) when (error is not OperationCanceledException)
                    {
                        result = ToolDiagnostics.FromException(name, skill, error);
                    }
                    return new JsonObject { ["id"] = call.GetInt32("id"), ["result"] = result };
                }
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested && lifetime.IsCancellationRequested)
        {
            throw new TimeoutException("The Code Mode execution reached its time limit.");
        }
        finally { port.CloseScriptIsolate(isolate); }
    }
}
