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
        catalog.BlockedPackages.Any(item => OwnsArchivedPlugin(workspace, preset, config, item));

    internal KeyValuePair<string, PluginPackage.ArchiveIdentity>[] PresetLegacyPlugins(string preset, JsonObject config, string workspace) =>
        catalog.BlockedArchives.Where(item => item.Value.Legacy && File.Exists(item.Key) &&
            Path.GetFileNameWithoutExtension(item.Key) == item.Value.Id && OwnsArchivedPlugin(workspace, preset, config, item.Value)).ToArray();

    private static bool OwnsArchivedPlugin(string workspace, string preset, JsonObject config, PluginPackage.ArchiveIdentity identity) =>
        identity.PresetId == preset || identity.PresetId.Length == 0 && IsLocalDraft(identity.Id, identity.PackageName) &&
        LegacyOwner(workspace, preset, config, identity.Id, identity.Signer);

    internal bool HasLoadedCatalog => catalog.Current.Length > 0;

    internal bool PresetDependenciesNeedUpgrade(string preset, JsonObject config)
    {
        if (HasLegacyProject(preset, config, Path.GetDirectoryName(root)!)) return true;
        var templates = config.GetObject("agentTemplates");
        var localPrefix = AgentTemplate.Preset + "agent-" + preset.Replace("-", "") + "-";
        var workspaceRoot = Path.GetDirectoryName(root) ?? root;
        HashSet<string>? published = null;
        try
        {
            foreach (var role in AgentTemplate.Roles)
            {
                var url = PresetLibrary.AssetReference(templates, role, AgentTemplate.BaseUrl(role));
                if (url == AgentTemplate.BaseUrl(role)) continue;
                if (PresetTemplateStore.IsValidAssignment(workspaceRoot, preset, role, url)) continue;
                if (url.StartsWith(localPrefix, StringComparison.Ordinal) &&
                    config.GetObject("agentTemplateAssets")[url] is JsonObject local)
                {
                    if (AgentTemplate.Parse(url, local).Role != role) return true;
                }
                else if (url.StartsWith(AgentTemplate.Preset, StringComparison.Ordinal) ||
                    url.StartsWith(AgentTemplate.Base, StringComparison.Ordinal) ||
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
        if (id.Length <= 6) return false;
        foreach (var directory in new[]
                 {
                     SessionFiles.PluginDirectory(workspace, preset),
                     Path.Combine(SessionFiles.PresetDirectory(workspace, preset), PluginProjects.Folder)
                 })
        {
            var deployment = Path.Combine(directory, id[6..], "deployment.json");
            if (!File.Exists(deployment)) continue;
            try
            {
                if (JsonValues.ParseObject(File.ReadAllText(deployment)).GetString("signer") == signer) return true;
            }
            catch (JsonException) { }
        }
        return false;
    }

    internal void ImportPresetPlugins(string preset, JsonObject config, string stage, string[] archives,
        Action<IReadOnlyDictionary<string, string>> commit, CancellationToken ct)
    {
        var candidates = new List<(string Source, PluginPackage.ArchiveIdentity Identity, PluginPackage? Active)>();
        var legacy = config.GetObject(LegacyOwners);
        foreach (var path in archives)
        {
            PluginPackage? package = null;
            PluginPackage.ArchiveIdentity identity;
            try
            {
                using var input = File.OpenRead(path);
                package = catalog.ReadPackage(input, path, ct: ct);
                identity = new(package.Id, package.PackageName, package.Signer, false, package.PresetId);
            }
            catch (InvalidDataException)
            {
                // Only original, cryptographically verified legacy archives can
                // enter this dormant path. A broken current package still fails.
                if (catalog.ReadIdentity(path, ct) is not { Legacy: true } archived) throw;
                identity = archived;
            }
            if (identity.Id + ".plugin" != Path.GetFileName(path) ||
                identity.PresetId != preset && !(identity.PresetId.Length == 0 && IsLocalDraft(identity.Id, identity.PackageName) &&
                    legacy.GetString(identity.Id) == identity.Signer) ||
                candidates.Any(other => other.Identity.Id == identity.Id || other.Identity.PackageName == identity.PackageName))
                throw new InvalidDataException("A bundled plugin does not belong to this preset.");
            candidates.Add((path, identity, package));
        }

        lock (PackageGate)
        {
            var installed = catalog.Current;
            var added = new List<PluginPackage>();
            var blocked = new Dictionary<string, PluginPackage.ArchiveIdentity>(StringComparer.Ordinal);
            var reserved = catalog.BlockedArchives;
            var files = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var (source, identity, package) in candidates)
            {
                var target = Path.Combine(root, identity.Id + ".plugin");
                var existing = installed.FirstOrDefault(item => item.Id == identity.Id || item.PackageName == identity.PackageName);
                var disabled = reserved.Where(item => File.Exists(item.Key) &&
                    (item.Value.Id == identity.Id || item.Value.PackageName == identity.PackageName)).ToArray();
                if (existing is not null)
                {
                    if (package is null || disabled.Length != 0 || existing.Id != identity.Id || existing.PackageName != identity.PackageName ||
                        existing.Signer != identity.Signer || !WorkspaceTransfer.SameFile(existing.ArchivePath, source, ct))
                        throw new InvalidOperationException("An installed plugin conflicts with this archive.");
                    continue;
                }
                if (disabled.Length != 0 || File.Exists(target))
                {
                    if (package is not null || disabled.Length != 1 || disabled[0].Key != target || disabled[0].Value != identity ||
                        !WorkspaceTransfer.SameFile(target, source, ct))
                        throw new InvalidOperationException("An installed plugin conflicts with this archive.");
                }
                else
                {
                    files.Add(target, source);
                    if (package is null) blocked.Add(target, identity);
                    else
                    {
                        package.CheckGroup(installed.Concat(added));
                        added.Add(ReadPolicy(package with { ArchivePath = target }));
                    }
                }
                var settings = Path.Combine(root, "data", identity.StorageKey, "settings.sqlite");
                if (!File.Exists(settings))
                {
                    var file = Path.Combine(stage, "scopes", identity.Id + ".sqlite");
                    using (var db = new MemoryDb(file))
                        db.Write("host/scope", JsonValues.Serialize(PluginScope.Include(preset).Describe()), internalWrite: true);
                    files.Add(settings, file);
                }
            }
            if (Directory.EnumerateFiles(root, "*.plugin").Take(MaxInstalledPlugins).Count() + added.Count + blocked.Count > MaxInstalledPlugins)
                throw new InvalidOperationException($"At most {MaxInstalledPlugins} plugins can be installed.");

            commit(files);
            foreach (var (path, identity) in blocked) catalog.BlockLegacy(path, identity);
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
