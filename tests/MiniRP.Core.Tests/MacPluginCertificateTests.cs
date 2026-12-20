using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Org.BouncyCastle.Asn1.Nist;
using Org.BouncyCastle.Asn1.Pkcs;
using Org.BouncyCastle.Asn1.Sec;
using Org.BouncyCastle.Asn1.X509;
using Org.BouncyCastle.Crypto.Generators;
using Org.BouncyCastle.Crypto.Operators;
using Org.BouncyCastle.Crypto.Parameters;
using Org.BouncyCastle.Math;
using Org.BouncyCastle.Pkcs;
using Org.BouncyCastle.Security;

namespace MiniRP.Core.Tests;

[TestClass]
public sealed class MacPluginCertificateTests
{
    [TestMethod]
    public void ManagedPfxCreatesStrongCertificateAndSignsWithoutAKeychain()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var password = "fixture-中文-" + WorkspaceIds.New();
            var pfx = Path.Combine(root.FullName, "sdk.pfx");
            MacPluginCertificates.Create(pfx, password);
            var container = Pfx.GetInstance(File.ReadAllBytes(pfx));
            Assert.AreEqual(NistObjectIdentifiers.IdSha256, container.MacData.Mac.DigestAlgorithm.Algorithm);
            Assert.IsGreaterThanOrEqualTo(200_000, container.MacData.Iterations.IntValueExact);

            var (_, certificate) = MacPluginCertificates.Load(pfx, password);
            Assert.AreEqual(3072, ((RsaKeyParameters)certificate.GetPublicKey()).Modulus.BitLength);
            Assert.IsTrue(certificate.GetCriticalExtensionOids().Contains(X509Extensions.KeyUsage.Id));
            Assert.IsTrue(certificate.GetKeyUsage()[0]);
            var fingerprint = Convert.ToHexString(ContentHash.Compute(certificate.GetEncoded()));

            var draft = Draft(root.FullName);
            var output = Path.Combine(root.FullName, "signed.plugin");
            MacPluginCertificates.Pack(draft, pfx, password, output);
            Assert.AreEqual(("example.pfx", fingerprint), PluginArchive.Verify(output));
            if (!OperatingSystem.IsMacOS())
            {
                using var imported = X509CertificateLoader.LoadPkcs12FromFile(pfx, password, X509KeyStorageFlags.EphemeralKeySet | X509KeyStorageFlags.Exportable);
                Assert.IsTrue(imported.HasPrivateKey);
                Assert.AreEqual(fingerprint, Convert.ToHexString(ContentHash.Compute(imported.RawData)));
            }

            var rejected = Path.Combine(root.FullName, "rejected.plugin");
            Assert.ThrowsExactly<CryptographicException>(() => MacPluginCertificates.Pack(draft, pfx, "wrong-" + password, rejected));
            Assert.IsFalse(File.Exists(rejected));

            var publicOnly = Path.Combine(root.FullName, "public.pfx");
            var publicStore = new Pkcs12StoreBuilder().Build();
            publicStore.SetCertificateEntry("public", new X509CertificateEntry(certificate));
            using (var file = File.Create(publicOnly)) publicStore.Save(file, password.ToCharArray(), new SecureRandom());
            Assert.ThrowsExactly<ArgumentException>(() => MacPluginCertificates.Pack(draft, publicOnly, password, rejected));
            Assert.IsFalse(File.Exists(rejected));
        }
        finally { root.Delete(true); }
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void ManagedPackerUsesSameSignerAsLegacyDotNetPfx(bool ec)
    {
        if (OperatingSystem.IsMacOS()) Assert.Inconclusive("Legacy PFX fixture requires native certificate private-key association.");
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var password = "密碼-" + WorkspaceIds.New();
            var pfx = Path.Combine(root.FullName, "legacy.pfx");
            using var key = ec ? (AsymmetricAlgorithm)ECDsa.Create(ECCurve.NamedCurves.nistP256) : RSA.Create(3072);
            var request = key is RSA rsa
                ? new CertificateRequest("CN=SDK legacy RSA", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1)
                : new CertificateRequest("CN=SDK legacy EC", (ECDsa)key, HashAlgorithmName.SHA256);
            using var certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
            File.WriteAllBytes(pfx, certificate.Export(X509ContentType.Pfx, password));
            var fingerprint = Convert.ToHexString(ContentHash.Compute(certificate.RawData));
            var output = Path.Combine(root.FullName, "legacy.plugin");
            MacPluginCertificates.Pack(Draft(root.FullName), pfx, password, output);
            Assert.AreEqual(("example.pfx", fingerprint), PluginArchive.Verify(output));
        }
        finally { root.Delete(true); }
    }

    [TestMethod]
    public void ManagedPackerRejectsAmbiguousPfxSigningIdentities()
    {
        if (OperatingSystem.IsMacOS()) Assert.Inconclusive("Legacy PFX fixture requires native certificate private-key association.");
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var password = WorkspaceIds.New();
            using var rsa = RSA.Create(3072);
            using var ec = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            var from = DateTimeOffset.UtcNow.AddDays(-1);
            var to = DateTimeOffset.UtcNow.AddDays(1);
            using var first = new CertificateRequest("CN=First SDK fixture", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1).CreateSelfSigned(from, to);
            using var second = new CertificateRequest("CN=Second SDK fixture", ec, HashAlgorithmName.SHA256).CreateSelfSigned(from, to);
            var collection = new X509Certificate2Collection(new[] { first, second });
            var pfx = Path.Combine(root.FullName, "multiple.pfx");
            File.WriteAllBytes(pfx, collection.Export(X509ContentType.Pfx, password)!);
            var output = Path.Combine(root.FullName, "multiple.plugin");
            var error = Assert.ThrowsExactly<ArgumentException>(() => MacPluginCertificates.Pack(Draft(root.FullName), pfx, password, output));
            StringAssert.Contains(error.Message, "multiple signing identities");
            Assert.IsFalse(File.Exists(output));
        }
        finally { root.Delete(true); }
    }

    [TestMethod]
    public void ManagedPackerAcceptsOneSigningPrivateKeyWithCertificateChain()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var random = new SecureRandom();
            var keys = new ECKeyPairGenerator();
            keys.Init(new ECKeyGenerationParameters(SecObjectIdentifiers.SecP256r1, random));
            var issuer = keys.GenerateKeyPair();
            var leaf = keys.GenerateKeyPair();
            var issuerName = new X509Name("CN=Fixture CA");
            var issuerGenerator = new Org.BouncyCastle.X509.X509V3CertificateGenerator();
            issuerGenerator.SetSerialNumber(BigInteger.One);
            issuerGenerator.SetIssuerDN(issuerName);
            issuerGenerator.SetSubjectDN(issuerName);
            issuerGenerator.SetPublicKey(issuer.Public);
            issuerGenerator.SetNotBefore(DateTime.UtcNow.AddDays(-1));
            issuerGenerator.SetNotAfter(DateTime.UtcNow.AddDays(1));
            issuerGenerator.AddExtension(X509Extensions.BasicConstraints, true, new BasicConstraints(true));
            issuerGenerator.AddExtension(X509Extensions.KeyUsage, true, new KeyUsage(KeyUsage.KeyCertSign));
            var issuerCertificate = issuerGenerator.Generate(new Asn1SignatureFactory("SHA256WITHECDSA", issuer.Private, random));

            var leafGenerator = new Org.BouncyCastle.X509.X509V3CertificateGenerator();
            leafGenerator.SetSerialNumber(BigInteger.Two);
            leafGenerator.SetIssuerDN(issuerName);
            leafGenerator.SetSubjectDN(new X509Name("CN=Fixture signing leaf"));
            leafGenerator.SetPublicKey(leaf.Public);
            leafGenerator.SetNotBefore(DateTime.UtcNow.AddDays(-1));
            leafGenerator.SetNotAfter(DateTime.UtcNow.AddDays(1));
            var leafCertificate = leafGenerator.Generate(new Asn1SignatureFactory("SHA256WITHECDSA", issuer.Private, random));

            var password = WorkspaceIds.New();
            var pfx = Path.Combine(root.FullName, "chain.pfx");
            var store = new Pkcs12StoreBuilder().Build();
            store.SetKeyEntry("signer", new AsymmetricKeyEntry(leaf.Private),
                [new X509CertificateEntry(leafCertificate), new X509CertificateEntry(issuerCertificate)]);
            using (var output = File.Open(pfx, FileMode.CreateNew)) store.Save(output, password.ToCharArray(), random);
            var plugin = Path.Combine(root.FullName, "chain.plugin");
            MacPluginCertificates.Pack(Draft(root.FullName), pfx, password, plugin);
            Assert.AreEqual(Convert.ToHexString(ContentHash.Compute(leafCertificate.GetEncoded())), PluginArchive.Verify(plugin).Signer);
        }
        finally { root.Delete(true); }
    }

    private static string Draft(string root)
    {
        var draft = Directory.CreateDirectory(Path.Combine(root, "draft")).FullName;
        ExtensionTestFixtures.WriteManifest(draft, """
            {"id":"pfx","packageName":"example.pfx","name":"PFX fixture","apiVersion":2,"entry":"index.js"}
            """);
        File.WriteAllText(Path.Combine(draft, "index.js"), "globalThis.handlers = {};");
        return draft;
    }
}
