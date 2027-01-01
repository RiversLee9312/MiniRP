using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using MiniRP.Core;

// Stable public topic keys outlive repository file names.
internal static partial class ManualSource
{
    internal static void Build(string root, string destination, bool verify)
    {
        var pages = new SortedDictionary<string, string>(StringComparer.Ordinal);
        var topicsByPath = new Dictionary<string, string>(StringComparer.Ordinal);
        var translations = Directory.GetDirectories(Path.Combine(root, "docs", "i18n"));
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
                topicsByPath.Add(file, key);
                foreach (var translation in translations)
                    topicsByPath.Add(Path.Combine(translation, area, name + ".md"), key);
                // These manuals are also the English instructions read by built-in agents.
                pages.Add(key, key is "codemode" or "sdk" or "preset-creation" or "roleplay-dialogue"
                    ? Path.Combine(root, "docs", "i18n", "en", area, name + ".md") : file);
            }
        }
        foreach (var (key, file) in PluginDevelopmentDocs.SdkFiles)
            pages.Add(key, Path.Combine(root, "sdk", "javascript", file.Name));

        using var db = new LibraryDb(":memory:", true);
        db.Begin([], "versionchange", 2);
        db.CreateStore(PluginDevelopmentDocs.Table, new());
        var order = 0;
        foreach (var (key, path) in pages)
        {
            if (new FileInfo(path).LinkTarget is not null) throw new InvalidDataException("Linked manual source: " + key);
            var text = File.ReadAllText(path, new UTF8Encoding(false, true));
            var markdown = path.EndsWith(".md", StringComparison.Ordinal);
            if (markdown) text = RewriteLinks(Clean(text), path, topicsByPath);
            if (key == "codemode")
                Publish(Path.Combine(Path.GetDirectoryName(destination)!, "codemode.md"), Encoding.UTF8.GetBytes(text), verify);
            var lines = markdown ? text.Split('\n') : [];
            var title = lines.FirstOrDefault(line => line.StartsWith("# ", StringComparison.Ordinal))?[2..].Trim()
                ?? Path.GetFileName(path);
            db.Put(PluginDevelopmentDocs.Table, key, new JsonObject
            {
                ["id"] = key, ["title"] = title, ["summary"] = Summary(key, lines, title),
                ["content"] = text, ["order"] = order++
            });
        }
        db.Commit();
        Publish(destination, db.Image(), verify);
    }

    [GeneratedRegex(@"\]\((?<path>(?:\.{1,2}/)*[\w./-]+\.md)(?:#(?<heading>[^\s)]+))?\)")]
    private static partial Regex LocalMarkdownLink();

    private static string RewriteLinks(string text, string article, Dictionary<string, string> topicsByPath)
    {
        var directory = Path.GetDirectoryName(article)!;
        var lines = text.Split('\n');
        var fence = "";
        for (var i = 0; i < lines.Length; i++)
        {
            var line = lines[i].TrimStart();
            if (fence.Length > 0)
            {
                if (line.StartsWith(fence, StringComparison.Ordinal)) fence = "";
                continue;
            }
            if (line.StartsWith("```", StringComparison.Ordinal) || line.StartsWith("~~~", StringComparison.Ordinal))
            {
                fence = new string(line[0], line.TakeWhile(c => c == line[0]).Count());
                continue;
            }
            lines[i] = LocalMarkdownLink().Replace(lines[i], match =>
            {
                var path = Path.GetFullPath(match.Groups["path"].Value, directory);
                if (!topicsByPath.TryGetValue(path, out var topic)) return match.Value;
                // Typed AssetURLs address an article. Keep the heading as a text locator.
                var heading = match.Groups["heading"].Value;
                var location = heading.Length == 0 ? "" : $" (§ {Uri.UnescapeDataString(heading)})";
                return "](" + PluginDevelopmentDocs.Prefix + topic + ")" + location;
            });
        }
        return string.Join('\n', lines);
    }

    private static string Summary(string key, string[] lines, string title) => key switch
    {
        "sdk-runtime" => "JavaScript implementation of the plugin SDK.",
        "schema" => "JSON Schema for the plugin manifest.",
        "sdk-package" => "Package metadata, entry points and dependencies for the plugin SDK.",
        "sdk" => "Find the SDK declarations, runtime and plugin manifest schema.",
        _ => string.Join(" · ", lines.Where(line => line.StartsWith("## ", StringComparison.Ordinal))
            .Take(5).Select(line => line[3..].Trim()).DefaultIfEmpty(title))
    };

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
