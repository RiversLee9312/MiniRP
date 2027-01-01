using System.IO.Compression;
using System.Text.Json.Nodes;
using MiniRP.Protocol;

namespace MiniRP.Core.Tests;

public sealed partial class WorldLibraryTests
{
    [TestMethod]
    public async Task LegacyWorldMigratesOnFirstAccessWithBackupHistoryAndObservation()
    {
        var temp = Temp();
        try
        {
            var world = new Workspace(temp.FullName);
            var preset = world.InitialPreset().Id;
            world.Select(preset, null);
            var room = world.ChatId;
            world.Chat["name"] = "Legacy title";
            world.Chat["title_source"] = "manual";
            world.Chat.GetArray("messages").AddNode(new JsonObject { ["role"] = "user", ["content"] = "Legacy history" });
            world.Chat.GetArray("blocks").AddNode(new JsonObject { ["kind"] = "user", ["id"] = "legacy-block", ["content"] = "Legacy history" });
            world.State["phase"] = "Legacy phase";
            world.State["chat_search_guidance"] = "Legacy guidance";
            world.State["canon"] = new JsonArray("Legacy fact");
            world.State.GetObject("pages")["https://fixture.invalid/hidden"] = new JsonObject
            {
                ["url"] = "https://fixture.invalid/hidden", ["title"] = "Hidden page", ["content"] = "HIDDEN_WORLD_CACHE"
            };
            world.State.GetObject("search_cache")["hidden query"] = new JsonArray(new JsonObject
            {
                ["title"] = "Hidden result", ["url"] = "https://fixture.invalid/hidden", ["snippet"] = "HIDDEN_WORLD_CACHE"
            });
            world.State[ResearchAssets.Index] = new JsonObject();
            world.Save(touch: false);
            world.State["phase"] = "Legacy edited";
            world.Save(touch: false);
            var legacyState = (JsonObject)world.State.DeepClone();
            var roomJson = world.ChatRoot + ".json";
            var legacyFeed = RoomLibrary.ReadChanges(world.ChatRoot, RoomLibraryView.World);
            Assert.IsNotEmpty(legacyFeed.Events);

            var skill = new WorldStateSkill(world, null).Create();
            var resource = (await skill.DataLibrary!("world", new(), default))!;
            var location = WorldLibrary.Location(world.ChatRoot);
            Assert.IsTrue(File.Exists(location));
            Assert.IsTrue(File.Exists(Path.Combine(world.ChatRoot, "migration", WorldLibrary.LegacyFileName)));
            Assert.IsTrue(JsonNode.DeepEquals(legacyState, JsonNode.Parse(
                File.ReadAllText(Path.Combine(world.ChatRoot, "migration", WorldLibrary.LegacyFileName)))));
            var migratedFeed = WorldLibrary.ReadObservation(location)!;
            Assert.AreEqual(legacyFeed.Epoch, migratedFeed.Epoch);
            CollectionAssert.AreEqual(legacyFeed.Events, migratedFeed.Events);
            var roomDocument = RoomLibrary.Read(roomJson);
            Assert.IsFalse(roomDocument.ContainsKey("world"));
            Assert.AreEqual("Legacy title", roomDocument.GetString("name"));
            Assert.AreEqual("Legacy history", roomDocument.GetArray("messages")[0]!.GetString("content"));
            Assert.AreEqual("legacy-block", roomDocument.GetArray("blocks")[0]!.GetString("id"));
            Assert.AreEqual("Legacy edited", world.State.GetString("phase"));
            Assert.AreEqual("Legacy fact", JsonValues.GetText(world.State.GetArray("canon")[0]));
            Assert.IsTrue(world.State.ContainsKey("pages"));
            Assert.IsTrue(world.State.ContainsKey(ResearchAssets.Index));

            using (var db = resource.Open())
            {
                db.Begin([WorldLibrary.Store], "readonly");
                var root = db.Get(WorldLibrary.Store, WorldLibrary.Key)!.AsObject();
                Assert.AreEqual("Legacy edited", root.GetString("phase"));
                Assert.IsFalse(root.ContainsKey("legacy"));
                Assert.IsFalse(root.ContainsKey("formatVersion"));
                Assert.IsFalse(root.ContainsKey("title_source"));
                Assert.IsEmpty(db.Scan(WorldLibrary.Store, new() { ["query"] = "HIDDEN_WORLD_CACHE" }));
                db.Commit();
            }
            using (var bridge = Bridge(skill))
            {
                Assert.AreEqual(0, (await bridge.Ripgrep(RootUrl, new JsonObject { ["pattern"] = "HIDDEN_WORLD_CACHE" }, false, default))
                    .GetInt32("total"));
            }

            var bytes = File.ReadAllBytes(location);
            new WorldLibrary(world).EnsureMigrated();
            new WorldLibrary(world).EnsureMigrated();
            CollectionAssert.AreEqual(bytes, File.ReadAllBytes(location));
            var reopened = new Workspace(temp.FullName, seedDefaultPreset: false);
            reopened.Select(preset, room);
            Assert.AreEqual("Legacy edited", reopened.State.GetString("phase"));
            Assert.AreEqual("Legacy title", reopened.RoomInfo.GetString("name"));
            Assert.AreEqual("manual", reopened.RoomInfo.GetString("title_source"));
            CollectionAssert.AreEqual(bytes, File.ReadAllBytes(WorldLibrary.Location(reopened.ChatRoot)));
            Assert.AreEqual(legacyFeed.Epoch, RoomLibrary.ReadChanges(reopened.ChatRoot, RoomLibraryView.World).Epoch);
        }
        finally { temp.Delete(true); }
    }

    [TestMethod]
    public async Task DamagedLegacyAndWorldLibrariesFailClosedWithoutBlockingOtherPresets()
    {
        var temp = Temp();
        try
        {
            var root = Path.Combine(temp.FullName, "workspace");
            var world = new Workspace(root);
            var preset = world.InitialPreset().Id;
            world.Select(preset, null);
            var badRoom = world.ChatId;
            world.State["phase"] = new JsonObject { ["damaged"] = true };
            world.Save(touch: false);
            var roomJson = world.ChatRoot + ".json";
            var before = RoomLibrary.Read(roomJson);
            var skill = new WorldStateSkill(world, null).Create();
            Assert.ThrowsExactlyAsync<InvalidDataException>(() => skill.DataLibrary!("world", new(), default)).GetAwaiter().GetResult();
            Assert.IsFalse(File.Exists(WorldLibrary.Location(world.ChatRoot)));
            Assert.IsFalse(File.Exists(Path.Combine(world.ChatRoot, "migration", WorldLibrary.LegacyFileName)));
            Assert.IsTrue(JsonNode.DeepEquals(before, RoomLibrary.Read(roomJson)));

            var otherPreset = world.CreatePreset("Other preset");
            world.Select(otherPreset, null);
            var otherRoom = world.ChatId;
            var otherSkill = new WorldStateSkill(world, null).Create();
            _ = await otherSkill.DataLibrary!("world", new(), default);
            var otherLocation = WorldLibrary.Location(world.ChatRoot);
            Assert.IsTrue(File.Exists(otherLocation));
            var otherBytes = File.ReadAllBytes(otherLocation);
            world.Save(touch: false);

            // A valid live Library with a damaged replacement file fails closed and
            // keeps the verified rollback copy and the other preset readable.
            var backup = Path.Combine(world.ChatRoot, "migration", WorldLibrary.LegacyFileName);
            Assert.IsTrue(File.Exists(backup));
            var backupBytes = File.ReadAllBytes(backup);
            File.WriteAllText(otherLocation, "not a sqlite library");
            var damaged = new Workspace(root, seedDefaultPreset: false);
            var error = Assert.Throws<Exception>(() => damaged.Select(otherPreset, otherRoom));
            Assert.IsTrue(error is InvalidDataException or IOException, error.GetType().FullName);
            CollectionAssert.AreEqual(backupBytes, File.ReadAllBytes(backup));
            var stillGood = new Workspace(root, seedDefaultPreset: false);
            stillGood.Select(preset, badRoom);
            Assert.IsTrue(JsonNode.DeepEquals(before.GetObject("world"), stillGood.Chat["world"]));
            Assert.AreNotEqual(otherBytes, File.ReadAllBytes(otherLocation));
        }
        finally { temp.Delete(true); }
    }

    [TestMethod]
    public async Task InterruptedMigrationCleanupPreservesWorldFileAndLegacyData()
    {
        var temp = Temp();
        try
        {
            var root = Path.Combine(temp.FullName, "workspace");
            var world = new Workspace(root);
            var preset = world.InitialPreset().Id;
            world.Select(preset, null);
            world.State["phase"] = "World state";
            world.State["canon"] = new JsonArray("Kept fact");
            world.Save(touch: false);
            var skill = new WorldStateSkill(world, null).Create();
            _ = await skill.DataLibrary!("world", new(), default);
            var location = WorldLibrary.Location(world.ChatRoot);
            var bytes = File.ReadAllBytes(location);
            var roomJson = world.ChatRoot + ".json";
            var orphan = new JsonObject
            {
                ["phase"] = "Orphaned legacy", ["chat_search_guidance"] = "", ["canon"] = new JsonArray("Kept fact"),
                ["pages"] = new JsonObject(), ["search_cache"] = new JsonObject()
            };
            var room = RoomLibrary.Read(roomJson);
            room["world"] = orphan.DeepClone();
            RoomLibrary.Write(roomJson, room);
            var backup = Path.Combine(world.ChatRoot, "migration", WorldLibrary.LegacyFileName);
            File.Delete(backup);

            var reopened = new Workspace(root, seedDefaultPreset: false);
            reopened.Select(preset, world.ChatId);
            Assert.AreEqual("World state", reopened.State.GetString("phase"));
            new WorldLibrary(reopened).EnsureMigrated();
            CollectionAssert.AreEqual(bytes, File.ReadAllBytes(location));
            Assert.IsTrue(File.Exists(backup));
            Assert.IsTrue(JsonNode.DeepEquals(orphan, JsonNode.Parse(File.ReadAllText(backup))));
            Assert.IsFalse(RoomLibrary.Read(roomJson).ContainsKey("world"));
            var verified = new Workspace(root, seedDefaultPreset: false);
            verified.Select(preset, world.ChatId);
            Assert.AreEqual("World state", verified.State.GetString("phase"));
            Assert.AreEqual("Kept fact", JsonValues.GetText(verified.State.GetArray("canon")[0]));

            // A damaged live file during cleanup must not discard legacy state.
            var restore = RoomLibrary.Read(roomJson);
            restore["world"] = orphan.DeepClone();
            RoomLibrary.Write(roomJson, restore);
            File.WriteAllText(location, "not a sqlite library");
            Assert.ThrowsExactly<InvalidDataException>(() => new WorldLibrary(verified).EnsureMigrated());
            Assert.IsTrue(JsonNode.DeepEquals(orphan, JsonNode.Parse(File.ReadAllText(backup))));
            using (var raw = new LibraryDb(Path.ChangeExtension(roomJson, ".library"), false))
            {
                raw.Begin(["head"], "readonly");
                Assert.IsTrue(raw.Get("head", "current")!.GetObject("room").GetObject("world").ContainsKey("phase"));
                raw.Commit();
            }
        }
        finally { temp.Delete(true); }
    }

    [TestMethod]
    public async Task ManagedWorldRoundTripsThroughSaveArchive()
    {
        var temp = Temp();
        try
        {
            var source = new Workspace(Path.Combine(temp.FullName, "source"));
            var preset = source.InitialPreset().Id;
            source.Select(preset, null);
            var room = source.ChatId;
            var skill = new WorldStateSkill(source, null).Create();
            _ = await skill.DataLibrary!("world", new(), default);
            source.Chat["name"] = "Archived world";
            source.Chat["title_source"] = "manual";
            var state = (JsonObject)source.State.DeepClone();
            state["phase"] = "Archived phase";
            state["chat_search_guidance"] = "Archived guidance";
            source.Commit(state);
            source.Chat.GetArray("messages").AddNode(new JsonObject { ["role"] = "user", ["content"] = "Archived history" });
            var version = ConversationVersions.Capture(source, new Dictionary<string, AgentSession>());
            source.Chat.GetArray("blocks").AddNode(new JsonObject
            {
                ["kind"] = "user", ["id"] = "archive-checkpoint", ["version"] = version, ["content"] = "Archived history"
            });
            source.Save(touch: false);
            await using var sourcePlugins = Runtime(source);
            var archive = Path.Combine(temp.FullName, "save.zip");
            await new WorkspaceTransfer(source, sourcePlugins).Export("save", preset, "", "", archive, default);
            using (var zip = ZipFile.OpenRead(archive))
                Assert.IsNotNull(zip.GetEntry($"conversations/{preset}/{room}/{WorldLibrary.FileName}"));

            var target = new Workspace(Path.Combine(temp.FullName, "target"), seedDefaultPreset: false);
            await using var targetPlugins = Runtime(target);
            await new WorkspaceTransfer(target, targetPlugins).Import("save", archive, default);
            target.Select(preset, room);
            Assert.AreEqual("Archived phase", target.State.GetString("phase"));
            Assert.AreEqual("Archived guidance", target.State.GetString("chat_search_guidance"));
            Assert.AreEqual("Archived world", target.RoomInfo.GetString("name"));
            Assert.AreEqual("manual", target.RoomInfo.GetString("title_source"));
            Assert.AreEqual("Archived history", target.Chat.GetArray("messages")[0]!.GetString("content"));
            Assert.IsTrue(File.Exists(WorldLibrary.Location(target.ChatRoot)));
            var branch = ConversationVersions.Fork(target, "archive-checkpoint", [], afterReply: false, seedDraft: false, name: "Archived branch");
            var reopened = new Workspace(Path.Combine(temp.FullName, "target"), seedDefaultPreset: false);
            reopened.Select(preset, branch.Id);
            Assert.AreEqual("Archived phase", reopened.State.GetString("phase"));
            Assert.AreEqual("Archived guidance", reopened.State.GetString("chat_search_guidance"));
            Assert.AreEqual("Archived branch", reopened.RoomInfo.GetString("name"));
        }
        finally { temp.Delete(true); }
    }

    [TestMethod]
    public async Task LegacyArchiveRoomsOpenHistoryAndMigrateWorldOnAccess()
    {
        var temp = Temp();
        try
        {
            var source = new Workspace(Path.Combine(temp.FullName, "source"));
            var preset = source.InitialPreset().Id;
            source.Select(preset, null);
            var room = source.ChatId;
            source.State["phase"] = "Legacy archived phase";
            source.State.GetArray("canon").Add("Archived fact");
            source.Chat.GetArray("messages").AddNode(new JsonObject { ["role"] = "user", ["content"] = "Archived legacy history" });
            source.Chat.GetArray("blocks").AddNode(new JsonObject { ["kind"] = "user", ["id"] = "archive-block", ["content"] = "Archived legacy history" });
            source.Save(touch: false);
            Assert.IsFalse(File.Exists(WorldLibrary.Location(source.ChatRoot)));
            await using var sourcePlugins = Runtime(source);
            var archive = Path.Combine(temp.FullName, "legacy.zip");
            await new WorkspaceTransfer(source, sourcePlugins).Export("save", preset, "", "", archive, default);
            using (var zip = ZipFile.OpenRead(archive))
                Assert.IsNull(zip.GetEntry($"conversations/{preset}/{room}/{WorldLibrary.FileName}"));

            var target = new Workspace(Path.Combine(temp.FullName, "target"), seedDefaultPreset: false);
            await using var targetPlugins = Runtime(target);
            await new WorkspaceTransfer(target, targetPlugins).Import("save", archive, default);
            target.Select(preset, room);
            Assert.AreEqual("Legacy archived phase", target.State.GetString("phase"));
            Assert.AreEqual("Archived legacy history", target.Chat.GetArray("messages")[0]!.GetString("content"));
            Assert.IsFalse(File.Exists(WorldLibrary.Location(target.ChatRoot)));
            var skill = new WorldStateSkill(target, null).Create();
            _ = await skill.DataLibrary!("world", new(), default);
            Assert.IsTrue(File.Exists(WorldLibrary.Location(target.ChatRoot)));
            var backup = Path.Combine(target.ChatRoot, "migration", WorldLibrary.LegacyFileName);
            Assert.IsTrue(File.Exists(backup));
            var legacy = JsonNode.Parse(File.ReadAllText(backup))!.AsObject();
            Assert.AreEqual("Legacy archived phase", legacy.GetString("phase"));
            Assert.AreEqual("Archived legacy history", RoomLibrary.Read(target.ChatRoot + ".json")
                .GetArray("messages")[0]!.GetString("content"));
        }
        finally { temp.Delete(true); }
    }
}
