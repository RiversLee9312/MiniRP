using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace MiniRP.Core;

// The explicit JSON-schema subset accepted by declarative Library record
// rules. Unsupported keywords are rejected when a host declares a policy
// instead of being silently ignored during validation.
internal static class LibraryRecordSchema
{
    private static readonly ConcurrentDictionary<string, Regex> Patterns = new(StringComparer.Ordinal);
    private static readonly HashSet<string> Types = new(StringComparer.Ordinal)
    {
        "null", "boolean", "object", "array", "string", "number", "integer"
    };
    private static readonly HashSet<string> Formats = new(StringComparer.Ordinal)
    {
        "typed-url", "blob", "buffer", "bytes", "uuid", "date"
    };

    internal static void ValidateSchema(JsonObject schema)
    {
        ArgumentNullException.ThrowIfNull(schema);
        if (schema.Count == 0)
            throw new ArgumentException("A record schema must declare validation constraints.");
        ValidateSchemaNode(schema, "$");
    }

    internal static void Validate(JsonNode? value, JsonObject schema, string store)
    {
        try { ValidateValue(value, schema, "$"); }
        catch (ArgumentException error)
        {
            throw new ArgumentException($"Invalid record for store '{store}': {error.Message}", error);
        }
    }

    private static void ValidateSchemaNode(JsonObject schema, string path)
    {
        foreach (var (keyword, node) in schema)
        {
            var keywordPath = path + "." + keyword;
            switch (keyword)
            {
                case "$schema":
                case "$id":
                case "title":
                case "description":
                    RequireString(node, keywordPath);
                    break;
                case "default":
                    break;
                case "examples":
                    if (node is not JsonArray) throw InvalidSchema(keywordPath, "an array");
                    break;
                case "deprecated":
                case "readOnly":
                case "writeOnly":
                    RequireBoolean(node, keywordPath);
                    break;
                case "type":
                    ValidateType(node, keywordPath);
                    break;
                case "const":
                    break;
                case "enum":
                    if (node is not JsonArray { Count: > 0 }) throw InvalidSchema(keywordPath, "a non-empty array");
                    break;
                case "properties":
                    if (node is not JsonObject properties) throw InvalidSchema(keywordPath, "an object of schemas");
                    foreach (var (name, child) in properties)
                    {
                        if (name.Length == 0 || name.Contains('\0'))
                            throw new ArgumentException($"Invalid record property name at {keywordPath}.");
                        if (child is not JsonObject childSchema)
                            throw InvalidSchema(keywordPath + "." + name, "a schema object");
                        ValidateSchemaNode(childSchema, keywordPath + "." + name);
                    }
                    break;
                case "required":
                    ValidateStringArray(node, keywordPath);
                    break;
                case "additionalProperties":
                    if (node is JsonValue value && value.TryGetValue<bool>(out _)) break;
                    if (node is JsonObject additional) { ValidateSchemaNode(additional, keywordPath); break; }
                    throw InvalidSchema(keywordPath, "a boolean or schema object");
                case "items":
                    if (node is not JsonObject items) throw InvalidSchema(keywordPath, "a schema object");
                    ValidateSchemaNode(items, keywordPath);
                    break;
                case "minItems":
                case "maxItems":
                case "minProperties":
                case "maxProperties":
                case "minLength":
                case "maxLength":
                    RequireNonNegativeInteger(node, keywordPath);
                    break;
                case "uniqueItems":
                    RequireBoolean(node, keywordPath);
                    break;
                case "pattern":
                    var pattern = RequireString(node, keywordPath);
                    _ = Pattern(pattern, keywordPath);
                    break;
                case "minimum":
                case "maximum":
                case "exclusiveMinimum":
                case "exclusiveMaximum":
                    _ = RequireFiniteNumber(node, keywordPath);
                    break;
                case "multipleOf":
                    if (RequireFiniteNumber(node, keywordPath) <= 0) throw InvalidSchema(keywordPath, "a positive number");
                    break;
                case "oneOf":
                case "anyOf":
                case "allOf":
                    if (node is not JsonArray { Count: > 0 } alternatives)
                        throw InvalidSchema(keywordPath, "a non-empty array of schemas");
                    for (var i = 0; i < alternatives.Count; i++)
                    {
                        if (alternatives[i] is not JsonObject alternative)
                            throw InvalidSchema($"{keywordPath}[{i}]", "a schema object");
                        ValidateSchemaNode(alternative, $"{keywordPath}[{i}]");
                    }
                    break;
                case "not":
                    if (node is not JsonObject negated) throw InvalidSchema(keywordPath, "a schema object");
                    ValidateSchemaNode(negated, keywordPath);
                    break;
                case "format":
                    var format = RequireString(node, keywordPath);
                    if (!Formats.Contains(format)) throw InvalidSchema(keywordPath, "a supported record format");
                    break;
                case "kind":
                    RequireString(node, keywordPath);
                    break;
                default:
                    throw new ArgumentException($"Unsupported record schema keyword '{keyword}' at {path}.");
            }
        }
        if (schema.GetString("format") == "typed-url")
        {
            var kind = schema.GetString("kind");
            if (!SkillUrlValue.IsKind(kind))
                throw new ArgumentException($"A typed-url schema at {path} needs a supported kind.");
        }
        else if (schema.ContainsKey("kind"))
        {
            throw new ArgumentException($"A record schema at {path} uses kind without format \"typed-url\".");
        }
        ValidateBounds(schema, path);
    }

    private static void ValidateBounds(JsonObject schema, string path)
    {
        var minimum = OptionalNumber(schema["minimum"]);
        var maximum = OptionalNumber(schema["maximum"]);
        if (minimum is not null && maximum is not null && minimum > maximum)
            throw new ArgumentException($"A record schema at {path} has minimum greater than maximum.");
        var minLength = OptionalInt(schema["minLength"]);
        var maxLength = OptionalInt(schema["maxLength"]);
        if (minLength is not null && maxLength is not null && minLength > maxLength)
            throw new ArgumentException($"A record schema at {path} has minLength greater than maxLength.");
        var minItems = OptionalInt(schema["minItems"]);
        var maxItems = OptionalInt(schema["maxItems"]);
        if (minItems is not null && maxItems is not null && minItems > maxItems)
            throw new ArgumentException($"A record schema at {path} has minItems greater than maxItems.");
        var minProperties = OptionalInt(schema["minProperties"]);
        var maxProperties = OptionalInt(schema["maxProperties"]);
        if (minProperties is not null && maxProperties is not null && minProperties > maxProperties)
            throw new ArgumentException($"A record schema at {path} has minProperties greater than maxProperties.");
    }

    private static void ValidateType(JsonNode? node, string path)
    {
        if (node is JsonValue value && value.TryGetValue<string>(out var single))
        {
            if (!Types.Contains(single)) throw InvalidSchema(path, "a supported JSON type");
            return;
        }
        if (node is JsonArray array && array.Count > 0)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var item in array)
            {
                if (item is not JsonValue itemValue || !itemValue.TryGetValue<string>(out var type) || !Types.Contains(type))
                    throw InvalidSchema(path, "supported JSON type names");
                if (!seen.Add(type)) throw InvalidSchema(path, "distinct JSON type names");
            }
            return;
        }
        throw InvalidSchema(path, "a type name or non-empty array of type names");
    }

    private static void ValidateStringArray(JsonNode? node, string path)
    {
        if (node is not JsonArray array) throw InvalidSchema(path, "an array of property names");
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in array)
        {
            if (item is not JsonValue value || !value.TryGetValue<string>(out var name) || name.Length == 0 ||
                name.Contains('\0') || !seen.Add(name))
                throw InvalidSchema(path, "distinct non-empty property names");
        }
    }

    private static string RequireString(JsonNode? node, string path)
    {
        if (node is JsonValue value && value.TryGetValue<string>(out var text)) return text;
        throw InvalidSchema(path, "a string");
    }

    private static void RequireBoolean(JsonNode? node, string path)
    {
        if (node is JsonValue value && value.TryGetValue<bool>(out _)) return;
        throw InvalidSchema(path, "a boolean");
    }

    private static void RequireNonNegativeInteger(JsonNode? node, string path)
    {
        if (TryInteger(node, out var number) && number >= 0) return;
        throw InvalidSchema(path, "a non-negative integer");
    }

    private static bool TryInteger(JsonNode? node, out int number)
    {
        number = 0;
        return node is JsonValue && int.TryParse(node.ToJsonString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out number);
    }

    private static double RequireFiniteNumber(JsonNode? node, string path)
    {
        if (node is not JsonValue) throw InvalidSchema(path, "a finite number");
        if (double.TryParse(node.ToJsonString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var number) &&
            double.IsFinite(number)) return number;
        throw InvalidSchema(path, "a finite number");
    }

    private static double? OptionalNumber(JsonNode? node) =>
        node is null ? null : RequireFiniteNumber(node, "$");

    private static int? OptionalInt(JsonNode? node) =>
        node is null ? null : TryInteger(node, out var value) && value >= 0 ? value : throw InvalidSchema("$", "a non-negative integer");

    private static int IntValue(JsonNode node, string path)
    {
        if (TryInteger(node, out var result)) return result;
        throw Invalid(path, "an integer constraint");
    }

    private static Regex Pattern(string pattern, string path)
    {
        if (Patterns.TryGetValue(pattern, out var cached)) return cached;
        try
        {
            var compiled = new Regex(pattern, RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
            return Patterns.GetOrAdd(pattern, compiled);
        }
        catch (ArgumentException error)
        {
            throw new ArgumentException($"Invalid regular expression at {path}.", error);
        }
    }

    private static void ValidateValue(JsonNode? value, JsonObject schema, string path)
    {
        if (schema["type"] is { } typeNode && !MatchesTypeSpec(value, typeNode))
            throw Invalid(path, DescribeTypes(typeNode));
        if (schema.ContainsKey("const") && !JsonNode.DeepEquals(schema["const"], value))
            throw Invalid(path, schema["const"]?.ToJsonString() ?? "null");
        if (schema["enum"] is JsonArray choices && !choices.Any(choice => JsonNode.DeepEquals(choice, value)))
            throw Invalid(path, "one of the declared values");

        if (schema.GetString("format") is { Length: > 0 } format)
            ValidateFormat(value, schema, format, path);

        if (value is JsonObject obj)
        {
            var properties = schema["properties"] as JsonObject;
            if (schema["required"] is JsonArray required)
                foreach (var item in required)
                {
                    var name = item!.GetValue<string>();
                    if (!obj.ContainsKey(name)) throw Invalid(Field(path, name), "present");
                }
            if (properties is not null)
                foreach (var (name, child) in properties)
                {
                    if (!obj.TryGetPropertyValue(name, out var childValue)) continue;
                    if (child is not JsonObject childSchema) continue;
                    ValidateValue(childValue, childSchema, Field(path, name));
                }
            if (schema["additionalProperties"] is { } additional)
            {
                foreach (var (name, childValue) in obj)
                {
                    if (properties is not null && properties.ContainsKey(name)) continue;
                    if (additional is JsonObject additionalSchema)
                        ValidateValue(childValue, additionalSchema, Field(path, name));
                    else if (additional is JsonValue flag && flag.TryGetValue<bool>(out var allowed) && !allowed)
                        throw Invalid(Field(path, name), "a declared property");
                }
            }
            if (schema["minProperties"] is { } minProperties && obj.Count < IntValue(minProperties, path))
                throw Invalid(path, $"at least {minProperties} properties");
            if (schema["maxProperties"] is { } maxProperties && obj.Count > IntValue(maxProperties, path))
                throw Invalid(path, $"at most {maxProperties} properties");
        }
        else if (value is JsonArray array)
        {
            if (schema["items"] is JsonObject itemSchema)
                for (var i = 0; i < array.Count; i++)
                    ValidateValue(array[i], itemSchema, $"{path}[{i}]");
            if (schema["minItems"] is { } minItems && array.Count < IntValue(minItems, path))
                throw Invalid(path, $"at least {minItems} items");
            if (schema["maxItems"] is { } maxItems && array.Count > IntValue(maxItems, path))
                throw Invalid(path, $"at most {maxItems} items");
            if (schema.GetBoolean("uniqueItems"))
                for (var i = 0; i < array.Count; i++)
                    for (var j = i + 1; j < array.Count; j++)
                        if (JsonNode.DeepEquals(array[i], array[j]))
                            throw Invalid($"{path}[{j}]", "unique");
        }
        else if (value is JsonValue scalar && scalar.TryGetValue<string>(out var text))
        {
            if (schema["minLength"] is { } minLength && text.Length < IntValue(minLength, path))
                throw Invalid(path, $"at least {minLength} characters");
            if (schema["maxLength"] is { } maxLength && text.Length > IntValue(maxLength, path))
                throw Invalid(path, $"at most {maxLength} characters");
            if (schema["pattern"] is { } patternNode && patternNode is JsonValue patternValue &&
                patternValue.TryGetValue<string>(out var pattern))
            {
                try
                {
                    if (!Pattern(pattern, path).IsMatch(text)) throw Invalid(path, $"matching pattern {pattern}");
                }
                catch (RegexMatchTimeoutException)
                {
                    throw Invalid(path, "matchable within the pattern time limit");
                }
            }
        }
        else if (value is JsonValue number && value.GetValueKind() == JsonValueKind.Number)
        {
            if (!decimal.TryParse(value.ToJsonString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed))
                throw Invalid(path, "a finite number");
            if (schema["minimum"] is { } minimum && parsed < DecimalValue(minimum, path))
                throw Invalid(path, $"at least {minimum}");
            if (schema["maximum"] is { } maximum && parsed > DecimalValue(maximum, path))
                throw Invalid(path, $"at most {maximum}");
            if (schema["exclusiveMinimum"] is { } exclusiveMin && parsed <= DecimalValue(exclusiveMin, path))
                throw Invalid(path, $"greater than {exclusiveMin}");
            if (schema["exclusiveMaximum"] is { } exclusiveMax && parsed >= DecimalValue(exclusiveMax, path))
                throw Invalid(path, $"less than {exclusiveMax}");
            if (schema["multipleOf"] is { } multiple && parsed % DecimalValue(multiple, path) != 0)
                throw Invalid(path, $"a multiple of {multiple}");
        }

        if (schema["allOf"] is JsonArray allOf)
            foreach (var alternative in allOf.OfType<JsonObject>())
                ValidateValue(value, alternative, path);
        if (schema["anyOf"] is JsonArray anyOf)
        {
            if (!MatchesAny(value, anyOf, path))
                throw Invalid(path, "any allowed variant");
        }
        if (schema["oneOf"] is JsonArray oneOf)
        {
            var matches = oneOf.OfType<JsonObject>().Count(alternative => Matches(value, alternative, path));
            if (matches != 1) throw Invalid(path, "exactly one allowed variant");
        }
        if (schema["not"] is JsonObject not)
            if (Matches(value, not, path)) throw Invalid(path, "a value outside the excluded schema");
    }

    private static bool MatchesAny(JsonNode? value, JsonArray alternatives, string path) =>
        alternatives.OfType<JsonObject>().Any(alternative => Matches(value, alternative, path));

    private static bool Matches(JsonNode? value, JsonObject schema, string path)
    {
        try { ValidateValue(value, schema, path); return true; }
        catch (ArgumentException) { return false; }
    }

    private static void ValidateFormat(JsonNode? value, JsonObject schema, string format, string path)
    {
        switch (format)
        {
            case "typed-url":
                try { _ = SkillUrlValue.Read(value, schema.GetString("kind")); }
                catch (Exception error) when (error is ArgumentException or InvalidDataException or UriFormatException)
                { throw Invalid(path, "a canonical " + schema.GetString("kind") + " URL"); }
                break;
            case "blob":
            case "buffer":
            case "bytes":
                if (value is not JsonObject binary || binary.GetString("$minirpBinary") != format ||
                    binary.Count != (format == "blob" ? 3 : 2) ||
                    !IsString(binary["base64"]) || format == "blob" &&
                    (!IsString(binary["type"]) || binary.GetString("type").Any(c => c is < ' ' or > '~')))
                    throw Invalid(path, format);
                var encoded = binary.GetString("base64");
                if (encoded.Any(char.IsWhiteSpace) || !System.Buffers.Text.Base64.IsValid(encoded, out _))
                    throw Invalid(path, "valid base64 data");
                break;
            case "uuid":
                if (value is not JsonValue uuid || !uuid.TryGetValue<string>(out var id) || !WorkspaceIds.IsValid(id))
                    throw Invalid(path, "a UUID");
                break;
            case "date":
                if (value is not JsonValue day || !day.TryGetValue<string>(out var text) ||
                    !DateOnly.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _))
                    throw Invalid(path, "Provide a date in YYYY-MM-DD format.");
                break;
        }
    }

    private static bool IsString(JsonNode? node) =>
        node is JsonValue value && value.TryGetValue<string>(out _);

    private static bool MatchesTypeSpec(JsonNode? value, JsonNode typeNode)
    {
        if (typeNode is JsonValue single && single.TryGetValue<string>(out var type))
            return MatchesType(value, type);
        if (typeNode is JsonArray array)
            return array.Any(item => item is JsonValue itemValue &&
                itemValue.TryGetValue<string>(out var type) && MatchesType(value, type));
        return false;
    }

    private static string DescribeTypes(JsonNode typeNode) =>
        typeNode is JsonArray array ? string.Join(" or ", array.Select(item => item?.ToJsonString())) :
        typeNode.ToJsonString();

    private static bool MatchesType(JsonNode? value, string type) => type switch
    {
        "null" => value is null,
        "boolean" => value?.GetValueKind() is JsonValueKind.True or JsonValueKind.False,
        "object" => value is JsonObject,
        "array" => value is JsonArray,
        "string" => value?.GetValueKind() == JsonValueKind.String,
        "number" => value?.GetValueKind() == JsonValueKind.Number,
        "integer" => value?.GetValueKind() == JsonValueKind.Number &&
            decimal.TryParse(value.ToJsonString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var number) &&
            decimal.Truncate(number) == number,
        _ => false
    };

    private static decimal DecimalValue(JsonNode node, string path)
    {
        if (decimal.TryParse(node.ToJsonString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var result))
            return result;
        throw Invalid(path, "a decimal constraint");
    }

    private static string Field(string path, string name) => path == "$" ? "$." + name : path + "." + name;

    private static ArgumentException Invalid(string path, string expected) =>
        new($"{path} must be {expected}.");

    private static ArgumentException InvalidSchema(string path, string expected) =>
        new($"Record schema at {path} must be {expected}.");
}
