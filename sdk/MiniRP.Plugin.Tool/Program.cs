using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json.Nodes;
using MiniRP.Core;

try
{
    switch (args)
    {
        case ["skills", "generate", var destination]:
        {
            var source = File.ReadAllText(destination).Replace("\r\n", "\n", StringComparison.Ordinal);
            const string startMarker = "// <generated-skill-contracts>";
            const string endMarker = "// </generated-skill-contracts>";
            var start = source.IndexOf(startMarker, StringComparison.Ordinal);
            var end = source.IndexOf(endMarker, StringComparison.Ordinal);
            if (start < 0 || end < start) throw new InvalidDataException("Missing SDK contract generation markers.");
            File.WriteAllText(destination, source[..start] + PluginRuntime.GenerateSkillSdk().TrimEnd('\n') + source[(end + endMarker.Length)..]);
            break;
        }
        case ["library", "import", var store, var source, var destination]:
        {
            var document = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(source))!.AsObject();
            var bytes = LibraryDocument.Encode(store, document);
            if (!System.Text.Json.Nodes.JsonNode.DeepEquals(document, LibraryDocument.Decode(store, bytes)))
                throw new InvalidDataException("Library verification failed.");
            using var output = File.Open(destination, FileMode.CreateNew);
            output.Write(bytes);
            break;
        }
        case ["library", "export", var store, var source]:
            Console.WriteLine(LibraryDocument.Decode(store, File.ReadAllBytes(source)).ToJsonString());
            break;
        case ["certificate", var path]:
        {
            var password = Password();
            if (MacPluginCertificates.IsSupported)
            {
                MacPluginCertificates.Create(path, password);
                break;
            }
            using var key = RSA.Create(3072);
            var request = new CertificateRequest("CN=MiniRP Plugin", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, critical: true));
            using var certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow.AddYears(10));
            using var file = File.Open(path, FileMode.CreateNew);
            file.Write(certificate.Export(X509ContentType.Pfx, password));
            break;
        }
        case ["pack", var directory, var certificatePath, var output]:
        {
            var password = Password();
            if (MacPluginCertificates.IsSupported)
                MacPluginCertificates.Pack(ExampleBuildDirectory(directory), certificatePath, password, output);
            else
            {
                using var certificate = X509CertificateLoader.LoadPkcs12FromFile(certificatePath, password,
                    X509KeyStorageFlags.EphemeralKeySet | X509KeyStorageFlags.Exportable);
                PluginArchive.Pack(ExampleBuildDirectory(directory), output, certificate);
            }
            PrintIdentity(output);
            break;
        }
        case ["verify", var path]:
            PrintIdentity(path);
            break;
        case ["type", "identify", var archive, var id]:
        {
            var pin = PluginArchive.IdentifyType(archive, id);
            Console.WriteLine(new JsonObject
            {
                ["id"] = pin.Id, ["signer"] = pin.Signer, ["version"] = pin.Version, ["digest"] = pin.Digest
            }.ToJsonString());
            break;
        }
        case ["migrate", var archive, var draft] when (draft.Length > 0):
        {
            PrintMigration(PluginLegacyMigration.Migrate(archive, draft));
            break;
        }
        case ["migrate", var archive, var draft, var expectedSigner]:
        {
            PrintMigration(PluginLegacyMigration.Migrate(archive, draft, expectedSigner));
            break;
        }
        default:
            Console.Error.WriteLine("Usage: skills generate <output.d.ts> | library import <store> <input.json> <output.library> | library export <store> <input.library> | certificate <output.pfx> | pack <source-dir> <certificate.pfx> <output.plugin> | verify <file.plugin> | type identify <provider.plugin> <id> | migrate <legacy.plugin> <draft-dir> [expected-signer]");
            return 2;
    }
    return 0;
}
catch (Exception error)
{
    Console.Error.WriteLine(error.Message);
    return 1;
}

static string Password() => (Environment.GetEnvironmentVariable("MINIRP_SIGNING_PASSWORD")
    ?? Environment.GetEnvironmentVariable("MINICHAT_SIGNING_PASSWORD")) is { Length: > 0 } password
    ? password
    : throw new InvalidOperationException("Set MINIRP_SIGNING_PASSWORD for the signing key.");

// Repository examples contain reviewable development sources. Only sign the
// compiled directory, and leave the normal manifest.library contract untouched.
static string ExampleBuildDirectory(string path)
{
    var directory = new DirectoryInfo(path);
    if (!File.Exists(Path.Combine(directory.FullName, "manifest.jsonl"))) return path;
    if (directory is not { Name: "plugin", Parent: { Name: var example, Parent: { Name: "examples", Parent: { } root } } } ||
        !File.Exists(Path.Combine(root.FullName, "MiniRP.slnx")))
        throw new InvalidDataException("Compile Library sources into a separate package directory before signing.");
    return Path.Combine(root.FullName, "artifacts", "libraries", "examples", example, "plugin");
}

static void PrintIdentity(string path)
{
    var (package, signer) = PluginArchive.Verify(path);
    Console.WriteLine(package);
    Console.WriteLine(signer);
}

static void PrintMigration(LegacyDraftMigration result)
{
    Console.WriteLine(result.PackageName);
    Console.WriteLine(result.Signer);
}
