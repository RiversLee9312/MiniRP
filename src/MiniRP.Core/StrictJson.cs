using System.Text.Json;
using System.Text.Json.Nodes;

namespace MiniRP.Core;

internal static class StrictJson
{
    internal static JsonNode? Parse(Stream stream) => Validate(JsonNode.Parse(stream));

    internal static JsonNode? Parse(string json) => Validate(JsonNode.Parse(json));

    internal static JsonNode? Parse(ReadOnlySpan<byte> utf8)
    {
        // Legacy manifests written by AtomicFile include the UTF-8 preamble.
        var preamble = System.Text.Encoding.UTF8.Preamble;
        if (utf8.StartsWith(preamble)) utf8 = utf8[preamble.Length..];
        return Validate(JsonNode.Parse(utf8));
    }

    private static JsonNode? Validate(JsonNode? value)
    {
        // Materialize all dictionaries before display or execution. JsonDocument's duplicate
        // validator initializes a cryptographic hash seed through OpenSSL on Linux-bionic.
        try { ValidateProperties(value); }
        catch (ArgumentException error) { throw new JsonException("JSON properties must have unique names within each object.", error); }
        return value;
    }

    private static void ValidateProperties(JsonNode? value)
    {
        if (value is JsonObject obj)
            foreach (var property in obj) ValidateProperties(property.Value);
        else if (value is JsonArray array)
            foreach (var item in array) ValidateProperties(item);
    }
}
