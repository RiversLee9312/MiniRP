using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Security.Cryptography;

namespace MiniRP.Core.Tests;

[TestClass]
public sealed class NativeDependencyTests
{
    [TestMethod]
    public void CoreCannotIntroduceOpenSslHashProvidersOnBionic()
    {
        // Inspect compiled references so using aliases and indirect static imports are covered.
        using var file = File.OpenRead(typeof(ContentHash).Assembly.Location);
        using var image = new PEReader(file);
        var metadata = image.GetMetadataReader();
        foreach (var handle in metadata.MemberReferences)
        {
            var member = metadata.GetMemberReference(handle);
            Assert.AreNotEqual("set_AllowDuplicateProperties", metadata.GetString(member.Name),
                "System.Text.Json's duplicate-property check can abort on Android. Use StrictJson.Parse.");
        }
        foreach (var handle in metadata.TypeReferences)
        {
            var type = metadata.GetTypeReference(handle);
            if (metadata.GetString(type.Namespace) != "System.Security.Cryptography") continue;
            var name = metadata.GetString(type.Name);
            Assert.IsFalse(name.StartsWith("SHA", StringComparison.Ordinal) ||
                name.StartsWith("HMAC", StringComparison.Ordinal) ||
                name is "MD5" or "IncrementalHash" or "HashAlgorithm" or "CryptoConfig" or "RandomNumberGenerator",
                $"The Android NativeAOT OpenSSL shim can abort on {name}. Use ContentHash for SHA-256.");
        }
    }

    [TestMethod]
    public void StrictParsingRejectsEscapedDuplicateKeysAtEveryDepth()
    {
        const string json = """[{"payload":{"a":1,"\u0061":2}}]""";
        Assert.ThrowsExactly<System.Text.Json.JsonException>(() => StrictJson.Parse(json));
        Assert.ThrowsExactly<System.Text.Json.JsonException>(() => StrictJson.Parse(System.Text.Encoding.UTF8.GetBytes(json)));
        Assert.IsNotNull(StrictJson.Parse("\uFEFF{}"u8));
        Assert.Throws<System.Text.Json.JsonException>(() => StrictJson.Parse("\uFEFF\uFEFF{}"u8));
        Assert.IsNotNull(StrictJson.Parse("""[{"a":1},{"a":2}]"""));
    }

    [TestMethod]
    public void ManagedDigestMatchesDesktopAcrossPaddingAndChunkBoundaries()
    {
        var random = new Random(927);
        foreach (var length in new[] { 0, 1, 55, 56, 63, 64, 65, 65535, 65536, 65537 })
        {
            var data = new byte[length];
            random.NextBytes(data);
            CollectionAssert.AreEqual(SHA256.HashData(data), ContentHash.Compute(data));
        }
    }
}
