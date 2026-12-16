using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;
using MiniRP.Core;

namespace MiniRP.Core.Tests;

[TestClass]
public sealed class AssetGrepTests
{
    [TestMethod]
    public void TextSearchPaginatesMatchesAndContext()
    {
        const string input = "intro\r\n中文 ABC\r\nbetween\nlast XYZ\nend";
        var args = new JsonObject { ["pattern"] = "[A-Z]{3}", ["regex"] = true, ["before"] = 1, ["after"] = 1, ["limit"] = 1 };
        var first = RipgrepEngine.Search(input, args);
        Assert.AreEqual(2, first.GetInt32("total"));
        Assert.AreEqual(1, first.GetInt32("nextOffset"));
        var match = first.GetArray("matches").Single();
        Assert.AreEqual("ABC", match.GetString("match"));
        Assert.AreEqual(4, match.GetInt32("column"));
        Assert.AreEqual("intro\r", JsonValues.GetText(match.GetArray("before")[0]));
        Assert.AreEqual("between", JsonValues.GetText(match.GetArray("after")[0]));
        args["offset"] = first.GetInt32("nextOffset");
        var next = RipgrepEngine.Search(input, args).GetArray("matches").Single();
        Assert.AreEqual("XYZ", next.GetString("match"));
        Assert.AreEqual(4, next.GetInt32("line"));
    }

    [TestMethod]
    public async Task BinarySearchFindsBytesAcrossInputChunks()
    {
        var bytes = Enumerable.Range(0, 65).Select(value => (byte)value).ToArray();
        async IAsyncEnumerable<byte[]> Chunks([EnumeratorCancellation] CancellationToken ct)
        {
            await Task.Yield(); ct.ThrowIfCancellationRequested();
            yield return bytes[..31]; yield return bytes[31..33]; yield return bytes[33..];
        }
        var asset = new PluginRuntime.AssetContent("application/octet-stream", null, Chunks, Text: "extracted text");
        var input = await LibraryDb.ReadBytes(asset, 1024, default);
        var result = RipgrepEngine.Search(input, new() { ["pattern"] = new JsonObject { ["base64"] = Convert.ToBase64String([30,31,32,33]) } });
        var match = result.GetArray("matches").Single();
        Assert.AreEqual(30, match.GetInt32("start"));
        Assert.AreEqual(34, match.GetInt32("end"));
        Assert.AreEqual(Convert.ToBase64String([30,31,32,33]), match.GetObject("match").GetString("base64"));
    }
}
