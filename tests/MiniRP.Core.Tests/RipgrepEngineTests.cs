using System.Text.Json.Nodes;
using MiniRP.Core;

namespace MiniRP.Core.Tests;

[TestClass]
public sealed class RipgrepEngineTests
{
    [TestMethod]
    public void IgnoreCaseAndWhitespaceClassesFollowNonUnicodeJavaScript()
    {
        static int Count(string source, string pattern, bool regex = true) =>
            RipgrepEngine.Search(source, new() { ["pattern"] = pattern, ["regex"] = regex, ["caseSensitive"] = false }).GetInt32("total");
        foreach (var pattern in new[] { "[k]", "[a-z]", @"\u006B", @"\x4b", @"[\u006b]" })
            Assert.AreEqual(2, Count("KKk", pattern), pattern);
        Assert.AreEqual(1, Count("KKk", "[^K]"));
        Assert.AreEqual(1, Count("KKk", "K", false));
        Assert.AreEqual(2, Count("KKk", "k", false));
        Assert.AreEqual(2, Count("\u00a0x\u0085\ufeff", @"[\S]"));
        Assert.AreEqual(2, Count("\u00a0x\u0085\ufeff", @"[^\S]"));
        Assert.AreEqual(1, Count("KkK", "[k]+"));
    }

    [TestMethod]
    public void MalformedLimitsAndBinaryValuesCannotSilentlySelectAllRecords()
    {
        foreach (var field in new[] { "limit", "offset", "before", "after" })
        foreach (var value in new JsonNode?[] { -1, 0.25, "2", null, true })
            Assert.ThrowsExactly<ArgumentOutOfRangeException>(() =>
                RipgrepEngine.Search("row", new() { ["pattern"] = "row", [field] = value }));
        Assert.ThrowsExactly<ArgumentException>(() =>
            RipgrepEngine.Search("row", new() { ["pattern"] = new JsonObject { ["base64"] = "YQ==" } }));
        Assert.ThrowsExactly<FormatException>(() =>
            RipgrepEngine.Search(new byte[] { 1 }, new() { ["pattern"] = new JsonObject { ["base64"] = "!?" } }));
        var result = RipgrepEngine.Search("X.77 X.76", new() { ["pattern"] = @"(?<letter>X)\.(\d)\2", ["regex"] = true });
        Assert.AreEqual(1, result.GetInt32("total"));
    }

    [TestMethod]
    public void MultiDigitReferencesUseSourceOrderAcrossNamedAndUnnamedGroups()
    {
        var result = RipgrepEngine.Search("abcdefghijj abcdefghija", new()
        {
            ["pattern"] = @"(?<first>a)(b)(c)(d)(e)(f)(g)(h)(i)(j)\10", ["regex"] = true
        });
        Assert.AreEqual(1, result.GetInt32("total"));
        Assert.AreEqual(0, result.GetArray("matches").Single().GetInt32("start", -1));
        // In non-Unicode ECMAScript a reference beyond the number of groups
        // is a legacy escape. It must not be remapped to a different capture.
        var escaped = RipgrepEngine.Search("a8 aa", new()
        {
            ["pattern"] = @"(?<first>a)\8", ["regex"] = true
        });
        Assert.AreEqual(1, escaped.GetInt32("total"));
        Assert.AreEqual(0, escaped.GetArray("matches").Single().GetInt32("start", -1));
    }

    [TestMethod]
    public void RegexEndAnchorAndGroupValidationFollowJavaScript()
    {
        var result = RipgrepEngine.Search("a\n", new() { ["pattern"] = "$", ["regex"] = true });
        Assert.AreEqual(1, result.GetInt32("total"));
        Assert.AreEqual(2, result.GetArray("matches")[0]!.GetInt32("start"));
        foreach (var pattern in new[] { "(?i)a", "(?>a)", "(?'name'a)", "(?#comment)a" })
            Assert.ThrowsExactly<ArgumentException>(() => RipgrepEngine.Search("a", new() { ["pattern"] = pattern, ["regex"] = true }));
    }

    [TestMethod]
    public void RegexReplacementHandlesUnmatchedGroupsAndOriginalContext()
    {
        foreach (var pattern in new[] { @"(a|(b))\2", @"(a|(?<b>b))\k<b>" })
            Assert.AreEqual(1, RipgrepEngine.Search("a", new() { ["pattern"] = pattern, ["regex"] = true }).GetInt32("total"));
        var edit = new JsonObject { ["edits"] = new JsonArray(new JsonObject { ["find"] = "(?<one>a)(b)?",
            ["regex"] = true, ["replace"] = "[$01][$02][$03][$0][$`][$'][$<missing>]" }) };
        Assert.AreEqual("x[a][b][$03][$0][x][z][]z", RipgrepEngine.Replace("xabz", edit).Value);
        edit = new JsonObject { ["edits"] = new JsonArray(new JsonObject { ["find"] = "(a)", ["regex"] = true, ["replace"] = "$02" }) };
        Assert.AreEqual("$02z", RipgrepEngine.Replace("az", edit).Value);
    }

    [TestMethod]
    public void RegexWhitespaceUsesJavaScriptUnicodeSet()
    {
        const string text = "a\u00a0\u0085\ufeffb";
        var matches = RipgrepEngine.Search(text, new() { ["pattern"] = @"\s", ["regex"] = true }).GetArray("matches");
        Assert.AreEqual(2, matches.Count);
        Assert.AreEqual(1, matches[0]!.GetInt32("start", -1));
        Assert.AreEqual(3, matches[1]!.GetInt32("start", -1));
        Assert.AreEqual(1, RipgrepEngine.Search(text, new() { ["pattern"] = @"[\s]", ["regex"] = true, ["offset"] = 1 }).GetArray("matches").Count);
        Assert.AreEqual(1, RipgrepEngine.Search("KK", new() { ["pattern"] = "k", ["regex"] = true, ["caseSensitive"] = false }).GetInt32("total"));
    }

    [TestMethod]
    public async Task BinaryLiteralStreamsBeyondAssetLimitAndAcrossChunks()
    {
        const int chunkSize = 65536, chunks = 2050;
        async IAsyncEnumerable<byte[]> Input([System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
        {
            for (var i = 0; i < chunks; i++)
            {
                ct.ThrowIfCancellationRequested();
                var data = new byte[chunkSize];
                if (i == 7) data[^1] = 42;
                if (i == 8) data[0] = 43;
                yield return data;
                await Task.Yield();
            }
        }
        var args = new JsonObject { ["pattern"] = new JsonObject { ["base64"] = Convert.ToBase64String([42, 43]) } };
        var result = await RipgrepStream.Search(Input(default), args, default);
        Assert.AreEqual(1, result.GetInt32("total"));
        var match = result.GetArray("matches").Single();
        Assert.AreEqual(8 * chunkSize - 1, match.GetInt32("start"));
        Assert.AreEqual(8 * chunkSize + 1, match.GetInt32("end"));
        using var canceled = new CancellationTokenSource(); canceled.Cancel();
        await Assert.ThrowsExactlyAsync<OperationCanceledException>(() => RipgrepStream.Search(Input(canceled.Token), args, canceled.Token));
    }
    [TestMethod]
    public async Task LargeTextStreamPreservesMatchesAcrossChunksAndHonorsMidStreamCancellation()
    {
        const int chunkSize = 65536, chunks = 2050;
        async IAsyncEnumerable<byte[]> Input([System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
        {
            for (var i = 0; i < chunks; i++)
            {
                ct.ThrowIfCancellationRequested();
                var chunk = new byte[chunkSize]; Array.Fill(chunk, (byte)'x');
                if (i == 1024) { chunk[^2] = (byte)'n'; chunk[^1] = (byte)'e'; }
                if (i == 1025) "edle"u8.CopyTo(chunk);
                yield return chunk; await Task.Yield();
            }
        }
        var result = await RipgrepStream.SearchText(Input(default), new() { ["pattern"] = "needle" }, default);
        Assert.AreEqual(1, result.GetInt32("total"));
        Assert.AreEqual(1025 * chunkSize - 2, result.GetArray("matches")[0]!.GetInt32("start"));
        using var cancel = new CancellationTokenSource();
        async IAsyncEnumerable<byte[]> CancelAfterChunk()
        {
            yield return new byte[chunkSize]; cancel.Cancel(); await Task.Yield();
            yield return new byte[chunkSize];
        }
        await Assert.ThrowsExactlyAsync<OperationCanceledException>(() => RipgrepStream.SearchText(CancelAfterChunk(), new() { ["pattern"] = "needle", ["encoding"] = "utf-8" }, cancel.Token));
    }

    [TestMethod]
    public async Task TextLiteralStreamsUtf16OffsetsAcrossChunks()
    {
        async IAsyncEnumerable<byte[]> Input()
        {
            yield return System.Text.Encoding.UTF8.GetBytes("😀 before\nxy");
            await Task.Yield();
            yield return System.Text.Encoding.UTF8.GetBytes("z after xyz");
        }
        var result = await RipgrepStream.SearchText(Input(), new JsonObject { ["pattern"] = "xyz" }, default);
        Assert.AreEqual(2, result.GetInt32("total"));
        var match = result.GetArray("matches")[0]!.AsObject();
        Assert.AreEqual(10, match.GetInt32("start"));
        Assert.AreEqual(2, match.GetInt32("line"));
        Assert.AreEqual(1, match.GetInt32("column"));
        using var canceled = new CancellationTokenSource(); canceled.Cancel();
        await Assert.ThrowsExactlyAsync<OperationCanceledException>(() => RipgrepStream.SearchText(Input(), new() { ["pattern"] = "x" }, canceled.Token));
    }

    [TestMethod]
    public async Task TextStreamMatchesContextCaseAndPaginationAcrossLinesAndChunks()
    {
        const string text = "head\n😀 Ab\nCd tail\nnext\nab\ncd last\nend\n";
        async IAsyncEnumerable<byte[]> Input()
        {
            var bytes = System.Text.Encoding.UTF8.GetBytes(text);
            foreach (var b in bytes) { yield return [b]; await Task.Yield(); }
        }
        foreach (var offset in new[] { 0, 1, 2 })
        {
            var args = new JsonObject { ["pattern"] = "ab\ncd", ["caseSensitive"] = false,
                ["before"] = 1, ["after"] = 2, ["offset"] = offset, ["limit"] = 1 };
            Assert.IsTrue(RipgrepStream.Supports(args));
            var actual = await RipgrepStream.SearchText(Input(), args, default);
            var expected = RipgrepEngine.Search(text, args);
            if (offset < 2)
            {
                var hit = actual.GetArray("matches")[0];
                Assert.AreEqual(offset == 0 ? "head" : "next", hit.GetArray("before")[0]!.GetValue<string>());
                CollectionAssert.AreEqual(offset == 0 ? new[] { "next", "ab" } : new[] { "end", "" },
                    hit.GetArray("after").Select(value => value!.GetValue<string>()).ToArray());
            }
            foreach (var match in actual.GetArray("matches").OfType<JsonObject>()) match.Remove("version");
            Assert.IsTrue(JsonNode.DeepEquals(expected, actual), $"Expected {expected}; got {actual}");
        }
    }

    [TestMethod]
    public async Task LargeTextStreamSupportsCaseInsensitiveContextAndPaging()
    {
        async IAsyncEnumerable<byte[]> Input()
        {
            yield return "before\nNE"u8.ToArray();
            yield return "edle\nafter\n"u8.ToArray();
            var chunk = new byte[65536]; Array.Fill(chunk, (byte)'x'); chunk[^1] = (byte)'\n';
            for (var i = 0; i < 2050; i++) { yield return chunk; await Task.Yield(); }
            yield return "before2\nNEEDLE\nafter2\n"u8.ToArray();
        }
        var result = await RipgrepStream.SearchText(Input(), new() { ["pattern"] = "needle", ["caseSensitive"] = false,
            ["before"] = 1, ["after"] = 1, ["offset"] = 1, ["limit"] = 1 }, default);
        Assert.AreEqual(2, result.GetInt32("total"));
        var item = result.GetArray("matches")[0]!.AsObject();
        Assert.AreEqual("NEEDLE", item.GetString("match"));
        Assert.AreEqual("before2", item.GetArray("before")[0]!.GetValue<string>());
        Assert.AreEqual("after2", item.GetArray("after")[0]!.GetValue<string>());
    }

    [TestMethod]
    public async Task AuthorizedAssetStreamMatchesMaterializedSearchAndRejectsStaleVersion()
    {
        var bytes = System.Text.Encoding.UTF8.GetBytes("😀\nneedle needle");
        async IAsyncEnumerable<byte[]> Input([System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
        {
            foreach (var b in bytes) { ct.ThrowIfCancellationRequested(); yield return [b]; await Task.Yield(); }
        }
        var asset = new PluginRuntime.AssetContent("text/plain", bytes.Length, Input);
        var args = new JsonObject { ["pattern"] = "needle", ["offset"] = 1, ["limit"] = 1 };
        var streamed = await RipgrepStream.TrySearch(asset, args, default);
        var materialized = RipgrepEngine.Search(System.Text.Encoding.UTF8.GetString(bytes), args);
        Assert.AreEqual(materialized.GetInt32("total"), streamed!.GetInt32("total"));
        var match = streamed.GetArray("matches")[0]!.AsObject();
        Assert.AreEqual(materialized.GetArray("matches")[0]!.GetInt32("start"), match.GetInt32("start"));
        Assert.AreEqual(Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(bytes)), match.GetString("version"));
        args["version"] = "stale";
        await Assert.ThrowsExactlyAsync<IOException>(() => RipgrepStream.TrySearch(asset, args, default));
    }

    [TestMethod]
    public void HostRegexStopsOnExcessiveBacktracking()
    {
        var args = new JsonObject { ["pattern"] = "(a+)+$", ["regex"] = true };
        Assert.ThrowsExactly<System.Text.RegularExpressions.RegexMatchTimeoutException>(() => RipgrepEngine.Search(new string('a', 64) + "!", args));
    }

    [TestMethod]
    public async Task PluginStorageRecursesMixedFilesAndPreflightsEveryTarget()
    {
        var root = Directory.CreateTempSubdirectory("minirp-ripgrep-");
        try
        {
            using var fs = new ContainerFS(root.FullName);
            using var session = new StorageSession(fs, "fixture", value => value);
            var container = fs.Container("fixture");
            var directory = fs.Get("fixture", container, "", directory: true, create: false);
            _ = fs.Get("fixture", container, "sub", directory: true, create: true);
            var text = fs.Get("fixture", container, "sub/note.txt", directory: false, create: true);
            var library = fs.Get("fixture", container, "facts.library", directory: false, create: true);
            var rights = ResourceAccess.Read | ResourceAccess.Write;
            File.WriteAllText(fs.Open("fixture", text, rights).Path, "needle text");
            File.WriteAllBytes(fs.Open("fixture", library, rights).Path, LibraryDb.Document("entries", new() { ["body"] = "needle library" }));
            Task<JsonObject> Run(JsonObject args, bool replace = false) => session.Ripgrep(args, replace, url => session.Read(url), default);
            var found = await Run(new() { ["path"] = directory, ["pattern"] = "needle" });
            Assert.AreEqual(2, found.GetInt32("total"));
            Assert.IsTrue(found.GetArray("matches").Any(item => item.GetString("path") == text));
            Assert.IsTrue(found.GetArray("matches").Any(item => item.GetString("path") == library && item.GetString("pointer") == "/body"));
            var textEdit = new JsonObject { ["path"] = text, ["find"] = "needle", ["replace"] = "changed" };
            var libEdit = new JsonObject { ["path"] = library, ["store"] = "entries", ["key"] = "root", ["pointer"] = "/body", ["find"] = "missing", ["replace"] = "changed" };
            await Assert.ThrowsExactlyAsync<IOException>(() => Run(new() { ["path"] = directory,
                ["edits"] = new JsonArray(textEdit.DeepClone(), libEdit.DeepClone()) }, true));
            Assert.AreEqual(2, (await Run(new() { ["path"] = directory, ["pattern"] = "needle" })).GetInt32("total"));
            libEdit["find"] = "needle";
            var edits = new JsonArray(textEdit.DeepClone(), libEdit.DeepClone());
            Assert.AreEqual(2, (await Run(new() { ["path"] = directory, ["edits"] = edits.DeepClone(), ["dryRun"] = true }, true)).GetInt32("changes"));
            Assert.AreEqual(2, (await Run(new() { ["path"] = directory, ["pattern"] = "needle" })).GetInt32("total"));
            Assert.AreEqual(2, (await Run(new() { ["path"] = directory, ["edits"] = edits.DeepClone() }, true)).GetInt32("changes"));
            Assert.AreEqual(2, (await Run(new() { ["path"] = directory, ["pattern"] = "changed" })).GetInt32("total"));
        }
        finally { root.Delete(true); }
    }

    [TestMethod]
    public void SearchesUtf16AndPagesWithContext()
    {
        var args = new JsonObject { ["pattern"] = "x(\\d)", ["regex"] = true, ["limit"] = 1, ["offset"] = 1, ["before"] = 1 };
        var result = RipgrepEngine.Search("😀 x1\nx2", args);
        Assert.AreEqual(2, result.GetInt32("total"));
        var match = result.GetArray("matches")[0]!.AsObject();
        Assert.AreEqual(6, match.GetInt32("start"));
        Assert.AreEqual(2, match.GetInt32("line"));
        Assert.AreEqual("2", match.GetArray("groups")[0]!.GetValue<string>());
        Assert.AreEqual("😀 x1", match.GetArray("before")[0]!.GetValue<string>());
    }

    [TestMethod]
    public void ReplacesOriginalRangesAndRejectsConflicts()
    {
        var args = JsonNode.Parse("""{"edits":[{"start":1,"end":3,"expect":"😀","replace":"X"},{"start":4,"end":5}]}""")!.AsObject();
        var (value, count) = RipgrepEngine.Replace("a😀bc", args);
        Assert.AreEqual("aXb", value);
        Assert.AreEqual(2, count);
        var conflict = JsonNode.Parse("""{"edits":[{"start":0,"end":2},{"start":1,"end":3}]}""")!.AsObject();
        Assert.ThrowsExactly<InvalidOperationException>(() => RipgrepEngine.Replace("abc", conflict));
        var ambiguous = JsonNode.Parse("""{"edits":[{"find":"aa","replace":"x"}]}""")!.AsObject();
        Assert.ThrowsExactly<InvalidOperationException>(() => RipgrepEngine.Replace("aaa", ambiguous));
        var regex = JsonNode.Parse("""{"edits":[{"find":"x(\\d)","regex":true,"replace":"[$1]"}]}""")!.AsObject();
        Assert.AreEqual("[2]", RipgrepEngine.Replace("x2", regex).Value);
    }

    [TestMethod]
    public void LiteralCaseInsensitiveEditsRejectOverlapsAndInvalidOptions()
    {
        var options = JsonNode.Parse("""{"edits":[{"find":"aB","caseSensitive":false,"replace":"!"}]}""")!.AsObject();
        Assert.AreEqual("x ! z", RipgrepEngine.Replace("x Ab z", options).Value);
        var overlap = JsonNode.Parse("""{"edits":[{"find":"aa","caseSensitive":false,"all":true,"replace":"!"}]}""")!.AsObject();
        Assert.ThrowsExactly<InvalidOperationException>(() => RipgrepEngine.Replace("aAa", overlap));
        foreach (var json in new[] { """{"find":"x","regex":"yes"}""", """{"find":"x","caseSensitive":0}""", """{"start":0,"end":1,"all":true}""", """{"start":0,"end":1,"caseSensitive":false}""" })
            Assert.ThrowsExactly<ArgumentException>(() => RipgrepEngine.Replace("x", new JsonObject { ["edits"] = new JsonArray(JsonNode.Parse(json)) }));
    }

    [TestMethod]
    public void NamedAndNumberedCaptureOrderAndReplacementFollowJavaScript()
    {
        var search = RipgrepEngine.Search("ab", new() { ["pattern"] = "(?<first>a)(b)", ["regex"] = true });
        var match = search.GetArray("matches")[0]!.AsObject();
        CollectionAssert.AreEqual(new[] { "a", "b" }, match.GetArray("groups").Select(item => JsonValues.GetText(item)).ToArray());
        Assert.AreEqual("a", match.GetObject("namedGroups").GetString("first"));
        Assert.AreEqual(1, RipgrepEngine.Search("aba", new() { ["pattern"] = @"(?<first>a)(b)\1", ["regex"] = true }).GetInt32("total"));
        Assert.AreEqual(1, RipgrepEngine.Search("(", new() { ["pattern"] = "(" }).GetInt32("total"));
        Assert.AreEqual(2, RipgrepEngine.Search("a\rb\u2028", new() { ["pattern"] = ".", ["regex"] = true }).GetInt32("total"));
        Assert.ThrowsExactly<ArgumentException>(() => RipgrepEngine.Search("a", new() { ["pattern"] = new string('x', 1048577) }));
        var edit = new JsonObject { ["edits"] = new JsonArray(new JsonObject { ["find"] = "(?<first>a)(b)",
            ["regex"] = true, ["replace"] = "$1-$2-$<first>-$0-$$-$&-$12" }) };
        Assert.AreEqual("a-b-a-$0-$-ab-a2", RipgrepEngine.Replace("ab", edit).Value);
    }

    [TestMethod]
    public void BinaryValuesUseByteOffsetsAndBase64Transport()
    {
        var args = JsonNode.Parse("""{"edits":[{"start":1,"end":2,"expect":{"base64":"/w=="},"replace":{"base64":"BA=="}}]}""")!.AsObject();
        var source = new byte[] { 0, 255, 2 };
        CollectionAssert.AreEqual(new byte[] { 0, 4, 2 }, RipgrepEngine.Replace(source, args).Value);
        CollectionAssert.AreEqual(new byte[] { 0, 255, 2 }, source);
        var found = RipgrepEngine.Search(source, JsonNode.Parse("""{"pattern":{"base64":"/w=="}}""")!.AsObject());
        var match = found.GetArray("matches")[0]!.AsObject();
        Assert.AreEqual(1, match.GetInt32("start"));
        Assert.AreEqual("bytes", match.GetObject("match").GetString("$minirpBinary"));
        Assert.AreEqual("/w==", match.GetObject("match").GetString("base64"));
        using var canceled = new CancellationTokenSource(); canceled.Cancel();
        Assert.ThrowsExactly<OperationCanceledException>(() => RipgrepEngine.Search("abc", new() { ["pattern"] = "a" }, canceled.Token));
    }
}
