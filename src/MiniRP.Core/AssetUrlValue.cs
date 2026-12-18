using System.Text.Json.Nodes;
using MiniRP.Protocol;

namespace MiniRP.Core;

internal static class AssetUrlValue
{
    internal static JsonObject Write(string href) => AssetUrl.Parse(href)?.ToJson() ??
        throw new ArgumentException("Invalid Asset URL.");

    internal static string Read(JsonNode? value) => AssetUrl.Read(value)?.Href ??
        throw new ArgumentException("Expected a canonical Asset URL object.");

    internal static string RequireHref(string href) => AssetUrl.Parse(href)?.Href ??
        throw new ArgumentException("Invalid Asset URL.");
}
