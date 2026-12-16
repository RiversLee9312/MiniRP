using Org.BouncyCastle.Crypto.Digests;

namespace MiniRP.Core;

// linux-bionic NativeAOT aborts on first use of the system OpenSSL shim.
// Keep all storage and signature digests on the same managed SHA-256 implementation.
internal static class ContentHash
{
    internal static byte[] Compute(ReadOnlySpan<byte> bytes)
    {
        var digest = new Sha256Digest();
        digest.BlockUpdate(bytes);
        return Finish(digest);
    }

    internal static byte[] Finish(Sha256Digest digest)
    {
        var result = new byte[digest.GetDigestSize()];
        digest.DoFinal(result, 0);
        return result;
    }

    internal static string Hex(ReadOnlySpan<byte> bytes) => Convert.ToHexStringLower(Compute(bytes));
}
