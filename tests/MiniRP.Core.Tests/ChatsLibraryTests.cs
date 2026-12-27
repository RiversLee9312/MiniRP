using System.Text.Json.Nodes;
using MiniRP.Protocol;
using static MiniRP.Core.Tests.ExtensionTestFixtures;

namespace MiniRP.Core.Tests;

[TestClass]
public sealed class ChatsLibraryTests
{
    private static DirectoryInfo Temp() => Directory.CreateTempSubdirectory("minirp-chats-");

    private static (string Preset, string Room, string Bridge, string Lab, string Archived) WriteLegacy(string root)
    {
        var preset = WriteEnsemblePreset(root);
        var room = WorkspaceIds.New();
        var bridge = WorkspaceIds.New();
        var lab = WorkspaceIds.New();
        var archived = WorkspaceIds.New();
        var legacy = new JsonObject
        {
            ["agents"] = new JsonArray(
                new JsonObject { ["id"] = "ada", ["name"] = "Ada" },
                new JsonObject { ["id"] = "bryn", ["name"] = "Bryn" }),
            ["player"] = new JsonObject { ["id"] = "player", ["name"] = "Player" },
            ["groups"] = new JsonArray(new JsonObject { ["id"] = "default", ["name"] = "Chats", ["singleThreaded"] = false }),
            ["chats"] = new JsonArray(
                new JsonObject
                {
                    ["id"] = bridge, ["name"] = "Bridge", ["group"] = "default",
                    ["members"] = new JsonObject { ["ada"] = 0, ["bryn"] = 0, ["player"] = 0 },
                    ["messages"] = new JsonArray(
                        new JsonObject { ["id"] = "legacy-1", ["sequence"] = 1, ["role"] = "user", ["content"] = "Legacy hello" },
                        new JsonObject { ["id"] = "legacy-2", ["sequence"] = 2, ["role"] = "assistant", ["participant"] = "ada", ["speaker"] = "Ada", ["content"] = "Legacy answer" }),
                    ["blocks"] = new JsonArray(
                        new JsonObject { ["id"] = "legacy-1", ["role"] = "user", ["content"] = "Legacy hello" },
                        new JsonObject { ["id"] = "legacy-2", ["role"] = "assistant", ["participant"] = "ada", ["content"] = "Legacy answer" })
                },
                new JsonObject
                {
                    ["id"] = lab, ["name"] = "Lab", ["group"] = "default",
                    ["members"] = new JsonObject { ["ada"] = 0, ["bryn"] = 0, ["player"] = 0 },
                    ["messages"] = new JsonArray(), ["blocks"] = new JsonArray()
                }),
            ["archived_chats"] = new JsonArray(new JsonObject
            {
                ["id"] = archived, ["name"] = "Old scene", ["group"] = "default",
                ["members"] = new JsonObject { ["ada"] = 0, ["player"] = 0 },
                ["messages"] = new JsonArray(new JsonObject { ["id"] = "archived-1", ["sequence"] = 1, ["role"] = "assistant", ["content"] = "Old archived reply" }),
                ["blocks"] = new JsonArray(new JsonObject { ["id"] = "archived-1", ["role"] = "assistant", ["content"] = "Old archived reply" })
            }),
            ["sequence"] = 2,
            ["trace_order"] = 0
        };
        var document = new JsonObject
        {
            ["id"] = room,
            ["name"] = "Legacy room",
            ["title_source"] = "manual",
            ["preset"] = preset,
            ["messages"] = new JsonArray(new JsonObject { ["role"] = "user", ["content"] = "Legacy room message" }),
            ["blocks"] = new JsonArray(new JsonObject { ["id"] = "room-block", ["kind"] = "user", ["content"] = "Legacy room block" }),
            ["ensemble"] = legacy,
            ["updated_at"] = DateTimeOffset.UtcNow.ToString("O")
        };
        var roomRoot = Path.Combine(root, "conversations", preset, room);
        RoomLibrary.Write(roomRoot + ".json", document);
        return (preset, room, bridge, lab, archived);
    }

    [TestMethod]
    public void LegacyEnsembleMigratesAtomicallyWithBackupHistoryArchiveAndObservation()
    {
        var temp = Temp();
        try
        {
            var root = temp.FullName;
            var (preset, room, bridge, lab, archived) = WriteLegacy(root);
            var roomRoot = Path.Combine(root, "conversations", preset, room);
            var roomJson = roomRoot + ".json";
            var legacyDocument = RoomLibrary.Read(roomJson);
            var legacyEnsemble = legacyDocument.GetObject("ensemble");
            var legacyEpoch = RoomLibrary.RegisterChatObservation(roomRoot,
                new RoomChatScope(ChatAudience.Character, "ada", bridge));
            var legacyScope = new RoomChatScope(ChatAudience.Character, "ada", bridge);

            var workspace = new Workspace(root, seedDefaultPreset: false);
            workspace.Select(preset, room);
            var location = ChatsLibrary.Location(roomRoot);
            Assert.IsTrue(File.Exists(location));
            Assert.IsFalse(RoomLibrary.Read(roomJson).ContainsKey("ensemble"));
            Assert.AreEqual("Legacy room message", RoomLibrary.Read(roomJson).GetArray("messages")[0]!.GetString("content"));
            Assert.AreEqual("room-block", RoomLibrary.Read(roomJson).GetArray("blocks")[0]!.GetString("id"));
            var backup = ChatsLibrary.LegacyBackupLocation(roomRoot);
            Assert.IsTrue(File.Exists(backup));
            Assert.IsTrue(JsonNode.DeepEquals(legacyEnsemble, JsonNode.Parse(File.ReadAllText(backup))));
            ChatsLibrary.ValidateFile(location);
            var stored = ChatsLibrary.LoadEnsembleFile(location);
            Assert.IsTrue(JsonNode.DeepEquals(legacyEnsemble, stored));
            Assert.AreEqual("Legacy answer", stored.GetArray("chats").Single(chat => chat.GetString("id") == bridge)
                .GetArray("messages")[1]!.GetString("content"));
            Assert.IsFalse(stored.GetArray("chats").Any(chat => chat.GetString("id") == archived));
            Assert.AreEqual("Old archived reply", stored.GetArray("archived_chats").Single(chat => chat.GetString("id") == archived)
                .GetArray("messages").Single().GetString("content"));
            Assert.IsFalse(stored.GetArray("chats").Any(chat => chat.GetString("id") == archived));
            Assert.IsTrue(workspace.Chat.GetObject("ensemble").GetArray("chats").Any(chat => chat.GetString("id") == bridge));
            Assert.IsTrue(JsonNode.DeepEquals(stored, workspace.Chat.GetObject("ensemble")));
            var observation = RoomLibrary.ReadChatObservation(roomRoot, legacyScope.Id);
            Assert.IsNotNull(observation);
            Assert.AreEqual(legacyEpoch, observation.Feed.Epoch);
            Assert.IsEmpty(observation.Feed.Events);

            var bytes = File.ReadAllBytes(location);
            new ChatsLibrary(workspace).EnsureMigrated();
            new ChatsLibrary(workspace).EnsureMigrated();
            CollectionAssert.AreEqual(bytes, File.ReadAllBytes(location));

            var reopened = new Workspace(root, seedDefaultPreset: false);
            reopened.Select(preset, room);
            Assert.AreEqual("Legacy answer", reopened.Chat.GetObject("ensemble").GetArray("chats")
                .Single(chat => chat.GetString("id") == bridge).GetArray("messages")[1]!.GetString("content"));
            Assert.AreEqual("Old archived reply", reopened.Chat.GetObject("ensemble").GetArray("archived_chats")
                .Single(chat => chat.GetString("id") == archived).GetArray("messages").Single().GetString("content"));
            Assert.IsFalse(RoomLibrary.Read(roomJson).ContainsKey("ensemble"));

            // A damaged live Library fails closed without removing the backup
            // or blocking access to an unrelated preset.
            var damagedBytes = System.Text.Encoding.UTF8.GetBytes("not a sqlite library");
            File.WriteAllBytes(location, damagedBytes);
            Assert.ThrowsExactly<InvalidDataException>(() =>
            {
                var damaged = new Workspace(root, seedDefaultPreset: false);
                damaged.Select(preset, room);
            });
            CollectionAssert.AreEqual(damagedBytes, File.ReadAllBytes(location));
            Assert.IsTrue(File.Exists(backup));
            var other = WriteEnsemblePreset(root);
            var otherWorkspace = new Workspace(root, seedDefaultPreset: false);
            otherWorkspace.Select(other, null);
            _ = new EnsembleConversation(otherWorkspace);
            otherWorkspace.Save(touch: false);
            Assert.IsTrue(File.Exists(ChatsLibrary.Location(otherWorkspace.ChatRoot)));
        }
        finally { temp.Delete(true); }
    }

    [TestMethod]
    public void InterruptedCleanupFinishesWithoutRewritingTheChatsLibrary()
    {
        var temp = Temp();
        try
        {
            var root = temp.FullName;
            var (preset, room, bridge, _, _) = WriteLegacy(root);
            var roomRoot = Path.Combine(root, "conversations", preset, room);
            var roomJson = roomRoot + ".json";
            var workspace = new Workspace(root, seedDefaultPreset: false);
            workspace.Select(preset, room);
            var location = ChatsLibrary.Location(roomRoot);
            var bytes = File.ReadAllBytes(location);
            var stale = RoomLibrary.Read(roomJson);
            stale["ensemble"] = new JsonObject
            {
                ["agents"] = new JsonArray(new JsonObject { ["id"] = "ada", ["name"] = "Ada" }),
                ["player"] = new JsonObject { ["id"] = "player", ["name"] = "Player" },
                ["groups"] = new JsonArray(new JsonObject { ["id"] = "default", ["name"] = "Chats", ["singleThreaded"] = false }),
                ["chats"] = new JsonArray(new JsonObject
                {
                    ["id"] = bridge, ["name"] = "Stale room copy", ["group"] = "default",
                    ["members"] = new JsonObject { ["ada"] = 0, ["player"] = 0 },
                    ["messages"] = new JsonArray(new JsonObject { ["id"] = "stale", ["role"] = "user", ["content"] = "Stale" }),
                    ["blocks"] = new JsonArray()
                })
            };
            RoomLibrary.Write(roomJson, stale);
            var backup = ChatsLibrary.LegacyBackupLocation(roomRoot);
            File.Delete(backup);

            var reopened = new Workspace(root, seedDefaultPreset: false);
            reopened.Select(preset, room);
            CollectionAssert.AreEqual(bytes, File.ReadAllBytes(location));
            Assert.IsFalse(RoomLibrary.Read(roomJson).ContainsKey("ensemble"));
            Assert.IsTrue(File.Exists(backup));
            Assert.AreEqual("Stale room copy", JsonNode.Parse(File.ReadAllText(backup))!.AsObject()
                .GetArray("chats")[0]!.GetString("name"));
            Assert.AreEqual("Legacy answer", reopened.Chat.GetObject("ensemble").GetArray("chats")
                .Single(chat => chat.GetString("id") == bridge).GetArray("messages")[1]!.GetString("content"));
            Assert.IsFalse(reopened.Chat.GetObject("ensemble").GetArray("chats")
                .Any(chat => chat.GetString("name") == "Stale room copy"));
        }
        finally { temp.Delete(true); }
    }

    [TestMethod]
    public void StandardManagementTransformEditsManyChatsOnceAndValidatesPolicy()
    {
        var temp = Temp();
        try
        {
            var root = temp.FullName;
            var preset = WriteEnsemblePreset(root);
            var workspace = new Workspace(root, seedDefaultPreset: false);
            workspace.UsePreset(preset);
            workspace.Select(preset, null);
            var room = new EnsembleConversation(workspace);
            var bridge = room.List().Single(chat => chat.GetString("name") == "Bridge").GetString("id");
            var lab = room.List().Single(chat => chat.GetString("name") == "Lab").GetString("id");
            room.Post(lab, "bryn", "assistant", "Lab saved history");
            workspace.Save(touch: false);
            var location = ChatsLibrary.Location(workspace.ChatRoot);
            Assert.IsTrue(File.Exists(location));

            var skill = room.WorldSkill((_, _) => { }, _ => { });
            var resource = skill.DataLibrary!("chats", new(), default).GetAwaiter().GetResult()!;
            Assert.IsNotNull(resource.Policy);
            Assert.IsNull(resource.Validate);
            Assert.IsNull(resource.PublishProjection);
            Assert.IsTrue(resource.DirectWrite);
            using (var probe = resource.Open())
            {
                Assert.ThrowsExactly<UnauthorizedAccessException>(() => probe.Image());
                probe.Begin(["chats"], "readonly");
                var rootDoc = probe.Get("chats", "root")!.AsObject();
                Assert.IsFalse(rootDoc.ContainsKey("state"));
                Assert.AreEqual("directory", rootDoc.Single().Key);
                probe.Commit();
            }

            var scope = new RoomChatScope(ChatAudience.Character, "ada", bridge);
            var epoch = RoomLibrary.RegisterChatObservation(workspace.ChatRoot, scope);
            var initialFeed = RoomLibrary.ReadChatObservation(workspace.ChatRoot, scope.Id);
            Assert.IsNotNull(initialFeed);
            Assert.AreEqual(epoch, initialFeed.Feed.Epoch);

            using (var edit = resource.Open())
            {
                edit.Begin(["chats"], "readwrite");
                var rootDoc = edit.Get("chats", "root")!.AsObject();
                var rows = rootDoc.GetObject("directory").GetArray("chats");
                var bridgeRow = rows.OfType<JsonObject>().Single(row => row.GetString("id") == bridge);
                bridgeRow["members"] = new JsonArray("ada", "player");
                rows.Remove(rows.OfType<JsonObject>().Single(row => row.GetString("id") == lab));
                rows.AddNode(new JsonObject
                {
                    ["name"] = "Watch", ["group"] = "default", ["members"] = new JsonArray("ada", "player")
                });
                rows.AddNode(new JsonObject
                {
                    ["name"] = "Gallery", ["group"] = "default", ["members"] = new JsonArray("ada", "bryn")
                });
                edit.Put("chats", "root", rootDoc);
                edit.Commit();
            }
            Assert.IsFalse(room.IsMember(bridge, "bryn"));
            var listed = room.List();
            var watch = listed.Single(chat => chat.GetString("name") == "Watch");
            var gallery = listed.Single(chat => chat.GetString("name") == "Gallery");
            AssertCanonicalUuid(watch.GetString("id"));
            AssertCanonicalUuid(gallery.GetString("id"));
            Assert.IsFalse(listed.Any(chat => chat.GetString("id") == lab));
            var archived = room.ListArchived().Single(chat => chat.GetString("id") == lab);
            Assert.AreEqual("Lab saved history", room.ArchivedBlocks(lab).Single(block => block.GetString("role") == "assistant")
                .GetString("content"));
            Assert.AreEqual("Lab saved history", ChatsLibrary.LoadEnsembleFile(location).GetArray("archived_chats")
                .Single(chat => chat.GetString("id") == lab).GetArray("messages").Single().GetString("content"));
            var updatedFeed = RoomLibrary.ReadChatObservation(workspace.ChatRoot, scope.Id);
            Assert.IsNotNull(updatedFeed);
            Assert.AreEqual(epoch, updatedFeed.Feed.Epoch);
            Assert.HasCount(1, updatedFeed.Feed.Events);
            var libraryRevision = ChatsLibrary.ReadObservation(location)!.Events.Last().Revision;
            Assert.AreEqual(libraryRevision, updatedFeed.Feed.Events[0].Revision);

            using (var invalid = resource.Open())
            {
                invalid.Begin(["chats"], "readwrite");
                var rootDoc = invalid.Get("chats", "root")!.AsObject();
                var rows = rootDoc.GetObject("directory").GetArray("chats");
                rows.OfType<JsonObject>().Single(row => row.GetString("id") == bridge)["members"] = new JsonArray("missing");
                Assert.ThrowsExactly<ArgumentException>(() => invalid.Put("chats", "root", rootDoc));
                invalid.Abort();
            }
            using (var protectedEdit = resource.Open())
            {
                protectedEdit.Begin(["chats"], "readwrite");
                var rootDoc = protectedEdit.Get("chats", "root")!.AsObject();
                var rows = rootDoc.GetObject("directory").GetArray("chats");
                rows.OfType<JsonObject>().Single(row => row.GetString("id") == bridge)["name"] = "Renamed";
                protectedEdit.Put("chats", "root", rootDoc);
                Assert.ThrowsExactly<UnauthorizedAccessException>(() => protectedEdit.Commit());
                protectedEdit.Abort();
            }
            Assert.IsTrue(room.List().Any(chat => chat.GetString("id") == bridge && chat.GetString("name") == "Bridge"));
            Assert.AreEqual(libraryRevision, ChatsLibrary.ReadObservation(location)!.Events.Last().Revision);

            // Revoking membership retires the old observation; rejoining needs a
            // fresh registration and retains the original join floor.
            using (var revoke = resource.Open())
            {
                revoke.Begin(["chats"], "readwrite");
                var rootDoc = revoke.Get("chats", "root")!.AsObject();
                rootDoc.GetObject("directory").GetArray("chats").OfType<JsonObject>()
                    .Single(row => row.GetString("id") == bridge)["members"] = new JsonArray("bryn", "player");
                revoke.Put("chats", "root", rootDoc);
                revoke.Commit();
            }
            Assert.IsNull(RoomLibrary.ReadChatObservation(workspace.ChatRoot, scope.Id));
            using (var rejoin = resource.Open())
            {
                rejoin.Begin(["chats"], "readwrite");
                var rootDoc = rejoin.Get("chats", "root")!.AsObject();
                rootDoc.GetObject("directory").GetArray("chats").OfType<JsonObject>()
                    .Single(row => row.GetString("id") == bridge)["members"] = new JsonArray("ada", "bryn", "player");
                rejoin.Put("chats", "root", rootDoc);
                rejoin.Commit();
            }
            var fresh = RoomLibrary.RegisterChatObservation(workspace.ChatRoot, scope);
            Assert.AreNotEqual(epoch, fresh);
            Assert.IsEmpty(RoomLibrary.ReadChatObservation(workspace.ChatRoot, scope.Id)!.Feed.Events);

            // The committed state survives a clean reopen.
            var reopened = new Workspace(root, seedDefaultPreset: false);
            reopened.Select(preset, workspace.ChatId);
            Assert.AreEqual(2, reopened.Chat.GetObject("ensemble").GetArray("chats")
                .Count(chat => chat.GetString("name") is "Watch" or "Gallery"));
            Assert.IsFalse(reopened.Chat.GetObject("ensemble").GetArray("chats")
                .Any(chat => chat.GetString("name") == "Lab"));
        }
        finally { temp.Delete(true); }
    }

    [TestMethod]
    public void LegacyAndCurrentVersionSnapshotsForkIntoChatsLibrary()
    {
        var temp = Temp();
        try
        {
            var root = temp.FullName;
            var preset = WriteEnsemblePreset(root);
            var world = new Workspace(root, seedDefaultPreset: false);
            world.UsePreset(preset);
            world.Select(preset, null);
            var room = new EnsembleConversation(world);
            var bridge = room.List().Single(chat => chat.GetString("name") == "Bridge").GetString("id");
            room.Post(bridge, "ada", "assistant", "Old branch reply");
            world.Save(touch: false);

            var legacyVersion = ConversationVersions.Capture(world, new Dictionary<string, AgentSession>());
            var legacyRoot = Path.Combine(root, "versions", legacyVersion);
            var savedEnsemble = ChatsLibrary.LoadEnsembleFile(ChatsLibrary.Location(world.ChatRoot));
            var legacyChatsSnapshot = Path.Combine(legacyRoot, ChatsLibrary.FileName);
            File.Delete(legacyChatsSnapshot);
            File.Delete(legacyChatsSnapshot + VersionBlocks.Extension);
            AtomicFile.Write(Path.Combine(legacyRoot, "ensemble.json"), JsonValues.Serialize(savedEnsemble));
            world.Chat.GetArray("blocks").AddNode(new JsonObject
            {
                ["kind"] = "user", ["id"] = "legacy-checkpoint", ["version"] = legacyVersion, ["content"] = "Old"
            });
            world.Save(touch: false);

            var legacyFork = ConversationVersions.Fork(world, "legacy-checkpoint", [], afterReply: false,
                seedDraft: false, name: "Legacy branch");
            var legacyBranch = new Workspace(root, seedDefaultPreset: false);
            legacyBranch.Select(preset, legacyFork.Id);
            Assert.IsTrue(File.Exists(ChatsLibrary.Location(legacyBranch.ChatRoot)));
            Assert.IsFalse(RoomLibrary.Read(legacyBranch.ChatRoot + ".json").ContainsKey("ensemble"));
            Assert.IsTrue(JsonNode.DeepEquals(savedEnsemble, ChatsLibrary.LoadEnsembleFile(ChatsLibrary.Location(legacyBranch.ChatRoot))));
            var legacyBackup = ChatsLibrary.LegacyBackupLocation(legacyBranch.ChatRoot);
            Assert.IsTrue(File.Exists(legacyBackup));
            Assert.IsTrue(JsonNode.DeepEquals(savedEnsemble, JsonNode.Parse(File.ReadAllText(legacyBackup))));
            Assert.IsTrue(new EnsembleConversation(legacyBranch).Blocks(bridge)
                .Any(block => block.GetString("content") == "Old branch reply"));

            var currentVersion = ConversationVersions.Capture(world, new Dictionary<string, AgentSession>());
            Assert.IsTrue(ConversationStorage.Exists(Path.Combine(root, "versions", currentVersion, ChatsLibrary.FileName)));
            world.Chat.GetArray("blocks").AddNode(new JsonObject
            {
                ["kind"] = "user", ["id"] = "current-checkpoint", ["version"] = currentVersion, ["content"] = "Current"
            });
            world.Save(touch: false);
            var currentFork = ConversationVersions.Fork(world, "current-checkpoint", [], afterReply: false,
                seedDraft: false, name: "Current branch");
            var currentBranch = new Workspace(root, seedDefaultPreset: false);
            currentBranch.Select(preset, currentFork.Id);
            Assert.IsTrue(File.Exists(ChatsLibrary.Location(currentBranch.ChatRoot)));
            Assert.IsFalse(File.Exists(ChatsLibrary.LegacyBackupLocation(currentBranch.ChatRoot)));
            Assert.IsFalse(RoomLibrary.Read(currentBranch.ChatRoot + ".json").ContainsKey("ensemble"));
            Assert.IsTrue(new EnsembleConversation(currentBranch).Blocks(bridge)
                .Any(block => block.GetString("content") == "Old branch reply"));
        }
        finally { temp.Delete(true); }
    }

    [TestMethod]
    public void CorruptLegacyInputFailsClosedWithoutCreatingFilesOrBlockingOtherPresets()
    {
        var temp = Temp();
        try
        {
            var root = temp.FullName;
            var preset = WriteEnsemblePreset(root);
            var room = WorkspaceIds.New();
            var roomRoot = Path.Combine(root, "conversations", preset, room);
            var roomJson = roomRoot + ".json";
            var document = new JsonObject
            {
                ["id"] = room, ["name"] = "Broken", ["preset"] = preset,
                ["messages"] = new JsonArray(), ["blocks"] = new JsonArray(),
                ["ensemble"] = new JsonObject { ["chats"] = "broken" }
            };
            RoomLibrary.Write(roomJson, document);
            var before = File.ReadAllBytes(roomRoot + ".library");
            Assert.ThrowsExactly<InvalidDataException>(() =>
            {
                var workspace = new Workspace(root, seedDefaultPreset: false);
                workspace.Select(preset, room);
            });
            Assert.IsFalse(File.Exists(ChatsLibrary.Location(roomRoot)));
            Assert.IsFalse(File.Exists(ChatsLibrary.LegacyBackupLocation(roomRoot)));
            CollectionAssert.AreEqual(before, File.ReadAllBytes(roomRoot + ".library"));
            var other = WriteEnsemblePreset(root);
            var otherWorkspace = new Workspace(root, seedDefaultPreset: false);
            otherWorkspace.Select(other, null);
            _ = new EnsembleConversation(otherWorkspace);
            otherWorkspace.Save(touch: false);
            Assert.IsTrue(File.Exists(ChatsLibrary.Location(otherWorkspace.ChatRoot)));
        }
        finally { temp.Delete(true); }
    }
}
