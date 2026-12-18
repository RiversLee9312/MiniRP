using System.Text.Json.Nodes;

namespace MiniRP.Protocol;

public sealed record AssetUrl
{
    public string Type => "asset";
    public string Href { get; }

    private AssetUrl(string href) => Href = href;

    public static AssetUrl? Parse(string href)
    {
        const string prefix = "minirp://assets/";
        if (href.Length > prefix.Length + 150 + 1 + 240 || !href.StartsWith(prefix, StringComparison.Ordinal) ||
            href[prefix.Length..].Split('/') is not [var owner, var id] ||
            id.Length is 0 or > 240 || id[0] == '.' ||
            !id.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.') ||
            owner.Length > 150 || owner.Split('.') is { Length: < 2 } || owner.Split('.').Any(segment =>
                segment.Length is 0 or > 48 || !char.IsAsciiLetterLower(segment[0]) ||
                segment.Any(c => !char.IsAsciiLetterLower(c) && !char.IsAsciiDigit(c) && c != '_')))
            return null;
        return new(href);
    }

    public static AssetUrl? Read(JsonNode? value) => value is JsonObject { Count: 2 } url &&
        url["type"] is JsonValue discriminator && discriminator.TryGetValue<string>(out var type) && type == "asset" &&
        url["href"] is JsonValue address && address.TryGetValue<string>(out var href) ? Parse(href) : null;

    public JsonObject ToJson() => new() { ["type"] = Type, ["href"] = Href };
}
