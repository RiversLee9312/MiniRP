using System.Runtime.CompilerServices;
using System.Text;

namespace MiniRP.Core;

internal readonly record struct PluginTypePin(TypeIdentifier Id, string Signer, int Version, string Digest)
{
    internal bool Matches(PluginPackage peer) => Id.Package == peer.PackageName && Signer == peer.Signer &&
        peer.SkillTypeExports.TryGetValue(Id.Skill, out var export) && export.Version == Version && export.Digest == Digest;
}

internal readonly record struct PluginTypeExport(int Version, string Digest);

// A proof belongs to the declaring archive. Its own imports are verified and
// resolved within that archive before its directly exported scopes are exposed.
internal sealed class SkillTypeDependencies
{
    private const string DirectoryName = "type-dependencies";
    private const string Prefix = DirectoryName + "/";
    private const string Suffix = ".plugin";
    private readonly string consumer;
    private readonly string? consumerSigner;
    private readonly string? consumerGroup;
    private readonly Dictionary<string, string> entries = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Provider> providers = new(StringComparer.Ordinal);
    private readonly HashSet<PluginTypePin> pins = [];
    private readonly Func<string, (Stream Stream, long Length)> open;
    private readonly Func<byte[], byte[], string>? platformVerifier;
    private readonly Budget budget;
    private readonly CancellationToken cancellationToken;

    private sealed record Provider(PluginPackage Package, IReadOnlyDictionary<string, SkillTypeScope> Scopes);

    internal SkillTypeDependencies(string consumer, string? consumerSigner, string? consumerGroup, IEnumerable<string> paths,
        Func<string, (Stream Stream, long Length)> open, Func<byte[], byte[], string>? platformVerifier,
        Budget budget, CancellationToken cancellationToken)
    {
        this.consumer = consumer;
        this.consumerSigner = consumerSigner;
        this.consumerGroup = consumerGroup;
        this.open = open;
        this.platformVerifier = platformVerifier;
        this.budget = budget;
        this.cancellationToken = cancellationToken;
        foreach (var path in paths.Where(IsReservedPath))
        {
            var name = PackageFromPath(path);
            if (name == consumer || !entries.TryAdd(name, path))
                throw new InvalidDataException("Invalid or duplicate type dependency: " + path);
        }
    }

    internal static bool IsReservedPath(string path) => path.Equals(DirectoryName, StringComparison.OrdinalIgnoreCase) ||
        path.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase);

    internal static string PackageFromPath(string path)
    {
        if (!path.StartsWith(Prefix, StringComparison.Ordinal) || !path.EndsWith(Suffix, StringComparison.Ordinal) ||
            path.Length <= Prefix.Length + Suffix.Length)
            throw new InvalidDataException("Place a signed type dependency at type-dependencies/<packageName>.plugin.");
        return PluginPackage.PackageIdentifier(path[Prefix.Length..^Suffix.Length]);
    }

    // Include sibling Skills and signed proof images because a local or foreign
    // import can affect an export without changing its own Library bytes.
    internal static string ContractDigest(IEnumerable<string> skillPaths, IReadOnlyDictionary<string, string> hashes)
    {
        var payload = new StringBuilder("MINIRP-SKILL-TYPES/5\n");
        foreach (var path in skillPaths.Concat(hashes.Keys.Where(IsReservedPath)).Order(StringComparer.Ordinal))
            payload.Append(hashes[path]).Append('\t').Append(path).Append('\n');
        return Convert.ToHexString(ContentHash.Compute(Encoding.UTF8.GetBytes(payload.ToString())));
    }

    internal PluginTypePin[] Complete()
    {
        if (entries.Count != providers.Count)
            throw new InvalidDataException("Unused type dependency proof: " + entries.Keys.First(name => !providers.ContainsKey(name)) + ".");
        return pins.OrderBy(pin => pin.Id.ToString(), StringComparer.Ordinal).ToArray();
    }

    internal SkillTypeScope Resolve(TypeIdentifier id, string signer, int version, string digest)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!providers.TryGetValue(id.Package, out var provider))
        {
            if (!entries.TryGetValue(id.Package, out var path))
                throw new InvalidDataException("Missing signed type dependency: " + Prefix + id.Package + Suffix + ".");
            var (source, length) = open(path);
            using (source)
            {
                if (!RuntimeHelpers.TryEnsureSufficientExecutionStack())
                    throw new InvalidDataException("Signed type dependencies are nested too deeply to verify.");
                if (length is <= 0 or > PluginPackage.MaxPackageBytes)
                    throw new InvalidDataException("Invalid signed type dependency size.");
                // ZIP entry streams are forward-only. The parent archive's budget
                // already accounts for this entry's size.
                using var buffered = source.CanSeek ? null : Buffer(source, length);
                var package = PluginPackage.ReadWithTypeScopes(buffered ?? source, out var scopes, platformVerifier: platformVerifier,
                    budget: budget, ct: cancellationToken);
                if (package.PackageName != id.Package)
                    throw new InvalidDataException("The signed type dependency identifies a different package: " + path + ".");
                providers.Add(id.Package, provider = new(package, scopes));
            }
        }

        var pin = Identify(provider.Package, provider.Scopes, id);
        if (pin != new PluginTypePin(id, signer, version, digest))
            throw new InvalidDataException("The signed type dependency does not match the pinned signer, Skill version and digest for " + id + ".");
        // The packer has no trusted consumer identity until its output is signed.
        // Its final verification runs this same check with the verified identity.
        if (consumerSigner is not null && !PluginRpc.AllowsPlugin(
                PluginSkillExports.Find(provider.Package, id.Skill)!.GetObject("access"), consumer, consumerSigner, consumerGroup, provider.Package))
            throw new InvalidDataException("The provider Skill forbids type imports by " + consumer + ": " + id + ".");
        pins.Add(pin);
        return provider.Scopes[id.Skill];
    }

    internal static PluginTypePin Identify(PluginPackage package, IReadOnlyDictionary<string, SkillTypeScope> scopes, TypeIdentifier id)
    {
        if (package.PackageName != id.Package || !scopes.TryGetValue(id.Skill, out var scope) || scope.FindExport(id) is null ||
            !package.SkillTypeExports.TryGetValue(id.Skill, out var export))
            throw new InvalidDataException("The signed plugin does not directly export type " + id + ".");
        return new(id, package.Signer, export.Version, export.Digest);
    }

    private static MemoryStream Buffer(Stream source, long length)
    {
        var bytes = new byte[checked((int)length)];
        source.ReadExactly(bytes);
        return new(bytes, writable: false);
    }

    internal sealed class Budget
    {
        private long remaining = PluginPackage.MaxPackageBytes;

        internal void AddBytes(long length)
        {
            if (length > remaining)
                throw new InvalidDataException("Signed type dependencies exceed the cumulative archive size limit.");
            remaining -= length;
        }
    }
}
