using System.Text.Json.Nodes;

namespace MiniRP.Core;

internal sealed partial class PluginRuntime
{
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

    private sealed record BaseGuide(string Instructions, Dictionary<string, JsonObject> Methods);

    // The packaged reference is the only source for method signatures and documentation.
    // Sessions project it to the methods available in the current role and turn.
    private static readonly Lazy<Dictionary<string, BaseGuide>> BaseGuides = new(() =>
    {
        var package = Base.Value;
        var guides = new Dictionary<string, BaseGuide>(StringComparer.Ordinal);
        foreach (var skill in package.Manifest.GetArray("skills"))
        {
            var id = skill.GetString("name");
            var asset = package.Assets!["guide-" + id];
            using var source = typeof(PluginRuntime).Assembly.GetManifestResourceStream(package.Resources![asset.Path])!;
            var data = new byte[source.Length];
            source.ReadExactly(data);
            using var library = LibraryDb.ReadImage(data);
            library.BeginSkillReference();
            var root = library.Get("documentation", "root");
            if (root.GetString("name") != id) throw new InvalidDataException("Mismatched built-in Skill guide.");
            var methods = new Dictionary<string, JsonObject>(StringComparer.Ordinal);
            foreach (var (method, binding) in package.Manifest.GetObject("actions").GetObject("services").GetObject(id).GetObject("methods"))
            {
                PluginActions.BindRequired(package.Manifest, binding.GetString("handler"));
                if (library.Get("methods", method) is not JsonObject doc || doc.GetString("name") != method ||
                    doc.GetString("signature").Length == 0 || doc.GetString("description").Length == 0)
                    throw new InvalidDataException($"Missing built-in Skill method reference for {id}.{method}.");
                methods.Add(method, doc);
            }
            library.Commit();
            guides.Add(id, new(root.GetString("instructions"), methods));
        }
        return guides;
    });

    private sealed class PackageCatalog(PluginRuntime owner)
    {
        private PluginPackage[] packages = [];
        private readonly Dictionary<string, PluginPackage.ArchiveIdentity> disabled = new(StringComparer.Ordinal);
        public object Gate { get; } = new();
        public PluginPackage[] Current => Volatile.Read(ref packages);

        public void Load()
        {
            Directory.CreateDirectory(owner.root);
            var installed = new List<PluginPackage> { Base.Value };
            disabled.Clear();
            foreach (var path in Directory.EnumerateFiles(owner.root, "*.plugin").Order(StringComparer.Ordinal).Take(32))
            {
                try
                {
                    using var stream = File.OpenRead(path);
                    var package = ReadPackage(stream, path, allowLegacy: true);
                    if (Path.GetFileNameWithoutExtension(path) == package.Id && installed.All(item => item.PackageName != package.PackageName))
                        installed.Add(package with { Enabled = owner.ReadEnabled(package) });
                }
                catch (Exception error)
                {
                    try
                    {
                        if (ReadIdentity(path) is { } identity) disabled.Add(path, identity);
                    }
                    catch (Exception identityError) when (identityError is IOException or InvalidDataException or ArgumentException or
                        InvalidOperationException or System.Security.Cryptography.CryptographicException or System.Text.Json.JsonException) { }
                    owner.Fault(Path.GetFileName(path), error.Message);
                }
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
                if (isNew && Directory.EnumerateFiles(owner.root, "*.plugin").Take(32).Count() >= 32)
                    throw new InvalidOperationException("At most 32 plugins can be installed.");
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
