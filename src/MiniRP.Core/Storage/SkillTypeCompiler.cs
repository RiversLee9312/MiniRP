using System.Collections.Immutable;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using static MiniRP.Core.SkillLibraries;

namespace MiniRP.Core;

// Only serializable data crosses the RPC boundary. Interpret the structural
// subset of type expressions here, never as JavaScript or executable code.
internal sealed partial class SkillTypeCompiler
{
    private readonly SkillTypeScope types;
    private sealed record TypeArgument(string Source, Context Context);
    private sealed class Context(SkillTypeScope owner, ImmutableHashSet<SkillTypeScope.Binding>? expanding = null)
    {
        internal SkillTypeScope Owner { get; } = owner;
        internal Dictionary<string, TypeArgument> Parameters { get; } = new(StringComparer.Ordinal);
        internal ImmutableHashSet<SkillTypeScope.Binding> Expanding { get; } = expanding
            ?? ImmutableHashSet.Create<SkillTypeScope.Binding>(ReferenceEqualityComparer.Instance);
    }
    private int budget;
    private readonly bool native;
    private static readonly string[] FunctionFields = ["arguments", "result", "summary", "desc", "example", "availableIn"];

    internal SkillTypeCompiler(SkillTypeScope scope, bool builtIn = false)
    {
        types = scope;
        native = builtIn;
    }

    internal SkillTypeCompiler(JsonObject[] exported, SkillTypeScope scope, bool builtIn = false) : this(scope, builtIn)
    {
        types.ValidateImports();
        foreach (var entry in exported)
        {
            var id = TypeIdentifier.Parse(entry.GetString("id"));
            var kind = Text(entry, "kind");
            Text(entry, "desc", 16000);
            if (entry.ContainsKey("summary")) Text(entry, "summary");
            var environments = Environments(entry);
            var parameters = TypeParameters(entry);
            if (kind == "alias")
            {
                Only(entry, "id", "kind", "desc", "summary", "typeParameters", "availableIn", "type");
                ValidateReferences(Text(entry, "type"), parameters);
                continue;
            }
            Only(entry, "id", "kind", "desc", "summary", "typeParameters", "availableIn", "extends", "implements", "fields", "methods");
            if (kind is not ("class" or "interface") || entry["fields"] is not JsonObject fields ||
                entry["methods"] is not JsonObject methods || (kind != "class" && entry.ContainsKey("implements")))
                throw new InvalidDataException("Invalid class or interface declaration.");
            foreach (var key in new[] { "extends", "implements" })
            {
                if (!entry.ContainsKey(key)) continue;
                if (entry[key] is not JsonArray bases || kind == "class" && key == "extends" && bases.Count > 1)
                    throw new InvalidDataException("Invalid base type list.");
                foreach (var parent in bases) ValidateReferences(JsonValues.GetText(parent), parameters);
            }
            foreach (var (name, node) in fields)
            {
                var field = Object(node);
                if (!SkillNaming.Field(name) && !(scope.IsSdk && SdkField(id.Name, name, field)))
                    throw new InvalidDataException("Expected a camelCase field name: " + name);
                Only(field, "type", "static", "optional", "readonly", "desc", "example", "availableIn");
                field.RequireBoolean("static");
                field.RequireBoolean("optional");
                field.RequireBoolean("readonly");
                ValidateReferences(Text(field, "type"), parameters);
                Text(field, "desc");
                Examples(field, Environments(field, environments), false);
            }
            foreach (var (name, node) in methods)
            {
                var constructor = kind == "class" && name == "constructor";
                if (!SkillNaming.Field(name) && !constructor && !(scope.IsSdk && name == "[Symbol.asyncIterator]"))
                    throw new InvalidDataException("Expected a camelCase method name: " + name);
                if (node is not JsonArray { Count: > 0 } overloads)
                    throw new InvalidDataException("Expected one or more method overloads.");
                foreach (var member in overloads)
                {
                    var method = Object(member);
                    Only(method, [.. FunctionFields, "static", "typeParameters"]);
                    if (method.RequireBoolean("static") && constructor)
                        throw new InvalidDataException("A class constructor cannot be static.");
                    Function(method, environments, TypeParameters(method, parameters));
                }
            }
        }
    }

    // SDK namespaces expose Skill names and class bindings. JavaScript's
    // constructor and iterator slots and a TypeScript index signature have no user-defined field name.
    private static bool SdkField(string type, string name, JsonObject field) => type switch
    {
        "MiniRPApi" or "GeneratedAgentSkills" or "ProtectedHostSkills" or "CodeModeFiles" or
            "CodeModeSkillMap" or "CheckpointCodeModeApi" or "AgentClientContracts" => SkillNaming.Skill(name),
        "ScriptGlobals" => field.GetString("type") is { } expression &&
            expression.StartsWith("typeof ", StringComparison.Ordinal) && TypeIdentifier.TryParse(expression[7..], out var id) && id.Name == name,
        "PluginEvent" => name == "[key: string]",
        _ => false
    };

    private static JsonObject Object(JsonNode? value) =>
        value as JsonObject ?? throw new InvalidDataException("Expected a structured Skill declaration.");

    private static string TypeName(JsonObject item, string key)
    {
        var name = Text(item, key, 128);
        if (!SkillNaming.Type(name)) throw new InvalidDataException("Expected a PascalCase type name: " + name);
        return name;
    }

    private HashSet<string> TypeParameters(JsonObject item, HashSet<string>? inherited = null)
    {
        if (!item.ContainsKey("typeParameters")) return inherited ?? new(StringComparer.Ordinal);
        if (item["typeParameters"] is not JsonArray parameters) throw new InvalidDataException("Invalid type parameters.");
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var node in parameters)
        {
            var parameter = Object(node);
            Only(parameter, "name", "desc", "constraint", "default");
            if (!names.Add(TypeName(parameter, "name"))) throw new InvalidDataException("Duplicate type parameter.");
            Text(parameter, "desc");
        }
        var defaults = new HashSet<string>(StringComparer.Ordinal);
        if (inherited is not null)
        {
            defaults.UnionWith(inherited);
            defaults.ExceptWith(names);
            names.UnionWith(inherited);
        }
        foreach (var parameter in parameters.OfType<JsonObject>())
        {
            if (parameter.ContainsKey("constraint")) ValidateReferences(Text(parameter, "constraint"), names);
            if (parameter.ContainsKey("default")) ValidateReferences(Text(parameter, "default"), defaults);
            defaults.Add(parameter.GetString("name"));
        }
        return names;
    }

    private void Function(JsonObject method, string[]? environments = null, HashSet<string>? parameters = null)
    {
        Text(method, "desc", 16000);
        if (method.ContainsKey("summary")) Text(method, "summary");
        Examples(method, Environments(method, environments), true);
        if (method["arguments"] is not JsonArray arguments) throw new InvalidDataException("Expected named arguments.");
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var node in arguments)
        {
            var arg = Object(node);
            Only(arg, "name", "type", "desc", "optional", "rest", "default");
            var name = Text(arg, "name", 64);
            if (!SkillNaming.Field(name) || !names.Add(name)) throw new InvalidDataException("Invalid or duplicate argument " + name);
            ValidateReferences(Text(arg, "type"), parameters);
            Text(arg, "desc");
            if (!arg.RequireBoolean("optional") && arg.ContainsKey("default"))
                throw new InvalidDataException("Only optional parameters may declare a default.");
            if (arg.ContainsKey("rest") && arg.RequireBoolean("rest") && (environments is null || node != arguments[^1]))
                throw new InvalidDataException("Only a method's last parameter may be variadic.");
        }
        var result = Object(method["result"]);
        Only(result, "type", "desc");
        ValidateReferences(Text(result, "type"), parameters);
        Text(result, "desc");
    }

    internal void ValidateAction(JsonObject action)
    {
        if (!native) Only(action, [.. FunctionFields, "name", "title", "assetResult", "presentation", "kind"]);
        Function(action);
        var name = Text(action, "name", 48);
        if (!SkillNaming.Member(name)) throw new InvalidDataException("Expected a camelCase Action name: " + name);
        var kind = action.ContainsKey("kind") ? Text(action, "kind") : "action";
        if (kind is not ("stream" or "action")) throw new InvalidDataException("Invalid Action kind.");
    }

    internal JsonObject Action(JsonObject action)
    {
        ValidateAction(action);
        var name = action.GetString("name");
        var kind = action.GetString("kind", "action");
        budget = 4096;
        var parameters = Parameters(action, 0);
        if (native)
            foreach (var (path, rules) in action.GetObject("constraints"))
            {
                var target = parameters;
                foreach (var part in path.Split('.')) target = target.GetObject("properties").GetObject(part);
                foreach (var (key, value) in rules!.AsObject()) target.Add(key, value!.DeepClone());
            }
        var output = action.GetObject("result").GetString("type");
        var returns = Parse(output, 0, kind != "stream");
        var input = string.Join(", ", action.GetArray("arguments").Select(arg =>
            arg.GetString("name") + (arg.GetBoolean("optional") ? "?" : "") + ": " + arg.GetString("type")));
        var result = new JsonObject
        {
            ["signature"] = $"{name}({(input.Length == 0 ? "" : "input: { " + input + " }")}): {(kind == "stream" ? "AsyncIterable" : "Promise")}<{output}>",
            ["description"] = action.GetString("desc"), ["parameters"] = parameters, ["returns"] = returns
        };
        if (kind == "stream") result.Add("kind", "stream");
        if (action.ContainsKey("availableIn")) result["availableIn"] = action["availableIn"]!.DeepClone();
        return result;
    }

    internal JsonObject Hook(JsonObject hook)
    {
        Only(hook, "name", "summary", "desc", "example", "type", "availableIn");
        var name = Text(hook, "name", 48);
        if (!SkillNaming.Member(name)) throw new InvalidDataException("Expected a camelCase Hook name: " + name);
        Text(hook, "summary");
        Examples(hook, Environments(hook), false);
        var payload = Text(hook, "type");
        ValidateReferences(payload);
        budget = 4096;
        var result = new JsonObject
        {
            ["signature"] = $"readonly {name}: {SkillSdkTypeIds.HookField}<{payload}>",
            ["description"] = Text(hook, "desc"), ["data"] = Parse(payload, 0)
        };
        if (hook.ContainsKey("availableIn")) result["availableIn"] = hook["availableIn"]!.DeepClone();
        return result;
    }

    // The SDK's PluginEvent index signature describes the open event envelope.
    // Only fields declared on the concrete event are accepted on the wire.
    internal static JsonObject EventSchema(string owner, string name)
    {
        var id = new TypeIdentifier("minirp.api", owner, name);
        var scope = SkillTypeScope.SdkResolver()(id) ?? throw new InvalidDataException($"Missing SDK event {id}.");
        var declaration = scope.FindExport(id)!.Declaration;
        var record = Record();
        var compiler = new SkillTypeCompiler(scope) { budget = 4096 };
        foreach (var (key, field) in declaration.GetObject("fields"))
            if (!field.GetBoolean("static"))
                Add(record, key, compiler.Parse(field.GetString("type"), 1), field.GetBoolean("optional"));
        return record;
    }

    private static JsonObject Record() => new()
    {
        ["type"] = "object", ["properties"] = new JsonObject(), ["required"] = new JsonArray(), ["additionalProperties"] = false
    };

    private static void Add(JsonObject schema, string name, JsonObject type, bool optional)
    {
        if (!SkillNaming.Field(name) || schema.GetObject("properties").ContainsKey(name))
            throw new InvalidDataException("Invalid or duplicate data field: " + name);
        schema.GetObject("properties").Add(name, type);
        if (!optional) schema.GetArray("required").AddNode(name);
    }

    private JsonObject Parameters(JsonObject action, int depth, Context? context = null)
    {
        var result = Record();
        foreach (var arg in action.GetArray("arguments").OfType<JsonObject>())
            Add(result, arg.GetString("name"), Parse(arg.GetString("type"), depth + 1, context: context), arg.GetBoolean("optional"));
        return result;
    }

    [GeneratedRegex("""
        "(?:\\.|[^"\\])*"|'(?:\\.|[^'\\])*'|`(?:\\.|[^`\\])*`|[0-9]+(?:\.[0-9]+)?(?:[eE][+-]?[0-9]+)?(?![\p{L}\p{N}_$.])|[\p{L}\p{N}_$]+(?:\.+[\p{L}\p{N}_$]+)*|\.{3}|=>|[^\s]
        """)]
    private static partial Regex TypeTokens();

    // Documentation can describe methods and other TypeScript shapes that are
    // never passed to RPC. Check their bindings without compiling wire schemas.
    private void ValidateReferences(string source, HashSet<string>? parameters = null)
    {
        if (string.IsNullOrWhiteSpace(source) || source.Length > 4096)
            throw new InvalidDataException("Invalid Skill type expression.");
        if (types.IsSdk) return;
        var tokens = TypeTokens().Matches(source);
        string At(int index) => index >= 0 && index < tokens.Count ? tokens[index].Value : "";
        for (var i = 0; i < tokens.Count; i++)
        {
            var token = At(i);
            if (token[0] is '"' or '\'' or '`')
            {
                if (token.Length == 1) throw new InvalidDataException("Unterminated type literal.");
                if (token[0] == '`') ValidateTemplate(token, parameters);
                continue;
            }
            if (TypeIdentifier.TryParse(token, out var id))
            {
                if (types.Find(id) is null)
                    throw new InvalidDataException($"Skill type '{id}' must be exported locally or explicitly imported.");
                continue;
            }
            if (!char.IsLetterOrDigit(token[0]) && token[0] is not ('_' or '$')) continue;
            if (parameters?.Contains(token) == true || Intrinsic(token) ||
                char.IsAsciiDigit(token[0]) && double.TryParse(token, NumberStyles.Float, CultureInfo.InvariantCulture, out _)) continue;
            var next = At(i + 1) == "?" ? At(i + 2) : At(i + 1);
            if ((At(i - 1) is "{" or "(" or "[" or "," or ";" or "..." or "readonly") && next is ":" or "(" or "in") continue;
            throw new InvalidDataException($"Skill type '{token}' requires a fully qualified Type Identifier.");
        }
    }

    private void ValidateTemplate(string literal, HashSet<string>? parameters)
    {
        for (var i = 1; i < literal.Length - 1; i++)
        {
            if (literal[i] == '\\') { i++; continue; }
            if (literal[i] != '$' || literal[i + 1] != '{') continue;
            var start = i + 2;
            var depth = 1;
            for (var token = TypeTokens().Match(literal, start); token.Success; token = token.NextMatch())
            {
                if (token.Value == "{") depth++;
                if (token.Value != "}" || --depth != 0) continue;
                ValidateReferences(literal[start..token.Index], parameters);
                i = token.Index;
                break;
            }
            if (depth != 0) throw new InvalidDataException("Unterminated template type expression.");
        }
    }

    private static bool Intrinsic(string token) => token is
        "string" or "number" or "integer" or "boolean" or "bigint" or "symbol" or "null" or "void" or "undefined" or
        "never" or "any" or "unknown" or "object" or "true" or "false" or "readonly" or "keyof" or "typeof" or
        "infer" or "extends" or "in" or "as" or "is" or "asserts" or "new" or "this" or
        "Blob" or "Uint8Array" or "ArrayBuffer" or "Array" or "ReadonlyArray" or "Readonly" or "Record" or
        "Promise" or "PromiseLike" or "AsyncIterable" or "AsyncIterableIterator" or "Iterable" or "IterableIterator" or
        "ReadableStream" or "WritableStream" or "AbortSignal" or "Partial" or "Required" or "Pick" or "Omit" or
        "Exclude" or "Extract" or "NonNullable" or "ReturnType" or "Parameters" or "Awaited";

    private static List<string> Split(string text, params char[] separators)
    {
        var stack = new Stack<char>();
        var parts = new List<string>();
        var start = 0;
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (c is '"' or '\'')
            {
                while (++i < text.Length && text[i] != c)
                    if (text[i] == '\\') i++;
                if (i >= text.Length) throw new InvalidDataException("Unterminated literal.");
            }
            else if (c is '(' or '[' or '<' or '{') stack.Push(c switch { '(' => ')', '[' => ']', '<' => '>', _ => '}' });
            else if (c is ')' or ']' or '>' or '}')
            {
                if (!stack.TryPop(out var end) || end != c) throw new InvalidDataException("Unbalanced type expression.");
            }
            else if (stack.Count == 0 && separators.Contains(c))
            {
                parts.Add(text[start..i].Trim());
                start = i + 1;
            }
        }
        if (stack.Count != 0) throw new InvalidDataException("Unbalanced type expression.");
        parts.Add(text[start..].Trim());
        return parts;
    }

    private JsonObject Parse(string text, int schemaDepth, bool tasks = false, Context? context = null)
    {
        var type = text.Trim();
        if (type.Length is 0 or > 4096 || --budget < 0 || !RuntimeHelpers.TryEnsureSufficientExecutionStack())
            throw new InvalidDataException("Invalid, recursive or oversized Skill type.");
        if (schemaDepth > PluginRpc.MaxSchemaDepth) throw new InvalidDataException("RPC schema is too deep.");
        context ??= new(types);
        JsonObject Child(string value, int additionalDepth = 0) => Parse(value, schemaDepth + additionalDepth, tasks, context);
        var alternatives = Split(type, '|');
        if (alternatives.Count > 1)
        {
            if (native && alternatives.Count == 2 && alternatives[1] == "null" &&
                alternatives[0] is "string" or "number" or "integer" or "boolean")
                return new() { ["type"] = new JsonArray(alternatives[0], "null") };
            var variants = alternatives.Select(value => Child(value)).ToArray();
            if (variants.All(v => v.ContainsKey("const") && v.GetString("type") == variants[0].GetString("type")))
                return new() { ["type"] = variants[0].GetString("type"), ["enum"] = new JsonArray(variants.Select(v => v["const"]!.DeepClone()).ToArray()) };
            return new() { ["type"] = "object", ["oneOf"] = new JsonArray(variants) };
        }
        if (type[0] == '(' && type[^1] == ')') return Child(type[1..^1]);
        if (type.EndsWith("[]", StringComparison.Ordinal))
        {
            var item = type[..^2];
            if (item.StartsWith("readonly ", StringComparison.Ordinal)) item = item[9..];
            return new() { ["type"] = "array", ["items"] = Child(item, 1) };
        }
        if (type[0] == '{' && type[^1] == '}')
        {
            var obj = Record();
            foreach (var field in Split(type[1..^1], ',', ';').Where(s => s.Length > 0))
            {
                var pair = Split(field, ':');
                if (pair.Count != 2) throw new InvalidDataException("Expected a named object field.");
                var key = pair[0].StartsWith("readonly ", StringComparison.Ordinal) ? pair[0][9..].Trim() : pair[0];
                Add(obj, key.TrimEnd('?'), Child(pair[1], 1), key.EndsWith('?'));
            }
            return obj;
        }
        if (type is "string" or "number" or "integer" or "boolean" or "null" or "void")
            return new() { ["type"] = type == "void" ? "null" : type };
        if (type[0] is '"' or '\'' or '-' || type is "true" or "false" ||
            char.IsAsciiDigit(type[0]) && double.TryParse(type, NumberStyles.Float, CultureInfo.InvariantCulture, out _))
        {
            var value = type[0] == '\'' && type[^1] == '\'' ? JsonValue.Create(type[1..^1]) : JsonNode.Parse(type);
            return new() { ["type"] = type[0] is '"' or '\'' ? "string" : type is "true" or "false" ? "boolean" : "number", ["const"] = value };
        }
        if (context.Parameters.TryGetValue(type, out var parameter))
            return Parse(parameter.Source, schemaDepth, tasks, parameter.Context);
        if (type is "Blob" or "Uint8Array" or "ArrayBuffer")
            return new() { ["type"] = "object", ["format"] = type switch { "Blob" => "blob", "Uint8Array" => "bytes", _ => "buffer" } };
        var start = type.IndexOf('<');
        var name = start > 0 ? type[..start].Trim() : type;
        string[] args = start > 0 && type[^1] == '>' ? Split(type[(start + 1)..^1], ',').ToArray() : [];
        if (args.Any(string.IsNullOrEmpty)) throw new InvalidDataException("Expected a generic type argument.");
        if (name == "Readonly" && args.Length == 1) return Child(args[0]);
        if (name is "Array" or "ReadonlyArray" && args.Length == 1) return new() { ["type"] = "array", ["items"] = Child(args[0], 1) };
        var id = TypeIdentifier.Parse(name);
        if (context.Owner.Find(id) is not { } binding)
            throw new InvalidDataException($"Unknown or non-serializable Skill type '{type}'.");
        var declaration = binding.Declaration;
        if (binding.Owner.IsSdk)
        {
            if (name == SkillSdkTypeIds.AssetChangedEvent && args.Length == 0)
                return PluginRpc.AssetChangedEventSchema.DeepClone().AsObject();
            if (name == SkillSdkTypeIds.UUID && args.Length == 0)
                return new() { ["type"] = "string" };
            if (native && name == SkillSdkTypeIds.JsonObject && args.Length == 0)
                return new() { ["type"] = "object" };
            if (name == SkillSdkTypeIds.TypedURL)
            {
                var kind = args.Length == 1 ? Child(args[0]).GetString("const") : "";
                if (!SkillUrlValue.IsKind(kind)) throw new InvalidDataException("Expected a TypedURL with one URL kind.");
                return new() { ["type"] = "object", ["format"] = "typed-url", ["kind"] = kind };
            }
            if (tasks && name is SkillSdkTypeIds.Task or SkillSdkTypeIds.ValueTask) return TaskType(name, args, schemaDepth, context);
            if (tasks && name is SkillSdkTypeIds.SharedFlow or SkillSdkTypeIds.StateFlow && args.Length == 1)
                return new() { ["type"] = "object", ["format"] = "action-flow",
                    ["flow"] = name == SkillSdkTypeIds.StateFlow ? "state" : "shared", ["item"] = Parse(args[0], schemaDepth + 1, context: context) };
        }
        if (context.Expanding.Contains(binding)) throw new InvalidDataException($"A recursive Skill type references '{id}'.");
        var variables = new Context(binding.Owner, context.Expanding.Add(binding));
        var parameters = declaration.GetArray("typeParameters");
        if (args.Length > parameters.Count) throw new InvalidDataException("Too many generic arguments.");
        for (var i = 0; i < parameters.Count; i++)
        {
            // Explicit arguments are caller expressions, while defaults belong
            // to the defining Skill and can refer to preceding parameters.
            variables.Parameters.Add(parameters[i].GetString("name"), i < args.Length
                ? new(args[i], context) : new(Text(Object(parameters[i]), "default"), variables));
        }
        JsonObject Resolve(string source, int additionalDepth = 0) => Parse(source, schemaDepth + additionalDepth, tasks, variables);
        if (declaration.GetString("kind") == "alias") return Resolve(declaration.GetString("type"));
        var record = Record();
        foreach (var parent in declaration.GetArray("extends"))
        {
            var inherited = Resolve(JsonValues.GetText(parent));
            if (!inherited.ContainsKey("properties")) throw new InvalidDataException("An interface must extend an object.");
            foreach (var (key, data) in inherited.GetObject("properties"))
                Add(record, key, data!.DeepClone().AsObject(), !inherited.GetArray("required").Any(v => JsonValues.GetText(v) == key));
        }
        foreach (var (key, field) in declaration.GetObject("fields"))
            if (!field.GetBoolean("static")) Add(record, key, Resolve(field.GetString("type"), 1), field.GetBoolean("optional"));
        return record;
    }

    private JsonObject TaskType(string name, string[] args, int schemaDepth, Context context)
    {
        var result = new JsonObject { ["type"] = "object", ["format"] = SkillTaskContract.Format, ["version"] = SkillTaskContract.Version };
        if (name == SkillSdkTypeIds.Task && args.Length == 0) return result;
        if (args.Length != (name == SkillSdkTypeIds.Task ? 1 : 2)) throw new InvalidDataException("Invalid Task parameters.");
        var cancel = new JsonObject { ["parameters"] = Record(), ["returns"] = Parse("{requested:boolean}", schemaDepth + 2) };
        var controller = new JsonObject { ["cancel"] = cancel };
        var contract = new TypeArgument(args[0], context);
        while (contract.Context.Parameters.TryGetValue(contract.Source, out var parameter))
        {
            if (--budget < 0) throw new InvalidDataException("Recursive controller type.");
            contract = parameter;
        }
        var controllerId = TypeIdentifier.Parse(contract.Source);
        if (contract.Context.Owner.Find(controllerId) is not { } binding ||
            binding.Declaration["methods"] is not JsonObject methods)
            throw new InvalidDataException("Task controller must be a declared interface.");
        if (!binding.Owner.IsSdk || contract.Source != SkillSdkTypeIds.TaskController)
        {
            if (contract.Context.Expanding.Contains(binding)) throw new InvalidDataException($"A recursive Task controller references '{controllerId}'.");
            var methodContext = new Context(binding.Owner, contract.Context.Expanding.Add(binding));
            foreach (var (key, node) in methods)
            {
                if (node is not JsonArray { Count: 1 } overloads || Object(overloads[0]) is not { } method || method.GetBoolean("static"))
                    throw new InvalidDataException("A controller method requires one instance signature.");
                var output = method.GetObject("result").GetString("type");
                if (output.StartsWith("Promise<", StringComparison.Ordinal) && output.EndsWith('>')) output = output[8..^1];
                var descriptor = new JsonObject
                {
                    ["parameters"] = Parameters(method, schemaDepth + 2, methodContext),
                    ["returns"] = Parse(output, schemaDepth + 2, context: methodContext)
                };
                if (key == "cancel" && !JsonNode.DeepEquals(descriptor, cancel)) throw new InvalidDataException("Invalid Task cancel signature.");
                controller[key] = descriptor;
            }
        }
        result["controller"] = controller;
        if (name == SkillSdkTypeIds.ValueTask)
        {
            result["valueTask"] = true;
            result["state"] = Parse(args[1], schemaDepth + 1, context: context);
        }
        return result;
    }
}
