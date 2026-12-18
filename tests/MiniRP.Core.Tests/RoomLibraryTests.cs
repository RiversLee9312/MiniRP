using System.Text.Json;
using System.Text.Json.Nodes;
using MiniRP.Core;

namespace MiniRP.Core.Tests;

[TestClass]
public sealed class RoomLibraryTests
{
    private const int Size = RoomLibrary.PageSize;
    private DirectoryInfo root = null!;
    private string JsonPath => Path.Combine(root.FullName, "room.json");
    private string LibraryPath => Path.ChangeExtension(JsonPath, ".library");

    [TestInitialize]
    public void CreateRoom() => root = Directory.CreateTempSubdirectory();

    [TestCleanup]
    public void RemoveRoom() => root.Delete(recursive: true);

    private static JsonObject Document(int count, int seed = 0)
    {
        var random = new Random(seed);
        var blocks = new JsonArray();
        var messages = new JsonArray();
        string[] agents = ["ChatAgent", "EnvAgent", "SearchAgent", "BrowserAgent", "PresetAgent", "PluginAgent"];
        for (var i = 0; i < count; i++)
        {
            var content = $"{seed} / {i} / 文字 🌏";
            var agent = agents[random.Next(agents.Length)];
            var block = new JsonObject { ["id"] = "b" + i, ["agent"] = agent, ["content"] = content };
            if (agent == "EnvAgent" && i % 3 == 0) block["speaker"] = "BrowserAgent";
            if (i % 11 == 0) block["tool"] = "exec";
            blocks.AddNode(block);
            messages.AddNode(new JsonObject { ["role"] = i % 3 == 1 ? "user" : "assistant", ["content"] = content });
        }
        return new() { ["name"] = "Room " + seed, ["blocks"] = blocks, ["messages"] = messages };
    }

    [TestMethod]
    public void LegacyMessageAssetUrlsMigrateAcrossRoomReadWriteAndLazyHistory()
    {
        const string oldUrl = "minichat://assets/minichat.base/fixture";
        const string currentUrl = "minirp://assets/minirp.base/fixture";
        var room = Document(1);
        room.GetArray("messages")[0]!["asset_urls"] = new JsonArray(oldUrl);
        room.GetArray("blocks")[0]!["attachments"] = new JsonArray(new JsonObject
        {
            ["id"] = "fixture", ["url"] = oldUrl, ["thumbnail_url"] = oldUrl + "?attachment=fixture"
        });
        room["ensemble"] = new JsonObject
        {
            ["chats"] = new JsonArray(new JsonObject
            {
                ["messages"] = new JsonArray(new JsonObject { ["asset_urls"] = new JsonArray(oldUrl) })
            }),
            ["archived_chats"] = new JsonArray(new JsonObject
            {
                ["messages"] = new JsonArray(new JsonObject { ["asset_urls"] = new JsonArray(oldUrl) })
            }),
            ["private_chats"] = new JsonArray(new JsonObject
            {
                ["messages"] = new JsonArray(new JsonObject { ["asset_urls"] = new JsonArray(oldUrl) })
            })
        };
        var legacy = room.ToJsonString();
        File.WriteAllText(JsonPath, legacy);
        var migrated = RoomLibrary.Read(JsonPath);
        Assert.AreEqual(legacy, File.ReadAllText(JsonPath));
        Assert.AreEqual(currentUrl, AssetUrlValue.Read(migrated.GetArray("messages")[0].GetArray("asset_urls")[0]));
        foreach (var view in new[] { "chats", "archived_chats", "private_chats" })
            Assert.AreEqual(currentUrl, AssetUrlValue.Read(migrated.GetObject("ensemble").GetArray(view)[0].GetArray("messages")[0].GetArray("asset_urls")[0]));
        RoomLibrary.Write(JsonPath, migrated);
        var (header, blocks, messages) = RoomLibrary.Open(JsonPath);
        Assert.AreEqual(currentUrl, AssetUrlValue.Read(header.GetArray("messages")[0].GetArray("asset_urls")[0]));
        Assert.AreEqual(currentUrl, AssetUrlValue.Read(messages()[0].GetArray("asset_urls")[0]));
        var attachment = blocks[0].GetArray("attachments")[0];
        Assert.AreEqual(currentUrl, AssetUrlValue.Read(attachment!["url"]));
        Assert.AreEqual(currentUrl, AssetUrlValue.Read(attachment["thumbnail_url"]));
        using (var db = new LibraryDb(LibraryPath, false))
        {
            db.Begin(["messages"], "readonly");
            Assert.AreEqual(currentUrl, AssetUrlValue.Read(db.Get("messages", 0)!.AsArray()[0].GetArray("asset_urls")[0]));
        }
        RoomLibrary.Write(JsonPath, RoomLibrary.Read(JsonPath));
        Assert.IsTrue(JsonNode.DeepEquals(migrated, RoomLibrary.Read(JsonPath)));
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void MigratingExistingSqliteRoomRetainsTheExactLegacyRevisionOnce(bool privateChat)
    {
        const string oldUrl = "minichat://assets/minichat.base/fixture";
        const string currentUrl = "minirp://assets/minirp.base/fixture";
        var (revision, _, _) = RoomLibrary.Write(JsonPath, Document(1));
        using (var db = new LibraryDb(LibraryPath, true))
        {
            db.Begin(["head", "messages"], "readwrite");
            var head = db.Get("head", "current")!.AsObject();
            head.Remove("assetUrlFormat");
            if (privateChat)
                head.GetObject("room")["ensemble"] = new JsonObject
                {
                    ["private_chats"] = new JsonArray(new JsonObject
                    {
                        ["messages"] = new JsonArray(new JsonObject { ["asset_urls"] = new JsonArray(oldUrl) })
                    })
                };
            else
            {
                var page = db.Get("messages", 0)!.AsArray();
                page[0]!["asset_urls"] = new JsonArray(oldUrl);
                db.Put("messages", 0, page);
            }
            db.Put("head", "current", head);
            db.Commit();
        }
        var migrated = RoomLibrary.Read(JsonPath);
        var messages = privateChat ? migrated.GetObject("ensemble").GetArray("private_chats")[0].GetArray("messages") : migrated.GetArray("messages");
        Assert.AreEqual(currentUrl, AssetUrlValue.Read(messages[0].GetArray("asset_urls")[0]));
        RoomLibrary.Write(JsonPath, migrated);
        var backups = Path.Combine(Path.ChangeExtension(LibraryPath, null), "migration");
        var backup = Directory.GetFiles(backups, "room-asset-urls-v1-*.library").Single();
        using (var db = new LibraryDb(backup, false))
        {
            db.Begin(["head", "messages"], "readonly");
            Assert.AreEqual(revision, JsonValues.GetText(db.Get("head", "revision")));
            var oldMessages = privateChat
                ? db.Get("head", "current").GetObject("room").GetObject("ensemble").GetArray("private_chats")[0].GetArray("messages")
                : db.Get("messages", 0)!.AsArray();
            Assert.AreEqual(oldUrl, JsonValues.GetText(oldMessages[0].GetArray("asset_urls")[0]));
        }
        RoomLibrary.Write(JsonPath, RoomLibrary.Read(JsonPath));
        Assert.AreEqual(backup, Directory.GetFiles(backups, "room-asset-urls-v1-*.library").Single());
    }

    [TestMethod]
    public void RandomizedPageBoundariesAndShrinksMatchTheInMemoryTranscript()
    {
        var random = new Random(72863);
        int[] boundaries = [0, 1, Size - 1, Size, Size + 1, 3 * Size, 2 * Size - 1, 0];
        var largest = 0;
        foreach (var count in boundaries.Concat(Enumerable.Range(0, 16).Select(_ => random.Next(4 * Size))))
        {
            var room = Document(count, random.Next());
            var source = room.GetArray("blocks");
            RoomLibrary.Write(JsonPath, room);
            var (header, blocks, messages) = RoomLibrary.Open(JsonPath);
            Assert.IsFalse(header.ContainsKey("blocks"));
            Assert.HasCount(Math.Min(count, 2), header.GetArray("messages"));
            Assert.IsTrue(JsonNode.DeepEquals(room, RoomLibrary.Read(JsonPath)));
            Assert.IsTrue(JsonNode.DeepEquals(room["messages"], messages()));
            foreach (var pane in new[] { "chat", "env" })
            {
                var last = -1;
                var subagents = false;
                var ruler = new List<string>();
                for (var end = 0; end <= count; end++)
                {
                    Assert.AreEqual(last, blocks.Previous(pane, end));
                    Assert.AreEqual(subagents, blocks.HasSubagents(pane, end));
                    if (end == count) break;
                    var block = source[end];
                    var agent = block.GetString("agent");
                    if (agent is "PresetAgent" or "PluginAgent" || (agent == "EnvAgent") != (pane == "env")) continue;
                    last = end;
                    subagents |= agent is "SearchAgent" or "BrowserAgent" || block.GetString("speaker") == "BrowserAgent";
                    if (block.GetString("tool").Length == 0) ruler.Add(block.GetString("id"));
                }
                CollectionAssert.AreEqual(ruler.ToArray(), blocks.Ruler(pane, count, "fixture")
                    .Select(row => row.GetString("id")).ToArray());
            }
            Assert.AreEqual(0, blocks.LoadedPages);
            Assert.IsTrue(JsonNode.DeepEquals(source, blocks.Materialize()));
            Assert.AreSame(blocks.Materialize(), blocks.Materialize());

            using var db = new LibraryDb(LibraryPath, false);
            db.Begin(["blocks", "messages", "ruler"], "readonly");
            var pages = (count + Size - 1) / Size;
            for (var i = pages; i < largest; ++i)
                foreach (var store in new[] { "blocks", "messages", "ruler" })
                    Assert.IsNull(db.Get(store, i), $"{store} retained obsolete page {i}");
            largest = Math.Max(largest, pages);
        }
    }

    [TestMethod]
    public void RevisionChangeRevokesEveryDeferredReadWithoutMixingCachedBlocks()
    {
        RoomLibrary.Write(JsonPath, Document(2 * Size + 1));
        var (_, blocks, messages) = RoomLibrary.Open(JsonPath);
        var first = blocks[0];
        var next = Document(2 * Size + 1, 1);
        RoomLibrary.Write(JsonPath, next);
        Assert.ThrowsExactly<InvalidOperationException>(() => _ = blocks[Size]);
        Assert.ThrowsExactly<InvalidOperationException>(() => blocks.Ruler("chat", Size, "old"));
        Assert.ThrowsExactly<InvalidOperationException>(() => blocks.Materialize());
        Assert.ThrowsExactly<InvalidOperationException>(() => messages());
        Assert.IsTrue(blocks.IsPaged);
        Assert.AreSame(first, blocks[0]);
        Assert.IsTrue(JsonNode.DeepEquals(next, RoomLibrary.Read(JsonPath)));
    }

    [TestMethod]
    public void CancelBetweenPagesAndFailAfterBlockWritesLeaveTheCommittedRevisionReadable()
    {
        var original = Document(Size + 1);
        RoomLibrary.Write(JsonPath, original);
        var (_, blocks, messages) = RoomLibrary.Open(JsonPath);
        using var cancel = new CancellationTokenSource();
        var visited = 0;
        Assert.ThrowsExactly<OperationCanceledException>(() => RoomLibrary.Project(JsonPath, (_, rows) =>
        {
            foreach (var row in rows)
                if (++visited == Size) cancel.Cancel();
            return visited;
        }, cancel.Token));
        Assert.AreEqual(Size, visited);

        // Blocks and ruler have already changed in the write transaction by the
        // time the invalid message exceeds the JSON reader's nesting limit.
        var replacement = Document(Size + 1, 3);
        var nested = new JsonArray();
        for (var i = 0; i < 80; i++) nested = new JsonArray(nested);
        replacement.GetArray("messages")[Size] = nested;
        Assert.Throws<JsonException>(() => RoomLibrary.Write(JsonPath, replacement));
        Assert.IsTrue(JsonNode.DeepEquals(original["blocks"], blocks.Materialize()));
        Assert.IsTrue(JsonNode.DeepEquals(original["messages"], messages()));
        Assert.IsTrue(JsonNode.DeepEquals(original, RoomLibrary.Read(JsonPath)));
    }

    [TestMethod]
    [DataRow("missing")]
    [DataRow("short")]
    public void BrokenMiddlePageDoesNotDetachAnAlreadyDisplayedBlock(string damage)
    {
        RoomLibrary.Write(JsonPath, Document(2 * Size + 1));
        var (_, blocks, _) = RoomLibrary.Open(JsonPath);
        var first = blocks[0];
        var parent = first!.Parent;
        using (var db = new LibraryDb(LibraryPath, true))
        {
            db.Begin(["blocks"], "readwrite");
            if (damage == "missing") db.Delete("blocks", 1);
            else db.Put("blocks", 1, new JsonArray());
            db.Commit();
        }
        Assert.ThrowsExactly<InvalidDataException>(() => _ = blocks[Size]);
        Assert.ThrowsExactly<InvalidDataException>(() => blocks.Materialize());
        Assert.IsTrue(blocks.IsPaged);
        Assert.AreSame(parent, first.Parent);
        Assert.AreSame(first, blocks[0]);
        Assert.ThrowsExactly<InvalidDataException>(() => RoomLibrary.Read(JsonPath));
        Assert.IsNotNull(blocks[2 * Size]);
    }

    [TestMethod]
    public void DamagedWebRulerCannotReadPastItsPageOrBlockAndroidHistory()
    {
        var room = Document(Size + 1);
        RoomLibrary.Write(JsonPath, room);
        using (var db = new LibraryDb(LibraryPath, true))
        {
            db.Begin(["ruler"], "readwrite");
            db.Put("ruler", 1, new JsonArray(new JsonObject { ["_offset"] = 1 }));
            db.Commit();
        }
        var (_, blocks, _) = RoomLibrary.Open(JsonPath);
        Assert.ThrowsExactly<InvalidDataException>(() => blocks.Ruler("chat", Size + 1, "fixture"));
        Assert.AreEqual(0, blocks.LoadedPages);
        Assert.IsTrue(JsonNode.DeepEquals(room.GetArray("blocks")[Size], blocks[Size]));
        Assert.IsTrue(JsonNode.DeepEquals(room, RoomLibrary.Read(JsonPath)));
    }

    [TestMethod]
    [DataRow("count")]
    [DataRow("summary")]
    [DataRow("panes")]
    public void RejectInvalidTranscriptMetadataBeforeReadingPages(string damage)
    {
        RoomLibrary.Write(JsonPath, Document(Size + 1));
        using (var db = new LibraryDb(LibraryPath, true))
        {
            db.Begin(["head"], "readwrite");
            var head = db.Get("head", "current")!.AsObject();
            if (damage == "count") head["blocks"] = int.MaxValue;
            else if (damage == "summary") head.GetArray("summaries").RemoveAt(0);
            else head.GetArray("summaries")[1]!["panes"] = "cc";
            db.Put("head", "current", head);
            db.Commit();
        }
        Assert.ThrowsExactly<InvalidDataException>(() => RoomLibrary.Open(JsonPath));
    }

    [TestMethod]
    public void FailedMigrationRetainsOriginalAndSuccessfulRetryKeepsOneRollbackCopy()
    {
        var world = new Workspace(root.FullName);
        var preset = world.InitialPreset().Id;
        var chat = WorkspaceIds.New();
        var folder = Directory.CreateDirectory(Path.Combine(root.FullName, "conversations", preset));
        var path = Path.Combine(folder.FullName, chat + ".json");
        var room = Document(Size + 1);
        room["id"] = chat;
        var valid = room.ToJsonString();
        room["blocks"] = "invalid";
        var invalid = room.ToJsonString();
        File.WriteAllText(path, invalid);
        Assert.ThrowsExactly<InvalidDataException>(() => RoomLibrary.Write(path, room));
        Assert.AreEqual(invalid, File.ReadAllText(path));
        Assert.IsFalse(File.Exists(Path.ChangeExtension(path, ".library")));
        Assert.IsEmpty(folder.GetFiles("*.tmp"));
        File.WriteAllText(path, valid);
        world.Select(preset, chat);
        var backup = Path.Combine(world.ChatRoot, "migration", "room-v1.json");
        Assert.AreEqual(valid, File.ReadAllText(backup));
        Assert.IsFalse(File.Exists(path));
        world.Chat["name"] = "Updated";
        world.Save();
        world.Select(preset, chat);
        Assert.AreEqual("Updated", world.RoomInfo.GetString("name"));
        Assert.AreEqual(valid, File.ReadAllText(backup));
    }

    [TestMethod]
    public async Task ArchivedRoomIsScannedOnePageAtATimeAndCancellationLeavesNoScratchFiles()
    {
        var document = Document(3 * Size + 1);
        RoomLibrary.Write(JsonPath, document);
        using var stream = File.OpenRead(LibraryPath);
        var pages = new List<JsonArray>();
        await ConversationStorage.ScanArchivedRoom(root.FullName, stream, node =>
        {
            if (node is JsonArray page) pages.Add(page);
            else Assert.AreEqual(document.GetString("name"), node.GetString("name"));
        }, default);
        Assert.HasCount(8, pages);
        Assert.IsTrue(pages.All(page => page.Count <= Size));
        foreach (var key in new[] { "blocks", "messages" })
        {
            var rows = document.GetArray(key);
            var start = pages.FindIndex(page => JsonNode.DeepEquals(page[0], rows[0]));
            Assert.IsTrue(start >= 0);
            for (var i = 0; i < rows.Count; i++)
                Assert.IsTrue(JsonNode.DeepEquals(rows[i], pages[start + i / Size][i % Size]));
        }
        stream.Position = 0;
        using var cancellation = new CancellationTokenSource();
        var seen = 0;
        await Assert.ThrowsAsync<OperationCanceledException>(() =>
            ConversationStorage.ScanArchivedRoom(root.FullName, stream, node =>
            {
                if (node is JsonArray && ++seen == 1) cancellation.Cancel();
            }, cancellation.Token));
        Assert.AreEqual(1, seen);
        stream.Position = 0;
        var header = new byte[99];
        stream.ReadExactly(header);
        using var truncated = new MemoryStream(header);
        var failure = await Assert.ThrowsAsync<Exception>(() =>
            ConversationStorage.ScanArchivedRoom(root.FullName, truncated, _ => Assert.Fail(), default));
        Assert.IsTrue(failure is InvalidDataException or InvalidOperationException, failure.Message);
        Assert.IsEmpty(root.GetFiles("asset-scan-*"));
    }
}
