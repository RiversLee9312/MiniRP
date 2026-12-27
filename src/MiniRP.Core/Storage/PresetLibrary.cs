using System.Text.Json.Nodes;

namespace MiniRP.Core;

// One preset per Library. JSON is read only when no Library has been published.
// Keep the original bytes for rollback. Never fall back to stale JSON on errors.
internal static class PresetLibrary
{
    private const string Store = PresetStore.Store;
    private static readonly Lock[] Gates = Enumerable.Range(0, 64).Select(_ => new Lock()).ToArray();
    private static Lock Gate(string path) => Gates[StringComparer.OrdinalIgnoreCase.GetHashCode(Path.GetFullPath(path)) & 63];

    internal static T Locked<T>(string path, Func<T> action)
    {
        lock (Gate(path)) return action();
    }

    internal static void Locked(string path, Action action)
    {
        lock (Gate(path)) action();
    }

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
                AgentTemplate.RetireSearchRoles(legacy);
                AgentTemplate.MigrateSearchSwitch(legacy);
                NormalizeUrls(legacy);
                Create(path, legacy);
                return legacy;
            }
            JsonObject config;
            JsonObject working;
            JsonObject rawRunnable;
            bool hasRunnable;
            using (var db = new LibraryDb(path, writable: false))
            {
                var stores = db.Schema().GetObject("stores");
                if (!stores.ContainsKey(Store)) throw new InvalidDataException("Missing preset document.");
                hasRunnable = stores.ContainsKey(PresetStore.RunnableStore);
                db.Begin(hasRunnable ? [Store, PresetStore.RunnableStore] : [Store], "readonly");
                try
                {
                    working = db.Get(Store, PresetStore.Key) as JsonObject
                        ?? throw new InvalidDataException("Missing preset document.");
                    config = hasRunnable
                        ? db.Get(PresetStore.RunnableStore, PresetStore.Key) as JsonObject
                            ?? throw new InvalidDataException("Missing runnable preset document.")
                        : (JsonObject)working.DeepClone();
                    rawRunnable = (JsonObject)config.DeepClone();
                    db.Commit();
                }
                catch { db.Abort(); throw; }
            }
            var retired = AgentTemplate.RemoveRetiredTitle(config);
            var searchMigrated = AgentTemplate.RetireSearchRoles(config);
            searchMigrated |= AgentTemplate.MigrateSearchSwitch(config);
            var normalized = NormalizeUrls(config);
            var templateMigrated = PresetTemplateStore.MigrateConfig(root, id, config);
            if (normalized || retired || searchMigrated || templateMigrated)
            {
                var backup = path + (retired ? ".before-title-retirement" :
                    normalized ? ".before-url-objects" :
                    searchMigrated ? ".before-search-migration" :
                    PresetTemplateStore.PresetMigrationBackupSuffix);
                var nextWorking = JsonNode.DeepEquals(working, rawRunnable) || JsonNode.DeepEquals(working, config)
                    ? (JsonObject)config.DeepClone()
                    : LegacyTurnEdits.Rebase(config, rawRunnable, working);
                PresetStore.ReplaceWithBackupCopy(path, nextWorking, config, hasRunnable, backup);
            }
            return config;
        }
    }

    internal static void Create(string path, JsonObject config)
    {
        AgentTemplate.RemoveRetiredTitle(config);
        AgentTemplate.RetireSearchRoles(config);
        AgentTemplate.MigrateSearchSwitch(config);
        MigrateTemplatesForPath(path, config);
        PresetStore.WriteNew(path, config, config);
    }

    private static void MigrateTemplatesForPath(string path, JsonObject config)
    {
        var full = Path.GetFullPath(path);
        var presets = Path.GetDirectoryName(full);
        var root = presets is null ? null : Path.GetDirectoryName(presets);
        if (presets is null || root is null || !Path.GetFileName(presets).Equals("presets", StringComparison.OrdinalIgnoreCase)) return;
        var id = config.GetString("id", Path.GetFileNameWithoutExtension(full));
        if (!WorkspaceIds.IsValid(id)) return;
        PresetTemplateStore.MigrateConfig(root, id, config);
    }

    internal static void EnsureEditing(string root, string id)
    {
        PresetStore.EnsureStructure(Location(root, id));
    }

    internal static void Write(string root, string id, JsonObject config)
    {
        var path = Location(root, id);
        PrincipalGroup.FromPreset(id, config);
        AgentTemplate.RemoveRetiredTitle(config);
        AgentTemplate.RetireSearchRoles(config);
        AgentTemplate.MigrateSearchSwitch(config);
        NormalizeUrls(config);
        var templateMigrated = PresetTemplateStore.MigrateConfig(root, id, config);
        if (templateMigrated && File.Exists(path))
        {
            var backup = path + PresetTemplateStore.PresetMigrationBackupSuffix;
            if (!File.Exists(backup)) File.Copy(path, backup);
        }
        PresetStore.WriteHost(path, config);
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
            if (File.Exists(path + ".before-search-migration"))
                File.Move(path + ".before-search-migration", Path.Combine(target, "preset.library.before-search-migration"));
            if (File.Exists(path + PresetTemplateStore.PresetMigrationBackupSuffix))
                File.Move(path + PresetTemplateStore.PresetMigrationBackupSuffix, Path.Combine(target, "preset.library.before-template-assets"));
            if (File.Exists(path + PresetStore.EditingBackupSuffix))
                File.Move(path + PresetStore.EditingBackupSuffix, Path.Combine(target, "preset.library.before-preset-editing"));
            if (File.Exists(path + PresetStore.RepairBackupSuffix))
                File.Move(path + PresetStore.RepairBackupSuffix, Path.Combine(target, "preset.library.before-repair"));
        }
    }
}
