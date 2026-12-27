using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace MiniRP.Core;

internal static class ToolArguments
{
    internal static void Validate(JsonObject arguments, JsonObject schema) => Check(arguments, schema, "");

    internal static void ValidateResult(JsonNode? value, JsonObject schema) => Check(value, schema, "result");

    internal static JsonObject SelectObject(JsonObject fields, JsonObject schema, string path = "")
    {
        if (schema["oneOf"] is not JsonArray variants) return schema;
        JsonObject? selected = null;
        foreach (var variant in variants.OfType<JsonObject>())
        {
            var definitions = variant.GetObject("properties");
            if (!variant.GetArray("required").All(key =>
            {
                var name = JsonValues.GetText(key);
                return fields.TryGetPropertyValue(name, out var field) &&
                    (definitions[name]?["const"] is not { } literal || JsonNode.DeepEquals(literal, field));
            })) continue;
            if (selected != null) throw Invalid(path, "exactly one declared variant");
            selected = variant;
        }
        return selected ?? throw Invalid(path, "exactly one declared variant");
    }

    private static void Check(JsonNode? value, JsonObject schema, string path)
    {
        if (schema["type"] is JsonArray alternatives)
        {
            if (!alternatives.Any(type => Matches(value, JsonValues.GetText(type))))
                throw Invalid(path, string.Join(" or ", alternatives.Select(option => JsonValues.GetText(option))));
        }
        else if (schema.GetString("type") is { Length: > 0 } type && !Matches(value, type))
            throw Invalid(path, type);
        if (schema["const"] is { } literal && !JsonNode.DeepEquals(literal, value))
            throw Invalid(path, literal.ToJsonString());
        if (schema["enum"] is JsonArray choices && !choices.Any(choice => JsonNode.DeepEquals(choice, value)))
            throw Invalid(path, string.Join(" or ", choices.Select(JsonValues.Serialize)));
        if (schema.GetString("format") == "typed-url")
        {
            var kind = schema.GetString("kind");
            try { _ = SkillUrlValue.Read(value, kind); }
            catch (Exception error) when (error is ArgumentException or InvalidDataException or UriFormatException)
            { throw Invalid(path, "a canonical " + kind + " URL object"); }
            return;
        }
        if (schema.GetString("format") is "asset-url" or "path-url" or "container-url")
            throw Invalid(path, "a declared structured URL type");
        if (schema.GetString("format") == "action-flow")
        {
            if (value is not JsonObject handle || handle.Count != 2 || handle.GetString("type") != "actionFlow" ||
                !WorkspaceIds.IsValid(handle.GetString("id")))
                throw Invalid(path, "a Flow result for the current execution");
            return;
        }
        if (schema.GetString("format") == "action-task")
        {
            if (!SkillTaskContract.Validate(value, schema, expectedValueTask: null, out _, out var error))
                throw Invalid(path, error);
            return;
        }

        if (value is JsonObject fields)
        {
            if (schema.GetString("format") is "blob" or "buffer" or "bytes")
            {
                var tag = schema.GetString("format");
                if (fields.GetString("$minirpBinary") != tag || fields.Count != (tag == "blob" ? 3 : 2) ||
                    !Matches(fields["base64"], "string") ||
                    tag == "blob" && (!Matches(fields["type"], "string") ||
                        fields.GetString("type").Any(c => c is < ' ' or > '~')))
                    throw Invalid(path, tag);
                var encoded = fields.GetString("base64");
                if (encoded.Any(char.IsWhiteSpace) || !System.Buffers.Text.Base64.IsValid(encoded, out _))
                    throw Invalid(path, "valid base64 data");
                return;
            }
            schema = SelectObject(fields, schema, path.Length == 0 ? "arguments" : path);
            var properties = schema.GetObject("properties");
            foreach (var required in schema.GetArray("required"))
            {
                var name = JsonValues.GetText(required);
                if (!fields.ContainsKey(name)) throw Invalid(Field(path, name), null);
            }
            foreach (var (name, field) in fields)
            {
                var fieldPath = Field(path, name);
                if (properties[name] is JsonObject definition) Check(field, definition, fieldPath);
                else if (!schema.GetBoolean("additionalProperties", true))
                    throw Invalid(fieldPath, "a declared argument");
            }
        }
        else if (value is JsonArray items && schema["items"] is JsonObject itemSchema)
            for (var index = 0; index < items.Count; index++) Check(items[index], itemSchema, $"{path}[{index}]");
    }

    internal static bool Matches(JsonNode? value, string type) => type switch
    {
        "json" => value is null || value.GetValueKind() is
            JsonValueKind.Null or JsonValueKind.String or JsonValueKind.Number or
            JsonValueKind.True or JsonValueKind.False or JsonValueKind.Object or JsonValueKind.Array,
        "null" => value is null,
        "object" => value is JsonObject,
        "array" => value is JsonArray,
        "string" => value?.GetValueKind() == JsonValueKind.String,
        "boolean" => value?.GetValueKind() is JsonValueKind.True or JsonValueKind.False,
        "number" => value?.GetValueKind() == JsonValueKind.Number,
        "integer" => value?.GetValueKind() == JsonValueKind.Number &&
            decimal.TryParse(value.ToJsonString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var number) &&
            decimal.Truncate(number) == number,
        _ => true
    };

    private static string Field(string path, string field) => path.Length == 0 ? field : path + "." + field;

    internal static ToolFailure Invalid(string field, string? expected) => new(
        expected is null ? $"Missing required argument '{field}'." : $"Argument '{field}' must be {expected}.",
        "invalid_arguments", "arguments", "Use the argument names and types listed in the tool definition.",
        new() { ["field"] = field, ["expected"] = expected });
}
