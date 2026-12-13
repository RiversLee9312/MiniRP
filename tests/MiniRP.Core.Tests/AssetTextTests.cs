using System.Text;
using System.Text.Json.Nodes;

namespace MiniRP.Core.Tests;

[TestClass]
public sealed class AssetTextTests
{
    private static PluginRuntime.AssetContent Source(byte[] bytes, string extracted = "") =>
        new("application/octet-stream", bytes.Length, ct => PluginRuntime.ReadBytes(bytes, ct), Text: extracted);

    [TestMethod]
    [DataRow("utf-8", "こんにちは，欢迎来到图书馆。")]
    [DataRow("gb18030", "欢迎来到图书馆。这里有很多有趣的故事和小说，大家可以慢慢阅读。")]
    [DataRow("big5", "歡迎來到圖書館。這裡有很多有趣的故事和小說，大家可以慢慢閱讀。")]
    [DataRow("shift-jis", "図書館にようこそ。たくさんの本がありますので、ごゆっくりお楽しみください。")]
    [DataRow("utf-16be", "Hello World")]
    public async Task DetectsTextDespiteBinaryMimeAndPreservesBytesOnEdit(string name, string line)
    {
        using var codecs = new AssetCodecs("", new(_ => Assert.Fail()));
        var encoding = AssetText.Named(name);
        var bytes = encoding.GetBytes(line + " old");
        var result = await codecs.ReadText(Source(bytes), new(), default);
        Assert.AreEqual(line + " old", result.GetString("text"));
        using var output = new MemoryStream();
        await PluginRuntime.ApplyAssetEdit("textEdit", new MemoryStream(bytes), output,
            new() { ["old_string"] = "old", ["new_string"] = "new" }, default);
        CollectionAssert.AreEqual(encoding.GetBytes(line + " new"), output.ToArray());
    }

    [TestMethod]
    public async Task ExplicitEncodingOverridesExtractedContentAndDoesNotFollowForeignBom()
    {
        using var codecs = new AssetCodecs("", new(_ => Assert.Fail()));
        var bytes = new byte[] { 0xef, 0xbb, 0xbf, 0x41 };
        var result = await codecs.ReadText(Source(bytes, "cached"), new() { ["encoding"] = "windows-1252" }, default);
        Assert.AreEqual("ï»¿A", result.GetString("text"));
        Assert.AreEqual("A", (await codecs.ReadText(Source(bytes), new(), default)).GetString("text"));
        using var output = new MemoryStream();
        await Assert.ThrowsExactlyAsync<EncoderFallbackException>(() => PluginRuntime.ApplyAssetEdit("textEdit",
            new MemoryStream(bytes), output, new() { ["encoding"] = "windows-1252", ["old_string"] = "A", ["new_string"] = "文字" }, default));
        Assert.AreEqual(0L, output.Length);
    }

    [TestMethod]
    public async Task MultibyteCodePointAcrossSampleBoundaryIsNotDroppedOrDuplicated()
    {
        using var codecs = new AssetCodecs("", new(_ => Assert.Fail()));
        var prefix = new string('z', AssetText.SampleSize - 1);
        var bytes = Encoding.UTF8.GetBytes(prefix + "🟢end");
        var result = await codecs.ReadText(Source(bytes), new() { ["offset"] = prefix.Length }, default);
        Assert.AreEqual("🟢end", result.GetString("text"));
    }
}
