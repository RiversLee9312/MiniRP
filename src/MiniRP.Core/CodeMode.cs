using System.Text.Json.Nodes;

namespace MiniRP.Core;

internal static class CodeMode
{
    internal const string Skill = "codemode";
    internal const string Name = "exec";
    internal const string CatalogLabel = "\nActive functions by skill: ";
    internal const string GuideUrl = "minirp://assets/minirp.base/codemode-guide";
    internal const string LibraryUrl = "minirp://assets/minirp.base/codemode-library";
    private const string Guidance = "Run an async JavaScript function body. Await tool calls and return a concise JSON value.";
    internal const string PromptMarker = "Code Mode is active by default.";
    internal const string Instructions = PromptMarker + "\n" + """
        Call activate_skill directly with {names: ["skill-id"]} to load instructions and enable additional Skills. Pass exact IDs and batch related Skills. Their functions are available in exec on the next model request.
        Pass an async JavaScript function body as exec's code. Use await skills["skill-id"].tool_name({...}). The exec description lists the currently active Skills and function names.
        Use await inspect_skill("skill-id") inside exec to read its instructions, function signatures and argument schemas. Calling inspect_skill() lists active Skill IDs.
        Tools return Promises. Use await for dependent calls and Promise.all for independent ones. Return only the results needed for your next decision.
        Handle a rejected tool with try/catch. error.toolResult contains its diagnostic when available. A pending result has a completion hook you can follow with the communications Skill.
        Each exec uses a fresh V8 isolate. Only the final exec result is saved as a temporary Asset URL when it is too large for the model. Tools called inside exec return their values to the script so you can filter or combine them first.
        """ + "\nRead the complete guide at " + GuideUrl +
        " or browse the built-in Code Mode library at " + LibraryUrl + ".";

    internal static AgentSkill CreateSkill() =>
        new(Skill, "Execute JavaScript that calls activated Skill tools.", new(Definition()),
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
            ["signature"] = $"(args: {TypeOf(schema)}) => Promise<unknown>",
            ["parameters"] = schema.DeepClone()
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
        Func<string, string, JsonObject, bool, CancellationToken, Task<JsonNode?>> invoke, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(code) || code.Length > 32_768)
            throw new ArgumentException("Supply a JavaScript body of up to 32,768 characters.");
        var isolate = WorkspaceIds.New();
        var run = WorkspaceIds.New();
        var steps = 0;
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
            await Send(new()
            {
                ["action"] = "load",
                ["bootstrap"] = PluginRuntime.Resource("MiniRP.CodeModeBootstrap.js"),
                ["source"] = "Object.defineProperty(globalThis, '__minirp_program', { value: async function (skills, inspect_skill) {\n" +
                    "'use strict';\n" + code + "\n} });"
            });
            var request = new JsonObject { ["action"] = "start", ["payload"] = JsonValues.Serialize(skills) };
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
                if (calls.Count == 0) throw new InvalidOperationException("The script is waiting without an outstanding tool call.");
                if ((steps += calls.Count) > 64) throw new InvalidOperationException("A Code Mode call can use up to 64 tool calls.");
                var replies = new Task<JsonNode?>[calls.Count];
                for (var index = 0; index < calls.Count; index++)
                    replies[index] = Invoke(calls[index], index == calls.Count - 1);
                request = new() { ["action"] = "resume", ["replies"] = new JsonArray(await Task.WhenAll(replies)) };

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
