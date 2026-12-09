using System.Collections.Concurrent;
using System.Text.Json.Nodes;

namespace MiniRP.Core;

internal sealed class WebPresentation
{
    private readonly ConcurrentDictionary<string, string> clients = new(StringComparer.Ordinal);
    private string[] locales = [];
    private readonly object gate = new();

    public string SetLocale(string client, string? requested)
    {
        var locale = AgentLanguage.Normalize(requested) ?? AgentLanguage.Default;
        lock (gate)
        {
            clients[client] = locale;
            UpdateLocales();
        }
        return locale;
    }

    public void Disconnect(string client)
    {
        lock (gate)
        {
            if (clients.TryRemove(client, out _)) UpdateLocales();
        }
    }

    public string? LocaleFor(string? client) => client is not null && clients.TryGetValue(client, out var locale) ? locale : null;
    public bool HasLocales => Volatile.Read(ref locales).Length > 0;

    private void UpdateLocales() => Volatile.Write(ref locales,
        clients.Values.Distinct(StringComparer.OrdinalIgnoreCase).ToArray());

    public void AddLocales(JsonObject item, Func<string, JsonObject> project)
    {
        var variants = item["display_locales"] as JsonObject;
        foreach (var locale in Volatile.Read(ref locales))
        {
            var key = locale.ToLowerInvariant();
            var fields = project(locale);
            if ((variants ??= new())[key] is JsonObject earlier)
                foreach (var field in fields) earlier[field.Key] = JsonValues.Clone(field.Value);
            else variants[key] = fields;
        }
        if (variants is { Parent: null }) item["display_locales"] = variants;
    }

    public static void Address(JsonObject item, string? client, string? locale)
    {
        if (client is null) return;
        item["web_client"] = client;
        item["web_locale"] = locale;
    }
}
