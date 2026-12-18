using System.Text.Json;
using System.Text.Json.Nodes;

namespace MiniRP.Core;

internal sealed partial class PluginRuntime
{
    internal const string LegacyOwners = "_portablePluginOwners";

    internal string ExportablePlugin(string id)
    {
        var package = Installed(id);
        if (package.BuiltIn || package.ArchivePath.Length == 0)
            throw new InvalidOperationException("This plugin has no installed archive.");
        return package.ArchivePath;
    }

    internal PluginPackage[] PresetPlugins(string preset, JsonObject config, string workspace)
    {
        return catalog.Current.Where(package => !package.BuiltIn && package.Signed &&
                (package.PresetId == preset || package.PresetId.Length == 0 && IsLocalDraft(package) && LegacyOwner(workspace, preset, config, package.Id, package.Signer)))
            .ToArray();
    }

    internal bool HasLegacyProject(string preset, JsonObject config, string workspace) =>
        catalog.BlockedPackages.Any(item => IsLocalDraft(item.Id, item.PackageName) &&
            LegacyOwner(workspace, preset, config, item.Id, item.Signer));

    internal bool HasLoadedCatalog => catalog.Current.Length > 0;

    internal bool PresetDependenciesNeedUpgrade(string preset, JsonObject config)
    {
        if (HasLegacyProject(preset, config, Path.GetDirectoryName(root)!)) return true;
        var templates = config.GetObject("agentTemplates");
        var localPrefix = AgentTemplate.Preset + "agent-" + preset.Replace("-", "") + "-";
        HashSet<string>? published = null;
        try
        {
            foreach (var role in AgentTemplate.Roles)
            {
                var url = PresetLibrary.AssetReference(templates, role, AgentTemplate.BaseUrl(role));
                if (url == AgentTemplate.BaseUrl(role)) continue;
                if (url.StartsWith(localPrefix, StringComparison.Ordinal) &&
                    config.GetObject("agentTemplateAssets")[url] is JsonObject local)
                {
                    if (AgentTemplate.Parse(url, local).Role != role) return true;
                }
                else if (url.StartsWith(AgentTemplate.Base, StringComparison.Ordinal) ||
                    !(published ??= TemplateUrls(preset).ToHashSet(StringComparer.Ordinal)).Contains(url))
                    return true;
            }
            var background = PresetLibrary.AssetReference(config.GetObject("appearance"), "background_url");
            if (background.Length > 0) RequirePresetBackground(background, preset);
            return false;
        }
        catch (Exception error) when (error is ArgumentException or InvalidDataException or UnauthorizedAccessException)
        {
            return true;
        }
    }

    private static bool LegacyOwner(string workspace, string preset, JsonObject config, string id, string signer)
    {
        if (config.GetObject(LegacyOwners).GetString(id) == signer) return true;
        var deployment = Path.Combine(SessionFiles.PluginDirectory(workspace, preset), id[6..], "deployment.json");
        if (!File.Exists(deployment)) return false;
        try { return JsonValues.ParseObject(File.ReadAllText(deployment)).GetString("signer") == signer; }
        catch (JsonException) { return false; }
    }

    internal void ImportPresetPlugins(string preset, JsonObject config, string stage, string[] archives,
        Action<IReadOnlyDictionary<string, string>> commit, CancellationToken ct)
    {
        var candidates = new List<PluginPackage>();
        var legacy = config.GetObject(LegacyOwners);
        foreach (var path in archives)
        {
            using var input = File.OpenRead(path);
            var package = catalog.ReadPackage(input, path, ct: ct);
            if (package.Id + ".plugin" != Path.GetFileName(path) ||
                package.PresetId != preset && !(package.PresetId.Length == 0 && IsLocalDraft(package) &&
                    legacy.GetString(package.Id) == package.Signer) ||
                candidates.Any(other => other.Id == package.Id || other.PackageName == package.PackageName))
                throw new InvalidDataException("A bundled plugin does not belong to this preset.");
            candidates.Add(package);
        }

        lock (PackageGate)
        {
            var installed = catalog.Current;
            var added = new List<PluginPackage>();
            var files = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var package in candidates)
            {
                var target = Path.Combine(root, package.Id + ".plugin");
                var existing = installed.FirstOrDefault(item => item.Id == package.Id || item.PackageName == package.PackageName);
                if (existing is not null || File.Exists(target))
                {
                    if (existing is null || existing.Id != package.Id || existing.PackageName != package.PackageName ||
                        existing.Signer != package.Signer || !WorkspaceTransfer.SameFile(existing.ArchivePath, package.ArchivePath, ct))
                        throw new InvalidOperationException($"The installed plugin {package.Name} conflicts with this archive.");
                    continue;
                }
                package.CheckGroup(installed.Concat(added));
                files.Add(target, package.ArchivePath);
                var settings = SettingsPath(package);
                if (!File.Exists(settings))
                {
                    var file = Path.Combine(stage, "scopes", package.Id + ".sqlite");
                    using (var db = new MemoryDb(file))
                        db.Write("host/scope", JsonValues.Serialize(PluginScope.Include(preset).Describe()), internalWrite: true);
                    files.Add(settings, file);
                }
                added.Add(package with { ArchivePath = target, Enabled = ReadEnabled(package) });
            }
            if (Directory.EnumerateFiles(root, "*.plugin").Take(MaxInstalledPlugins).Count() + added.Count > MaxInstalledPlugins)
                throw new InvalidOperationException($"At most {MaxInstalledPlugins} plugins can be installed.");

            commit(files);
            foreach (var package in added) scopes.TryRemove(package.StorageKey, out _);
            if (added.Count == 0) return;
            SetPackages([.. installed, .. added]);
            foreach (var package in added) PublishEnabled(package, new() { ["preset"] = preset });
        }
    }

    private static bool IsLocalDraft(PluginPackage package) => IsLocalDraft(package.Id, package.PackageName);

    private static bool IsLocalDraft(string id, string name) => id.StartsWith("draft-", StringComparison.Ordinal) &&
        (name == PluginDevelopmentProject.DraftPackageName(id[6..]) || name == PluginDevelopmentProject.DraftPackageName(id[6..], legacy: true));
}
