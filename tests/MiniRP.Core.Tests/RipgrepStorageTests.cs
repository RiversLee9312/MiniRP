using System.Text;
using System.Text.Json.Nodes;

namespace MiniRP.Core.Tests;

[TestClass]
public sealed class RipgrepStorageTests
{
    [TestMethod]
    public async Task CombinedExternalScopeRejectsWriteAndReleasesStagingOnCommitOrRevocation()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            using var fs = new ContainerFS(root.FullName);
            using var session = new StorageSession(fs, "owner", _ => "other");
            const string url = "minirp://assets/example.external/fixture.library";
            var bytes = LibraryDb.Document("records", new() { ["body"] = "sample" });
            var allowed = true;
            PluginRuntime.AssetContent Resolve(string _) => allowed
                ? new("application/vnd.sqlite3", bytes.Length, token => PluginRuntime.ReadBytes(bytes, token))
                : throw new UnauthorizedAccessException();
            Task<JsonNode?> Open(string mode) => session.Snapshot("open", new() { ["url"] = url, ["scope"] = mode, ["begin"] = true }, Resolve, default);
            Task<JsonNode?> Call(string method, string scope) => session.Snapshot(method,
                new() { ["url"] = url, ["scopeId"] = scope, ["close"] = true }, Resolve, default);
            void Empty() => Assert.IsFalse(Directory.EnumerateFileSystemEntries(fs.TemporaryDirectory).Any());
            await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(() => Open("readwrite"));
            Empty();
            var first = (await Open("readonly")).GetString("scopeId");
            await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(() => Call("abort", WorkspaceIds.New()));
            await Call("commit", first);
            Empty();
            var second = (await Open("readonly")).GetString("scopeId");
            allowed = false;
            await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(() => Call("abort", second));
            Empty();
            allowed = true;
            var third = (await Open("readonly")).GetString("scopeId");
            await Call("abort", third);
            Empty();
        }
        finally { root.Delete(true); }
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void EditingNestedInlineKeyCannotOverwriteAnotherRowAndRollsBackEarlierChanges(bool dryRun)
    {
        using var db = new LibraryDb(":memory:", true);
        db.Begin([], "versionchange", 1);
        db.CreateStore("cards", new() { ["keyPath"] = "meta.id" });
        static JsonArray Key(string name) => new("group", new JsonArray(name));
        foreach (var name in new[] { "a", "b", "c" })
            db.Put("cards", null, new JsonObject
            {
                ["meta"] = new JsonObject { ["id"] = Key(name), ["idLabel"] = name }
            });
        db.Commit();

        var first = new JsonObject { ["store"] = "cards", ["key"] = Key("a"), ["pointer"] = "/meta/idLabel",
            ["find"] = "a", ["replace"] = "changed" };
        var collision = new JsonObject { ["store"] = "cards", ["key"] = Key("b"), ["pointer"] = "/meta/id/1/0",
            ["find"] = "b", ["replace"] = "c" };
        var edits = new JsonArray(first, collision);
        var request = new JsonObject { ["edits"] = edits, ["dryRun"] = dryRun };
        Assert.ThrowsExactly<UnauthorizedAccessException>(() =>
            StorageSession.RipgrepLibrary(db, request, true, null, null, default));
        db.Begin(["cards"], "readonly");
        foreach (var name in new[] { "a", "b", "c" })
            Assert.AreEqual(name, db.Get("cards", Key(name)).GetObject("meta").GetString("idLabel"));
        db.Abort();

        edits.RemoveAt(1);
        Assert.AreEqual(1, StorageSession.RipgrepLibrary(db, request, true, null, null, default).GetInt32("changes"));
    }

    [TestMethod]
    public async Task ExternalSnapshotsRecheckAccessAndReleaseStagingOnCloseRevocationAndCancellation()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            using var fs = new ContainerFS(root.FullName);
            using var session = new StorageSession(fs, "owner", _ => "other");
            const string url = "minirp://assets/example.external/fixture.library";
            var args = new JsonObject { ["url"] = url };
            var search = new JsonObject { ["asset"] = url, ["pattern"] = "needle" };
            var bytes = LibraryDb.Document("records", new() { ["body"] = "needle" + new string('x', 70000) });
            var allowed = true;
            var revokeDuringRead = false;
            var reads = 0;
            async IAsyncEnumerable<byte[]> Stream([System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken token)
            {
                reads++;
                await Task.Yield();
                for (var i = 0; i < bytes.Length; i += 8192)
                {
                    token.ThrowIfCancellationRequested();
                    yield return bytes[i..Math.Min(i + 8192, bytes.Length)];
                }
                if (revokeDuringRead) allowed = false;
            }
            PluginRuntime.AssetContent Resolve(string id) => id == url && allowed
                ? new("application/vnd.sqlite3", null, Stream) : throw new UnauthorizedAccessException();
            Task<JsonNode?> Call(string method, CancellationToken ct = default) => session.Snapshot(method, args, Resolve, ct);
            void Empty() => Assert.IsFalse(Directory.EnumerateFileSystemEntries(fs.TemporaryDirectory).Any());

            await Call("open");
            Assert.AreEqual(1, Directory.GetFiles(fs.TemporaryDirectory).Length);
            Assert.AreEqual(1, reads);
            await Call("close");
            Empty();
            await Call("open");
            allowed = false;
            await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(() => Call("begin"));
            Empty();
            allowed = true;
            await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => Call("begin"));
            Assert.AreEqual(1, (await session.Ripgrep(search, false, Resolve, default)).GetInt32("total"));
            Empty();
            revokeDuringRead = true;
            await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(() => session.Ripgrep(search, false, Resolve, default));
            Empty();
            allowed = true;
            await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(() => Call("open"));
            Empty();
            allowed = true;
            using var cancelled = new CancellationTokenSource();
            cancelled.Cancel();
            await Assert.ThrowsAsync<OperationCanceledException>(() => Call("open", cancelled.Token));
            Empty();
        }
        finally { root.Delete(true); }
    }

    [TestMethod]
    public async Task ExternalLibraryIsNeverReturnedAsRawTextWhenItsHeaderIsCorrupt()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            using var fs = new ContainerFS(root.FullName);
            using var session = new StorageSession(fs, "owner", _ => "other");
            var bytes = Encoding.UTF8.GetBytes("secret from corrupt database");
            var request = new JsonObject { ["asset"] = "minirp://assets/external/document", ["pattern"] = "secret" };
            foreach (var content in new PluginRuntime.AssetContent[]
            {
                new("application/vnd.sqlite3", bytes.Length, token => PluginRuntime.ReadBytes(bytes, token)),
                new("application/octet-stream", bytes.Length, token => PluginRuntime.ReadBytes(bytes, token), LibraryFile: true)
            })
                await Assert.ThrowsExactlyAsync<InvalidDataException>(() => session.Ripgrep(request, false, _ => content, default));
        }
        finally { root.Delete(true); }
    }

    [TestMethod]
    public async Task StreamingRangesKeepByteOffsetsAcrossChunksAndRejectLateConflicts()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            using var fs = new ContainerFS(root.FullName);
            using var session = new StorageSession(fs, "owner", _ => "other");
            var url = fs.Get("owner", fs.Container("owner"), "data.bin", false, true);
            var path = fs.Open("owner", url, ResourceAccess.Read).Path;
            const int size = MessageAttachments.MaxAssetBytes + 17;
            await using (var stream = File.Create(path))
            {
                stream.SetLength(size);
                stream.Position = 65535;
                stream.Write([0xfe, 0xff, 0x00]);
            }
            JsonObject Binary(params byte[] value) => new() { ["base64"] = Convert.ToBase64String(value) };
            var edit = new JsonObject { ["start"] = 65535, ["end"] = 65538, ["expect"] = Binary(254, 255, 0), ["replace"] = Binary(1, 128) };
            var request = new JsonObject { ["path"] = url, ["edits"] = new JsonArray(
                new JsonObject { ["start"] = size, ["end"] = size, ["replace"] = Binary(3) }, edit) };
            edit["version"] = "stale";
            await Assert.ThrowsExactlyAsync<IOException>(() => session.Ripgrep(request, true, session.Read, default));
            edit.Remove("version");
            using (var stream = File.OpenRead(path))
            {
                stream.Position = 65535;
                Assert.AreEqual(254, stream.ReadByte());
            }
            Assert.AreEqual(2, (await session.Ripgrep(request, true, session.Read, default)).GetInt32("changes"));
            using var result = File.OpenRead(path);
            Assert.AreEqual((long)size, result.Length);
            result.Position = 65535;
            Assert.AreEqual(1, result.ReadByte());
            Assert.AreEqual(128, result.ReadByte());
            result.Position = size - 1;
            Assert.AreEqual(3, result.ReadByte());
        }
        finally { root.Delete(true); }
    }

    [TestMethod]
    public async Task StreamingRangesPreserveBomCrLfAndUtf16Offsets()
    {
        var text = new string('x', 65534) + "🌒月\r\n";
        var encoding = new UnicodeEncoding(true, true, true);
        byte[] Encode(string value) => [.. encoding.GetPreamble(), .. encoding.GetBytes(value)];
        var bytes = Encode(text);
        var asset = new PluginRuntime.AssetContent("text/plain", bytes.Length, ct => PluginRuntime.ReadBytes(bytes, ct));
        var edit = new JsonObject { ["start"] = 65534, ["end"] = 65536, ["expect"] = "🌒", ["replace"] = "雪" };
        var request = new JsonObject { ["edits"] = new JsonArray(edit) };
        using var output = new MemoryStream();
        await RipgrepEngine.WriteRanges(asset, output, request, default);
        CollectionAssert.AreEqual(Encode(text.Replace("🌒", "雪")), output.ToArray());
        edit["expect"] = "🟢";
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => RipgrepEngine.WriteRanges(asset, Stream.Null, request, default));
        using var cancel = new CancellationTokenSource();
        cancel.Cancel();
        await Assert.ThrowsAsync<OperationCanceledException>(() => RipgrepEngine.WriteRanges(asset, Stream.Null, request, cancel.Token));
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void ManagedValidationRunsOnlyForEditedRowsIncludingDryRuns(bool dryRun)
    {
        var original = LibraryDb.Document("state", new() { ["title"] = "Original" });
        var request = new JsonObject { ["dryRun"] = dryRun, ["edits"] = new JsonArray(new JsonObject
        {
            ["store"] = "state", ["key"] = "root", ["pointer"] = "/title",
            ["find"] = "Original", ["replace"] = "Changed"
        }) };
        var validations = 0;
        Assert.ThrowsExactly<UnauthorizedAccessException>(() =>
            StorageSession.RipgrepImage(original, request, true, default, (method, args) =>
            {
                Assert.AreEqual("put", method);
                Assert.AreEqual("state", args.GetString("store"));
                Assert.AreEqual("root", args.GetString("key"));
                Assert.AreEqual("Changed", args.GetObject("value").GetString("title"));
                validations++;
                throw new UnauthorizedAccessException();
            }));
        Assert.AreEqual(1, validations);
        Assert.AreEqual("Original", LibraryDb.ReadDocument("state", original).GetString("title"));
    }

    [TestMethod]
    public async Task DirectoryPreflightRejectsInvalidLaterFileBeforeWritingAndPagesFiles()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            using var fs = new ContainerFS(root.FullName);
            using var session = new StorageSession(fs, "owner", _ => "other");
            var container = fs.Container("owner");
            var directory = fs.Get("owner", container, "docs", true, true);
            var first = fs.Get("owner", container, "docs/a.txt", false, true);
            var second = fs.Get("owner", container, "docs/b.txt", false, true);
            string PathOf(string file) => fs.Open("owner", file, ResourceAccess.Read).Path;
            File.WriteAllText(PathOf(first), "alpha"); File.WriteAllText(PathOf(second), "alpha");
            var files = await session.Ripgrep(new() { ["path"] = directory, ["pattern"] = "alpha", ["mode"] = "files", ["limit"] = 1 }, false, session.Read, default);
            Assert.AreEqual(2, files.GetInt32("fileCount"));
            Assert.AreEqual(1, files.GetArray("files").Count);
            Assert.AreEqual(1, files.GetInt32("nextOffset"));
            var edits = new JsonArray(new JsonObject { ["path"] = first, ["find"] = "alpha", ["replace"] = "new" },
                new JsonObject { ["path"] = second, ["find"] = "missing", ["replace"] = "new" });
            var request = new JsonObject { ["path"] = directory, ["edits"] = edits };
            var failure = await Assert.ThrowsExactlyAsync<IOException>(() => session.Ripgrep(request, true, session.Read, default));
            StringAssert.Contains(failure.Message, second);
            Assert.AreEqual("alpha", File.ReadAllText(PathOf(first)));
            edits[1]!["find"] = "alpha";
            Assert.AreEqual(2, (await session.Ripgrep(request, true, session.Read, default)).GetInt32("changes"));
            Assert.AreEqual("new", File.ReadAllText(PathOf(first)));
            Assert.AreEqual("new", File.ReadAllText(PathOf(second)));
        }
        finally { root.Delete(true); }
    }
    [TestMethod]
    public async Task RecursiveSearchAndLogicalEditsPreserveVersionsAndAbortUnmatchedBatches()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            using var fs = new ContainerFS(root.FullName);
            using var session = new StorageSession(fs, "owner", _ => "other");
            var container = fs.Container("owner");
            var directory = fs.Get("owner", container, "nested", true, true);
            var library = fs.Get("owner", container, "nested/state.library", false, true);
            var plain = fs.Get("owner", container, "nested/a.txt", false, true);
            string PathOf(string file) => fs.Open("owner", file, ResourceAccess.Read).Path;
            File.WriteAllBytes(PathOf(library), LibraryDb.Document("state", new() { ["a/b~"] = new JsonArray("雪山") }));
            File.WriteAllText(PathOf(plain), "雪山\r\n", new UTF8Encoding(true));
            Task<JsonObject> Run(JsonObject request, bool write = false) =>
                session.Ripgrep(request, write, session.Read, default);
            var search = new JsonObject { ["path"] = directory, ["pattern"] = "雪山", ["limit"] = 1 };
            var first = await Run(search);
            Assert.AreEqual(2, first.GetInt32("total"));
            search["offset"] = first.GetInt32("nextOffset");
            var hit = (await Run(search)).GetArray("matches").Single();
            Assert.AreEqual(library, hit.GetString("path"));
            Assert.AreEqual("/a~1b~0/0", hit.GetString("pointer"));
            var edits = new JsonArray(new JsonObject { ["store"] = "state", ["key"] = "root",
                ["pointer"] = hit.GetString("pointer"), ["version"] = hit.GetString("version"), ["find"] = "雪山", ["replace"] = "森林" });
            var update = new JsonObject { ["path"] = library, ["edits"] = edits, ["dryRun"] = true };
            Assert.AreEqual(1, (await Run(update, true)).GetInt32("changes"));
            update["dryRun"] = false;
            edits.AddNode(new JsonObject { ["store"] = "unknown", ["key"] = "root", ["pointer"] = "", ["find"] = "雪山" });
            var failed = await Assert.ThrowsExactlyAsync<IOException>(() => Run(update, true));
            Assert.IsInstanceOfType<ArgumentException>(failed.InnerException);
            StringAssert.Contains(failed.Message, library);
            edits.RemoveAt(1);
            Assert.AreEqual(1, (await Run(update, true)).GetInt32("changes"));
            await Assert.ThrowsExactlyAsync<IOException>(() => Run(update, true));
            var data = LibraryDb.ReadDocument("state", File.ReadAllBytes(PathOf(library)));
            Assert.AreEqual("森林", JsonValues.GetText(data.GetArray("a/b~")[0]));
            await Run(new() { ["path"] = plain, ["edits"] = new JsonArray(new JsonObject { ["find"] = "雪山", ["replace"] = "山" }) }, true);
            CollectionAssert.AreEqual(new byte[] { 239, 187, 191, 229, 177, 177, 13, 10 }, File.ReadAllBytes(PathOf(plain)));
            using var other = new StorageSession(fs, "other", _ => "owner");
            await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(() => other.Ripgrep(search, false, other.Read, default));
        }
        finally { root.Delete(true); }
    }
}
