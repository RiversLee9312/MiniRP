using System.IO.Compression;
using System.Text.Json.Nodes;
using MiniRP.Protocol;

namespace MiniRP.Core.Tests;

[TestClass]
public sealed class WorldLibraryTests
{
    private static DirectoryInfo Temp() => Directory.CreateTempSubdirectory("minirp-world-");

    private static AgentLibraryBridge Bridge(AgentSkill skill) => new(async (_, ct) =>
        await skill.DataLibrary!("world", new(), ct) ?? throw new UnauthorizedAccessException());

    private static long Latest(Workspace world) =>
        WorldLibrary.ReadObservation(WorldLibrary.Location(world.ChatRoot))?.Latest ?? 0;

    private static string RootUrl => "minirp://assets/fixture/world";

    private static async Task<JsonObject> ReadRoot(LibraryProjectionFixture.Invocation edit)
    {
        return (await edit.Call("get", new() { ["store"] = WorldLibrary.Store, ["key"] = WorldLibrary.Key }))!.AsObject();
    }

    private static async Task PutRoot(LibraryProjectionFixture.Invocation edit, JsonObject value) =>
        await edit.Call("put", new() { ["store"] = WorldLibrary.Store, ["key"] = WorldLibrary.Key, ["value"] = value.DeepClone() });

    private static async Task UpdateRoot(AgentLibraryBridge bridge, Action<JsonObject> update)
    {
        var edit = new LibraryProjectionFixture.Invocation(bridge, RootUrl);
        await edit.Start("readwrite", WorldLibrary.Store);
        var document = await ReadRoot(edit);
        update(document);
        await PutRoot(edit, document);
        await edit.Finish();
    }

    [TestMethod]
    public async Task ManagedWorldEditsPersistInOneTransactionAndEnforcePolicy()
    {
        var temp = Temp();
        try
        {
            var world = new Workspace(temp.FullName);
            var preset = world.InitialPreset().Id;
            world.Select(preset, null);
            var skill = new WorldStateSkill(world, null).Create();
            using var bridge = Bridge(skill);
            var location = WorldLibrary.Location(world.ChatRoot);

            var started = new LibraryProjectionFixture.Invocation(bridge, RootUrl);
            await started.Start("readwrite", WorldLibrary.Store);
            var document = await ReadRoot(started);
            Assert.IsFalse(document.ContainsKey("manual_date"));
            Assert.IsFalse(document.ContainsKey("manual_day"));
            Assert.IsFalse(document.ContainsKey("legacy"));
            Assert.IsFalse(document.ContainsKey("formatVersion"));
            document["phase"] = "Edited phase";
            document["sim_date"] = "2032-03-01";
            document["chat_search_guidance"] = "Guide";
            await PutRoot(started, document);
            await started.Finish();

            Assert.AreEqual("Edited phase", world.State.GetString("phase"));
            Assert.AreEqual("Guide", world.State.GetString("chat_search_guidance"));
            Assert.AreEqual(WorldCalendar.Render(WorldCalendar.Today), world.State.GetObject("manual_date").GetString("local_day"));
            Assert.AreEqual("2032-03-01", world.WorldDate);
            Assert.AreEqual(1, Latest(world));
            using (var verify = new LibraryDb(location, false))
            {
                verify.Begin([WorldLibrary.Store], "readonly");
                var stored = verify.Get(WorldLibrary.Store, WorldLibrary.Key)!.AsObject();
                Assert.AreEqual("2032-03-01", stored.GetString("sim_date"));
                Assert.AreEqual("real", stored.GetString("date_mode"));
                Assert.AreEqual(WorldCalendar.Render(WorldCalendar.Today), stored.GetString("manual_day"));
                verify.Commit();
            }

            // Invalid date, missing required field and protected/hidden fields all
            // roll back the complete transaction without an observation revision.
            async Task Rejected(Action<JsonObject> edit, Type error)
            {
                var attempt = new LibraryProjectionFixture.Invocation(bridge, RootUrl);
                await attempt.Start("readwrite", WorldLibrary.Store);
                var copy = await ReadRoot(attempt);
                edit(copy);
                Exception? caught = null;
                try
                {
                    await PutRoot(attempt, copy);
                    await attempt.Call("abort", new() { ["close"] = true });
                }
                catch (Exception failure) { caught = failure; }
                finally
                {
                    try { await attempt.Call("abort", new() { ["close"] = true }); } catch { }
                }
                Assert.IsNotNull(caught);
                Assert.IsTrue(error.IsInstanceOfType(caught), caught.GetType().FullName + ": " + caught.Message);
                Assert.AreEqual("Edited phase", world.State.GetString("phase"));
                Assert.AreEqual("2032-03-01", world.WorldDate);
                Assert.AreEqual(1, Latest(world));
            }
            await Rejected(value =>
            {
                value["phase"] = "Should rollback";
                value["sim_date"] = "2032-02-30";
            }, typeof(ArgumentException));
            await Rejected(value => value.Remove("phase"), typeof(ArgumentException));
            await Rejected(value => value["date_mode"] = "plugin", typeof(UnauthorizedAccessException));
            await Rejected(value => value["legacy"] = new JsonObject(), typeof(UnauthorizedAccessException));

            var deniedDelete = new LibraryProjectionFixture.Invocation(bridge, RootUrl);
            await deniedDelete.Start("readwrite", WorldLibrary.Store);
            await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(() =>
                deniedDelete.Call("delete", new() { ["store"] = WorldLibrary.Store, ["key"] = WorldLibrary.Key }));
            await deniedDelete.Call("abort", new() { ["close"] = true });
            var deniedClear = new LibraryProjectionFixture.Invocation(bridge, RootUrl);
            await deniedClear.Start("readwrite", WorldLibrary.Store);
            await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(() =>
                deniedClear.Call("clear", new() { ["store"] = WorldLibrary.Store }));
            await deniedClear.Call("abort", new() { ["close"] = true });
            Assert.AreEqual(1, Latest(world));

            var resource = (await skill.DataLibrary!("world", new(), default))!;
            using (var raw = resource.Open())
                Assert.ThrowsExactly<UnauthorizedAccessException>(() => raw.Image());
            using (var deniedRole = new LibraryDb(location, false))
            {
                deniedRole.ConfigurePolicy(WorldLibrary.Policy, "chat");
                Assert.ThrowsExactly<UnauthorizedAccessException>(() => deniedRole.Begin([WorldLibrary.Store], "readonly"));
            }

            var found = await bridge.Ripgrep(RootUrl, new JsonObject { ["pattern"] = "Edited phase" }, false, default);
            Assert.AreEqual(1, found.GetInt32("total"));
            var dry = await bridge.Ripgrep(RootUrl, new JsonObject
            {
                ["dryRun"] = true,
                ["edits"] = new JsonArray(new JsonObject
                {
                    ["store"] = WorldLibrary.Store, ["key"] = WorldLibrary.Key, ["pointer"] = "/phase",
                    ["find"] = "Edited phase", ["replace"] = "Dry phase"
                })
            }, true, default);
            Assert.AreEqual(1, dry.GetInt32("changes"));
            Assert.AreEqual("Edited phase", world.State.GetString("phase"));
            Assert.AreEqual(1, Latest(world));
            await bridge.Ripgrep(RootUrl, new JsonObject
            {
                ["edits"] = new JsonArray(new JsonObject
                {
                    ["store"] = WorldLibrary.Store, ["key"] = WorldLibrary.Key, ["pointer"] = "/phase",
                    ["find"] = "Edited phase", ["replace"] = "Committed phase"
                })
            }, true, default);
            Assert.AreEqual("Committed phase", world.State.GetString("phase"));
            Assert.AreEqual(2, Latest(world));
            await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(() =>
                bridge.Ripgrep(RootUrl, new JsonObject
                {
                    ["dryRun"] = true,
                    ["edits"] = new JsonArray(new JsonObject
                    {
                        ["store"] = WorldLibrary.Store, ["key"] = WorldLibrary.Key, ["pointer"] = "/date_mode",
                        ["find"] = "real", ["replace"] = "invalid"
                    })
                }, true, default));
            Assert.AreEqual("real", new WorldLibrary(world).ReadRecordForWorkspace().GetString("date_mode"));
            Assert.AreEqual(2, Latest(world));
        }
        finally { temp.Delete(true); }
    }

    [TestMethod]
    public async Task ManualTitleProtectionAndGeneratedTitlesUseTheWorldTransaction()
    {
        var temp = Temp();
        try
        {
            var world = new Workspace(temp.FullName);
            var preset = world.InitialPreset().Id;
            world.Select(preset, null);
            new WorldLibrary(world).EnsureMigrated();
            world.Chat["name"] = "Manual title";
            world.Chat["title_source"] = "manual";
            world.Save(touch: false);
            var latest = Latest(world);

            var calls = new List<string>();
            Task<JsonNode?> Update(string title, bool replace, CancellationToken token)
            {
                token.ThrowIfCancellationRequested();
                calls.Add(title);
                if (!world.Chat["name"].GetValue<string>().Equals(title, StringComparison.Ordinal) ||
                    world.Chat.GetString("title_source") != "generated")
                {
                    world.Chat["name"] = title;
                    world.Chat["title_source"] = "generated";
                    world.Save();
                }
                return Task.FromResult<JsonNode?>(new JsonObject { ["updated"] = true, ["title"] = title });
            }

            var guardedSkill = new WorldStateSkill(world, Update, () => false).Create();
            using (var guarded = Bridge(guardedSkill))
            {
                await UpdateRoot(guarded, document =>
                {
                    document["phase"] = "Phase survived";
                    document["title"] = "Automatic title";
                    document["replace_manual"] = true;
                });
            }
            Assert.AreEqual("Manual title", world.RoomInfo.GetString("name"));
            Assert.AreEqual("manual", world.RoomInfo.GetString("title_source"));
            Assert.AreEqual("Phase survived", world.State.GetString("phase"));
            Assert.AreEqual("Manual title", new WorldLibrary(world).ReadRecordForWorkspace().GetString("title"));
            Assert.IsEmpty(calls);
            Assert.AreEqual(latest + 1, Latest(world));

            var skill = new WorldStateSkill(world, Update, () => true).Create();
            using (var bridge = Bridge(skill))
            {
                await UpdateRoot(bridge, document =>
                {
                    document["phase"] = "Generated phase";
                    document["title"] = "Generated title";
                    document["replace_manual"] = true;
                });
                var root = new WorldLibrary(world).ReadRecordForWorkspace();
                Assert.AreEqual("Generated title", root.GetString("title"));
                Assert.AreEqual("generated", root.GetString("title_source"));
                Assert.IsFalse(root.GetBoolean("replace_manual"));
                Assert.AreEqual("Generated phase", world.State.GetString("phase"));
                Assert.AreEqual("Generated title", world.RoomInfo.GetString("name"));
                Assert.AreEqual("generated", world.RoomInfo.GetString("title_source"));
                Assert.HasCount(1, calls);
                Assert.AreEqual("Generated title", RoomLibrary.Read(world.ChatRoot + ".json").GetString("name"));
                Assert.AreEqual(latest + 2, Latest(world));

                // A generated title may be updated again without the manual flag.
                await UpdateRoot(bridge, document => document["title"] = "Next generated title");
                Assert.AreEqual("Next generated title", world.RoomInfo.GetString("name"));
                Assert.HasCount(2, calls);
            }

            var unavailable = new WorldStateSkill(world, null).Create();
            using (var blocked = Bridge(unavailable))
            {
                var edit = new LibraryProjectionFixture.Invocation(blocked, RootUrl);
                await edit.Start("readwrite", WorldLibrary.Store);
                var root = await ReadRoot(edit);
                root["title"] = "Not allowed";
                await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(() => PutRoot(edit, root));
                await edit.Call("abort", new() { ["close"] = true });
            }
            Assert.AreEqual("Next generated title", world.RoomInfo.GetString("name"));
        }
        finally { temp.Delete(true); }
    }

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
    public void WorldBranchRestoresCheckpointStateTitleAndFreshObservation()
    {
        var temp = Temp();
        try
        {
            var world = new Workspace(temp.FullName);
            var preset = world.InitialPreset().Id;
            world.Select(preset, null);
            var room = world.ChatId;
            new WorldLibrary(world).EnsureMigrated();
            world.Chat["name"] = "Checkpoint title";
            world.Chat["title_source"] = "manual";
            world.Save(touch: false);
            var before = (JsonObject)world.State.DeepClone();
            before["phase"] = "Before fork";
            before["custom_world_field"] = "Checkpoint fact";
            world.Commit(before);
            var version = ConversationVersions.Capture(world, new Dictionary<string, AgentSession>());
            world.Chat.GetArray("blocks").AddNode(new JsonObject
            {
                ["kind"] = "user", ["id"] = "checkpoint", ["version"] = version, ["content"] = "Old"
            });
            world.Chat.GetArray("messages").AddNode(new JsonObject { ["role"] = "user", ["content"] = "Old" });
            world.Save(touch: false);
            var after = (JsonObject)world.State.DeepClone();
            after["phase"] = "After fork";
            world.Commit(after);
            world.Chat["name"] = "Changed title";
            world.Chat["title_source"] = "manual";
            world.Save(touch: false);
            var sourceEpoch = RoomLibrary.ReadChanges(world.ChatRoot, RoomLibraryView.World).Epoch;

            var fork = ConversationVersions.Fork(world, "checkpoint", [], afterReply: false, seedDraft: false, name: "Branched title");
            var branch = new Workspace(temp.FullName, seedDefaultPreset: false);
            branch.Select(preset, fork.Id);
            Assert.AreEqual("Before fork", branch.State.GetString("phase"));
            Assert.AreEqual("Checkpoint fact", branch.State.GetString("custom_world_field"));
            Assert.AreEqual("Branched title", branch.RoomInfo.GetString("name"));
            Assert.AreEqual("branch", branch.RoomInfo.GetString("title_source"));
            Assert.IsFalse(RoomLibrary.Read(branch.ChatRoot + ".json").ContainsKey("world"));
            var branchFeed = RoomLibrary.ReadChanges(branch.ChatRoot, RoomLibraryView.World);
            Assert.AreNotEqual(sourceEpoch, branchFeed.Epoch);
            Assert.IsEmpty(branchFeed.Events);
            Assert.IsTrue(File.Exists(WorldLibrary.Location(branch.ChatRoot)));

            var edited = (JsonObject)branch.State.DeepClone();
            edited["phase"] = "Branch edit";
            branch.Commit(edited);
            Assert.AreEqual("Branch edit", branch.State.GetString("phase"));
            var sourceAgain = new Workspace(temp.FullName, seedDefaultPreset: false);
            sourceAgain.Select(preset, room);
            Assert.AreEqual("After fork", sourceAgain.State.GetString("phase"));
            Assert.AreEqual("Changed title", sourceAgain.RoomInfo.GetString("name"));
        }
        finally { temp.Delete(true); }
    }

    [TestMethod]
    public async Task LegacyVersionSnapshotForksIntoTheWorldLibrary()
    {
        var temp = Temp();
        try
        {
            var world = new Workspace(temp.FullName);
            var preset = world.InitialPreset().Id;
            world.Select(preset, null);
            var room = world.ChatId;
            world.State["phase"] = "Old checkpoint";
            world.State["custom_world_field"] = "Old fact";
            world.Save(touch: false);
            var version = ConversationVersions.Capture(world, new Dictionary<string, AgentSession>());
            world.Chat.GetArray("blocks").AddNode(new JsonObject
            {
                ["kind"] = "user", ["id"] = "legacy-checkpoint", ["version"] = version, ["content"] = "Old"
            });
            world.Save(touch: false);
            var skill = new WorldStateSkill(world, null).Create();
            _ = await skill.DataLibrary!("world", new(), default);
            var current = (JsonObject)world.State.DeepClone();
            current["phase"] = "New source";
            world.Commit(current);
            Assert.IsTrue(File.Exists(WorldLibrary.Location(world.ChatRoot)));

            var fork = ConversationVersions.Fork(world, "legacy-checkpoint", [], afterReply: false, seedDraft: false, name: "Legacy branch");
            var branch = new Workspace(temp.FullName, seedDefaultPreset: false);
            branch.Select(preset, fork.Id);
            Assert.AreEqual("Old checkpoint", branch.State.GetString("phase"));
            Assert.IsFalse(File.Exists(WorldLibrary.Location(branch.ChatRoot)));
            var branchSkill = new WorldStateSkill(branch, null).Create();
            _ = await branchSkill.DataLibrary!("world", new(), default);
            Assert.IsTrue(File.Exists(WorldLibrary.Location(branch.ChatRoot)));
            var backup = Path.Combine(branch.ChatRoot, "migration", WorldLibrary.LegacyFileName);
            Assert.IsTrue(File.Exists(backup));
            var legacy = JsonNode.Parse(File.ReadAllText(backup))!.AsObject();
            Assert.AreEqual("Old checkpoint", legacy.GetString("phase"));
            Assert.AreEqual("Old fact", legacy.GetString("custom_world_field"));
            Assert.AreEqual("Old checkpoint", branch.State.GetString("phase"));
            Assert.AreEqual("Legacy branch", branch.RoomInfo.GetString("name"));
        }
        finally { temp.Delete(true); }
    }

    [TestMethod]
    public async Task StaleWorkspaceSaveCannotOverwriteNewerStandardWorldCommit()
    {
        var temp = Temp();
        try
        {
            var root = temp.FullName;
            var first = new Workspace(root);
            var preset = first.InitialPreset().Id;
            first.Select(preset, null);
            var room = first.ChatId;
            first.Chat["name"] = "Stale title";
            first.Chat["title_source"] = "manual";
            first.Save(touch: false);
            _ = await new WorldStateSkill(first, null).Create().DataLibrary!("world", new(), default);

            var second = new Workspace(root, seedDefaultPreset: false);
            second.Select(preset, room);
            Task<JsonNode?> Update(string title, bool replace, CancellationToken token)
            {
                second.Chat["name"] = title;
                second.Chat["title_source"] = "generated";
                second.Save();
                return Task.FromResult<JsonNode?>(new JsonObject { ["updated"] = true, ["title"] = title });
            }
            var skill = new WorldStateSkill(second, Update).Create();
            using (var bridge = Bridge(skill))
            {
                await UpdateRoot(bridge, document =>
                {
                    document["phase"] = "New phase";
                    document["title"] = "New title";
                    document["replace_manual"] = true;
                });
            }
            var latest = Latest(first);
            Assert.AreEqual("", first.State.GetString("phase", ""));
            Assert.AreEqual("New phase", new WorldLibrary(first).ReadRecordForWorkspace().GetString("phase"));
            Assert.AreEqual("New title", first.ChatEntries(preset).Single(item => item.GetString("id") == room).GetString("name"));

            first.Save(touch: false);
            var record = new WorldLibrary(first).ReadRecordForWorkspace();
            Assert.AreEqual("New phase", record.GetString("phase"));
            Assert.AreEqual("New title", record.GetString("title"));
            Assert.AreEqual("generated", record.GetString("title_source"));
            Assert.AreEqual(latest, Latest(first));
            Assert.AreEqual("New phase", first.State.GetString("phase"));
            Assert.AreEqual("New title", first.RoomInfo.GetString("name"));
            Assert.AreEqual("New title", RoomLibrary.Read(first.ChatRoot + ".json").GetString("name"));
            Assert.AreEqual("New title", first.ChatEntries(preset).Single(item => item.GetString("id") == room).GetString("name"));
        }
        finally { temp.Delete(true); }
    }

    [TestMethod]
    public void StaleHostCommitsMergeDisjointChangesAndRejectConflicts()
    {
        var temp = Temp();
        try
        {
            var root = temp.FullName;
            var first = new Workspace(root);
            var preset = first.InitialPreset().Id;
            first.Select(preset, null);
            var room = first.ChatId;
            new WorldLibrary(first).EnsureMigrated();
            first.Save(touch: false);
            var second = new Workspace(root, seedDefaultPreset: false);
            second.Select(preset, room);

            var guide = (JsonObject)first.State.DeepClone();
            guide["chat_search_guidance"] = "First guide";
            first.Commit(guide);
            var phase = (JsonObject)second.State.DeepClone();
            phase["phase"] = "Second phase";
            second.Commit(phase);
            var merged = new WorldLibrary(first).ReadRecordForWorkspace();
            Assert.AreEqual("First guide", merged.GetString("chat_search_guidance"));
            Assert.AreEqual("Second phase", merged.GetString("phase"));
            var latest = Latest(first);

            var conflict = (JsonObject)first.State.DeepClone();
            conflict["phase"] = "First phase";
            Assert.ThrowsExactly<InvalidOperationException>(() => first.Commit(conflict));
            var unchanged = new WorldLibrary(first).ReadRecordForWorkspace();
            Assert.AreEqual("Second phase", unchanged.GetString("phase"));
            Assert.AreEqual("First guide", unchanged.GetString("chat_search_guidance"));
            Assert.AreEqual(latest, Latest(first));
            Assert.AreEqual("Second phase", second.State.GetString("phase"));
        }
        finally { temp.Delete(true); }
    }

    [TestMethod]
    public async Task ConcurrentHostCommitAndStandardWorldTransformKeepBothChanges()
    {
        var temp = Temp();
        try
        {
            var root = temp.FullName;
            var host = new Workspace(root);
            var preset = host.InitialPreset().Id;
            host.Select(preset, null);
            var room = host.ChatId;
            _ = await new WorldStateSkill(host, null).Create().DataLibrary!("world", new(), default);
            host.Save(touch: false);
            var agent = new Workspace(root, seedDefaultPreset: false);
            agent.Select(preset, room);
            var skill = new WorldStateSkill(agent, null).Create();
            using var bridge = Bridge(skill);
            var hostState = (JsonObject)host.State.DeepClone();
            WorldCalendar.Set(host.Config, hostState, new DateOnly(2032, 3, 1), WorldCalendar.Today);
            hostState["chat_search_guidance"] = "Host guide";
            using var start = new ManualResetEventSlim(false);
            var hostTask = Task.Run(() =>
            {
                start.Wait();
                host.Commit(hostState);
            });
            var agentTask = Task.Run(async () =>
            {
                start.Wait();
                await UpdateRoot(bridge, document => document["phase"] = "Agent phase");
            });
            start.Set();
            await Task.WhenAll(hostTask, agentTask);

            var record = new WorldLibrary(host).ReadRecordForWorkspace();
            Assert.AreEqual("Agent phase", record.GetString("phase"));
            Assert.AreEqual("Host guide", record.GetString("chat_search_guidance"));
            Assert.AreEqual("2032-03-01", record.GetString("sim_date"));
            Assert.AreEqual(WorldCalendar.Render(WorldCalendar.Today), record.GetString("manual_day"));
            var verified = new Workspace(root, seedDefaultPreset: false);
            verified.Select(preset, room);
            Assert.AreEqual("Agent phase", verified.State.GetString("phase"));
            Assert.AreEqual("Host guide", verified.State.GetString("chat_search_guidance"));
            Assert.AreEqual("2032-03-01", verified.WorldDate);
        }
        finally { temp.Delete(true); }
    }

    [TestMethod]
    public async Task FailedRoomPreflightDoesNotPublishHalfWorldCommit()
    {
        var temp = Temp();
        try
        {
            var world = new Workspace(temp.FullName);
            var preset = world.InitialPreset().Id;
            world.Select(preset, null);
            _ = await new WorldStateSkill(world, null).Create().DataLibrary!("world", new(), default);
            world.Save(touch: false);
            var location = WorldLibrary.Location(world.ChatRoot);
            var bytes = File.ReadAllBytes(location);
            var latest = Latest(world);
            var phase = world.State.GetString("phase");
            File.WriteAllText(Path.ChangeExtension(world.ChatRoot + ".json", ".library"), "not a sqlite library");
            var next = (JsonObject)world.State.DeepClone();
            next["phase"] = "Half commit";
            Assert.ThrowsExactly<InvalidDataException>(() => world.Commit(next));
            CollectionAssert.AreEqual(bytes, File.ReadAllBytes(location));
            Assert.AreEqual(latest, Latest(world));
            Assert.AreEqual(phase, world.State.GetString("phase"));
        }
        finally { temp.Delete(true); }
    }

    [TestMethod]
    public async Task LegacyWorkspaceBaselineMergesWithLaterWorldMigration()
    {
        var temp = Temp();
        try
        {
            var root = temp.FullName;
            var legacy = new Workspace(root);
            var preset = legacy.InitialPreset().Id;
            legacy.Select(preset, null);
            var room = legacy.ChatId;
            legacy.State["phase"] = "Legacy phase";
            legacy.State["chat_search_guidance"] = "Legacy guide";
            legacy.Chat["name"] = "Legacy title";
            legacy.Chat["title_source"] = "manual";
            legacy.Save(touch: false);

            var first = new Workspace(root, seedDefaultPreset: false);
            first.Select(preset, room);
            var second = new Workspace(root, seedDefaultPreset: false);
            second.Select(preset, room);
            var third = new Workspace(root, seedDefaultPreset: false);
            third.Select(preset, room);
            first.State["chat_search_guidance"] = "First local guide";

            var skill = new WorldStateSkill(second, null).Create();
            _ = await skill.DataLibrary!("world", new(), default);
            second.Chat["name"] = "Migrated title";
            var next = (JsonObject)second.State.DeepClone();
            next["phase"] = "Migrated phase";
            second.Commit(next);
            var latest = Latest(second);

            first.Save(touch: false);
            var merged = new WorldLibrary(first).ReadRecordForWorkspace();
            Assert.AreEqual("Migrated phase", merged.GetString("phase"));
            Assert.AreEqual("First local guide", merged.GetString("chat_search_guidance"));
            Assert.AreEqual("Migrated title", merged.GetString("title"));
            Assert.AreEqual("manual", merged.GetString("title_source"));
            Assert.AreEqual("First local guide", first.State.GetString("chat_search_guidance"));
            Assert.AreEqual("Migrated title", first.RoomInfo.GetString("name"));
            Assert.AreEqual(latest + 1, Latest(first));

            third.Save(touch: false);
            Assert.AreEqual(latest + 1, Latest(first));
            Assert.AreEqual("Migrated phase", third.State.GetString("phase"));
            Assert.AreEqual("Migrated title", third.RoomInfo.GetString("name"));
            Assert.AreEqual("Migrated title", RoomLibrary.Read(third.ChatRoot + ".json").GetString("name"));
            Assert.AreEqual("Migrated title", third.ChatEntries(preset).Single(item => item.GetString("id") == room).GetString("name"));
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

    private static PluginRuntime Runtime(Workspace workspace)
    {
        var runtime = new PluginRuntime(workspace.Root, new HostPort(_ => { }), _ => { },
            (_, _, _, _, _) => throw new InvalidOperationException("Transfer needs no Harness calls."));
        runtime.Load();
        return runtime;
    }
}
