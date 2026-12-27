using System.Text.Json.Nodes;

namespace MiniRP.Core;

internal sealed record SkillTaskControllerMember(string Name, JsonObject Parameters, JsonObject Returns);

internal static class SkillTaskContract
{
    internal const string Format = "action-task";
    internal const int Version = 1;
    internal const string CancelName = "cancel";
    internal const string WatchName = "watch";
    internal const string HistoryName = "readHistory";

    internal static bool IsKind(string kind) =>
        kind is not ("task" or "valueTask") && (SkillNaming.Field(kind) ||
            kind.StartsWith("minirp://", StringComparison.Ordinal) && kind.Length is >= 11 and <= 249 &&
            kind.AsSpan(9).IndexOfAnyExcept("ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789._/%-") < 0 &&
            Uri.IsWellFormedUriString(kind, UriKind.Absolute));

    internal static bool HasReferences(JsonObject schema) =>
        schema.GetString("format") == Format ||
        schema["items"] is JsonObject item && HasReferences(item) ||
        schema.GetObject("properties").Any(field => field.Value is JsonObject child && HasReferences(child)) ||
        schema.GetArray("oneOf").OfType<JsonObject>().Any(HasReferences);

    internal static void RequireRegistered(JsonObject reference, JsonObject registered)
    {
        if (reference.GetString("id") != registered.GetString("id") ||
            reference.GetString("kind") != registered.GetString("kind") ||
            !Same(reference["valueTask"], registered["valueTask"]) ||
            !Same(reference["controller"], registered["controller"]) ||
            !Same(reference["state"], registered["state"]))
            throw new UnauthorizedAccessException("The task result does not match its registered source.");
    }

    // Follow the declared data shape, including the same unique variant chosen by RPC validation.
    internal static IEnumerable<JsonObject> References(JsonNode? value, JsonObject schema)
    {
        if (schema.GetString("format") == Format)
        {
            ToolArguments.ValidateResult(value, schema);
            yield return (JsonObject)value!;
        }
        else if (schema["items"] is JsonObject item && value is JsonArray array)
        {
            foreach (var element in array)
                foreach (var reference in References(element, item))
                    yield return reference;
        }
        else if (value is JsonObject fields)
        {
            var properties = ToolArguments.SelectObject(fields, schema).GetObject("properties");
            foreach (var (key, child) in properties)
                if (child is JsonObject property && fields.TryGetPropertyValue(key, out var member))
                    foreach (var reference in References(member, property))
                        yield return reference;
        }
    }

    // Resolve invocation-local locators only at declared Task positions.
    internal static JsonNode? ResolveReferences(JsonNode? value, JsonObject schema, Func<JsonNode?, JsonObject> resolve)
    {
        if (schema.GetString("format") == Format)
        {
            var reference = resolve(value);
            ToolArguments.ValidateResult(reference, schema);
            return reference;
        }
        if (value is JsonArray array && schema["items"] is JsonObject item && HasReferences(item))
        {
            for (var i = 0; i < array.Count; i++)
            {
                var resolved = ResolveReferences(array[i], item, resolve);
                if (!ReferenceEquals(resolved, array[i])) array[i] = resolved;
            }
        }
        else if (value is JsonObject fields)
        {
            foreach (var (key, child) in ToolArguments.SelectObject(fields, schema).GetObject("properties"))
            {
                if (child is not JsonObject property || !HasReferences(property) || !fields.TryGetPropertyValue(key, out var member))
                    continue;
                var resolved = ResolveReferences(member, property, resolve);
                if (!ReferenceEquals(resolved, member)) fields[key] = resolved;
            }
        }
        return value;
    }

    internal static JsonObject EmptyInputSchema() => new()
    {
        ["type"] = "object",
        ["properties"] = new JsonObject(),
        ["required"] = new JsonArray(),
        ["additionalProperties"] = false
    };

    internal static JsonObject CancelReturnsSchema() => new()
    {
        ["type"] = "object",
        ["properties"] = new JsonObject
        {
            ["requested"] = new JsonObject { ["type"] = "boolean" }
        },
        ["required"] = new JsonArray("requested"),
        ["additionalProperties"] = false
    };

    internal static JsonObject CancelDescriptor() => new()
    {
        ["parameters"] = EmptyInputSchema(),
        ["returns"] = CancelReturnsSchema()
    };

    internal static JsonObject AnySchema() => new()
    {
        ["type"] = "object",
        ["format"] = Format,
        ["version"] = Version
    };

    internal static JsonObject Controller(IEnumerable<SkillTaskControllerMember> members)
    {
        var controller = new JsonObject { [CancelName] = CancelDescriptor() };
        foreach (var member in members)
        {
            if (!SkillNaming.Member(member.Name) || member.Name is CancelName or WatchName or HistoryName)
                throw new InvalidDataException($"Invalid task controller member: {member.Name}.");
            if (controller.ContainsKey(member.Name))
                throw new InvalidDataException($"Duplicate task controller member: {member.Name}.");
            controller[member.Name] = new JsonObject
            {
                ["parameters"] = member.Parameters.DeepClone(),
                ["returns"] = member.Returns.DeepClone()
            };
        }
        PluginRpc.TaskController(controller, 0, native: true);
        return controller;
    }

    internal static JsonObject TaskSchema(JsonObject controller, bool valueTask = false, JsonObject? state = null)
    {
        var schema = new JsonObject
        {
            ["type"] = "object",
            ["format"] = Format,
            ["version"] = Version
        };
        if (valueTask)
        {
            schema["valueTask"] = true;
            schema["state"] = (state ?? throw new ArgumentException("A ValueTask requires a State schema.")).DeepClone();
        }
        schema["controller"] = controller.DeepClone();
        PluginRpc.Schema(schema, 0, native: true);
        return schema;
    }

    internal static JsonObject Wire(string id, string kind, string status, bool valueTask, JsonObject? state,
        JsonObject controller)
    {
        var wire = new JsonObject
        {
            ["type"] = "actionTask",
            ["version"] = Version,
            ["id"] = id,
            ["kind"] = kind,
            ["status"] = status,
            ["valueTask"] = valueTask,
            ["controller"] = controller.DeepClone()
        };
        if (valueTask)
            wire["state"] = (state ?? throw new ArgumentException("A ValueTask requires a State schema.")).DeepClone();
        return ValidateOrThrow(wire, schema: null, valueTask);
    }

    internal static JsonObject ValidateOrThrow(JsonNode? value, JsonObject? schema = null, bool? valueTask = null)
    {
        Validate(value, schema, valueTask, out var wire, out var error);
        return error is null ? wire! : throw new ArgumentException(error);
    }

    internal static bool Same(JsonNode? left, JsonNode? right)
    {
        if (left is JsonObject leftObject && right is JsonObject rightObject)
        {
            if (leftObject.Count != rightObject.Count) return false;
            foreach (var (key, value) in leftObject)
                if (!rightObject.TryGetPropertyValue(key, out var peer) || !Same(value, peer)) return false;
            return true;
        }
        if (left is JsonArray leftArray && right is JsonArray rightArray)
        {
            if (leftArray.Count != rightArray.Count) return false;
            for (var index = 0; index < leftArray.Count; index++)
                if (!Same(leftArray[index], rightArray[index])) return false;
            return true;
        }
        return JsonNode.DeepEquals(left, right);
    }

    // A TypeScript result may promise number where the native codec supplies
    // an integer. Keep the native descriptor and keep input schemas exact.
    private static bool MatchesResult(JsonNode? actual, JsonNode? declared)
    {
        if (actual is JsonObject observed && declared is JsonObject expected)
            return observed.Count == expected.Count && observed.All(field =>
                expected.TryGetPropertyValue(field.Key, out var peer) &&
                (field.Key == "type" && JsonValues.GetText(field.Value) == "integer" && JsonValues.GetText(peer) == "number" ||
                    MatchesResult(field.Value, peer)));
        if (actual is JsonArray list && declared is JsonArray expectedList)
            return list.Count == expectedList.Count && list.Zip(expectedList).All(pair => MatchesResult(pair.First, pair.Second));
        return Same(actual, declared);
    }

    private static bool MatchesController(JsonObject actual, JsonObject declared) =>
        actual.Count == declared.Count && actual.All(member =>
            declared[member.Key] is JsonObject expected &&
            Same(member.Value?["parameters"], expected["parameters"]) &&
            MatchesResult(member.Value?["returns"], expected["returns"]));

    internal static bool Validate(JsonNode? value, JsonObject? schema, bool? expectedValueTask,
        out JsonObject? wire, out string? error)
    {
        wire = null;
        error = null;
        if (value is not JsonObject source)
        {
            error = "Expected a task object.";
            return false;
        }
        if (source.GetString("type") != "actionTask" || source["version"] is not JsonValue version ||
            !version.TryGetValue<int>(out var versionNumber) || versionNumber != Version)
        {
            error = "Expected an actionTask v1 descriptor.";
            return false;
        }
        var id = source.GetString("id");
        var kind = source.GetString("kind");
        var status = source.GetString("status");
        if (!WorkspaceIds.IsValid(id))
        {
            error = "Expected a canonical task UUID.";
            return false;
        }
        if (!IsKind(kind) || !SkillNaming.Field(status))
        {
            error = "Expected an open task kind and status.";
            return false;
        }
        if (source["valueTask"] is not JsonValue valueTaskValue || !valueTaskValue.TryGetValue<bool>(out var valueTask))
        {
            error = "Expected a boolean valueTask marker.";
            return false;
        }
        if (expectedValueTask is { } required && valueTask != required)
        {
            error = valueTask ? "Expected a ValueTask reference." : "Expected a Task reference.";
            return false;
        }
        var expectedKeys = valueTask ? 8 : 7;
        if (source.Count != expectedKeys ||
            !source.ContainsKey("type") || !source.ContainsKey("version") || !source.ContainsKey("id") ||
            !source.ContainsKey("kind") || !source.ContainsKey("status") || !source.ContainsKey("valueTask") ||
            !source.ContainsKey("controller") || valueTask != source.ContainsKey("state"))
        {
            error = "Unexpected or missing task descriptor fields.";
            return false;
        }
        if (source["controller"] is not JsonObject controller)
        {
            error = "Expected a task controller descriptor.";
            return false;
        }
        try
        {
            PluginRpc.TaskController(controller, 0, native: true);
            if (valueTask)
            {
                if (source["state"] is not JsonObject state)
                {
                    error = "A ValueTask requires a State schema.";
                    return false;
                }
                PluginRpc.Schema(state, 0, native: true);
            }
        }
        catch (InvalidDataException failure)
        {
            error = failure.Message;
            return false;
        }
        if (schema is not null)
        {
            if (schema.GetString("format") != Format)
            {
                error = "Expected a task return schema.";
                return false;
            }
            var constrained = schema.ContainsKey("valueTask") || schema.ContainsKey("state") || schema.ContainsKey("controller");
            if (constrained)
            {
                var schemaValueTask = schema.GetBoolean("valueTask");
                if (valueTask != schemaValueTask)
                {
                    error = schemaValueTask ? "Expected a ValueTask result." : "Expected a Task result.";
                    return false;
                }
                if (schemaValueTask)
                {
                    if (!MatchesResult(source["state"], schema["state"]))
                    {
                        error = "The ValueTask State schema does not match its declared contract.";
                        return false;
                    }
                }
                if (schema["controller"] is JsonObject declared && !MatchesController(controller, declared))
                {
                    error = "The task controller does not match its declared contract.";
                    return false;
                }
            }
        }
        wire = (JsonObject)source.DeepClone();
        return true;
    }
}

internal abstract class SkillTask
{
    private readonly JsonObject descriptor;

    internal string Id { get; }
    internal string Kind { get; }
    internal string Status { get; }
    internal bool ValueTask { get; }
    internal JsonObject Controller { get; }
    internal JsonObject? State { get; }

    internal SkillTask(JsonObject descriptor, bool? valueTask = null)
        : this(descriptor, schema: null, valueTask) { }

    internal SkillTask(JsonObject descriptor, JsonObject? schema, bool? valueTask = null)
    {
        this.descriptor = SkillTaskContract.ValidateOrThrow(descriptor, schema, valueTask);
        Id = this.descriptor.GetString("id");
        Kind = this.descriptor.GetString("kind");
        Status = this.descriptor.GetString("status");
        ValueTask = this.descriptor.GetBoolean("valueTask");
        Controller = (JsonObject)this.descriptor.GetObject("controller").DeepClone();
        State = this.descriptor["state"] is JsonObject state ? (JsonObject)state.DeepClone() : null;
    }

    internal JsonObject Descriptor() => (JsonObject)descriptor.DeepClone();
    internal JsonObject ToWire() => (JsonObject)descriptor.DeepClone();
}

internal sealed class SkillTask<TController> : SkillTask
{
    internal SkillTask(JsonObject descriptor) : base(descriptor, valueTask: false) { }

    internal SkillTask(string id, string kind, string status, JsonObject controller)
        : base(SkillTaskContract.Wire(id, kind, status, false, null, controller), valueTask: false) { }
}

internal sealed class SkillValueTask<TController, TState> : SkillTask
{
    internal SkillValueTask(JsonObject descriptor) : base(descriptor, valueTask: true) { }

    internal SkillValueTask(string id, string kind, string status, JsonObject controller, JsonObject state)
        : base(SkillTaskContract.Wire(id, kind, status, true, state, controller), valueTask: true) { }
}

internal sealed class SkillTaskMethod<TInput>(string name, string description, SkillValue<TInput> input,
    JsonObject returnsSchema, SkillBehavior behavior)
{
    private readonly JsonObject returns = (JsonObject)returnsSchema.DeepClone();

    internal string Name => name;
    internal SkillBehavior Behavior => behavior;

    internal JsonObject Definition()
    {
        var tool = Tools.Define(name, description);
        var function = tool.GetObject("function");
        function["kind"] = "promise";
        function["parameters"] = input.Schema.DeepClone();
        function["returns"] = returns.DeepClone();
        return tool;
    }

    internal SkillAction Bind(Func<TInput, CancellationToken, Task<SkillTask>> handler) =>
        BindCore(handler);

    internal SkillAction Bind<TController>(Func<TInput, CancellationToken, Task<SkillTask<TController>>> handler) =>
        BindCore(async (input, token) => (SkillTask)await handler(input, token).ConfigureAwait(false));

    private SkillAction BindCore(Func<TInput, CancellationToken, Task<SkillTask>> handler) =>
        new(name, Definition(), Behavior, async (args, token) =>
        {
            var task = await handler(input.Read(args), token).ConfigureAwait(false);
            var wire = task.ToWire();
            ToolArguments.ValidateResult(wire, returns);
            return wire;
        });

    internal SkillAction BindMany(Func<TInput, CancellationToken, Task<SkillTask[]>> handler) =>
        new(name, Definition(), Behavior, async (args, token) =>
        {
            var tasks = await handler(input.Read(args), token).ConfigureAwait(false);
            var items = new JsonArray();
            foreach (var task in tasks)
                items.AddNode(task.ToWire());
            ToolArguments.ValidateResult(items, returns);
            return items;
        });
}
