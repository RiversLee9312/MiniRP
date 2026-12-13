using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace MiniRP.Core;

internal static class ToolArguments
{
    internal static void Validate(JsonObject arguments, JsonObject schema) => Check(arguments, schema, "");

    internal static void ValidateResult(JsonNode? value, JsonObject schema) => Check(value, schema, "result");

    private static void Check(JsonNode? value, JsonObject schema, string path)
    {
        if (schema["type"] is JsonArray alternatives)
        {
            if (!alternatives.Any(type => Matches(value, JsonValues.GetText(type))))
                throw Invalid(path, string.Join(" or ", alternatives.Select(option => JsonValues.GetText(option))));
        }
        else if (schema.GetString("type") is { Length: > 0 } type && !Matches(value, type))
            throw Invalid(path, type);

        if (value is JsonObject fields)
        {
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

    private static bool Matches(JsonNode? value, string type) => type switch
    {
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
