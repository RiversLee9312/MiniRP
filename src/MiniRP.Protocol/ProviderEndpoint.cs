using System.Text.Json.Nodes;

namespace MiniRP.Protocol;

public sealed record ProviderEndpoint
{
    public WebUrl Url { get; }

    private ProviderEndpoint(WebUrl url) => Url = url;

    public static ProviderEndpoint? Parse(string text) => From(WebUrl.Parse(text));

    public static ProviderEndpoint? Read(JsonNode? value) => From(WebUrl.Read(value));

    private static ProviderEndpoint? From(WebUrl? url) =>
        url is not null && !url.Href.Contains('#') ? new(url) : null;
}
