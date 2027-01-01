using System.Text.Json.Nodes;

namespace MiniRP.Core;

internal static class SkillUrl
{
    internal static JsonObject Write(string href) => new() { ["type"] = "skill", ["href"] = href };

    internal static JsonObject Schema() => new()
    {
        ["type"] = "object",
        ["properties"] = new JsonObject
        {
            ["type"] = new JsonObject { ["type"] = "string", ["const"] = "skill" },
            ["href"] = new JsonObject { ["type"] = "string" }
        },
        ["required"] = new JsonArray("type", "href"),
        ["additionalProperties"] = false
    };

    internal static string ReadTarget(JsonNode? value)
    {
        if (value is JsonValue symbol && symbol.TryGetValue<string>(out var name) && SkillNaming.Skill(name)) return name;
        return Read(value);
    }

    private static string Href(JsonNode? value)
    {
        if (value is not JsonObject { Count: 2 } url || url.GetString("type") != "skill" ||
            url["href"] is not JsonValue hrefNode || !hrefNode.TryGetValue<string>(out var href))
            throw new ArgumentException("Expected a Skill URL object from api.Skills.list().");
        return href;
    }

    internal static string Read(JsonNode? value)
    {
        var href = Href(value);
        _ = Parse(href);
        return href;
    }

    internal static (string Package, string Name) ReadAddress(JsonNode? value) => Parse(Href(value));

    internal static (string Package, string Name) Parse(string href)
    {
        if (!href.StartsWith("minirp://skills/", StringComparison.Ordinal) ||
            PluginUrls.Route(href, "skills").Split('/') is not [var owner, var id] || !SkillNaming.Skill(id))
            throw new ArgumentException("Expected a Skill URL object from api.Skills.list().");
        try { PluginPackage.PackageIdentifier(owner, allowReserved: true); }
        catch (InvalidDataException)
        {
            throw new ArgumentException("Expected a Skill URL object from api.Skills.list().");
        }
        return (owner, id);
    }
}
