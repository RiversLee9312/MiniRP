using System.Text.Json.Nodes;

namespace MiniRP.Core;

internal static class PluginDevelopmentDocs
{
    internal const string Prefix = "minirp://assets/minirp.library/";
    internal const string Library = Prefix + "manual";
    internal const string Table = "knowledge";
    internal static readonly Dictionary<string, (string Name, string Mime)> SdkFiles = new(StringComparer.Ordinal)
    {
        ["sdk-runtime"] = ("index.js", "text/javascript"),
        ["schema"] = ("manifest.schema.json", "application/json"),
        ["sdk-package"] = ("package.json", "application/json"),
    };
    // Built once from docs/ and the shipped SDK. Each reader opens its own read-only view.
    private static readonly Lazy<byte[]> Manual = new(() =>
    {
        using var stream = typeof(PluginDevelopmentDocs).Assembly.GetManifestResourceStream("MiniRP.PluginDocs.manual.library")
            ?? throw new InvalidOperationException("Bundled manual is missing.");
        var bytes = new byte[checked((int)stream.Length)];
        stream.ReadExactly(bytes);
        return bytes;
    });

    internal static byte[] LibraryImage() => Manual.Value;

    internal static PluginRuntime.AssetContent Open(string url)
    {
        if (!url.StartsWith(Prefix, StringComparison.Ordinal)) throw new FileNotFoundException("Unknown manual Asset.");
        var id = url[Prefix.Length..].Split('#', 2)[0];
        using var library = LibraryDb.ReadImage(LibraryImage());
        library.Begin([Table], "readonly");
        var text = id == "manual"
            ? "# MiniRP manual\n\n" + string.Join("\n", Topics(library).Select(key => $"- [{key}]({Prefix}{key})"))
            : library.Get(Table, id)?["content"]?.GetValue<string>() ?? throw new FileNotFoundException("Unknown manual Asset.");
        library.Commit();
        var bytes = System.Text.Encoding.UTF8.GetBytes(text);
        var (name, mime) = SdkFiles.GetValueOrDefault(id, (id + ".md", "text/markdown"));
        return new(mime, bytes.Length, token => PluginRuntime.ReadBytes(bytes, token), Name: name);
    }

    // The Markdown landing page only needs the IDs, not every SDK file and chapter.
    private static IEnumerable<string> Topics(LibraryDb library)
    {
        var options = new JsonObject { ["keysOnly"] = true };
        while (library.Scan(Table, options) is { Count: > 0 } page)
        {
            foreach (var row in page) yield return row.GetString("key");
            options["afterKey"] = page[^1]?["key"]?.DeepClone();
            options["afterPrimaryKey"] = page[^1]?["primaryKey"]?.DeepClone();
        }
    }
}
