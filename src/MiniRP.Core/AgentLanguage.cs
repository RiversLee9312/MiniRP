using System.Text.Json.Nodes;

namespace MiniRP.Core;

internal static class AgentLanguage
{
    public const string Default = "en";
    private static readonly Lazy<JsonObject> SkillNames = new(() => ReadLabels("AgentSkillNames"));

    public static string? Normalize(string? locale) => locale is not null && PluginManifestLocalization.ValidLocale(locale)
        ? locale : null;

    public static string SkillName(string id, string locale) =>
        Localized(SkillNames.Value.GetObject(id switch
        {
            "Search" or "search" or "web-research" => "search",
            "SearchFull" or "search-full" or "research" or "direct-research" => "search-full",
            "Assets" or "assets" or "asset_storage" or "view_asset" or "edit_asset" => "assets",
            "Subagents" or "subagents" or "base-plugin-development" or "plugin-development" or "subagent" => "subagents",
            "PluginDev" or "plugin-dev" or "base-plugin-project" or "plugin-project" or "project_assets" => "plugin-dev",
            "WorldState" or "world-state" => "world-state",
            "PresetEditing" or "preset-editing" => "preset-editing",
            "CodeMode" or "codemode" => "codemode",
            "read-page" => "BrowserFetchWorkflow",
            "read-search" => "BrowserSearchWorkflow",
            "Communications" => "communications",
            "containerFS" => "ContainerFS",
            "agents" => "Agents",
            "Workspace" => "container",
            "Curl" => "curl",
            "FFmpeg" => "ffmpeg",
            "FFprobe" => "ffprobe",
            _ => BuiltInSkillIds.Current(id)
        }), locale, id);

    internal static string Localized(JsonObject names, string? locale, string fallback = "")
    {
        if (Normalize(locale)?.ToLowerInvariant() is { } tag && BundledLocale.SupportsRequestedScript(tag))
        {
            foreach (var candidate in PluginManifestLocalization.Parents(tag))
                if (names.GetString(candidate) is { Length: > 0 } title) return title;
            if (PlatformLocaleAlias(tag) is { } alias && names.GetString(alias) is { Length: > 0 } platformTitle)
                return platformTitle;
        }
        return names.GetString(Default, fallback);
    }

    internal static string? PlatformLocaleAlias(string locale)
    {
        var parts = locale.ToLowerInvariant().Split('-');
        if (parts[0] != "zh") return parts[0] switch
        {
            "pt" => "pt-br", "iw" => "he", "in" => "id", "no" => "nb", "tl" => "fil", _ => null
        };
        // Skip any extended language identifiers before the script or region.
        var index = 1;
        while (index < parts.Length && parts[index].Length == 3 && char.IsAsciiLetter(parts[index][0])) index++;
        return index < parts.Length && parts[index] is "hant" or "tw" or "hk" or "mo" ? "zh-hant" : "zh-hans";
    }

    internal static JsonObject ReadLabels(string file)
    {
        using var stream = typeof(AgentLanguage).Assembly.GetManifestResourceStream($"MiniRP.{file}.json")
            ?? throw new InvalidOperationException("Bundled display labels are missing.");
        return JsonNode.Parse(stream) as JsonObject ?? throw new InvalidOperationException("Invalid bundled display labels.");
    }
}
