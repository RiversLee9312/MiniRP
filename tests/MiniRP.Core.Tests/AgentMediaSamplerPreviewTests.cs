using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using MiniRP.Desktop;

namespace MiniRP.Core.Tests;

[TestClass]
public sealed class AgentMediaSamplerPreviewTests
{
    private static readonly byte[] PngSignature = [137, 80, 78, 71, 13, 10, 26, 10];
    private static readonly uint[] CrcTable = CreateCrcTable();

    [TestMethod]
    public async Task RenderPagePngOverOldWebpThresholdRemainsCompletePng()
    {
        var root = Directory.CreateTempSubdirectory("minirp-pdf-page-png-").FullName;
        try
        {
            var path = Path.Combine(root, "asset-sample-page");
            WritePng(path, 1600, 1600);
            var original = File.ReadAllBytes(path);
            Assert.IsGreaterThan(10_000_000, original.Length);

            var result = await AgentMediaSampler.FinishPreview(path, 400, 100, default, preservePng: true);

            Assert.AreEqual("image/png", result.GetString("mime"));
            Assert.AreEqual(1600, result.GetInt32("width"));
            Assert.AreEqual(1600, result.GetInt32("height"));
            Assert.AreEqual(400, result.GetInt32("source_width"));
            Assert.AreEqual(100, result.GetInt32("source_height"));
            CollectionAssert.AreEqual(original, File.ReadAllBytes(path));
            Assert.IsFalse(File.Exists(path + ".webp"));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [TestMethod]
    public async Task RenderPagePngOverAssetBudgetFailsExplicitly()
    {
        var root = Directory.CreateTempSubdirectory("minirp-pdf-page-limit-").FullName;
        try
        {
            var path = Path.Combine(root, "asset-sample-page");
            WritePng(path, 64, 64);
            using (var file = new FileStream(path, FileMode.Open, FileAccess.Write)) file.SetLength(AgentMediaSampler.MaxSampleAssetBytes + 1);

            var error = await Assert.ThrowsExactlyAsync<IOException>(() =>
                AgentMediaSampler.FinishPreview(path, 64, 64, default, preservePng: true));

            StringAssert.Contains(error.Message, "128 MiB");
            StringAssert.Contains(error.Message, "PNG");
            Assert.IsGreaterThan(AgentMediaSampler.MaxSampleAssetBytes, new FileInfo(path).Length);
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    private static void WritePng(string path, int width, int height)
    {
        var stride = 1 + width * 4;
        var raw = new byte[height * stride];
        var random = new Random(1700);
        for (var y = 0; y < height; y++)
            random.NextBytes(raw.AsSpan(y * stride + 1, width * 4));
        using var compressed = new MemoryStream();
        using (var zlib = new ZLibStream(compressed, CompressionLevel.NoCompression, leaveOpen: true))
            zlib.Write(raw);
        var ihdr = new byte[13];
        BinaryPrimitives.WriteInt32BigEndian(ihdr, width);
        BinaryPrimitives.WriteInt32BigEndian(ihdr.AsSpan(4), height);
        ihdr[8] = 8;
        ihdr[9] = 6;
        using var file = File.Create(path);
        file.Write(PngSignature);
        WriteChunk(file, "IHDR", ihdr);
        WriteChunk(file, "IDAT", compressed.ToArray());
        WriteChunk(file, "IEND", []);
    }

    private static void WriteChunk(Stream stream, string type, ReadOnlySpan<byte> data)
    {
        var header = new byte[4];
        BinaryPrimitives.WriteInt32BigEndian(header, data.Length);
        stream.Write(header);
        var typeBytes = Encoding.ASCII.GetBytes(type);
        stream.Write(typeBytes);
        stream.Write(data);
        var crc = UpdateCrc(0xFFFFFFFFu, typeBytes);
        crc = ~UpdateCrc(crc, data);
        BinaryPrimitives.WriteUInt32BigEndian(header, crc);
        stream.Write(header);
    }

    private static uint UpdateCrc(uint crc, ReadOnlySpan<byte> data)
    {
        foreach (var value in data) crc = CrcTable[(crc ^ value) & 0xFF] ^ (crc >> 8);
        return crc;
    }

    private static uint[] CreateCrcTable()
    {
        var table = new uint[256];
        for (uint index = 0; index < table.Length; index++)
        {
            var crc = index;
            for (var bit = 0; bit < 8; bit++) crc = (crc & 1) != 0 ? (crc >> 1) ^ 0xEDB88320u : crc >> 1;
            table[index] = crc;
        }
        return table;
    }
}
