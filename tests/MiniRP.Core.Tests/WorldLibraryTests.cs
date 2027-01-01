using System.IO.Compression;
using System.Text.Json.Nodes;
using MiniRP.Protocol;

namespace MiniRP.Core.Tests;

[TestClass]
public sealed partial class WorldLibraryTests
{
    private static DirectoryInfo Temp() => Directory.CreateTempSubdirectory("minirp-world-");

    private static AgentLibraryBridge Bridge(AgentSkill skill) => new(async (_, ct) =>
        await skill.DataLibrary!("world", new(), ct) ?? throw new UnauthorizedAccessException());

    private static long Latest(Workspace world) =>
        WorldLibrary.ReadObservation(WorldLibrary.Location(world.ChatRoot))?.Latest ?? 0;

    private static string RootUrl => "minirp://assets/fixture/world";

    private static async Task<JsonObject> ReadRoot(LibraryProjectionFixture.Invocation edit)
    {
        return (await edit.ReadOne(WorldLibrary.Store, WorldLibrary.Key))!.AsObject();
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

    private static PluginRuntime Runtime(Workspace workspace)
    {
        var runtime = new PluginRuntime(workspace.Root, new HostPort(_ => { }), _ => { },
            (_, _, _, _, _) => throw new InvalidOperationException("Transfer needs no Harness calls."));
        runtime.Load();
        return runtime;
    }
}
