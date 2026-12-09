using System.Text.Json.Nodes;

namespace MiniRP.Core;

internal static class PluginLicenses
{
    private sealed record LicenseProject(string Key, string Title, string Entry)
    {
        public JsonObject Row() => new() { ["key"] = Key, ["type"] = "page", ["title"] = Title, ["plugin"] = "base" };

        public JsonObject Page()
        {
            using var archive = OpenLicenseArchive();
            using var reader = new StreamReader(archive.GetEntry(Entry)!.Open());
            var rows = new JsonArray();
            var chunk = new System.Text.StringBuilder();
            void AddChunk()
            {
                rows.AddNode(new JsonObject { ["key"] = Key + "-" + rows.Count, ["plugin"] = "base",
                    ["type"] = "license-text", ["markdown"] = chunk.ToString() });
                chunk.Clear();
            }
            while (reader.ReadLine() is { } line)
            {
                chunk.AppendLine(line);
                if (chunk.Length >= 3000 && line.Length == 0 || chunk.Length >= 6000) AddChunk();
            }
            if (chunk.Length > 0) AddChunk();
            var page = Row();
            page["items"] = rows;
            return page;
        }
    }

    private static System.IO.Compression.ZipArchive OpenLicenseArchive() => new(
        typeof(PluginLicenses).Assembly.GetManifestResourceStream("MiniRP.BasePlugin.licenses")!);

    private static readonly Lazy<Dictionary<string, LicenseProject>> LicensePages = new(() =>
    {
        using var archive = OpenLicenseArchive();
        using var reader = new StreamReader(archive.GetEntry("index.json")!.Open());
        var pages = new Dictionary<string, LicenseProject>(StringComparer.Ordinal);
        foreach (var (name, entry) in JsonValues.ParseObject(reader.ReadToEnd()))
        {
            var key = "license-" + string.Concat(name.ToLowerInvariant().Select(c => char.IsAsciiLetterOrDigit(c) ? c : '-'));
            pages.Add(key, new(key, name, JsonValues.GetText(entry)));
        }
        return pages;
    });

    internal static JsonObject? Read(string key) => LicensePages.Value.TryGetValue(key, out var notice)
        ? notice.Page() : null;

    internal static IEnumerable<JsonObject> List() => LicensePages.Value.Values.Select(detail => detail.Row());
}
