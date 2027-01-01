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
    private static readonly Lazy<(PluginPackage Package, IReadOnlyDictionary<string, SkillTypeScope> Scopes)> BaseDefinitions = new(() =>
    {
        using var source = typeof(PluginRuntime).Assembly.GetManifestResourceStream("MiniRP.BasePlugin.manifest.library")!;
        var manifest = PluginManifestEncoding.Decode(PluginPackage.ReadManifest(source, source.Length));
        var resources = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["app-info.openui"] = "MiniRP.BasePlugin.appinfo",
            ["notices.md"] = "MiniRP.BasePlugin.notices.md",
            ["LICENSE"] = "MiniRP.BasePlugin.license",
            ["codemode/index.md"] = "MiniRP.BasePlugin.codemode.index",
            ["codemode/guide.md"] = "MiniRP.BasePlugin.codemode.guide"
        };
        foreach (var asset in manifest.GetArray("assets"))
        {
            var path = asset.GetString("path");
            if (path.StartsWith("skills/", StringComparison.Ordinal) && path.EndsWith(".library", StringComparison.Ordinal))
                resources.Add(path, "MiniRP.BasePlugin." + path.Replace('/', '.'));
        }
        foreach (var url in manifest.GetArray("agentTemplates"))
        {
            var id = JsonValues.GetText(url).Split('/')[^1]["agent-".Length..];
            resources.Add($"agents/{id}.library", $"MiniRP.BasePlugin.agents.{id}.library");
        }
        var assets = PluginPackage.ReadAssets(manifest, resources.ContainsKey);
        var scopes = SkillLibraries.Load(manifest, assets, path => Embedded(resources[path]), builtIn: true);
        PluginSkillExports.Validate(manifest);
        ValidateStateDeclarations(manifest, signed: true);
        ValidateToolPresentations(manifest, signed: true);
        AgentTemplate.ValidateDeclarations(manifest, true, assets);
        ValidateLibraries(manifest, signed: true, assets);
        return (new(manifest.GetString("id"), manifest.GetString("name"), Resource("MiniRP.BasePlugin.index.js"), manifest, BuiltIn: true,
            Assets: assets, Resources: resources), scopes);
    });
    private static readonly Lazy<PluginPackage> Base = new(() => BaseDefinitions.Value.Package);

    private static byte[] Embedded(string resource)
    {
        using var source = typeof(PluginRuntime).Assembly.GetManifestResourceStream(resource)
            ?? throw new InvalidDataException("Missing embedded Library " + resource);
        var bytes = new byte[source.Length];
        source.ReadExactly(bytes);
        return bytes;
    }

    private sealed record BaseGuide(string Context, string Instructions, Dictionary<string, JsonObject> Methods,
        JsonObject[] HookReferences, Dictionary<string, JsonObject> References, SkillDocument Document);

    // The guide supplies usage and descriptions. Registered native Actions share
    // the same validation and signature in both guest environments.
    private static readonly Lazy<Dictionary<string, BaseGuide>> BaseGuides = new(() =>
    {
        var (package, scopes) = BaseDefinitions.Value;
        var guides = new Dictionary<string, BaseGuide>(StringComparer.Ordinal);
        foreach (var binding in PluginSkillExports.Bindings(package))
        {
            var id = binding.Name;
            var (owner, assetId) = ParseAssetUrl(binding.Skill.GetString("documentation"));
            if (owner != package.PackageName)
                throw new InvalidDataException("Invalid built-in Skill documentation URL.");
            var asset = package.Assets![assetId];
            var doc = SkillDocumentation.Read(Embedded(package.Resources![asset.Path]));
            if (doc.Metadata.GetString("name") != id) throw new InvalidDataException("Mismatched built-in Skill guide.");
            var types = new SkillTypeCompiler(scopes[id], builtIn: true);
            var context = id switch { "Search" => "search", "Assets" => "assets", "PluginDev" => "development", _ => "" };
            var table = doc.Metadata.GetObject("guide").GetString("table");
            using var knowledge = LibraryDb.ReadImage(Embedded("MiniRP.BasePlugin.skills.knowledge.library"));
            knowledge.Begin([table], "readonly");
            var instructions = knowledge.Get(table, "overview").GetString("content");
            knowledge.Commit();
            var methods = new Dictionary<string, JsonObject>(StringComparer.Ordinal);
            foreach (var (method, endpoint) in binding.Methods)
            {
                if (!SkillNaming.Member(method)) throw new InvalidDataException("Invalid built-in Action name.");
                JsonObject? native = null;
                if (endpoint.GetString("hostAction") is { Length: > 0 } operation)
                {
                    RequireHostSkill(package, operation, binding.Name);
                    var route = ResolveHostOperation(operation);
                    if (!HarnessActions.TryGetValue(operation, out var sourceSkill) || sourceSkill != binding.Name ||
                        route.Method != method || endpoint is not JsonObject { Count: 1 })
                        throw new InvalidDataException("Invalid native Skill binding.");
                    native = HostSkills!.Value.GetObject(route.Skill).GetObject("methods").GetObject(method);
                }
                else PluginActions.BindRequired(package.Manifest, endpoint.GetString("handler"));
                var declaration = doc.Actions.Single(item => item.GetString("name") == method);
                var reference = native?.DeepClone().AsObject() ?? types.Action(declaration);
                if (context == "assets" && reference["returns"] is JsonObject response)
                    response["additionalProperties"] = true;
                reference["name"] = method;
                reference["description"] = declaration.GetString("summary");
                reference["usage"] = declaration.GetString("desc");
                if (context == "search") reference["basic"] = true;
                methods.Add(method, reference);
            }
            if (context == "development")
            {
                var preview = types.Action(doc.Actions.Single(item => item.GetString("name") == "preview"));
                preview.GetObject("returns")["additionalProperties"] = true;
                preview["name"] = "preview";
                methods.Add("preview", preview);
            }
            guides.Add(binding.Name, new(context, instructions, methods, doc.Hooks, new(StringComparer.Ordinal), doc));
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
        public KeyValuePair<string, PluginPackage.ArchiveIdentity>[] BlockedArchives
        {
            get { lock (Gate) return disabled.ToArray(); }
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
                    var package = ReadPackage(stream, path);
                    if (Path.GetFileNameWithoutExtension(path) == package.Id && package.PackageName != Base.Value.PackageName)
                        installed.Add(owner.ReadPolicy(package));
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
                lock (Gate) disabled[package.ArchivePath] = new(package.Id, package.PackageName, package.Signer,
                    false, package.PresetId, package.Name, package.Manifest.GetString("version"));
                owner.Fault(package.Id, duplicateNames.Contains(package.PackageName)
                    ? "Multiple archives claim this plugin package." : "Plugin group belongs to multiple signers.");
            }
            Replace(installed.ToArray());
        }

        public PluginPackage ReadPackage(Stream source, string path = "", CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            return PluginPackage.Read(source, path, PlatformVerifier(ct), ct);
        }

        public PluginPackage.ArchiveIdentity? ReadIdentity(string path, CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            using var input = File.OpenRead(path);
            return PluginPackage.ReadArchivedIdentity(input, PlatformVerifier(ct));
        }

        public void BlockLegacy(string path, PluginPackage.ArchiveIdentity identity)
        {
            lock (Gate) disabled[path] = identity;
            owner.Fault(identity.Id, "Legacy plugin disabled. Ask PresetAgent to upgrade this plugin.", upgrade: true);
        }

        internal Func<byte[], byte[], string>? PlatformVerifier(CancellationToken ct)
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
                var preserveLegacy = false;
                foreach (var (path, identity) in disabled)
                    if (File.Exists(path) && (path == target || identity.PackageName == package.PackageName || identity.Id == package.Id))
                        RequireSameIdentity(path, identity);
                if (!isNew && Current.All(existing => existing.Id != package.Id) && !disabled.ContainsKey(target) &&
                    ReadIdentity(target) is { } former)
                    RequireSameIdentity(target, former);
                if (inspect) return package;
                if (isNew && Directory.EnumerateFiles(owner.root, "*.plugin").Take(MaxInstalledPlugins).Count() >= MaxInstalledPlugins)
                    throw new InvalidOperationException($"At most {MaxInstalledPlugins} plugins can be installed.");
                package = owner.ReadPolicy(package);
                var temp = target + ".tmp";
                input.Position = 0;
                try
                {
                    using (var output = File.Create(temp)) input.CopyTo(output);
                    if (isNew && (initialScope is not null || package.PresetId.Length > 0))
                        owner.SaveScope(package, initialScope ?? PluginScope.Include(package.PresetId));
                    if (isNew) File.Move(temp, target);
                    else
                    {
                        string? backup = null;
                        if (preserveLegacy)
                        {
                            var directory = Directory.CreateDirectory(Path.Combine(owner.root, "upgrade-backups"));
                            backup = Path.Combine(directory.FullName, package.Id + "." + WorkspaceIds.New() + ".plugin");
                        }
                        File.Replace(temp, target, backup);
                    }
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
                    preserveLegacy |= identity.Legacy;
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
