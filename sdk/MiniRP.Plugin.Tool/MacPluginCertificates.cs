using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Cryptography.Pkcs;
using MiniRP.Core;
using Org.BouncyCastle.Asn1;
using Org.BouncyCastle.Asn1.Pkcs;
using Org.BouncyCastle.Asn1.X509;
using Org.BouncyCastle.Crypto;
using Org.BouncyCastle.Crypto.Generators;
using Org.BouncyCastle.Crypto.Operators;
using Org.BouncyCastle.Crypto.Parameters;
using Org.BouncyCastle.Math;
using Org.BouncyCastle.Pkcs;
using Org.BouncyCastle.Security;
using Org.BouncyCastle.X509;

internal static class MacPluginCertificates
{
    private const string RsaSignature = "SHA256WITHRSA";
    private const string AmbiguousSigners = "The PFX contains multiple signing identities. Use a PFX with only the intended signing private key.";
    private const int PbeIterations = 200_000;

    internal static bool IsSupported => OperatingSystem.IsMacOS() && RuntimeInformation.ProcessArchitecture == Architecture.Arm64;

    internal static void Create(string path, string password)
    {
        var random = new SecureRandom();
        var keys = new RsaKeyPairGenerator();
        keys.Init(new RsaKeyGenerationParameters(BigInteger.ValueOf(65537), random, 3072, 128));
        var pair = keys.GenerateKeyPair();

        var name = new X509Name("CN=MiniRP Plugin");
        var generator = new X509V3CertificateGenerator();
        generator.SetSerialNumber(new BigInteger(128, random).Add(BigInteger.One));
        generator.SetIssuerDN(name);
        generator.SetSubjectDN(name);
        generator.SetNotBefore(DateTime.UtcNow.AddMinutes(-5));
        generator.SetNotAfter(DateTime.UtcNow.AddYears(10));
        generator.SetPublicKey(pair.Public);
        generator.AddExtension(X509Extensions.KeyUsage, true, new KeyUsage(KeyUsage.DigitalSignature));
        var certificate = generator.Generate(new Asn1SignatureFactory(RsaSignature, pair.Private, random));

        // The native X509Certificate2 private-key association requires an Apple
        // keychain. Generate the encrypted PFX in memory instead. PKCS12Store's
        // save API has fixed legacy MAC and iteration settings, so use the
        // platform-independent Pkcs12Builder with explicit stronger parameters.
        var secret = password.ToCharArray();
        var privateKey = PrivateKeyInfoFactory.CreatePrivateKeyInfo(pair.Private).GetDerEncoded();
        try
        {
            var pbe = new PbeParameters(PbeEncryptionAlgorithm.Aes256Cbc, HashAlgorithmName.SHA256, PbeIterations);
            var keyInfo = Pkcs8PrivateKeyInfo.Decode(privateKey, out _, skipCopy: true);
            var keyBag = new Pkcs12ShroudedKeyBag(keyInfo.Encrypt(secret, pbe));
            var certBag = new Pkcs12CertBag(new Oid(PkcsObjectIdentifiers.X509Certificate.Id),
                new DerOctetString(certificate.GetEncoded()).GetDerEncoded());
            byte[] keyId = SecureRandom.GetNextBytes(random, 20);
            keyBag.Attributes.Add(new Pkcs9LocalKeyId(keyId));
            certBag.Attributes.Add(new Pkcs9LocalKeyId(keyId));

            var keyContents = new Pkcs12SafeContents();
            keyContents.AddSafeBag(keyBag);
            var certificateContents = new Pkcs12SafeContents();
            certificateContents.AddSafeBag(certBag);
            var builder = new Pkcs12Builder();
            builder.AddSafeContentsUnencrypted(keyContents);
            builder.AddSafeContentsEncrypted(certificateContents, secret, pbe);
            builder.SealWithMac(secret, HashAlgorithmName.SHA256, PbeIterations);

            var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
            if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            using var output = new FileStream(path, options);
            output.Write(builder.Encode());
        }
        finally
        {
            Array.Clear(secret);
            CryptographicOperations.ZeroMemory(privateKey);
        }
    }

    internal static void Pack(string sourceDirectory, string certificatePath, string password, string output)
    {
        var (key, certificate) = Load(certificatePath, password);
        var algorithm = key switch
        {
            RsaKeyParameters => RsaSignature,
            ECPrivateKeyParameters => "SHA256WITHECDSA",
            _ => throw new ArgumentException("The certificate must have an RSA or ECDSA private key.")
        };
        PluginArchive.Pack(sourceDirectory, output, (payload, _) => Task.FromResult(PluginSignature.Sign(payload, key, certificate, algorithm)),
            path => PluginArchive.Verify(path).Signer, CancellationToken.None).GetAwaiter().GetResult();
    }

    internal static (AsymmetricKeyParameter Key, X509Certificate Certificate) Load(string path, string password)
    {
        var bytes = File.ReadAllBytes(path);
        var secret = password.ToCharArray();
        try
        {
            var info = Pkcs12Info.Decode(bytes, out _);
            if (info.IntegrityMode == Pkcs12IntegrityMode.Password && !info.VerifyMac(secret))
                throw new CryptographicException("The PFX password is invalid or its integrity check failed.");
            if (info.IntegrityMode is not (Pkcs12IntegrityMode.Password or Pkcs12IntegrityMode.None))
                throw new CryptographicException("Unsupported PFX integrity mode.");

            return ReadIdentity(info, secret);
        }
        finally
        {
            Array.Clear(secret);
            CryptographicOperations.ZeroMemory(bytes);
        }

    }

    private static (AsymmetricKeyParameter Key, X509Certificate Certificate) ReadIdentity(Pkcs12Info info, char[] password)
    {
        var pending = new Stack<Pkcs12SafeContents>(info.AuthenticatedSafe);
        var certificates = new List<X509Certificate>();
        Pkcs12SafeBag? privateKeyBag = null;
        while (pending.TryPop(out var contents))
        {
            if (contents.ConfidentialityMode == Pkcs12ConfidentialityMode.Password) contents.Decrypt(password);
            foreach (var bag in contents.GetBags())
            {
                if (bag is Pkcs12KeyBag or Pkcs12ShroudedKeyBag)
                {
                    if (privateKeyBag is not null) throw new ArgumentException(AmbiguousSigners);
                    privateKeyBag = bag;
                }
                if (bag is Pkcs12CertBag { IsX509Certificate: true } cert)
                {
                    var encoded = Asn1OctetString.GetInstance(cert.EncodedCertificate.ToArray()).GetOctets();
                    certificates.Add(new X509CertificateParser().ReadCertificate(encoded));
                }
                if (bag is Pkcs12SafeContentsBag { SafeContents: { } nested }) pending.Push(nested);
            }
        }

        var privateKeyBytes = privateKeyBag switch
        {
            Pkcs12KeyBag clear => clear.Pkcs8PrivateKey.ToArray(),
            Pkcs12ShroudedKeyBag shrouded => Pkcs8PrivateKeyInfo.DecryptAndDecode(password, shrouded.EncryptedPkcs8PrivateKey, out _).Encode(),
            _ => throw new ArgumentException("The certificate has no private signing key.")
        };
        try
        {
            var key = PrivateKeyFactory.CreateKey(privateKeyBytes);
            AsymmetricKeyParameter publicKey = key switch
            {
                RsaPrivateCrtKeyParameters rsa => new RsaKeyParameters(false, rsa.Modulus, rsa.PublicExponent),
                ECPrivateKeyParameters ec => new ECPublicKeyParameters(ec.Parameters.G.Multiply(ec.D).Normalize(), ec.Parameters),
                _ => throw new ArgumentException("The certificate must have an RSA or ECDSA private key.")
            };
            var matching = certificates.Where(certificate => certificate.GetPublicKey().Equals(publicKey)).Distinct().ToArray();
            if (matching.Length > 1) throw new ArgumentException(AmbiguousSigners);
            if (matching.Length == 0) throw new ArgumentException("The PFX has no certificate matching its private signing key.");
            return (key, matching[0]);
        }
        finally { CryptographicOperations.ZeroMemory(privateKeyBytes); }
    }
}
