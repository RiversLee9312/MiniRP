using System.IO.Compression;
using System.Text.Json.Nodes;
using MiniRP.Core;
using MiniRP.Desktop;
using static MiniRP.Core.Tests.ExtensionTestFixtures;

namespace MiniRP.Core.Tests;

[TestClass]
public sealed class KnowledgeLibraryTests
{
    private static DirectoryInfo Temp() => Directory.CreateTempSubdirectory("minirp-knowledge-");
    private static string Url(Workspace world) => KnowledgeLibrary.LibraryUrl(world.PresetId);
    private static long Latest(Workspace world) =>
        KnowledgeLibrary.ReadObservation(KnowledgeLibrary.Location(world.ChatRoot))?.Latest ?? 0;

    private static PluginRuntime Runtime(Workspace workspace)
    {
        var runtime = new PluginRuntime(workspace.Root, new HostPort(_ => { }), _ => { },
            (_, _, _, _, _) => throw new InvalidOperationException("Knowledge needs no Harness calls."));
        runtime.Load();
        return runtime;
    }

    private static async Task<AgentLibraryBridge.Resource> Resource(Workspace world, string role, string? url = null)
    {
        var root = world.Root;
        await using var runtime = Runtime(world);
        using var db = new MemoryDb(Path.Combine(root, "attachments", role + "-" + WorkspaceIds.New() + ".sqlite"));
        var context = new JsonObject
        {
            ["preset"] = world.PresetId, ["agent"] = role,
            ["room"] = role == "preset" ? null : world.ChatId,
            ["chat"] = role == "preset" ? null : world.ChatId
        };
        var assets = new AgentAssets(runtime, db, Path.Combine(root, "attachments"), () => context,
            role == "preset" ? null : () => world, role: role);
        return await assets.LibraryResource(url ?? Url(world), default);
    }

    private static async Task Write(Workspace world, string role, string id, JsonObject value)
    {
        var resource = await Resource(world, role);
        using var bridge = new AgentLibraryBridge((_, _) => Task.FromResult(resource));
        var edit = new LibraryProjectionFixture.Invocation(bridge, Url(world));
        await edit.Start("readwrite", KnowledgeLibrary.Store);
        await edit.Call("put", new() { ["store"] = KnowledgeLibrary.Store, ["key"] = id, ["value"] = value.DeepClone() });
        await edit.Finish();
    }

    private static async Task<JsonArray> SelectEntries(Workspace world, string role)
    {
        var resource = await Resource(world, role);
        var read = new LibraryProjectionFixture.Invocation(new AgentLibraryBridge((_, _) => Task.FromResult(resource)), Url(world));
        await read.Start("readonly", KnowledgeLibrary.Store);
        var rows = await read.Select(KnowledgeLibrary.Store, includeKeys: true);
        await read.Finish();
        return rows;
    }

    private static void SeedPreset(Workspace world, string id, string body)
    {
        LibraryProjectionFixture.EditKnowledge(new PresetKnowledge(world.Root, world.PresetId), db => db.Put(
            KnowledgeLibrary.Store, id, new JsonObject { ["title"] = "Seed", ["category"] = "Lore", ["body"] = body }));
    }

    private static void PersistLegacyRoom(Workspace world)
    {
        RoomLibrary.Write(world.ChatRoot + ".json", new JsonObject
        {
            ["id"] = world.ChatId, ["name"] = "Legacy room", ["messages"] = new JsonArray(),
            ["blocks"] = new JsonArray(), ["world"] = world.State.DeepClone()
        });
    }

    [TestMethod]
    public async Task ManagedRoomKnowledgeEnforcesPolicyNormalizationObservationAndSearch()
    {
        var temp = Temp();
        try
        {
            var world = new Workspace(temp.FullName);
            var preset = world.InitialPreset().Id;
            world.Select(preset, null);
            var id = WorkspaceIds.New();

            await Write(world, "env", id, new JsonObject
            {
                ["title"] = "  Harbor  ", ["category"] = "  Places  ", ["body"] = "  The needle is here.  "
            });
            var rows = await SelectEntries(world, "env");
            Assert.HasCount(1, rows);
            var stored = rows[0]!.GetObject("value");
            Assert.AreEqual("Harbor", stored.GetString("title"));
            Assert.AreEqual("Places", stored.GetString("category"));
            Assert.AreEqual("The needle is here.", stored.GetString("body"));
            Assert.IsTrue(File.Exists(KnowledgeLibrary.Location(world.ChatRoot)));
            Assert.IsFalse(File.Exists(RoomFacts.LegacyLocation(world.ChatRoot)));

            var resource = await Resource(world, "env");
            using var bridge = new AgentLibraryBridge((_, _) => Task.FromResult(resource));
            var found = await bridge.Ripgrep(Url(world), new JsonObject { ["pattern"] = "needle" }, false, default);
            Assert.AreEqual(1, found.GetInt32("total"));
            var latest = Latest(world);
            await bridge.Ripgrep(Url(world), new JsonObject
            {
                ["edits"] = new JsonArray(new JsonObject
                {
                    ["store"] = KnowledgeLibrary.Store, ["key"] = id, ["pointer"] = "/body",
                    ["find"] = "needle", ["replace"] = "marker"
                })
            }, true, default);
            Assert.AreEqual(latest + 1, Latest(world));
            Assert.AreEqual("The marker is here.", (await SelectEntries(world, "env"))[0]!.GetObject("value").GetString("body"));

            var chat = await Resource(world, "chat");
            Assert.IsFalse(chat.DirectWrite);
            using (var denied = chat.Open())
            {
                denied.Begin([KnowledgeLibrary.Store], "readonly");
                Assert.AreEqual("Harbor", denied.Get(KnowledgeLibrary.Store, id)!.GetString("title"));
                denied.Commit();
                Assert.ThrowsExactly<UnauthorizedAccessException>(() => denied.Begin([KnowledgeLibrary.Store], "readwrite"));
            }
            Assert.IsFalse(KnowledgeLibrary.CanAccess("stranger", false, preset: false));
            Assert.IsFalse(KnowledgeLibrary.CanAccess("chat", true, preset: false));

            var failed = new LibraryProjectionFixture.Invocation(bridge, Url(world));
            await failed.Start("readwrite", KnowledgeLibrary.Store);
            await Assert.ThrowsExactlyAsync<ArgumentException>(() => failed.Call("put", new()
            {
                ["store"] = KnowledgeLibrary.Store, ["key"] = WorkspaceIds.New(),
                ["value"] = new JsonObject { ["title"] = new string('x', 161), ["body"] = "Invalid" }
            }));
            await failed.Call("abort", new() { ["close"] = true });
            var badKey = new LibraryProjectionFixture.Invocation(bridge, Url(world));
            await badKey.Start("readwrite", KnowledgeLibrary.Store);
            await Assert.ThrowsExactlyAsync<ArgumentException>(() => badKey.Call("put", new()
            {
                ["store"] = KnowledgeLibrary.Store, ["key"] = "not-a-uuid",
                ["value"] = new JsonObject { ["title"] = "Invalid", ["body"] = "Invalid" }
            }));
            await badKey.Call("abort", new() { ["close"] = true });
            var noClear = new LibraryProjectionFixture.Invocation(bridge, Url(world));
            await noClear.Start("readwrite", KnowledgeLibrary.Store);
            await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(() =>
                noClear.Call("clear", new() { ["store"] = KnowledgeLibrary.Store }));
            await noClear.Call("close");
            Assert.AreEqual(latest + 1, Latest(world));

            // Missing category gets the former facts default for EnvAgent writes.
            var defaulted = WorkspaceIds.New();
            await Write(world, "env", defaulted, new JsonObject { ["title"] = "Fact", ["body"] = "Established" });
            var defaultRow = (await SelectEntries(world, "env")).Single(row => row!.GetString("key") == defaulted)!;
            Assert.AreEqual(KnowledgeLibrary.DefaultCategory, defaultRow.GetObject("value").GetString("category"));
        }
        finally { temp.Delete(true); }
    }

    [TestMethod]
    public async Task RoomSnapshotsAreIndependentFromPresetChangesAndOtherRooms()
    {
        var temp = Temp();
        try
        {
            var root = temp.FullName;
            var world = new Workspace(root);
            var preset = world.InitialPreset().Id;
            world.UsePreset(preset);
            var seedId = WorkspaceIds.New();
            SeedPreset(world, seedId, "Seed v1");
            world.Select(preset, null);
            var roomA = world.ChatId;
            // Real room creation persists the seed snapshot before any Library read.
            world.Save(touch: false);
            Assert.IsTrue(File.Exists(KnowledgeLibrary.Location(world.ChatRoot)));
            SeedPreset(world, seedId, "Seed v2");
            var reopenedA = new Workspace(root, seedDefaultPreset: false);
            reopenedA.Select(preset, roomA);
            Assert.AreEqual("Seed v1", (await SelectEntries(reopenedA, "env")).Single()!.GetObject("value").GetString("body"));

            await Write(reopenedA, "env", seedId, new JsonObject
            {
                ["title"] = "Seed", ["category"] = "Lore", ["body"] = "Room A edit"
            });
            var roomAOnly = WorkspaceIds.New();
            await Write(reopenedA, "env", roomAOnly, new JsonObject
            {
                ["title"] = "A only", ["category"] = "Lore", ["body"] = "Only A"
            });
            reopenedA.Save(touch: false);
            Assert.AreEqual("Seed v2", new PresetKnowledge(root, preset).Entries(default).Single().Body);

            var seedNew = WorkspaceIds.New();
            LibraryProjectionFixture.EditKnowledge(new PresetKnowledge(root, preset), db => db.Put(
                KnowledgeLibrary.Store, seedNew, new JsonObject { ["title"] = "New", ["category"] = "Lore", ["body"] = "Seed new" }));
            world.Select(preset, null);
            var roomB = world.ChatId;
            // Creating B persists its snapshot immediately; changing the seed later must not modify it.
            world.Save(touch: false);
            SeedPreset(world, seedId, "Seed v3");
            var reopenedB = new Workspace(root, seedDefaultPreset: false);
            reopenedB.Select(preset, roomB);
            var rowsB = (await SelectEntries(reopenedB, "env")).Select(row => row!.GetObject("value")).ToArray();
            Assert.AreEqual("Seed v2", rowsB.Single(row => row.GetString("title") == "Seed").GetString("body"));
            Assert.IsTrue(rowsB.Any(row => row.GetString("body") == "Seed new"));
            Assert.IsFalse(rowsB.Any(row => row.GetString("body") == "Only A"));

            var rowsA = (await SelectEntries(reopenedA, "env")).Select(row => row!.GetObject("value")).ToArray();
            Assert.AreEqual("Room A edit", rowsA.Single(row => row.GetString("title") == "Seed").GetString("body"));
            Assert.IsTrue(rowsA.Any(row => row.GetString("body") == "Only A"));
            Assert.IsFalse(rowsA.Any(row => row.GetString("body") == "Seed new"));

            await Write(reopenedA, "env", seedId, new JsonObject
            {
                ["title"] = "Seed", ["category"] = "Lore", ["body"] = "Room B untouched"
            });
            Assert.AreEqual("Seed v2", (await SelectEntries(reopenedB, "env"))
                .Single(row => row!.GetObject("value").GetString("title") == "Seed")!.GetObject("value").GetString("body"));
            Assert.AreNotEqual(KnowledgeLibrary.ReadObservation(KnowledgeLibrary.Location(reopenedA.ChatRoot))!.Epoch,
                KnowledgeLibrary.ReadObservation(KnowledgeLibrary.Location(reopenedB.ChatRoot))!.Epoch);
        }
        finally { temp.Delete(true); }
    }

    [TestMethod]
    public async Task LegacyFactsAddressUsesUnifiedEntriesRolesWithoutWritingOldFileBytes()
    {
        var temp = Temp();
        try
        {
            var root = temp.FullName;
            var world = new Workspace(root);
            var preset = world.InitialPreset().Id;
            world.UsePreset(preset);
            world.Select(preset, null);
            var room = world.ChatId;
            PersistLegacyRoom(world);
            Directory.CreateDirectory(world.ChatRoot);
            var oldPath = RoomFacts.LegacyLocation(world.ChatRoot);
            using (var created = new LibraryDb(oldPath, true))
            {
                created.Begin([], "versionchange", 1);
                created.CreateStore("facts", new());
                created.Commit();
            }
            var oldId = WorkspaceIds.New();
            using (var writer = new LibraryDb(oldPath, true))
            {
                writer.Begin(["facts"], "readwrite");
                writer.Put("facts", oldId, new JsonObject
                {
                    ["title"] = "Old", ["category"] = "World facts", ["body"] = "Old fact"
                });
                writer.Commit();
                writer.ObserveCommits(_ => { });
            }
            var originalBytes = File.ReadAllBytes(oldPath);
            var legacy = new KnowledgeLibrary(world);
            legacy.EnsureMigrated();
            CollectionAssert.AreEqual(originalBytes, File.ReadAllBytes(oldPath));
            Assert.AreEqual("Old fact", legacy.Entries().Single(entry => entry.Url.EndsWith(oldId)).Body);

            var env = await Resource(world, "env", RoomFacts.Library);
            Assert.AreEqual(KnowledgeLibrary.Location(world.ChatRoot), env.ReadOnlyPath);
            var edit = new LibraryProjectionFixture.Invocation(new AgentLibraryBridge((_, _) => Task.FromResult(env)), RoomFacts.Library);
            await edit.Start("readwrite", KnowledgeLibrary.Store);
            var newId = WorkspaceIds.New();
            await edit.Call("put", new() { ["store"] = KnowledgeLibrary.Store, ["key"] = newId,
                ["value"] = new JsonObject { ["title"] = "New", ["body"] = "New fact" } });
            await edit.Finish();
            CollectionAssert.AreEqual(originalBytes, File.ReadAllBytes(oldPath));
            Assert.IsTrue(new KnowledgeLibrary(world).Entries().Any(entry => entry.Url.EndsWith(newId) && entry.Body == "New fact"));

            var chat = await Resource(world, "chat", RoomFacts.Library);
            Assert.IsFalse(chat.DirectWrite);
            using (var denied = chat.Open())
            {
                denied.Begin([KnowledgeLibrary.Store], "readonly");
                Assert.IsNotNull(denied.Get(KnowledgeLibrary.Store, newId));
                denied.Commit();
                Assert.ThrowsExactly<UnauthorizedAccessException>(() => denied.Begin([KnowledgeLibrary.Store], "readwrite"));
            }
            Assert.IsFalse(KnowledgeLibrary.CanAccess("chat", true, preset: false));
            CollectionAssert.AreEqual(originalBytes, File.ReadAllBytes(oldPath));
        }
        finally { temp.Delete(true); }
    }

    [TestMethod]
    public async Task EmptyHomeDoesNotCreateRoomOrKnowledgeSnapshot()
    {
        var temp = Temp();
        try
        {
            await using var engine = new Engine(temp.FullName);
            var preset = engine.Workspace.PresetId;
            Assert.AreEqual("", engine.Workspace.ChatId);
            var rooms = Path.Combine(temp.FullName, "conversations", preset);
            if (Directory.Exists(rooms))
            {
                Assert.IsEmpty(Directory.EnumerateFiles(rooms, "*.library"));
                Assert.IsEmpty(Directory.EnumerateDirectories(rooms).Where(dir =>
                    File.Exists(KnowledgeLibrary.Location(dir))).ToArray());
            }
        }
        finally { temp.Delete(true); }
    }

    [TestMethod]
    public async Task FailedNewRoomCreationLeavesNoSnapshotAndRetryUsesCurrentSeed()
    {
        var temp = Temp();
        try
        {
            var root = temp.FullName;
            var world = new Workspace(root);
            var preset = world.InitialPreset().Id;
            world.UsePreset(preset);
            var seedDir = Path.Combine(SessionFiles.PresetDirectory(root, preset), PresetKnowledge.Folder);
            Directory.CreateDirectory(seedDir);
            var legacy = Path.Combine(seedDir, WorkspaceIds.New() + ".json");
            File.WriteAllText(legacy, "{}");
            world.Select(preset, null);
            Assert.ThrowsExactly<ArgumentException>(() => world.Save(touch: false));
            Assert.IsFalse(RoomLibrary.Exists(world.ChatRoot + ".json"));
            Assert.IsFalse(KnowledgeLibrary.Exists(world.ChatRoot));
            Assert.AreEqual("{}", File.ReadAllText(legacy));
            File.WriteAllText(legacy, """{"title":"Retry","category":"Lore","body":"Seed after repair"}""");
            world.Save(touch: false);
            Assert.IsTrue(RoomLibrary.Exists(world.ChatRoot + ".json"));
            var entries = new KnowledgeLibrary(world).Entries().ToArray();
            Assert.IsTrue(entries.Any(entry => entry.Body == "Seed after repair"));
            CollectionAssert.AreEqual(File.ReadAllBytes(legacy), System.Text.Encoding.UTF8.GetBytes(
                """{"title":"Retry","category":"Lore","body":"Seed after repair"}"""));
        }
        finally { temp.Delete(true); }
    }

    [TestMethod]
    public async Task LegacyRoomFreezesPresetAndFactsWithBackupsAndIdempotentReopen()
    {
        var temp = Temp();
        try
        {
            var root = temp.FullName;
            var world = new Workspace(root);
            var preset = world.InitialPreset().Id;
            world.UsePreset(preset);
            var seedId = WorkspaceIds.New();
            SeedPreset(world, seedId, "Preset at migration");
            world.Select(preset, null);
            var room = world.ChatId;
            var existingId = WorkspaceIds.New();
            var longTitle = new string('x', 161);
            world.State["canon"] = new JsonArray("Repeated", "Repeated",
                new JsonObject { ["id"] = existingId, ["title"] = "Existing", ["body"] = "Repeated" },
                new JsonObject { ["title"] = longTitle, ["body"] = "Long legacy title" });
            var legacyCanon = world.State["canon"]!.DeepClone();
            world.Save(touch: false);
            var feed = RoomLibrary.ReadChanges(world.ChatRoot, RoomLibraryView.Facts);

            var library = new KnowledgeLibrary(world);
            library.EnsureMigrated();
            Assert.IsTrue(File.Exists(KnowledgeLibrary.Location(world.ChatRoot)));
            Assert.IsFalse(world.State.ContainsKey("canon"));
            var backup = KnowledgeLibrary.LegacyBackupLocation(world.ChatRoot);
            Assert.IsTrue(File.Exists(backup));
            Assert.IsTrue(JsonNode.DeepEquals(legacyCanon, JsonNode.Parse(File.ReadAllText(backup))));
            var entries = library.Entries().ToArray();
            Assert.HasCount(5, entries);
            Assert.IsTrue(entries.Any(entry => entry.Body == "Preset at migration" && entry.Title == "Seed"));
            Assert.HasCount(3, entries.Where(entry => entry.Body == "Repeated").ToArray());
            Assert.IsTrue(entries.Any(entry => entry.Title == longTitle));
            var migratedFeed = KnowledgeLibrary.ReadObservation(KnowledgeLibrary.Location(world.ChatRoot))!;
            Assert.AreEqual(feed.Epoch, migratedFeed.Epoch);
            CollectionAssert.AreEqual(feed.Events, migratedFeed.Events);

            var bytes = File.ReadAllBytes(KnowledgeLibrary.Location(world.ChatRoot));
            library.EnsureMigrated();
            CollectionAssert.AreEqual(bytes, File.ReadAllBytes(KnowledgeLibrary.Location(world.ChatRoot)));

            // Legacy facts Library is preserved byte-for-byte and migrated with its observation epoch.
            var oldFactsWorld = new Workspace(Path.Combine(root, "old-facts"), seedDefaultPreset: false);
            PresetLibrary.Write(oldFactsWorld.Root, preset, PresetLibrary.Read(root, preset));
            oldFactsWorld.UsePreset(preset);
            SeedPreset(oldFactsWorld, WorkspaceIds.New(), "Preset at migration");
            oldFactsWorld.Select(preset, null);
            var oldFactsPath = RoomFacts.LegacyLocation(oldFactsWorld.ChatRoot);
            Directory.CreateDirectory(oldFactsWorld.ChatRoot);
            using (var created = new LibraryDb(oldFactsPath, true))
            {
                created.Begin([], "versionchange", 1);
                created.CreateStore("facts", new());
                created.Commit();
            }
            var oldId = WorkspaceIds.New();
            using (var writer = new LibraryDb(oldFactsPath, true))
            {
                writer.Begin(["facts"], "readwrite");
                writer.Put("facts", oldId, new JsonObject { ["title"] = "Old file fact", ["category"] = "World facts", ["body"] = "Old body" });
                writer.Commit();
                writer.ObserveCommits(_ => { });
            }
            oldFactsWorld.State["canon"] = new JsonArray("Ignored when facts Library exists");
            oldFactsWorld.Save(touch: false);
            var oldBytes = File.ReadAllBytes(oldFactsPath);
            var oldLibrary = new KnowledgeLibrary(oldFactsWorld);
            oldLibrary.EnsureMigrated();
            CollectionAssert.AreEqual(oldBytes, File.ReadAllBytes(oldFactsPath));
            Assert.AreEqual("Old body", oldLibrary.Entries().Single(entry => entry.Url.EndsWith(oldId)).Body);
            Assert.IsTrue(oldLibrary.Entries().Any(entry => entry.Body == "Preset at migration"));
            Assert.IsFalse(oldLibrary.Entries().Any(entry => entry.Body == "Ignored when facts Library exists"));

            // A crash after the file move but before cleanup completes on reopen.
            var interrupted = new Workspace(Path.Combine(root, "interrupted"), seedDefaultPreset: false);
            PresetLibrary.Write(interrupted.Root, preset, PresetLibrary.Read(root, preset));
            interrupted.Select(preset, null);
            interrupted.State["canon"] = new JsonArray("Interrupted fact");
            interrupted.Save(touch: false);
            var roomFile = interrupted.ChatRoot + ".json";
            new KnowledgeLibrary(interrupted).EnsureMigrated();
            var backupPath = KnowledgeLibrary.LegacyBackupLocation(interrupted.ChatRoot);
            File.Delete(backupPath);
            var orphan = new JsonObject { ["canon"] = new JsonArray("Interrupted fact"), ["phase"] = "Legacy" };
            var roomDoc = RoomLibrary.Read(roomFile);
            roomDoc["world"] = orphan.DeepClone();
            RoomLibrary.Write(roomFile, roomDoc);
            var reopened = new Workspace(interrupted.Root, seedDefaultPreset: false);
            reopened.Select(preset, interrupted.ChatId);
            new KnowledgeLibrary(reopened).EnsureMigrated();
            Assert.IsTrue(File.Exists(backupPath));
            Assert.IsFalse(reopened.State.ContainsKey("canon"));
            var damaged = File.ReadAllBytes(KnowledgeLibrary.Location(reopened.ChatRoot));
            File.WriteAllText(KnowledgeLibrary.Location(reopened.ChatRoot), "not a sqlite library");
            Assert.ThrowsExactly<InvalidDataException>(() => new KnowledgeLibrary(reopened).EnsureMigrated());
            Assert.IsTrue(JsonNode.DeepEquals(orphan["canon"], JsonNode.Parse(File.ReadAllText(backupPath))));
            File.WriteAllBytes(KnowledgeLibrary.Location(reopened.ChatRoot), damaged);
        }
        finally { temp.Delete(true); }
    }

    [TestMethod]
    public async Task DamagedLegacyAndKnowledgeInputsFailClosedWithoutBlockingOtherPresets()
    {
        var temp = Temp();
        try
        {
            var root = temp.FullName;
            var world = new Workspace(root);
            var preset = world.InitialPreset().Id;
            var other = world.CreatePreset("Other");
            var seedDir = Path.Combine(SessionFiles.PresetDirectory(root, preset), PresetKnowledge.Folder);
            Directory.CreateDirectory(seedDir);
            var badSeed = Path.Combine(seedDir, WorkspaceIds.New() + ".json");
            File.WriteAllText(badSeed, "{}");
            world.Select(preset, null);
            var badRoom = world.ChatId;
            await Assert.ThrowsExactlyAsync<ArgumentException>(() => Resource(world, "env"));
            Assert.IsFalse(File.Exists(KnowledgeLibrary.Location(world.ChatRoot)));
            Assert.AreEqual("{}", File.ReadAllText(badSeed));
            Assert.IsFalse(File.Exists(KnowledgeLibrary.LegacyBackupLocation(world.ChatRoot)));

            world.Select(other, null);
            await Write(world, "env", WorkspaceIds.New(), new JsonObject { ["title"] = "Other", ["category"] = "Lore", ["body"] = "Available" });
            Assert.AreEqual("Available", (await SelectEntries(world, "env")).Single()!.GetObject("value").GetString("body"));

            // Damaged legacy canon fails closed during new-room creation without a Library or backup.
            world.Select(other, null);
            world.State["canon"] = new JsonObject { ["bad"] = true };
            Assert.ThrowsExactly<InvalidDataException>(() => world.Save(touch: false));
            Assert.IsFalse(RoomLibrary.Exists(world.ChatRoot + ".json"));
            Assert.IsFalse(File.Exists(KnowledgeLibrary.Location(world.ChatRoot)));
            Assert.IsFalse(File.Exists(KnowledgeLibrary.LegacyBackupLocation(world.ChatRoot)));
        }
        finally { temp.Delete(true); }
    }

    [TestMethod]
    public async Task BranchRestoresKnowledgeIndependentlyWithFreshObservationAndSourceIsolation()
    {
        var temp = Temp();
        try
        {
            var root = temp.FullName;
            var world = new Workspace(root);
            var preset = world.InitialPreset().Id;
            world.UsePreset(preset);
            var seedId = WorkspaceIds.New();
            SeedPreset(world, seedId, "Seed checkpoint");
            world.Select(preset, null);
            var room = world.ChatId;
            var factId = WorkspaceIds.New();
            await Write(world, "env", factId, new JsonObject
            {
                ["title"] = "Checkpoint fact", ["category"] = "World facts", ["body"] = "Before fork"
            });
            var version = ConversationVersions.Capture(world, new Dictionary<string, AgentSession>());
            world.Chat.GetArray("blocks").AddNode(new JsonObject
            {
                ["kind"] = "user", ["id"] = "checkpoint", ["version"] = version, ["content"] = "Old"
            });
            world.Chat.GetArray("messages").AddNode(new JsonObject { ["role"] = "user", ["content"] = "Old" });
            world.Save(touch: false);
            var sourceEpoch = KnowledgeLibrary.ReadObservation(KnowledgeLibrary.Location(world.ChatRoot))!.Epoch;
            await Write(world, "env", factId, new JsonObject
            {
                ["title"] = "Checkpoint fact", ["category"] = "World facts", ["body"] = "After fork"
            });

            var fork = ConversationVersions.Fork(world, "checkpoint", [], afterReply: false, seedDraft: false, name: "Branch");
            var branch = new Workspace(root, seedDefaultPreset: false);
            branch.Select(preset, fork.Id);
            Assert.AreEqual("Before fork", (await SelectEntries(branch, "env"))
                .Single(row => row!.GetString("key") == factId)!.GetObject("value").GetString("body"));
            var branchFeed = KnowledgeLibrary.ReadObservation(KnowledgeLibrary.Location(branch.ChatRoot))!;
            Assert.AreNotEqual(sourceEpoch, branchFeed.Epoch);
            Assert.IsEmpty(branchFeed.Events);
            await Write(branch, "env", factId, new JsonObject
            {
                ["title"] = "Checkpoint fact", ["category"] = "World facts", ["body"] = "Branch edit"
            });
            var source = new Workspace(root, seedDefaultPreset: false);
            source.Select(preset, room);
            Assert.AreEqual("After fork", (await SelectEntries(source, "env"))
                .Single(row => row!.GetString("key") == factId)!.GetObject("value").GetString("body"));
            Assert.AreEqual("Branch edit", (await SelectEntries(branch, "env"))
                .Single(row => row!.GetString("key") == factId)!.GetObject("value").GetString("body"));
            Assert.IsTrue(new KnowledgeLibrary(branch).Entries().Any(entry => entry.Body == "Seed checkpoint"));
        }
        finally { temp.Delete(true); }
    }

    [TestMethod]
    public async Task LegacyArchivedCheckpointIsNotBackfilledAndBranchRestoresOldFacts()
    {
        var temp = Temp();
        try
        {
            var root = temp.FullName;
            var world = new Workspace(root);
            var preset = world.InitialPreset().Id;
            world.UsePreset(preset);
            var seedId = WorkspaceIds.New();
            SeedPreset(world, seedId, "Seed before");
            world.Select(preset, null);
            var room = world.ChatId;
            Directory.CreateDirectory(world.ChatRoot);
            var legacyPath = RoomFacts.LegacyLocation(world.ChatRoot);
            using (var created = new LibraryDb(legacyPath, true))
            {
                created.Begin([], "versionchange", 1);
                created.CreateStore("facts", new());
                created.Commit();
            }
            var oldId = WorkspaceIds.New();
            using (var writer = new LibraryDb(legacyPath, true))
            {
                writer.Begin(["facts"], "readwrite");
                writer.Put("facts", oldId, new JsonObject
                {
                    ["title"] = "Old fact", ["category"] = "World facts", ["body"] = "Old fact"
                });
                writer.Commit();
                writer.ObserveCommits(_ => { });
            }
            PersistLegacyRoom(world);
            var version = ConversationVersions.Capture(world, new Dictionary<string, AgentSession>());
            var versionRoot = ConversationVersions.VersionRoot(world, version);
            Assert.IsFalse(ConversationStorage.Exists(Path.Combine(versionRoot, KnowledgeLibrary.FileName)));
            Assert.IsTrue(ConversationStorage.Exists(Path.Combine(versionRoot, RoomFacts.FileName)));
            world.Chat.GetArray("blocks").AddNode(new JsonObject
            {
                ["kind"] = "user", ["id"] = "legacy-checkpoint", ["version"] = version, ["content"] = "Old"
            });
            world.Chat.GetArray("messages").AddNode(new JsonObject { ["role"] = "user", ["content"] = "Old" });
            PersistLegacyRoom(world);

            SeedPreset(world, seedId, "Seed after");
            var roomLibrary = new KnowledgeLibrary(world);
            roomLibrary.EnsureMigrated();
            Assert.IsTrue(roomLibrary.Entries().Any(entry => entry.Body == "Seed after"));
            Assert.IsFalse(ConversationStorage.Exists(Path.Combine(versionRoot, KnowledgeLibrary.FileName)));

            var fork = ConversationVersions.Fork(world, "legacy-checkpoint", [], afterReply: false, seedDraft: false, name: "Legacy branch");
            var branch = new Workspace(root, seedDefaultPreset: false);
            branch.Select(preset, fork.Id);
            Assert.IsFalse(KnowledgeLibrary.Exists(branch.ChatRoot));
            Assert.IsTrue(File.Exists(RoomFacts.LegacyLocation(branch.ChatRoot)));
            var branchLibrary = new KnowledgeLibrary(branch);
            var entries = branchLibrary.Entries().ToArray();
            Assert.IsTrue(entries.Any(entry => entry.Body == "Old fact"));
            Assert.IsTrue(entries.Any(entry => entry.Body == "Seed after"));
            Assert.IsFalse(ConversationStorage.Exists(Path.Combine(versionRoot, KnowledgeLibrary.FileName)));
            _ = room;
        }
        finally { temp.Delete(true); }
    }

    [TestMethod]
    public async Task EnvAgentUsesManagedRoomKnowledgeThroughStandardEntry()
    {
        var root = ExtensionTestFixtures.NewRoot();
        await using var engine = new Engine(root);
        using var scripts = new PluginScripts();
        ExtensionTestFixtures.Configure(engine);
        var preset = engine.Workspace.PresetId;
        var seedId = WorkspaceIds.New();
        SeedPreset(engine.Workspace, seedId, "Seed body");
        engine.Dispatch(new() { ["op"] = "select_chat", ["preset"] = preset });
        await ExtensionTestFixtures.Until(engine, "loaded", scripts);
        // Real room creation persisted the seed snapshot without any knowledge access.
        Assert.IsTrue(KnowledgeLibrary.Exists(engine.Workspace.ChatRoot));
        Assert.AreEqual("Seed body", new KnowledgeLibrary(engine.Workspace).Entries().Single().Body);
        SeedPreset(engine.Workspace, seedId, "Seed changed after room creation");
        engine.Dispatch(new() { ["op"] = "message", ["agent"] = "env", ["text"] = "Update the room knowledge." });
        var request = await ExtensionTestFixtures.NextModel(engine, scripts);
        var factId = WorkspaceIds.New();
        ExtensionTestFixtures.ReplyTool(engine, request, "exec", new()
        {
            ["code"] = $$$"""
                const directory = await api.Storage.listLibraries();
                const knowledge = directory.libraries.find(item => item.kind === "knowledge");
                if (!knowledge || !knowledge.modes.includes("read") || !knowledge.modes.includes("modify") || !knowledge.modes.includes("watch"))
                    throw new Error("Knowledge discovery did not advertise read, transform and watch.");
                const url = await api.Storage.getLibraryAssetURL("knowledge", {context:"room"});
                await using read = await api.Library.read(url);
                const [seeded] = await Selector.where(Selector.key().eq("{{{seedId}}}")).select(read.tables.entries).result();
                if (!seeded || seeded.body !== "Seed body") throw new Error("The room did not snapshot the preset seed.");
                if ((await Selector.all().select(read.tables.entries).result()).length !== 1) throw new Error("Unexpected seed count.");
                await read.finish();
                await using edit = await api.Library.modify(url);
                await Transform.insert({title:"Room fact", body:"A room fact."}, "{{{factId}}}").apply(edit.tables["entries"]);
                await edit.finish();
                if ((await api.Ripgrep.search({asset:url, pattern:"A room fact."})).total !== 1)
                    throw new Error("Knowledge search failed.");
                const editRequest = {store:"entries", key:"{{{factId}}}", pointer:"/body", find:"A room fact.", replace:"Changed fact."};
                if ((await api.Ripgrep.replace({asset:url, dryRun:true, edits:[editRequest]})).changes !== 1)
                    throw new Error("Knowledge dry run failed.");
                await api.Ripgrep.replace({asset:url, edits:[editRequest]});
                return {saved:true};
                """
        });
        var next = await ExtensionTestFixtures.NextModel(engine, scripts);
        StringAssert.Contains(next.GetString("body"), "saved");
        ExtensionTestFixtures.Reply(engine, next, "Knowledge updated.");
        await ExtensionTestFixtures.Until(engine, "completed", scripts);
        var library = new KnowledgeLibrary(engine.Workspace);
        var entries = library.Entries().ToArray();
        Assert.IsTrue(entries.Any(entry => entry.Url.EndsWith(factId) && entry.Body == "Changed fact." &&
            entry.Category == KnowledgeLibrary.DefaultCategory));
        Assert.IsTrue(entries.Any(entry => entry.Url.EndsWith(seedId) && entry.Body == "Seed body"));
    }

    [TestMethod]
    public async Task PresetBranchRestoresItsKnowledgeSeedCheckpointIndependently()
    {
        var temp = Temp();
        try
        {
            var root = temp.FullName;
            var world = new Workspace(root);
            var preset = world.InitialPreset().Id;
            world.UsePreset(preset);
            var seedId = WorkspaceIds.New();
            SeedPreset(world, seedId, "Seed at checkpoint");
            var version = JsonValues.NewId();
            var versionRoot = ConversationVersions.VersionRoot(world, version);
            Directory.CreateDirectory(versionRoot);
            using (var db = new MemoryDb(Path.Combine(root, "preset-session.sqlite")))
            {
                db.Write("test", "value");
                ConversationStorage.Capture(db, Path.Combine(versionRoot, "preset.sqlite"));
            }
            ConversationStorage.WriteWorld(Path.Combine(versionRoot, "preset.json"), JsonValues.Serialize(world.Config));
            new PresetKnowledge(root, preset).Capture(Path.Combine(versionRoot, KnowledgeLibrary.FileName));
            var config = (JsonObject)world.Config.DeepClone();
            config["id"] = WorkspaceIds.New();
            config["name"] = "Branched preset";
            await WorkspaceTransfer.PublishPresetFork(world, versionRoot, config, new JsonArray(), null, default);
            SeedPreset(world, seedId, "Seed later");
            var branch = new Workspace(root, seedDefaultPreset: false);
            branch.UsePreset(config.GetString("id"));
            var entries = new PresetKnowledge(root, branch.PresetId).Entries(default).ToArray();
            Assert.IsTrue(entries.Any(entry => entry.Body == "Seed at checkpoint"));
            Assert.IsFalse(entries.Any(entry => entry.Body == "Seed later"));
        }
        finally { temp.Delete(true); }
    }

    [TestMethod]
    public async Task KnowledgeRoundTripsThroughSaveArchiveAndOldFactsArchivesStillOpen()
    {
        var temp = Temp();
        try
        {
            var source = new Workspace(Path.Combine(temp.FullName, "source"));
            var preset = source.InitialPreset().Id;
            source.UsePreset(preset);
            SeedPreset(source, WorkspaceIds.New(), "Archived seed");
            source.Select(preset, null);
            var room = source.ChatId;
            var factId = WorkspaceIds.New();
            await Write(source, "env", factId, new JsonObject
            {
                ["title"] = "Archived fact", ["category"] = "World facts", ["body"] = "Archived body"
            });
            source.Save(touch: false);
            await using var sourcePlugins = Runtime(source);
            var archive = Path.Combine(temp.FullName, "save.zip");
            await new WorkspaceTransfer(source, sourcePlugins).Export("save", preset, "", "", archive, default);
            using (var zip = ZipFile.OpenRead(archive))
                Assert.IsNotNull(zip.GetEntry($"conversations/{preset}/{room}/{KnowledgeLibrary.FileName}"));

            var target = new Workspace(Path.Combine(temp.FullName, "target"), seedDefaultPreset: false);
            await using var targetPlugins = Runtime(target);
            await new WorkspaceTransfer(target, targetPlugins).Import("save", archive, default);
            target.Select(preset, room);
            var rows = await SelectEntries(target, "env");
            Assert.HasCount(2, rows);
            Assert.IsTrue(rows.Any(row => row!.GetObject("value").GetString("body") == "Archived seed"));
            Assert.IsTrue(rows.Any(row => row!.GetObject("value").GetString("body") == "Archived body"));
        }
        finally { temp.Delete(true); }
    }
}
