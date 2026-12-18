using System.Text.Json.Nodes;
using MiniRP.Protocol;

namespace MiniRP.Core;

internal static class SkillUrlValue
{
    internal static bool IsKind(string kind) => kind is "asset" or "path" or "container" or "skill" or "action" or "hook" or "web";

    internal static JsonObject Write(string href, string kind)
    {
        var url = new JsonObject { ["type"] = kind, ["href"] = href };
        _ = Read(url, kind);
        return url;
    }

    internal static string Read(JsonNode? value, string kind)
    {
        if (kind == "asset") return AssetUrlValue.Read(value);
        if (kind == "skill") return SkillUrl.Read(value);
        if (value is not JsonObject { Count: 2 } url || url.GetString("type") != kind ||
            url["href"] is not JsonValue address || !address.TryGetValue<string>(out var href) ||
            href.Length is 0 or > 8192 || href.Any(c => char.IsControl(c) || char.IsWhiteSpace(c) || c == '\\'))
            throw Invalid(kind);
        if (kind == "web") return WebUrl.Read(url) is { } web && web.Href == href ? href : throw Invalid(kind);
        if (kind is "action" or "hook")
        {
            if (kind == "hook") return href == PluginActions.Parse(href).Url ? href : throw Invalid(kind);
            var (owner, service) = PluginRpc.Parse(href);
            return href == $"minirp://actions/{owner}/{service}" ? href : throw Invalid(kind);
        }
        var family = kind switch { "path" => "files", "container" => "containers", _ => throw Invalid(kind) };
        if (!href.StartsWith($"minirp://{family}/", StringComparison.Ordinal)) throw Invalid(kind);
        var parts = PluginUrls.Route(href, family).Split('/');
        WorkspaceIds.Require(parts[0]);
        if (parts.Length == 1) return href;
        if (kind != "path" || parts.Length != 2) throw Invalid(kind);
        var path = Uri.UnescapeDataString(parts[1]);
        if (path.Length > 240 || Uri.EscapeDataString(path) != parts[1] || path.Length > 0 && path.Split('/').Any(segment =>
            segment is "" or "." or ".." || segment.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('.' or '_' or '-'))))
            throw Invalid(kind);
        return href;
    }

    internal static string ReadHttpEndpoint(JsonNode? value)
    {
        var href = Read(value, "web");
        if (href.Contains('#')) throw new ArgumentException("An HTTP endpoint cannot contain a fragment.");
        return href;
    }

    private static ArgumentException Invalid(string kind) => new($"Expected a canonical {kind} URL object.");
}
