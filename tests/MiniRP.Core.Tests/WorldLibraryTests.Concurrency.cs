using System.IO.Compression;
using System.Text.Json.Nodes;
using MiniRP.Protocol;

namespace MiniRP.Core.Tests;

public sealed partial class WorldLibraryTests
{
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
}
