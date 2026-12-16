using System.Text.Json.Nodes;

namespace MiniRP.Core;

internal sealed partial class PluginRuntime
{
    internal const int MaxInstalledPlugins = 32;

    internal static string Resource(string name)
    {
        using var stream = typeof(PluginRuntime).Assembly.GetManifestResourceStream(name)!;
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
    private static readonly Lazy<PluginPackage> Base = new(() =>
    {
        using var source = typeof(PluginRuntime).Assembly.GetManifestResourceStream("MiniRP.BasePlugin.manifest.library")!;
        var manifest = PluginPackage.ReadManifest(source, source.Length);
        PluginSkillExports.Validate(manifest);
        ValidateStateDeclarations(manifest, signed: true);
        ValidateToolPresentations(manifest, signed: true);
        var resources = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["app-info.openui"] = "MiniRP.BasePlugin.appinfo",
            ["notices.md"] = "MiniRP.BasePlugin.notices.md",
            ["LICENSE"] = "MiniRP.BasePlugin.license",
            ["codemode/index.md"] = "MiniRP.BasePlugin.codemode.index",
            ["codemode/guide.md"] = "MiniRP.BasePlugin.codemode.guide"
        };
        foreach (var skill in manifest.GetArray("skills"))
        {
            var id = skill.GetString("name");
            if (skill.GetString("service") != $"minirp://actions/minirp.base/{id}" ||
                skill.GetString("documentation") != $"minirp://assets/minirp.base/guide-{id}" ||
                skill.GetObject("access").ContainsKey("plugins"))
                throw new InvalidDataException("Invalid built-in Agent service binding.");
            resources.Add($"skills/{id}.library", $"MiniRP.BasePlugin.skills.{id}.library");
        }
        foreach (var url in manifest.GetArray("agentTemplates"))
        {
            var id = JsonValues.GetText(url).Split('/')[^1]["agent-".Length..];
            resources.Add($"agents/{id}.library", $"MiniRP.BasePlugin.agents.{id}.library");
        }
        var assets = PluginPackage.ReadAssets(manifest, resources.ContainsKey);
        AgentTemplate.ValidateDeclarations(manifest, true, assets);
        ValidateLibraries(manifest, signed: true, assets);
        return new(manifest.GetString("id"), manifest.GetString("name"), Resource("MiniRP.BasePlugin.index.js"), manifest, BuiltIn: true,
            Assets: assets, Resources: resources);
    });

    private sealed record BaseGuide(string Context, string Instructions, Dictionary<string, JsonObject> Methods,
        JsonObject[] HookReferences);

    // The packaged reference is the only source for method signatures and documentation.
    // Sessions project it to the methods available in the current role and turn.
    private static readonly Lazy<Dictionary<string, BaseGuide>> BaseGuides = new(() =>
    {
        var package = Base.Value;
        var guides = new Dictionary<string, BaseGuide>(StringComparer.Ordinal);
        foreach (var binding in PluginSkillExports.Bindings(package))
        {
            var id = binding.Name;
            var (owner, assetId) = ParseAssetUrl(binding.Skill.GetString("documentation"));
            if (owner != package.PackageName)
                throw new InvalidDataException("Invalid built-in Skill documentation URL.");
            var asset = package.Assets![assetId];
            using var source = typeof(PluginRuntime).Assembly.GetManifestResourceStream(package.Resources![asset.Path])!;
            var data = new byte[source.Length];
            source.ReadExactly(data);
            using var library = LibraryDb.ReadImage(data);
            library.BeginSkillReference();
            var root = library.Get("documentation", "root");
            if (root.GetString("name") != id) throw new InvalidDataException("Mismatched built-in Skill guide.");
            var methods = new Dictionary<string, JsonObject>(StringComparer.Ordinal);
            foreach (var (method, endpoint) in binding.Methods)
            {
                if (method.Length > 64) throw new InvalidDataException("Plugin tool name is too long.");
                if (endpoint.GetString("hostAction") is { Length: > 0 } operation)
                {
                    RequireHostSkill(package, operation, id);
                    if (!HarnessActions.TryGetValue(operation, out var sourceSkill) || sourceSkill != id ||
                        ResolveHostOperation(operation).Method != method || endpoint is not JsonObject { Count: 1 })
                        throw new InvalidDataException("Invalid native Skill binding.");
                }
                else PluginActions.BindRequired(package.Manifest, endpoint.GetString("handler"));
                if (library.Get("methods", method) is not JsonObject doc || doc.GetString("name") != method ||
                    doc.GetString("signature").Length == 0 || doc.GetString("description").Length == 0)
                    throw new InvalidDataException($"Missing built-in Skill method reference for {id}.{method}.");
                if (endpoint.GetString("hostAction").Length == 0 && (doc["parameters"] is not JsonObject ||
                    doc["returns"] is not JsonObject result || result.GetString("type") != "object"))
                    throw new InvalidDataException($"Incomplete built-in service contract for {id}.{method}.");
                methods.Add(method, doc);
            }
            if (root.GetString("context") == "development")
                methods.Add("preview", library.Get("methods", "preview") as JsonObject ??
                    throw new InvalidDataException("Missing OpenUI preview declaration."));
            // A documented dynamic Hook can be returned by an Action without adding
            // a callable event source to the service manifest.
            var hooks = library.Scan("methods", new() { ["lower"] = "event:", ["upper"] = "event;", ["upperOpen"] = true })
                .Select(row => row?["value"] is JsonObject hook && hook.GetString("kind") == "event" &&
                    hook.GetString("name") == row.GetString("key") ? hook.DeepClone().AsObject() :
                    throw new InvalidDataException($"Invalid built-in Skill Hook reference for {id}."))
                .ToArray();
            library.Commit();
            guides.Add(id, new(root.GetString("context"), root.GetString("instructions"), methods, hooks));
        }
        return guides;
    });

    private sealed class PackageCatalog(PluginRuntime owner)
    {
        private PluginPackage[] packages = [];
        private readonly Dictionary<string, PluginPackage.ArchiveIdentity> disabled = new(StringComparer.Ordinal);
        public object Gate { get; } = new();
        public PluginPackage.ArchiveIdentity[] LegacyPackages
        {
            get { lock (Gate) return disabled.Values.Where(item => item.Legacy).ToArray(); }
        }
        public PluginPackage.ArchiveIdentity[] BlockedPackages
        {
            get { lock (Gate) return disabled.Values.ToArray(); }
        }
        public PluginPackage[] Current => Volatile.Read(ref packages);

        public void Load()
        {
            Directory.CreateDirectory(owner.root);
            var installed = new List<PluginPackage> { Base.Value };
            lock (Gate) disabled.Clear();
            foreach (var path in Directory.EnumerateFiles(owner.root, "*.plugin").Order(StringComparer.Ordinal).Take(MaxInstalledPlugins))
            {
                try
                {
                    using var stream = File.OpenRead(path);
                    var package = ReadPackage(stream, path, allowLegacy: true);
                    if (Path.GetFileNameWithoutExtension(path) == package.Id && package.PackageName != Base.Value.PackageName)
                        installed.Add(package with { Enabled = owner.ReadEnabled(package) });
                }
                catch (Exception error)
                {
                    try
                    {
                        if (ReadIdentity(path) is { } identity)
                        {
                            lock (Gate) disabled.Add(path, identity);
                            if (identity.Legacy)
                            {
                                owner.Fault(Path.GetFileName(path), error.Message, upgrade: true);
                                continue;
                            }
                        }
                    }
                    catch (Exception identityError) when (identityError is IOException or InvalidDataException or ArgumentException or
                        InvalidOperationException or System.Security.Cryptography.CryptographicException or System.Text.Json.JsonException) { }
                    owner.Fault(Path.GetFileName(path), error.Message);
                }
            }
            // A copied workspace may contain multiple conflicting archives. Never let
            // filesystem enumeration order select a trusted group owner.
            var external = installed.Where(p => !p.BuiltIn).ToArray();
            var duplicateNames = external.GroupBy(p => p.PackageName, StringComparer.Ordinal)
                .Where(group => group.Skip(1).Any()).Select(group => group.Key).ToHashSet(StringComparer.Ordinal);
            var conflictingGroups = external.GroupBy(p => p.GroupId, StringComparer.Ordinal)
                .Where(group => group.Select(p => p.Signer).Distinct(StringComparer.OrdinalIgnoreCase).Skip(1).Any())
                .Select(group => group.Key).ToHashSet(StringComparer.Ordinal);
            var collisions = external.Where(p => duplicateNames.Contains(p.PackageName) || conflictingGroups.Contains(p.GroupId));
            foreach (var package in collisions)
            {
                installed.Remove(package);
                lock (Gate) disabled[package.ArchivePath] = new(package.Id, package.PackageName, package.Signer, false);
                owner.Fault(package.Id, duplicateNames.Contains(package.PackageName)
                    ? "Multiple archives claim this plugin package." : "Plugin group belongs to multiple signers.");
            }
            Replace(installed.ToArray());
        }

        public PluginPackage ReadPackage(Stream source, string path = "", bool allowLegacy = false, CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            return PluginPackage.Read(source, path, allowLegacy, PlatformVerifier(ct));
        }

        private PluginPackage.ArchiveIdentity? ReadIdentity(string path)
        {
            using var input = File.OpenRead(path);
            return PluginPackage.ReadArchivedIdentity(input, PlatformVerifier(default));
        }

        private Func<byte[], byte[], string>? PlatformVerifier(CancellationToken ct)
        {
    #if MINIRP_ANDROID_BIONIC
            return (payload, signature) =>
            {
                using var deadline = CancellationTokenSource.CreateLinkedTokenSource(owner.stop.Token, ct);
                var reply = owner.port.CallHost("plugin_verify", new()
                {
                    ["payload"] = Convert.ToBase64String(payload),
                    ["signature"] = Convert.ToBase64String(signature)
                }, deadline.Token, TimeSpan.FromSeconds(15)).GetAwaiter().GetResult();
                var signer = reply.GetString("signer");
                if (signer.Length != 64 || signer.Any(value => !char.IsAsciiHexDigit(value)))
                    throw new InvalidDataException("Invalid plugin signer fingerprint.");
                return signer.ToUpperInvariant();
            };
    #else
            return null;
    #endif
        }

        public void Replace(PluginPackage[] installed)
        {
            lock (Gate)
            {
                for (var i = 0; i < installed.Length; i++) installed[i].CheckGroup(installed.Take(i));
                var former = Interlocked.Exchange(ref packages, installed);
                owner.RetirePackages(former, installed);
            }
        }

        public PluginPackage Install(string source, bool inspect, PluginScope? initialScope = null, JsonObject? environment = null)
        {
            if (!source.EndsWith(".plugin", StringComparison.OrdinalIgnoreCase)) throw new ArgumentException("Choose a .plugin archive.");
            using var input = File.OpenRead(source);
            var package = ReadPackage(input);
            lock (Gate)
            {
                package.CheckGroup(Current.Where(item => item.Id != package.Id));
                var conflicts = Current.Where(item => item.Id == package.Id || item.PackageName == package.PackageName);
                if (conflicts.Any(existing => existing.Id != package.Id || existing.BuiltIn ||
                    existing.Signed && (existing.Signer != package.Signer || existing.PackageName != package.PackageName)))
                    throw new InvalidOperationException("An installed package can only be updated by its verified signer.");
                var target = Path.Combine(owner.root, package.Id + ".plugin");
                var isNew = !File.Exists(target);
                foreach (var (path, identity) in disabled)
                    if (File.Exists(path) && (path == target || identity.PackageName == package.PackageName || identity.Id == package.Id))
                        RequireSameIdentity(path, identity);
                if (!isNew && Current.All(existing => existing.Id != package.Id) && !disabled.ContainsKey(target) &&
                    ReadIdentity(target) is { } former)
                    RequireSameIdentity(target, former);
                if (inspect) return package;
                if (isNew && Directory.EnumerateFiles(owner.root, "*.plugin").Take(MaxInstalledPlugins).Count() >= MaxInstalledPlugins)
                    throw new InvalidOperationException($"At most {MaxInstalledPlugins} plugins can be installed.");
                package = package with { Enabled = owner.ReadEnabled(package) };
                var temp = target + ".tmp";
                input.Position = 0;
                try
                {
                    using (var output = File.Create(temp)) input.CopyTo(output);
                    if (isNew && (initialScope is not null || package.PresetId.Length > 0))
                        owner.SaveScope(package, initialScope ?? PluginScope.Include(package.PresetId));
                    if (isNew) File.Move(temp, target);
                    else File.Replace(temp, target, destinationBackupFileName: null);
                }
                finally { File.Delete(temp); }
                package = package with { ArchivePath = target };
                disabled.Remove(target);
                Replace([.. Current.Where(item => item.Id != package.Id), package]);
                owner.PublishEnabled(package, environment ?? new());
                return package;

                void RequireSameIdentity(string path, PluginPackage.ArchiveIdentity identity)
                {
                    if (path != target || identity.Id != package.Id || identity.PackageName != package.PackageName ||
                        identity.Signer != package.Signer)
                        throw new InvalidOperationException("An installed package can only be updated by its verified signer.");
                }
            }
        }

        public void Uninstall(string id)
        {
            lock (Gate)
            {
                if (Current.Any(package => package.Id == id && package.BuiltIn))
                    throw new InvalidOperationException("Built-in plugins cannot be uninstalled.");
                var path = Path.Combine(owner.root, PluginPackage.Identifier(id) + ".plugin");
                File.Delete(path);
                disabled.Remove(path);
                Replace(Current.Where(item => item.Id != id).ToArray());
            }
        }
    }
}
