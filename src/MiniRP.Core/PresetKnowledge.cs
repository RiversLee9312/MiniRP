using System.Text;
using System.Text.Json.Nodes;

namespace MiniRP.Core;

internal sealed class PresetKnowledge(string root, string preset)
{
    internal const string Prefix = "minirp://assets/minirp.knowledge/";
    internal const string Folder = "library";
    private const int MaxText = 65536;
    private const int MaxTitle = 160;
    private const int MaxCategory = 80;
    private const int InlineLimit = 4000;
    internal const int MaxFileBytes = 6 * (MaxText + MaxTitle + MaxCategory) + 1024;
    private static readonly object Writes = new();

    internal string Library => Prefix + WorkspaceIds.Require(preset);
    private string DirectoryPath => Path.Combine(SessionFiles.PresetDirectory(root, WorkspaceIds.Require(preset)), Folder);

    internal sealed record Entry(string Url, string Title, string Category, string Body);

    internal static bool IsEntryFile(string file) => file.EndsWith(".json", StringComparison.Ordinal) && WorkspaceIds.IsValid(file[..^5]);

    internal IEnumerable<Entry> Entries(CancellationToken token)
    {
        if (!Directory.Exists(DirectoryPath)) yield break;
        foreach (var path in Directory.EnumerateFiles(DirectoryPath, "*.json").Order(StringComparer.Ordinal))
        {
            token.ThrowIfCancellationRequested();
            if (IsEntryFile(Path.GetFileName(path))) yield return Read(path, Path.GetFileNameWithoutExtension(path));
        }
    }

    internal static void Validate(JsonObject record)
    {
        var title = record.GetString("title").Trim();
        var body = record.GetString("body").Trim();
        if (title.Length is 0 or > MaxTitle || body.Length is 0 or > MaxText)
            throw new ArgumentException($"Use a title of up to {MaxTitle} characters and an entry body of up to {MaxText} characters.");
        if (record.GetString("category").Trim() is { } category && (category.Length > MaxCategory || category.Any(char.IsControl)))
            throw new ArgumentException($"Use a one-line category of up to {MaxCategory} characters.");
    }

    internal JsonObject Write(JsonObject args)
    {
        var target = args.GetString("asset_url");
        var id = target.Length == 0 ? WorkspaceIds.New() : Id(target);
        var path = Path.Combine(DirectoryPath, id + ".json");
        lock (Writes)
        {
            var existing = target.Length == 0 ? null : Read(path, id);
            var title = args.GetString("title", existing?.Title ?? "").Trim();
            var category = args.GetString("category", existing?.Category ?? "").Trim();
            if (category.Length == 0) throw new ArgumentException("Choose a category for this knowledge entry.");
            var record = new JsonObject { ["title"] = title, ["category"] = category, ["body"] = args.GetString("body").Trim() };
            Validate(record);
            AtomicFile.Write(path, JsonValues.Serialize(record));
            return new() { ["title"] = title, ["category"] = category, ["asset_url"] = Url(id), ["library"] = Library };
        }
    }

    internal JsonObject Read(JsonObject args)
    {
        var url = args.GetString("asset_url");
        var id = Id(url);
        var entry = Read(Path.Combine(DirectoryPath, id + ".json"), id);
        return ReadResult(entry, Library);
    }

    internal static JsonObject ReadResult(Entry entry, string library)
    {
        var result = new JsonObject { ["title"] = entry.Title, ["category"] = entry.Category, ["asset_url"] = entry.Url, ["library"] = library };
        if (entry.Body.Length <= InlineLimit) result["text"] = entry.Body;
        else
        {
            result["text_in_asset"] = true;
            result["characters"] = entry.Body.Length;
            result["instructions"] = "Activate the assets skill and use grep with this Asset URL. Search for the section you need, or use pattern ^ and next_line to read consecutive lines.";
        }
        return result;
    }

    internal JsonObject Delete(string url)
    {
        var path = Path.Combine(DirectoryPath, Id(url) + ".json");
        lock (Writes)
        {
            if (!File.Exists(path)) throw new FileNotFoundException("The knowledge entry is unavailable.");
            File.Delete(path);
        }
        return new() { ["deleted"] = true };
    }

    internal PluginRuntime.AssetContent Open(string url, CancellationToken token = default)
    {
        if (url == Library)
        {
            var groups = Entries(token).GroupBy(entry => entry.Category, StringComparer.OrdinalIgnoreCase)
                .OrderBy(group => group.Key, StringComparer.OrdinalIgnoreCase);
            var index = "# Preset knowledge\n\n" + string.Join("\n\n", groups.Select(group => $"## {group.Key}\n\n" +
                string.Join('\n', group.OrderBy(entry => entry.Title, StringComparer.OrdinalIgnoreCase).Select(entry => $"- {entry.Title}: {entry.Url}"))));
            return TextAsset(index, "preset-knowledge.md");
        }
        var id = Id(url);
        var entry = Read(Path.Combine(DirectoryPath, id + ".json"), id);
        return TextAsset($"# {entry.Title}\n\n{entry.Body}", id + ".md");
    }

    internal bool CanReference(string url) => WorkspaceIds.IsValid(preset) && (url == Library ||
        url.StartsWith(Library + ".", StringComparison.Ordinal) && WorkspaceIds.IsValid(url[(Library.Length + 1)..]) &&
        File.Exists(Path.Combine(DirectoryPath, url[(Library.Length + 1)..] + ".json")));

    private string Url(string id) => Library + "." + id;

    private string Id(string url)
    {
        if (!url.StartsWith(Library + ".", StringComparison.Ordinal) || !WorkspaceIds.IsValid(url[(Library.Length + 1)..]))
            throw new UnauthorizedAccessException("Choose a knowledge entry in the current preset.");
        return url[(Library.Length + 1)..];
    }

    private Entry Read(string path, string id)
    {
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        if (file.Length > MaxFileBytes) throw new InvalidDataException("The knowledge entry exceeds its size limit.");
        using var reader = new StreamReader(file);
        var record = JsonValues.ParseObject(reader.ReadToEnd());
        Validate(record);
        return new(Url(id), record.GetString("title"), record.GetString("category", "General"), record.GetString("body"));
    }

    internal static PluginRuntime.AssetContent TextAsset(string text, string name)
    {
        var bytes = Encoding.UTF8.GetBytes(text);
        return new("text/markdown", bytes.Length, token => PluginRuntime.ReadBytes(bytes, token), Name: name);
    }
}
