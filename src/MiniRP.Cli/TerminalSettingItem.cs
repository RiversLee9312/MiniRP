using System.Text.Json.Nodes;
using MiniRP.Protocol;

namespace MiniRP.Cli;

internal sealed record TerminalSettingItem(JsonObject Source, TerminalSettingItem.Destination Opens)
{
    internal enum Destination { Page, Language, Providers, Models, Research, Plugins, Thoughts, FetchMode }

    public string Key => Source.GetString("key");
    public string Plugin => Source.GetString("plugin");

    public static TerminalSettingItem? Read(JsonObject source)
    {
        Destination? opens = source.GetString("type") switch
        {
            "page" => Destination.Page,
            "link" => Link(source.GetString("url")),
            "boolean" when source.GetString("binding") == "thoughts" => Destination.Thoughts,
            "choice" when source.GetString("binding") == "fetch" => Destination.FetchMode,
            _ => null
        };
        return opens is { } destination ? new(source, destination) : null;
    }

    private static Destination? Link(string url)
    {
        const string hook = "minirp://hooks/minirp.app/";
        const string action = "minirp://actions/minirp.app/hooks/";
        var key = url.StartsWith(hook, StringComparison.Ordinal) ? url[hook.Length..] :
            url.StartsWith(action, StringComparison.Ordinal) ? url[action.Length..] : "";
        return key switch
        {
            "language" => Destination.Language,
            "providers" => Destination.Providers,
            "models" => Destination.Models,
            "research-services" => Destination.Research,
            "plugins" => Destination.Plugins,
            _ => null
        };
    }

    public static string Title(JsonObject item, TerminalLanguage language, string fallback)
    {
        if (item.GetString("localizedTitle") is { Length: > 0 } localized) return localized;
        if (language.Find(item.GetString("label")) is { Length: > 0 } label) return label;
        var titles = item.GetObject("titles");
        for (var culture = language.Culture; culture.Name.Length > 0; culture = culture.Parent)
            if (titles.GetString(culture.Name) is { Length: > 0 } translated) return translated;
        return item.GetString("title", item.GetString(fallback));
    }
}
