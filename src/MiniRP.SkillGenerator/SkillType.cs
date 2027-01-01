using System.Text.Json.Nodes;
using System.Xml.Linq;
using Microsoft.CodeAnalysis;
using MiniRP.Core;
using static MiniRP.SkillGenerator.SkillGenerator;

namespace MiniRP.SkillGenerator;

// Keep the public type names next to the validated wire schema. Only declarations
// reachable from an authorized member will be included in the reader's Library.
internal sealed record SkillType(string Name, JsonObject? Declaration = null, params SkillType[] Dependencies)
{
    private const string OwnerPlaceholder = "$nativeSkillOwner$";
    private string? ImportedId { get; init; }

    internal static string LocalId(INamedTypeSymbol symbol) => $"{OwnerPlaceholder}.{symbol.Name}";

    internal static SkillType Reference(string id, params SkillType[] arguments) =>
        new(arguments.Length == 0 ? id : $"{id}<{string.Join(", ", arguments.Select(t => t.Name))}>", null, arguments)
        {
            ImportedId = id
        };

    internal static SkillType Record(INamedTypeSymbol symbol, IEnumerable<(string Key, SkillType Type, bool Optional)> members)
    {
        var fields = new JsonObject();
        var dependencies = new List<SkillType>();
        var comments = Comments(symbol);
        foreach (var (name, type, optional) in members)
        {
            dependencies.Add(type);
            var description = comments?.Elements("param").FirstOrDefault(element =>
                Camel(element.Attribute("name")?.Value ?? "") == name)?.Value.Trim();
            fields[name] = new JsonObject
            {
                ["static"] = false, ["optional"] = optional, ["readonly"] = false, ["type"] = type.Name,
                ["desc"] = Text(description, $"{Words(name)} of the {Words(symbol.Name).ToLowerInvariant()}.")
            };
        }
        var declaration = Interface(symbol);
        declaration["fields"] = fields;
        return new(LocalId(symbol), declaration, dependencies.ToArray());
    }

    internal static SkillType Union(INamedTypeSymbol symbol, SkillType[] branches)
    {
        var declaration = Interface(symbol);
        declaration["kind"] = "alias";
        declaration.Remove("fields");
        declaration.Remove("methods");
        declaration["type"] = string.Join(" | ", branches.Select(branch => branch.Name));
        return new(LocalId(symbol), declaration, branches);
    }

    internal static JsonObject Interface(INamedTypeSymbol symbol) => new()
    {
        ["id"] = LocalId(symbol), ["kind"] = "interface", ["methods"] = new JsonObject(), ["fields"] = new JsonObject(),
        ["desc"] = Text(Comments(symbol)?.Element("summary")?.Value, Words(symbol.Name) + ".")
    };

    internal static JsonObject ControllerMethod(IMethodSymbol method, SkillType? input, SkillType result)
    {
        var name = Camel(method.Name);
        var comments = Comments(method);
        var arguments = new JsonArray();
        if (input is not null)
            arguments.Add(new JsonObject
            {
                ["name"] = "input", ["type"] = input.Name, ["optional"] = false,
                ["desc"] = Text(comments?.Element("param")?.Value, $"Input for {name}.")
            });
        var example = $"await task.controller.{name}({(input is null ? "" : "input")})";
        return new()
        {
            ["static"] = false, ["arguments"] = arguments,
            ["result"] = new JsonObject
            {
                ["type"] = $"Promise<{result.Name}>",
                ["desc"] = Text(comments?.Element("returns")?.Value, $"Completion of {name}.")
            },
            ["desc"] = Text(comments?.Element("summary")?.Value, Words(method.Name) + " on this task."),
            ["example"] = new JsonObject { ["codemode"] = example, ["plugin"] = example }
        };
    }

    internal static string Describe(string member, SkillType? input, SkillType result)
    {
        var exports = new JsonObject();
        var imports = new SortedSet<string>(StringComparer.Ordinal);
        void Visit(SkillType type)
        {
            if (type.ImportedId is { } id) imports.Add(id);
            if (type.Declaration is { } declaration)
            {
                if (exports[type.Name] is { } previous)
                {
                    if (!JsonNode.DeepEquals(previous, declaration))
                        throw new InvalidDataException($"Conflicting public type name {type.Name} in {member}.");
                    return;
                }
                exports.Add(type.Name, declaration.DeepClone());
            }
            foreach (var dependency in type.Dependencies) Visit(dependency);
        }
        if (input is not null) Visit(input);
        Visit(result);
        var record = new JsonObject
        {
            ["input"] = input?.Name, ["result"] = result.Name, ["types"] = exports,
            ["imports"] = new JsonArray(imports.Select(id => (JsonNode?)JsonValue.Create(id)).ToArray())
        };
        return $"{Quote(member)} => JsonNode.Parse({Quote(record.ToJsonString())}.Replace({Quote(OwnerPlaceholder)}, owner, StringComparison.Ordinal))!.AsObject()";
    }

    private static XElement? Comments(ISymbol symbol)
    {
        var xml = symbol.GetDocumentationCommentXml();
        if (string.IsNullOrWhiteSpace(xml)) return null;
        try { return XElement.Parse(xml); }
        catch (System.Xml.XmlException) { return null; }
    }

    private static string Words(string identifier) =>
        System.Text.Json.JsonNamingPolicy.SnakeCaseLower.ConvertName(identifier).Replace('_', ' ') is { Length: > 0 } words
            ? char.ToUpperInvariant(words[0]) + words[1..] : identifier;
    private static string Text(string? text, string fallback) => string.IsNullOrWhiteSpace(text) ? fallback : text.Trim();
}
