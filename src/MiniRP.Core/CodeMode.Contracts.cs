using System.Text.Json.Nodes;

namespace MiniRP.Core;

internal static partial class CodeMode
{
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

    internal static string ActionSignature(JsonObject function, Func<string, string>? reference = null)
    {
        var schema = function.GetObject("parameters");
        var optional = schema.GetArray("required").Count == 0 ? "?" : "";
        var output = function.GetString("flow") switch
        {
            "state" => TypeReference(SkillSdkTypeIds.StateFlow, reference),
            "shared" => TypeReference(SkillSdkTypeIds.SharedFlow, reference),
            _ => function.GetString("kind") == "stream" ? "AsyncIterable" : "Promise"
        };
        return $"(args{optional}: {TypeOf(schema, reference: reference)}) => {output}<{(function["returns"]?.GetString("type") == "null" ? "void" : TypeOf(function["returns"], reference: reference))}>";
    }

    private static string TypeReference(string id, Func<string, string>? reference) => reference?.Invoke(id) ?? id;

    internal static string TypeOf(JsonNode? schema, int depth = 0, Func<string, string>? reference = null)
    {
        if (depth > 12) return "unknown";
        if (schema?["const"] is { } literal) return JsonValues.Serialize(literal);
        if (schema?["oneOf"] is JsonArray variants)
            return string.Join(" | ", variants.Select(item => TypeOf(item, depth + 1, reference)));
        var format = schema.GetString("format") switch
        {
            "typed-url" => $"{TypeReference(SkillSdkTypeIds.TypedURL, reference)}<{JsonValues.Serialize(JsonValue.Create(schema.GetString("kind")))}>",
            "blob" => "Blob", "bytes" => "Uint8Array", "buffer" => "ArrayBuffer",
            "flow-argument" => "AsyncIterable<unknown>",
            "action-flow" => TypeReference(schema.GetString("flow") == "shared" ? SkillSdkTypeIds.SharedFlow : SkillSdkTypeIds.StateFlow, reference) +
                "<" + TypeOf(schema?["item"], depth + 1, reference) + ">",
            "action-task" => TaskType(schema is JsonObject taskSchema ? taskSchema : throw new ArgumentException("Expected a task schema."), depth + 1, reference),
            _ => null
        };
        if (format is not null) return format;
        var values = schema.GetArray("enum");
        if (values.Count > 0) return string.Join(" | ", values.Select(JsonValues.Serialize));
        if (schema?["type"] is JsonArray alternatives)
            return string.Join(" | ", alternatives.Select(type => TypeOf(new JsonObject { ["type"] = JsonValues.Clone(type) }, depth + 1, reference)));
        return schema.GetString("type") switch
        {
            "object" => ObjectType(schema, depth, reference),
            "array" => $"Array<{TypeOf(schema?["items"], depth + 1, reference)}>",
            "integer" or "number" => "number",
            "string" => "string",
            "boolean" => "boolean",
            "null" => "null",
            "json" => TypeReference(SkillSdkTypeIds.Json, reference),
            _ => schema is JsonObject { Count: 0 } ? TypeReference(SkillSdkTypeIds.Json, reference) : "unknown"
        };
    }

    private static string TaskType(JsonObject schema, int depth, Func<string, string>? reference)
    {
        if (!schema.ContainsKey("controller") && !schema.ContainsKey("valueTask"))
            return $"{TypeReference(SkillSdkTypeIds.Task, reference)} | {TypeReference(SkillSdkTypeIds.ValueTask, reference)}";
        var controller = schema["controller"] is JsonObject members
            ? "{" + string.Join(" ", members.Select(pair =>
            {
                var descriptor = pair.Value!.AsObject();
                var parameters = descriptor.GetObject("parameters");
                var input = parameters.GetObject("properties").Count == 0 ? ""
                    : "input: " + TypeOf(parameters, depth + 1, reference);
                return $"{pair.Key}({input}): Promise<{TypeOf(descriptor["returns"], depth + 1, reference)}>;";
            })) + "}"
            : TypeReference(SkillSdkTypeIds.TaskController, reference);
        return schema.GetBoolean("valueTask")
            ? $"{TypeReference(SkillSdkTypeIds.ValueTask, reference)}<{controller}, {TypeOf(schema["state"], depth + 1, reference)}>"
            : $"{TypeReference(SkillSdkTypeIds.Task, reference)}<{controller}>";
    }

    private static string ObjectType(JsonNode? schema, int depth, Func<string, string>? reference)
    {
        var fields = schema.GetObject("properties");
        if (fields.Count == 0)
            return schema.GetBoolean("additionalProperties", true) ? TypeReference(SkillSdkTypeIds.JsonObject, reference) : "Record<string, never>";
        var required = schema.GetArray("required").Select(value => JsonValues.GetText(value)).ToHashSet(StringComparer.Ordinal);
        var record = "{ " + string.Join(", ", fields.Select(pair => JsonValues.Serialize(JsonValue.Create(pair.Key)) +
            (required.Contains(pair.Key) ? "" : "?") + ": " + TypeOf(pair.Value, depth + 1, reference))) + " }";
        return schema.GetBoolean("additionalProperties", true) ? $"({TypeReference(SkillSdkTypeIds.JsonObject, reference)} & {record})" : record;
    }
}
