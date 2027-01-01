using System.IO.Compression;
using System.Text.Json.Nodes;
using System.Security.Cryptography.X509Certificates;

namespace MiniRP.Core;

/// <summary>Packages a plugin with the same parser and signature contract used by both hosts.</summary>
public static class PluginArchive
{
    public static void Pack(string sourceDirectory, string destinationFile, X509Certificate2 certificate)
    {
#if MINIRP_ANDROID_BIONIC
        throw new PlatformNotSupportedException("Use the Android host to sign plugin archives.");
#else
        if (!certificate.HasPrivateKey) throw new ArgumentException("The certificate has no private signing key.");
        Pack(sourceDirectory, destinationFile, (payload, _) => Task.FromResult(PluginSignature.Sign(payload, certificate)),
            path => Verify(path).Signer, CancellationToken.None).GetAwaiter().GetResult();
#endif
    }

    internal static async Task<string> Pack(string sourceDirectory, string destinationFile,
        Func<byte[], CancellationToken, Task<byte[]>> sign, Func<string, string> verify, CancellationToken ct,
        HostPort? port = null, Func<byte[], byte[], string>? platformVerifier = null)
    {
        ct.ThrowIfCancellationRequested();
        var source = Path.GetFullPath(sourceDirectory);
        var destination = Path.GetFullPath(destinationFile);
        var root = Path.TrimEndingDirectorySeparator(HostFilePath.Key(source)) + Path.DirectorySeparatorChar;
        var comparer = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        if (!destination.EndsWith(".plugin", StringComparison.OrdinalIgnoreCase) || HostFilePath.Key(destination).StartsWith(root, comparer))
            throw new ArgumentException("Choose a .plugin destination outside the source directory.");
        var inputs = new Dictionary<string, string>(StringComparer.Ordinal);
        var outputs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var options = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint };
        long total = 0;
        foreach (var file in Directory.EnumerateFiles(source, "*", options))
        {
            ct.ThrowIfCancellationRequested();
            var name = Path.GetRelativePath(source, file).Replace(Path.DirectorySeparatorChar, '/');
            if (SkillTypeDependencies.IsReservedPath(name)) SkillTypeDependencies.PackageFromPath(name);
            if (PluginCompiler.DevelopmentOnly(name)) continue;
            if (!PluginPackage.SafePath(name) || name.Equals(PluginSignature.EntryName, StringComparison.OrdinalIgnoreCase)
                || !outputs.Add(PluginCompiler.Output(name)))
                throw new InvalidDataException("Invalid or conflicting package entry: " + name);
            if (outputs.Count >= 256 || (total += new FileInfo(file).Length) > PluginPackage.MaxPackageBytes - 65536)
                throw new InvalidDataException("The plugin exceeds the archive size or entry limit.");
            inputs.Add(name, file);
        }
        if (!inputs.TryGetValue(PluginPackage.ManifestFile, out var manifestPath) ||
            inputs.Keys.Any(path => path.Equals("manifest.json", StringComparison.OrdinalIgnoreCase)))
            throw new InvalidDataException("The only supported manifest is manifest.library. Ask PresetAgent to migrate older plugins.");
        JsonObject manifest;
        using (var input = File.OpenRead(manifestPath)) manifest = PluginPackage.ReadManifest(input, input.Length);
        PluginPackage.PackageIdentifier(manifest.GetString("packageName"));
        if (manifest.ContainsKey("skillContractVersion") &&
            manifest.GetInt32("skillContractVersion") != PluginPackage.SkillContractVersion)
            throw new InvalidDataException($"A draft must use Skill contract version {PluginPackage.SkillContractVersion}.");
        if (manifest.GetArray("skills").Any(item => item is not JsonObject { Count: 2 } || item.GetString("type") != "asset"))
            throw new InvalidDataException("Declare Skill Library references only. Ask PresetAgent to upgrade legacy plugins.");
        manifest = PluginManifestEncoding.Decode(manifest, legacyDraft: true);
        manifest["skillContractVersion"] = PluginPackage.SkillContractVersion;
        if (SkillTypeDependencies.IsReservedPath(manifest.GetString("entry")))
            throw new InvalidDataException("A type dependency cannot be a plugin entry point.");
        var compiled = await PluginCompiler.Compile(inputs, manifest, port, ct);
        // The archive contains the authored references. Validate a separate runtime projection before signing.
        var projection = manifest.DeepClone().AsObject();
        var assets = PluginPackage.ReadAssets(projection, inputs.ContainsKey);
        var budget = new SkillTypeDependencies.Budget();
        budget.AddBytes(total);
        var typeDependencies = new SkillTypeDependencies(manifest.GetString("packageName"), null, null, inputs.Keys, path =>
        {
            var input = File.OpenRead(inputs[path]);
            return (input, input.Length);
        }, platformVerifier, budget, ct);
        SkillLibraries.Load(projection, assets, path =>
        {
            ct.ThrowIfCancellationRequested();
            return File.ReadAllBytes(inputs[path]);
        }, typeDependencies: typeDependencies);
        typeDependencies.Complete();
        PluginActions.Validate(projection);
        PluginRuntime.ValidateStateDeclarations(projection, true);
        PluginRuntime.ValidateToolPresentations(projection, true);
        var published = LibraryDb.Document("manifest", PluginManifestEncoding.Encode(manifest));

        var temp = destination + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var archive = ZipFile.Open(temp, ZipArchiveMode.Create))
            {
                foreach (var (name, file) in inputs)
                {
                    ct.ThrowIfCancellationRequested();
                    if (name == PluginPackage.ManifestFile)
                    {
                        using var output = archive.CreateEntry(name, CompressionLevel.Optimal).Open();
                        await output.WriteAsync(published, ct);
                    }
                    else if (compiled[name] is { } script)
                    {
                        using var output = archive.CreateEntry(PluginCompiler.Output(name), CompressionLevel.Optimal).Open();
                        await output.WriteAsync(System.Text.Encoding.UTF8.GetBytes(script.GetValue<string>()), ct);
                    }
                    else archive.CreateEntryFromFile(file, name, CompressionLevel.Optimal);
                }
            }
            byte[] payload;
            using (var archive = ZipFile.OpenRead(temp)) (payload, _) = PluginSignature.Payload(archive);
            var signature = await sign(payload, ct);
            ct.ThrowIfCancellationRequested();
            using (var archive = ZipFile.Open(temp, ZipArchiveMode.Update))
            using (var output = archive.CreateEntry(PluginSignature.EntryName).Open()) output.Write(signature);
            var signer = verify(temp);
            PluginLegacyMigration.RequireOriginalSigner(source, manifest.GetString("id"),
                manifest.GetString("packageName"), signer);
            ct.ThrowIfCancellationRequested();
            File.Move(temp, destination, overwrite: false);
            return signer;
        }
        finally { File.Delete(temp); }
    }

    public static (string PackageName, string Signer) Verify(string path)
    {
        using var input = File.OpenRead(path);
        var package = PluginPackage.Read(input);
        return (package.PackageName, package.Signer);
    }

    /// <summary>Reads a type pin from a locally supplied, verified provider archive.</summary>
    public static (string Id, string Signer, int Version, string Digest) IdentifyType(string path, string typeId)
    {
        var id = TypeIdentifier.Parse(typeId);
        using var input = File.OpenRead(path);
        var package = PluginPackage.ReadWithTypeScopes(input, out var scopes);
        var pin = SkillTypeDependencies.Identify(package, scopes, id);
        return (pin.Id.ToString(), pin.Signer, pin.Version, pin.Digest);
    }
}
