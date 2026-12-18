using System.Text.Json.Nodes;

namespace MiniRP.Protocol;

public sealed record WebUrl
{
    public string Type => "web";
    public string Href { get; }

    private WebUrl(string href) => Href = href;

    public static WebUrl? Parse(string text)
    {
        if (text.Length is 0 or > 8192 || text.Any(c => char.IsControl(c) || char.IsWhiteSpace(c) || c == '\\') ||
            !Uri.TryCreate(text, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https") ||
            !text.StartsWith(uri.Scheme + "://", StringComparison.OrdinalIgnoreCase) ||
            uri.Host.Length == 0 || !uri.IsWellFormedOriginalString())
            return null;
        var authority = text.AsSpan((uri.Scheme.Length + 3)..);
        var end = authority.IndexOfAny('/', '?', '#');
        if ((end < 0 ? authority : authority[..end]).Contains('@')) return null;
        try
        {
            var host = uri.IdnHost;
            return new(host == uri.Host ? uri.AbsoluteUri : new UriBuilder(uri) { Host = host }.Uri.AbsoluteUri);
        }
        catch (UriFormatException) { return null; }
    }

    public static WebUrl? Read(JsonNode? value) => value is JsonObject { Count: 2 } url &&
        url["type"] is JsonValue discriminator && discriminator.TryGetValue<string>(out var type) && type == "web" &&
        url["href"] is JsonValue address && address.TryGetValue<string>(out var href) ? Parse(href) : null;

    public JsonObject ToJson() => new() { ["type"] = Type, ["href"] = Href };
}
