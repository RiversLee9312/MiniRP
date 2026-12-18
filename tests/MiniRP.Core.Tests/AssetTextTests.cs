using System.Text;
using System.Text.Json.Nodes;

namespace MiniRP.Core.Tests;

[TestClass]
public sealed class AssetTextTests
{
    private static PluginRuntime.AssetContent Source(byte[] bytes, string extracted = "") =>
        new("application/octet-stream", bytes.Length, ct => PluginRuntime.ReadBytes(bytes, ct), Text: extracted);

    [TestMethod]
    public async Task LibraryAssetsAreRejectedBeforeTextDecoding()
    {
        using var codecs = new AssetCodecs("", new(_ => Assert.Fail()));
        var asset = new PluginRuntime.AssetContent("application/vnd.sqlite3", null,
            _ => throw new AssertFailedException("A Library must not be opened by the text codec."));
        var error = await Assert.ThrowsExactlyAsync<ArgumentException>(() => codecs.ReadText(asset,
            new() { ["encoding"] = "utf-8" }, default));
        StringAssert.Contains(error.Message, "Library.read(url)");
    }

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
        var (_, output) = StorageSession.RipgrepImage(bytes, new() { ["edits"] = new JsonArray(
            new JsonObject { ["find"] = "old", ["replace"] = "new" }) }, true, default);
        CollectionAssert.AreEqual(encoding.GetBytes(line + " new"), output);
    }

    [TestMethod]
    public async Task ExplicitEncodingOverridesExtractedContentAndDoesNotFollowForeignBom()
    {
        using var codecs = new AssetCodecs("", new(_ => Assert.Fail()));
        var bytes = new byte[] { 0xef, 0xbb, 0xbf, 0x41 };
        var result = await codecs.ReadText(Source(bytes, "cached"), new() { ["encoding"] = "windows-1252" }, default);
        Assert.AreEqual("ï»¿A", result.GetString("text"));
        Assert.AreEqual("A", (await codecs.ReadText(Source(bytes), new(), default)).GetString("text"));
        Assert.ThrowsExactly<EncoderFallbackException>(() => StorageSession.RipgrepImage(bytes,
            new() { ["encoding"] = "windows-1252", ["edits"] = new JsonArray(
                new JsonObject { ["find"] = "A", ["replace"] = "文字" }) }, true, default));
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
