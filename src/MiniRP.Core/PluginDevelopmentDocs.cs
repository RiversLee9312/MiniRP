using System.Text.Json.Nodes;

namespace MiniRP.Core;

internal static class PluginDevelopmentDocs
{
    internal const string Prefix = "minirp://assets/minirp.library/";
    internal const string Library = Prefix + "manual";
    private const string SdkGuide = """
        # Bundled MiniRP plugin SDK

        Use TypeScript in index.ts or an index.mts module. The plugin-dev tools compile the draft to JavaScript
        for debugging and signing. Use .js or .mjs in relative imports. Type checking is a separate development step.

        Use these files from the running app when you need types, a manifest template or SDK helpers.
        - [TypeScript declarations](minirp://assets/minirp.library/sdk-types)
        - [JavaScript helpers](minirp://assets/minirp.library/sdk-runtime)
        - [Manifest JSON Schema](minirp://assets/minirp.library/schema)
        - [Local SDK package metadata](minirp://assets/minirp.library/sdk-package)

        If your plugin uses helpers, use containerFS.getFile with create:true and sdk-runtime as source at lib/minirp-sdk.mjs.
        With an .mjs entry, import the helpers from ./lib/minirp-sdk.mjs. The bundled module has no external dependencies.
        For an optional local TypeScript check, use container export_asset to write the files as index.d.ts, index.js,
        manifest.schema.json and package.json in the same SDK directory inside your project. Keep the type-checking files outside the plugin draft.
        """;
    private static readonly Dictionary<string, (string Name, string Mime)> SdkFiles = new(StringComparer.Ordinal)
    {
        ["sdk-types"] = ("index.d.ts", "text/typescript"),
        ["sdk-runtime"] = ("index.js", "text/javascript"),
        ["schema"] = ("manifest.schema.json", "application/json"),
        ["sdk-package"] = ("package.json", "application/json"),
    };
    private static readonly Dictionary<string, string[]> Topics = new(StringComparer.Ordinal)
    {
        ["development"] = ["plugins.foundations", "plugins.getting-started", "plugins.packaging"],
        ["api"] = ["plugins.host-skills"],
        ["skills"] = ["plugins.foundations", "plugins.host-skills"],
        ["storage"] = ["plugins.library", "plugins.state"],
        ["assets"] = ["plugins.actions-assets"],
        ["schema"] = ["schema"],
        ["sdk"] = ["sdk"],
        ["sdk-types"] = ["sdk-types"],
        ["sdk-runtime"] = ["sdk-runtime"],
        ["sdk-package"] = ["sdk-package"],
        ["preset"] = ["presets.modes", "presets.search", "presets.workflows"],
        ["preset-creation"] = ["presets.preset-creation"],
        ["roleplay-dialogue"] = ["presets.roleplay-dialogue"],
        ["automation"] = ["plugins.automation"],
        ["search"] = ["presets.search"],
        ["rooms"] = ["presets.modes"],
        ["state"] = ["plugins.state"],
    };

    public static JsonObject Read(JsonObject args, bool presetOnly = false)
    {
        var topic = args.GetString("topic", presetOnly ? "preset" : "development");
        if (!Topics.TryGetValue(topic, out var pages)) throw new ArgumentException("Choose " + string.Join(", ", Topics.Keys) + ".");
        var text = string.Join("\n\n", pages.Select(ReadPage));
        var start = Math.Clamp(args.GetInt32("offset"), 0, text.Length);
        var query = args.GetString("query").Trim();
        if (query.Length > 0)
        {
            start = text.IndexOf(query, start, StringComparison.OrdinalIgnoreCase);
            if (start < 0) return new() { ["topic"] = topic, ["found"] = false, ["asset_url"] = Prefix + topic };
            start = Math.Max(0, start - 80);
        }
        var end = Math.Min(text.Length, start + Math.Clamp(args.GetInt32("length", query.Length == 0 ? 4000 : 1800), 1, 8000));
        if (end < text.Length && char.IsHighSurrogate(text[end - 1])) end++;
        return new() { ["topic"] = topic, ["asset_url"] = Prefix + topic, ["text"] = text[start..end], ["offset"] = start,
            ["next_offset"] = end == text.Length ? null : JsonValue.Create(end) };
    }

    internal static IEnumerable<string> Names => Topics.Keys;

    internal static string Description(string topic) => topic switch
    {
        "preset-creation" => "Preset setup interview, imports, play modes, Copilot, search, and opening scenes. 预设创建、设定导入和开场",
        "roleplay-dialogue" => "Natural character dialogue, distinct voices, subtext, and prompt examples. 角色扮演、自然对白、口语化和提示词",
        "sdk" => "Offline MiniRP plugin SDK, supported development workflow, and downloadable files",
        "sdk-types" => "MiniRP plugin SDK TypeScript definitions (index.d.ts)",
        "sdk-runtime" => "MiniRP plugin SDK JavaScript module (index.js), including defineI18n and getLocale",
        "sdk-package" => "Local SDK package metadata (package.json)",
        "schema" => "MiniRP plugin manifest JSON Schema (manifest.schema.json)",
        _ => "MiniRP manual",
    };

    internal static PluginRuntime.AssetContent Open(string url)
    {
        var id = url[Prefix.Length..];
        if (SdkFiles.TryGetValue(id, out var file))
        {
            var resource = "MiniRP.PluginDocs." + id;
            using var stream = typeof(PluginDevelopmentDocs).Assembly.GetManifestResourceStream(resource)
                ?? throw new InvalidOperationException("Bundled SDK file is missing: " + file.Name);
            return new(file.Mime, stream.Length, token => ReadSdkFile(resource, token), Name: file.Name);
        }
        var text = id == "manual" ? "# MiniRP manual\n\n" +
            string.Join("\n", Topics.Keys.Select(topic => $"- [{topic}]({Prefix}{topic})")) :
            Topics.TryGetValue(id, out var pages) ? string.Join("\n\n", pages.Select(ReadPage)) :
            throw new FileNotFoundException("Unknown manual Asset.");
        var bytes = System.Text.Encoding.UTF8.GetBytes(text);
        return new("text/markdown", bytes.Length, token => PluginRuntime.ReadBytes(bytes, token), Name: id + ".md");
    }

    private static string ReadPage(string page)
    {
        if (page == "sdk") return SdkGuide;
        using var stream = typeof(PluginDevelopmentDocs).Assembly.GetManifestResourceStream("MiniRP.PluginDocs." + page)
            ?? throw new InvalidOperationException("Bundled documentation page is missing: " + page);
        using var reader = new StreamReader(stream);
        var text = reader.ReadToEnd();
        // The language switcher links to files in the repository, outside the bundled manual.
        const string startMarker = "<!-- doc-languages -->";
        const string endMarker = "<!-- /doc-languages -->";
        var start = text.IndexOf(startMarker, StringComparison.Ordinal);
        var end = start < 0 ? -1 : text.IndexOf(endMarker, start + startMarker.Length, StringComparison.Ordinal);
        return end < 0 ? text : text.Remove(start, end + endMarker.Length - start).TrimEnd() + "\n";
    }

    private static async IAsyncEnumerable<byte[]> ReadSdkFile(string resource,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
    {
        await using var stream = typeof(PluginDevelopmentDocs).Assembly.GetManifestResourceStream(resource)!;
        await foreach (var chunk in PluginRuntime.ReadChunks(stream, ct)) yield return chunk;
    }
}
