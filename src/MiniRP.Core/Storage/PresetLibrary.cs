using System.Text.Json.Nodes;

namespace MiniRP.Core;

// One preset per Library. JSON is read only when no Library has been published.
// Keep the original bytes for rollback. Never fall back to stale JSON on errors.
internal static class PresetLibrary
{
    private const string Store = "preset";
    private static readonly Lock[] Gates = Enumerable.Range(0, 64).Select(_ => new Lock()).ToArray();
    private static Lock Gate(string path) => Gates[StringComparer.OrdinalIgnoreCase.GetHashCode(Path.GetFullPath(path)) & 63];

    internal static string Location(string root, string id) =>
        Path.Combine(root, "presets", WorkspaceIds.Require(id) + ".library");

    internal static IEnumerable<string> Ids(string root) =>
        Directory.EnumerateFiles(Path.Combine(root, "presets"))
            .Where(path => Path.GetExtension(path) is ".json" or ".library")
            .Select(path => Path.GetFileNameWithoutExtension(path))
            .Where(WorkspaceIds.IsValid).Distinct(StringComparer.Ordinal);

    internal static bool IsUnreadable(Exception error) => error is System.Text.Json.JsonException or
        InvalidDataException or IOException or UnauthorizedAccessException or InvalidOperationException;

    internal static JsonObject Read(string root, string id)
    {
        var path = Location(root, id);
        lock (Gate(path))
        {
            if (!File.Exists(path))
            {
                var legacy = StrictJson.Parse(AtomicFile.Read(Path.ChangeExtension(path, ".json"))) as JsonObject
                    ?? throw new InvalidDataException("Expected a preset document.");
                if (legacy.ContainsKey("id") && legacy.GetString("id") != id)
                    throw new InvalidDataException("The preset identifier does not match the file.");
                AgentTemplate.RemoveRetiredTitle(legacy);
                NormalizeUrls(legacy);
                Create(path, legacy);
                return legacy;
            }
            JsonObject config;
            using (var db = new LibraryDb(path, writable: false))
            {
                db.Begin([Store], "readonly");
                config = ReadRoot(db);
                db.Commit();
            }
            var retired = AgentTemplate.RemoveRetiredTitle(config);
            if (NormalizeUrls(config) || retired)
                Publish(path, config, replace: true, backup: path + (retired ? ".before-title-retirement" : ".before-url-objects"));
            return config;
        }
    }

    private static JsonObject ReadRoot(LibraryDb db) =>
        db.Get(Store, "root") as JsonObject ?? throw new InvalidDataException("Missing preset document.");

    internal static void Create(string path, JsonObject config)
    {
        AgentTemplate.RemoveRetiredTitle(config);
        Publish(path, config, replace: false);
    }

    // Android's platform SQLite and the embedded SQLite engine have separate
    // connection pools. Publish a closed, verified file to readers of either.
    private static void Publish(string path, JsonObject config, bool replace, string? backup = null)
    {
        var temporary = path + "." + WorkspaceIds.New() + ".tmp";
        try
        {
            if (replace)
            {
                using (var current = new LibraryDb(path, writable: false))
                {
                    current.Begin([Store], "readonly");
                    var unchanged = JsonNode.DeepEquals(config, ReadRoot(current));
                    current.Commit();
                    if (unchanged) return;
                }
                File.Copy(path, temporary);
                using var writer = new LibraryDb(temporary, writable: true);
                writer.Begin([Store], "readwrite");
                writer.Put(Store, "root", config);
                writer.Commit();
            }
            else
            {
                using var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                output.Write(LibraryDb.Document(Store, config));
                output.Flush(flushToDisk: true);
            }
            using (var verify = new LibraryDb(temporary, writable: false))
            {
                verify.Begin([Store], "readonly");
                if (!JsonNode.DeepEquals(config, ReadRoot(verify)))
                    throw new InvalidDataException("Preset Library verification failed.");
                verify.Commit();
            }
            if (backup is not null && !File.Exists(backup)) File.Replace(temporary, path, backup);
            else File.Move(temporary, path, overwrite: replace);
        }
        finally { File.Delete(temporary); }
    }

    internal static void Write(string root, string id, JsonObject config)
    {
        var path = Location(root, id);
        PrincipalGroup.FromPreset(id, config);
        AgentTemplate.RemoveRetiredTitle(config);
        NormalizeUrls(config);
        lock (Gate(path)) Publish(path, config, replace: File.Exists(path));
    }

    internal static string AssetReference(JsonObject fields, string key, string fallback = "") =>
        fields[key] is { } value ? AssetUrlValue.Read(value) : fallback;

    internal static bool NormalizeUrls(JsonObject config)
    {
        var changed = false;
        void Normalize(JsonObject fields, string key)
        {
            if (fields[key] is JsonValue value && value.TryGetValue<string>(out var href))
            {
                fields[key] = AssetUrlValue.Write(AssetUrlValue.RequireHref(href));
                changed = true;
            }
            else if (fields[key] is { } address) _ = AssetUrlValue.Read(address);
        }
        try
        {
            var roles = config.GetObject("agentTemplates");
            foreach (var (role, _) in roles.ToArray()) Normalize(roles, role);
            foreach (var template in config.GetObject("agentTemplateAssets").Select(entry => entry.Value).OfType<JsonObject>())
                Normalize(template, "url");
            var appearance = config.GetObject("appearance");
            if (appearance["background_url"] is JsonValue background && background.TryGetValue<string>(out var text) && text.Length == 0)
                changed |= appearance.Remove("background_url");
            else Normalize(appearance, "background_url");
        }
        catch (ArgumentException error) { throw new InvalidDataException("The preset has an invalid Asset reference.", error); }
        return changed;
    }

    internal static void Trash(string root, string id, string target)
    {
        var path = Location(root, id);
        lock (Gate(path))
        {
            var legacy = Path.ChangeExtension(path, ".json");
            if (File.Exists(legacy)) File.Move(legacy, Path.Combine(target, "preset.json"));
            if (File.Exists(path)) File.Move(path, Path.Combine(target, "preset.library"));
            if (File.Exists(path + ".before-url-objects"))
                File.Move(path + ".before-url-objects", Path.Combine(target, "preset.library.before-url-objects"));
            if (File.Exists(path + ".before-title-retirement"))
                File.Move(path + ".before-title-retirement", Path.Combine(target, "preset.library.before-title-retirement"));
        }
    }
}
