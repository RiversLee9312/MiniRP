namespace MiniRP.Core;

internal static class PluginDevelopmentDocs
{
    internal const string Prefix = "minirp://assets/minirp.library/";
    internal const string Library = Prefix + "manual";
    internal static readonly Dictionary<string, (string Name, string Mime)> SdkFiles = new(StringComparer.Ordinal)
    {
        ["sdk-types"] = ("index.d.ts", "text/typescript"),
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
        library.Begin(["topics", "index"], "readonly");
        var text = id == "manual"
            ? "# MiniRP manual\n\n" + string.Join("\n", library.Get("index", "root")!.AsArray()
                .Select(item => $"- [{item.GetString("key")}]({AssetUrlValue.Read(item?["assetUrl"])})"))
            : library.Get("topics", id)?["text"]?.GetValue<string>() ?? throw new FileNotFoundException("Unknown manual Asset.");
        library.Commit();
        var bytes = System.Text.Encoding.UTF8.GetBytes(text);
        var (name, mime) = SdkFiles.GetValueOrDefault(id, (id + ".md", "text/markdown"));
        return new(mime, bytes.Length, token => PluginRuntime.ReadBytes(bytes, token), Name: name);
    }
}
