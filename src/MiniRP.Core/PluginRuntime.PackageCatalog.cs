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
        var manifest = JsonValues.ParseObject(Resource("MiniRP.BasePlugin.manifest.json"));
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
        foreach (var url in manifest.GetArray("agentTemplates"))
        {
            var id = JsonValues.GetText(url).Split('/')[^1]["agent-".Length..];
            resources.Add($"agents/{id}.json", $"MiniRP.BasePlugin.agents.{id}.json");
        }
        var assets = PluginPackage.ReadAssets(manifest, resources.ContainsKey);
        AgentTemplate.ValidateDeclarations(manifest, true, assets);
        ValidateLibraries(manifest, signed: true, assets);
        return new(manifest.GetString("id"), manifest.GetString("name"), Resource("MiniRP.BasePlugin.index.js"), manifest, BuiltIn: true,
            Assets: assets, Resources: resources);
    });

    private sealed class PackageCatalog(PluginRuntime owner)
    {
        private PluginPackage[] packages = [];
        public object Gate { get; } = new();
        public PluginPackage[] Current => Volatile.Read(ref packages);

        public void Load()
        {
            Directory.CreateDirectory(owner.root);
            var installed = new List<PluginPackage> { Base.Value };
            foreach (var path in Directory.EnumerateFiles(owner.root, "*.plugin").Order(StringComparer.Ordinal).Take(32))
            {
                try
                {
                    using var stream = File.OpenRead(path);
                    var package = ReadPackage(stream, path, allowLegacy: true);
                    if (Path.GetFileNameWithoutExtension(path) == package.Id && installed.All(item => item.PackageName != package.PackageName))
                        installed.Add(package with { Enabled = owner.ReadEnabled(package) });
                }
                catch (Exception error) { owner.Fault(Path.GetFileName(path), error.Message); }
            }
            Replace(installed.ToArray());
        }

        public PluginPackage ReadPackage(Stream source, string path = "", bool allowLegacy = false, CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
    #if MINIRP_ANDROID_BIONIC
            return PluginPackage.Read(source, path, allowLegacy, (payload, signature) =>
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
            });
    #else
            return PluginPackage.Read(source, path, allowLegacy);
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
                if (inspect) return package;
                var target = Path.Combine(owner.root, package.Id + ".plugin");
                var isNew = !File.Exists(target);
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
                Replace([.. Current.Where(item => item.Id != package.Id), package]);
                owner.PublishEnabled(package, environment ?? new());
                return package;
            }
        }

        public void Uninstall(string id)
        {
            lock (Gate)
            {
                if (Current.Any(package => package.Id == id && package.BuiltIn))
                    throw new InvalidOperationException("Built-in plugins cannot be uninstalled.");
                File.Delete(Path.Combine(owner.root, PluginPackage.Identifier(id) + ".plugin"));
                Replace(Current.Where(item => item.Id != id).ToArray());
            }
        }
    }
}
