using System.Text;
using System.Text.Json.Nodes;
using MiniRP.Core;

// Stable public topic keys outlive repository file names.
internal static class ManualSource
{
    internal static void Build(string root, string destination, bool verify)
    {
        var pages = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var area in new[] { "plugins", "presets" })
        {
            var directory = Path.Combine(root, "docs", area);
            foreach (var file in Directory.EnumerateFiles(directory, "*.md"))
            {
                var name = Path.GetFileNameWithoutExtension(file);
                if (name == "README") continue;
                var key = name switch
                {
                    "getting-started" => "development",
                    "host-skills" => "api",
                    "foundations" => "skills",
                    "library" => "storage",
                    "actions-assets" => "assets",
                    "workflows" => "preset",
                    "modes" => "rooms",
                    _ => name
                };
                // These manuals are also the English instructions read by built-in agents.
                pages.Add(key, key is "codemode" or "sdk" or "preset-creation" or "roleplay-dialogue"
                    ? Path.Combine(root, "docs", "i18n", "en", area, name + ".md") : file);
            }
        }
        foreach (var (key, file) in PluginDevelopmentDocs.SdkFiles)
            pages.Add(key, Path.Combine(root, "sdk", "javascript", file.Name));

        using var db = new LibraryDb(":memory:", true);
        db.Begin([], "versionchange", 1);
        db.CreateStore("topics", new());
        db.CreateStore("index", new());
        var index = new JsonArray();
        foreach (var (key, path) in pages)
        {
            if (new FileInfo(path).LinkTarget is not null) throw new InvalidDataException("Linked manual source: " + key);
            var text = File.ReadAllText(path, new UTF8Encoding(false, true));
            var markdown = path.EndsWith(".md", StringComparison.Ordinal);
            if (markdown)
            {
                text = Clean(text);
                // Resolve local documentation links while keeping repository Markdown browsable.
                foreach (var (target, file) in pages)
                {
                    if (!file.EndsWith(".md", StringComparison.Ordinal)) continue;
                    var relative = Path.GetRelativePath(Path.GetDirectoryName(path)!, file).Replace('\\', '/');
                    text = text.Replace("](" + relative + ")", "](" + PluginDevelopmentDocs.Prefix + target + ")", StringComparison.Ordinal)
                        .Replace("](" + relative + "#", "](" + PluginDevelopmentDocs.Prefix + target + "#", StringComparison.Ordinal);
                }
            }
            if (key == "codemode")
                Publish(Path.Combine(Path.GetDirectoryName(destination)!, "codemode.md"), Encoding.UTF8.GetBytes(text), verify);
            var url = PluginDevelopmentDocs.Prefix + key;
            var lines = markdown ? text.Split('\n') : [];
            index.AddNode(new JsonObject
            {
                ["key"] = key, ["assetUrl"] = AssetUrlValue.Write(url),
                ["title"] = lines.FirstOrDefault(line => line.StartsWith("# ", StringComparison.Ordinal))?[2..] ?? Path.GetFileName(path),
                ["sections"] = new JsonArray(lines.Where(line => line.StartsWith("## ", StringComparison.Ordinal))
                    .Select(line => (JsonNode?)JsonValue.Create(line[3..])).ToArray())
            });
            db.Put("topics", key, new JsonObject { ["assetUrl"] = AssetUrlValue.Write(url), ["text"] = text });
        }
        db.Put("index", "root", index);
        db.Commit();
        Publish(destination, db.Image(), verify);
    }

    private static void Publish(string destination, byte[] bytes, bool verify)
    {
        if (File.Exists(destination) && File.ReadAllBytes(destination).AsSpan().SequenceEqual(bytes)) return;
        if (verify) throw new InvalidDataException("Missing or stale " + Path.GetFileName(destination));
        var temporary = destination + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllBytes(temporary, bytes);
            File.Move(temporary, destination, overwrite: true);
        }
        finally { File.Delete(temporary); }
    }

    private static string Clean(string text)
    {
        text = text.ReplaceLineEndings("\n");
        const string start = "<!-- doc-languages -->", end = "<!-- /doc-languages -->";
        var offset = text.IndexOf(start, StringComparison.Ordinal);
        if (offset < 0) return text;
        var last = text.IndexOf(end, offset + start.Length, StringComparison.Ordinal);
        if (last < 0) throw new InvalidDataException("Unclosed documentation language switcher.");
        return text.Remove(offset, last + end.Length - offset).TrimEnd() + "\n";
    }
}
