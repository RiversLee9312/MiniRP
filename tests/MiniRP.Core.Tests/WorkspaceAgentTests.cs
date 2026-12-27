using MiniRP.Desktop;
using System.Text.Json.Nodes;
using MiniRP.Core;

namespace MiniRP.Core.Tests;

[TestClass]
public sealed class WorkspaceAgentTests
{
    [TestMethod]
    public void RoomDirectorySearchAndLegacyPresetProjectionReadOnlyRelevantPages()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var world = new Workspace(root.FullName);
            var preset = world.InitialPreset().Id;
            world.Select(preset, null);
            var blocks = world.Chat.GetArray("blocks");
            var messages = world.Chat.GetArray("messages");
            for (var i = 0; i <= RoomLibrary.PageSize; i++)
            {
                blocks.AddNode(new JsonObject { ["kind"] = "user", ["agent"] = i == RoomLibrary.PageSize ? "preset" : "chat", ["id"] = "row" + i });
                messages.AddNode(new JsonObject { ["role"] = "user", ["content"] = "value-" + i });
            }
            world.Save();
            var json = world.ChatRoot + ".json";
            using (var damaged = new LibraryDb(Path.ChangeExtension(json, ".library"), true))
            {
                damaged.Begin(["blocks", "messages"], "readwrite");
                damaged.Delete("blocks", 0);
                damaged.Delete("messages", 1);
                damaged.Commit();
            }
            // If a reader unnecessarily loads a page, these deliberate faults
            // make that visible without relying on timing or allocation limits.
            Assert.AreEqual(world.ChatId, world.ChatEntries(preset).Single().GetString("id"));
            Assert.AreEqual(world.ChatId, world.ChatEntries(preset, "value-23").Single().GetString("id"));
            Assert.AreEqual("value-2", RoomLibrary.Project(json, (_, rows) => rows.Skip(2).First().GetString("content"), default));
            var shared = new PresetConversation(world);
            shared.Load(world);
            Assert.AreEqual("row" + RoomLibrary.PageSize, shared.Blocks.Single().GetString("id"));
            Assert.ThrowsExactly<InvalidDataException>(() => RoomLibrary.Read(json));
            Assert.ThrowsExactly<OperationCanceledException>(() => RoomLibrary.Project(json, (_, rows) => rows.First(), new(true)));
        }
        finally { root.Delete(true); }
    }

    [TestMethod]
    public async Task ImportsPythonConversationAndRetainsOriginalBackup()
    {
        var root = NewRoot();
        AtomicFile.Write(Path.Combine(root, "presets", "default.json"), """{"name":"Default"}""");
        var legacy = """{"id":"legacy","preset_id":"default","name":"Legacy","chat":{"history":[{"role":"user","content":"Hello"}],"summary":"Retained summary"},"trace":[{"kind":"thought","agent":"ChatAgent","text":"Prior trace"}]}""";
        AtomicFile.Write(Path.Combine(root, "conversations", "default", "legacy.json"), legacy);
        var state = new JsonObject { ["sim_date"] = "2026-11-17", ["phase"] = "Prior phase", ["canon"] = new JsonArray(), ["pages"] = new JsonObject { ["page"] = new JsonObject { ["content"] = "CACHED_BODY_SENTINEL" } } };
        AtomicFile.Write(Path.Combine(root, "world_state.json"), JsonValues.Serialize(new JsonObject { ["presets"] = new JsonObject { ["default"] = state } }));

        await using (var migration = new Engine(root)) { }
        var world = new Workspace(root);
        var preset = world.InitialPreset().Id;
        var chat = world.Chats(preset).Single().GetString("id");
        Assert.IsTrue(Guid.TryParseExact(preset, "D", out _));
        Assert.IsTrue(Guid.TryParseExact(chat, "D", out _));
        world.Select(preset, chat);
        Assert.AreEqual("Prior phase", world.State.GetString("phase"));
        Assert.AreEqual("Prior trace", world.Chat.GetArray("blocks")[0].GetString("reasoning"));
        Assert.AreEqual(legacy, File.ReadAllText(Path.Combine(world.ChatRoot, "migration", "python-v1.json")));
        Assert.IsFalse(world.WorldText.Contains("CACHED_BODY_SENTINEL", StringComparison.Ordinal));
    }

    [TestMethod]
    public async Task WorldChangesCommitAtEachSuccessfulEdit()
    {
        var world = NewWorld();
        var model = Fixture(round => round == 0
            ? Assistant(Call("exec", new() { ["code"] = """
                await using f=await api.Library.transform(await api.Storage.getLibrary('knowledge'));
                await f.put('entries',{title:'Fact',category:'World facts',body:'Established fact'},'7d63ff44-cd10-466e-903b-4f6ac6e58b44'); await f.finish();
                await using d=await api.Library.transform(await api.Storage.getLibrary('world'));
                const x=await d.get('world','root'); x.phase='Updated phase'; await d.put('world',x,'root'); await d.finish();
                """ }))
            : new JsonObject { ["content"] = "Updated." });
        await using var plugins = new PluginRuntime(world.Root, model.Port, _ => { }, (_, _, _, _, _) => throw new NotSupportedException());
        plugins.Load();
        var factory = new AgentSession.Factory(model.Port, plugins, Path.Combine(world.Root, "attachments"), () => "", () => world);
        using var session = factory.Open(AgentTemplate.BuiltIn("env"), Path.Combine(world.ChatRoot, "env-test.sqlite"),
            () => model.SelectedProvider, () => new() { ["agent"] = "env", ["preset"] = world.PresetId,
                ["chat"] = world.ChatId, ["room"] = world.ChatId }, _ => { });
        await new EnvAgent(world, session).Run("Update facts", false, CancellationToken.None);
        Assert.AreEqual("Updated phase", world.State.GetString("phase"));
        Assert.AreEqual("Established fact", new RoomFacts(world).Entries().Single().Body);
    }

    [TestMethod]
    public void WorldCalendarFollowsLocalDaysAndPreservesLegacyTimeline()
    {
        var today = new DateOnly(2026, 11, 21);
        var tomorrow = today.AddDays(1);
        var scenario = new DateOnly(2040, 2, 29);
        var config = Workspace.Default();
        var state = new JsonObject { ["sim_date"] = "2040-02-29" };

        Assert.AreEqual(today, WorldCalendar.Date(config, state, today));
        WorldCalendar.Set(config, state, scenario.AddDays(1), today);
        Assert.AreEqual(scenario.AddDays(1), WorldCalendar.Date(config, state, today));
        Assert.AreEqual(tomorrow, WorldCalendar.Date(config, state, tomorrow));

        config.Remove("date_mode");
        Assert.AreEqual(scenario, WorldCalendar.Date(config, state, tomorrow));
        WorldCalendar.Configure(config, WorldCalendar.Plugin, today);
        Assert.AreEqual(today, WorldCalendar.Date(config, new(), tomorrow));
        Assert.AreEqual(scenario, WorldCalendar.Date(config, state, tomorrow));
    }

    [TestMethod]
    public async Task PresetAndWorldSkillsConfigureAndManuallySetTheRoomDate()
    {
        var world = NewWorld();
        var presetModel = Fixture(round => round == 0
            ? Assistant(Call("exec", PresetScript.Edit("doc.date_mode = 'plugin'; doc.sim_date = '2032-02-29';")))
            : new JsonObject { ["content"] = "Date source saved." });
        using var preset = TestAgentSession.Open("preset", Path.Combine(world.ChatRoot, "calendar-preset.sqlite"), presetModel, _ => { });
        await new PresetAgent(world, preset).Run("Use a plugin calendar starting 2032-02-29.", CancellationToken.None);
        Assert.AreEqual("2032-02-29", world.WorldDate);

        var requests = new List<JsonObject>();
        var envModel = Fixture(round => round switch
        {
            0 => Assistant(Call("set_date", new() { ["date"] = "2032-02-30" })),
            1 => Assistant(Call("set_date", new() { ["date"] = "2032-03-01" })),
            _ => new JsonObject { ["content"] = "Date set." }
        }, requests.Add);
        using var env = TestAgentSession.Open("env", Path.Combine(world.ChatRoot, "calendar-env.sqlite"), envModel, _ => { });
        await new EnvAgent(world, env).Run("Manually set the date to 2032-03-01.", false, CancellationToken.None);
        StringAssert.Contains(JsonValues.Serialize(requests[1]), "Provide a date in YYYY-MM-DD format.");
        Assert.AreEqual("2032-03-01", world.WorldDate);
        var loaded = new Workspace(world.Root);
        loaded.Select(world.PresetId, world.ChatId);
        Assert.AreEqual("2032-03-01", loaded.WorldDate);
        loaded.Select(world.PresetId, null);
        Assert.AreEqual("2032-02-29", loaded.WorldDate);
    }

    [TestMethod]
    public async Task PresetPromptAndConversationSurviveReload()
    {
        var world = NewWorld();
        var model = Fixture(round => round == 0
            ? Assistant(Call("exec", PresetScript.Edit("doc.instructions = 'Date: {date}';", store: "template")))
            : new JsonObject { ["content"] = "Saved." });
        using var session = TestAgentSession.Open("preset", Path.Combine(world.ChatRoot, "preset-test.sqlite"), model, _ => { });
        await new PresetAgent(world, session).Run("Set prompt", CancellationToken.None);
        var loaded = new Workspace(world.Root);
        loaded.Select(world.PresetId, world.ChatId);
        Assert.AreEqual("Date: {date}", loaded.AgentPrompt("chat"));
        Assert.AreEqual(world.ChatId, loaded.ChatId);
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task PresetAgentCanUpdateALegacyEnsembleWithAnExplicitPlayerAndDebugGroup(bool debugGroup)
    {
        var world = NewWorld();
        var config = (JsonObject)world.Config.DeepClone();
        config["chat_mode"] = "ensemble";
        config["setup_status"] = "complete";
        config["ensemble"] = JsonValues.ParseObject("""
            {"direct_messages_in_story":true,"agents":[{"id":"lead","name":"Lead"},
              {"id":"ada","name":"Ada"},{"id":"bryn","name":"Bryn"}],
             "groups":[{"id":"places","name":"Places","singleThreaded":true}],
             "chats":[{"name":"Observatory","group":"places","members":["lead","ada","bryn"]}]}
            """);
        world.CommitConfig(config);
        var update = JsonValues.ParseObject("""
            {"mode":"ensemble","search_enabled":false,"ensemble":{
              "direct_messages_in_story":true,"player":{"id":"lead","name":"Lead"},
              "agents":[{"id":"ada","name":"Ada"},{"id":"bryn","name":"Bryn"}],
              "groups":[{"id":"places","name":"Places","singleThreaded":true}],
              "chats":[{"name":"Observatory","group":"places","members":["lead","ada","bryn"]}],
              "loading_messages":["A lantern swings beside the door."],"private_chat_group":null}}
            """);
        if (debugGroup) update.GetObject("ensemble")["private_chat_group"] = new JsonObject
            { ["name"] = "Character debugging", ["prompt"] = "The player sends out-of-character system messages." };
        var requests = new List<JsonObject>();
        var model = Fixture(round => round switch
        {
            0 => Assistant(Call("exec", PresetScript.Edit("doc.chat_mode = input.mode; doc.ensemble = input.ensemble; doc.search_enabled = input.search_enabled;", update))),
            1 => Assistant(Call("exec", PresetScript.Edit("doc.copilot = {enabled:true};"))),
            _ => new JsonObject { ["content"] = "Saved." }
        }, requests.Add);
        using var session = TestAgentSession.Open("preset", Path.Combine(world.ChatRoot, "ensemble-update.sqlite"), model, _ => { });
        await new PresetAgent(world, session).Run("Use Lead as my playable character.", CancellationToken.None);
        var result = requests[1].GetArray("messages").Single(item => item.GetString("name") == "exec" && item.GetString("role") == "tool");
        Assert.IsTrue(JsonValues.ParseObject(result.GetString("content")).GetBoolean("staged"), result.GetString("content"));

        var reloaded = new Workspace(world.Root);
        reloaded.Select(world.PresetId, null);
        var template = reloaded.Config.GetObject("ensemble");
        Assert.IsTrue(template.ContainsKey("private_chat_group"));
        Assert.IsFalse(template.ContainsKey("direct_messages_in_story"));
        Assert.AreEqual(debugGroup, template["private_chat_group"] is JsonObject);
        Assert.IsTrue(reloaded.CopilotEnabled);
        var room = new EnsembleConversation(reloaded);
        Assert.AreEqual("lead", room.PlayerId);
        CollectionAssert.AreEqual(new[] { "ada", "bryn" }, room.Agents.Select(agent => agent.GetString("id")).ToArray());
        var scene = room.List().Single(chat => chat.GetString("name") == "Observatory");
        Assert.IsFalse(scene.GetBoolean("player_joined"), "Listing the player as a member does not join a physical scene.");
        Assert.AreEqual(debugGroup ? 2 : 0, room.List().Count(chat => chat.GetString("private_participant").Length > 0));

        update.GetObject("ensemble").Remove("private_chat_group");
        update.GetObject("ensemble").Remove("player");
        PresetDesign.SetExperience(reloaded.Config, update, () => true);
        Assert.IsTrue(reloaded.Config.GetObject("ensemble").ContainsKey("private_chat_group"));
        Assert.AreEqual(debugGroup, reloaded.Config.GetObject("ensemble")["private_chat_group"] is JsonObject);
        Assert.AreEqual("lead", reloaded.Config.GetObject("ensemble").GetObject("player").GetString("id"));
    }

    [TestMethod]
    public void InitialEnsembleAuthoringAssignsCanonicalIdsAndEditsPreserveReferences()
    {
        var config = new JsonObject { ["setup_status"] = "draft" };
        var arguments = JsonValues.ParseObject("""
            {"mode":"ensemble","search_enabled":false,"ensemble":{
              "agents":[{"id":"ada","name":"Ada"},{"id":"bryn","name":"Bryn"}],
              "groups":[{"id":"scenes","name":"Scenes","singleThreaded":true}],
              "chats":[{"id":"observatory","name":"Observatory","group":"scenes","members":["ada","bryn"]}]}}
            """);
        var receipt = PresetDesign.SetExperience(config, arguments, () => false);
        var id = receipt.GetArray("chats").Single().GetString("id");
        Assert.IsTrue(WorkspaceIds.IsValid(id));
        var original = config.GetObject("ensemble").GetArray("chats").Single();
        Assert.AreEqual(id, original.GetString("id"));
        CollectionAssert.AreEqual(new[] { "ada", "bryn" }, original.GetArray("members").Select(item => JsonValues.GetText(item)).ToArray());
        var before = config.DeepClone();
        Assert.ThrowsExactly<ArgumentException>(() => PresetDesign.SetExperience(config, arguments, () => true));
        Assert.IsTrue(JsonNode.DeepEquals(before, config));
        var scene = arguments.GetObject("ensemble").GetArray("chats").Single()!.AsObject();
        scene["id"] = id;
        scene["name"] = "East observatory";
        PresetDesign.SetExperience(config, arguments, () => true);
        Assert.AreEqual(id, config.GetObject("ensemble").GetArray("chats").Single().GetString("id"));
        Assert.ThrowsExactly<ArgumentException>(() => WorkspaceIds.Require("observatory"));
    }

    [TestMethod]
    public void EditingAnEnsembleRevalidatesTheExistingPlayerAgainstTheProposedCast()
    {
        var config = JsonValues.ParseObject("""
            {"chat_mode":"ensemble","setup_status":"complete","ensemble":{
              "player":{"id":"lead","name":"Lead"},"private_chat_group":null}}
            """);
        var update = JsonValues.ParseObject("""
            {"mode":"ensemble","search_enabled":false,"ensemble":{
              "agents":[{"id":"ada","name":"Ada"},{"id":"lead","name":"Lead"}],
              "groups":[{"id":"scenes","name":"Scenes","singleThreaded":false}],
              "chats":[{"name":"Observatory","group":"scenes","members":["ada"]}]}}
            """);
        var before = config.DeepClone();
        var error = Assert.ThrowsExactly<ArgumentException>(() => PresetDesign.SetExperience(config, update, () => true));
        StringAssert.Contains(error.Message, "player");
        Assert.IsTrue(JsonNode.DeepEquals(before, config));
    }

    [TestMethod]
    [DataRow("character", "ensemble")]
    [DataRow("ensemble", "tabletop")]
    public async Task ExistingPresetCannotConvertBetweenRegularAndEnsemble(string current, string requested)
    {
        var world = NewWorld();
        var config = (JsonObject)world.Config.DeepClone();
        config["chat_mode"] = current;
        config["setup_status"] = "complete";
        world.CommitConfig(config);
        var requests = new List<JsonObject>();
        var model = Fixture(round => round == 0 ? Assistant(Call("exec", PresetScript.Edit(
            "doc.chat_mode = input.mode; doc.search_enabled = true;", new() { ["mode"] = requested }))) : new JsonObject { ["content"] = "Create a new preset." },
            requests.Add);
        using var session = TestAgentSession.Open("preset", Path.Combine(world.ChatRoot, "mode-test.sqlite"), model, _ => { });
        await new PresetAgent(world, session).Run("Change the chat structure.", CancellationToken.None);
        Assert.AreEqual(current, world.Config.GetString("chat_mode"));
        var result = requests[1].GetArray("messages").Single(message => message.GetString("name") == "exec" && message.GetString("role") == "tool");
        StringAssert.Contains(result.GetString("content"), "Create a new preset to use the other format.");
    }

    [TestMethod]
    public async Task CompactionArchivesFullHistoryAndRetainsAnActiveRequest()
    {
        var world = NewWorld();
        var requests = new List<JsonObject>();
        var model = Fixture(round => new JsonObject { ["content"] = round == 0 ? "Preserved key: note/task. Continue the request." : "Done." },
            requests.Add, new("fixture", "Fixture", "openai", ProviderEndpoint.Parse("http://fixture.invalid")!, "", "fixture", BackgroundCompaction: false));
        using var session = TestAgentSession.Open("chat", Path.Combine(world.ChatRoot, "compact-test.sqlite"), model, _ => { });
        var original = new string('x', 330000);
        const string recent = "Recent but already covered by the checkpoint.";
        session.Restore(new JsonArray(new JsonObject { ["role"] = "user", ["content"] = original },
            new JsonObject { ["role"] = "assistant", ["content"] = recent }));
        await session.Run("Test", "Continue", CancellationToken.None);
        var archives = session.Db.ListEntries(new() { ["prefix"] = "_archive/history/" }).GetArray("entries");
        Assert.AreEqual(1, archives.Count);
        var archived = JsonValues.ParseObject(session.Db.Get(archives[0].GetString("key"))!).GetArray("history");
        CollectionAssert.AreEqual(new[] { original, recent, "Continue" }, archived.Select(item => item.GetString("content")).ToArray());
        CollectionAssert.AreEqual(new[] { "Continue", "Done." }, session.History.Select(item => item.GetString("content")).ToArray());
        var outgoing = requests.Last().GetArray("messages");
        CollectionAssert.AreEqual(new[] { "system", "system", "user", "user" }, outgoing.Select(item => item.GetString("role")).ToArray());
        Assert.AreEqual("Continue", outgoing[3].GetString("content"));
        StringAssert.Contains(CheckpointData(outgoing), "Preserved key: note/task.");
        Assert.AreEqual(ContextCheckpoint.ReadbackReminder, outgoing[1].GetString("content"));
        Assert.IsTrue(session.Summary.Contains("note/task", StringComparison.Ordinal));
    }

    private static bool IsCheckpointRequest(JsonArray messages) => messages.Skip(1).Any(message =>
        message.GetString("role") == "system" &&
        message.GetString("content").StartsWith("Write a continuation checkpoint", StringComparison.Ordinal));

    private static string CheckpointData(JsonArray messages) => messages.Single(message =>
        message.GetString("role") == "user" && message.GetString("content").StartsWith(ContextCheckpoint.SummaryLabel, StringComparison.Ordinal))
        .GetString("content");

    private static int ReadbackReminders(JsonArray messages) => messages.Count(message =>
        message.GetString("role") == "system" && message.GetString("content") == ContextCheckpoint.ReadbackReminder);

    private static string IndexRow(string key, string when) => JsonValues.Serialize(new JsonObject { ["key"] = key, ["when"] = when });

    [TestMethod]
    [DataRow("notes/inspection-label", "Label J19 is bolted to the brass rack. Deliver it to the upper plumb gallery.", 9)]
    [DataRow("notes/bridge-route", "Reach the inspection box by the west steps of the bridge.", 1)]
    public async Task PostCheckpointAgentCanReadItsOwnIndexedNoteWithoutSeeingAnotherRolesMemory(string key, string fact, int revision)
    {
        const string otherKey = "notes/other-character";
        const string otherFact = "Other character's private amber-latch canary.";
        const string probe = "Where do I go to complete the inspection handoff?";
        var world = NewWorld();
        var path = Path.Combine(world.ChatRoot, "role-a", "chat.sqlite");
        var otherPath = Path.Combine(world.ChatRoot, "role-b", "chat.sqlite");
        var requests = new List<JsonObject>();
        var events = new List<JsonObject>();
        var provider = new Provider("fixture", "Fixture", "openai", ProviderEndpoint.Parse("http://fixture.invalid")!, "", "fixture",
            ContextWindow: 20000, MaxOutput: 1500, CompactAt: 5600, BackgroundCompaction: false);

        using (var other = TestAgentSession.Open("chat", otherPath, Fixture(_ => new() { ["content"] = "Recorded." }), _ => { }))
        {
            other.Db.Write(otherKey, otherFact);
            other.Receive("private-original", otherFact);
        }
        using (var original = TestAgentSession.Open("chat", path, Fixture(_ =>
        {
            var messages = requests[^1].GetArray("messages");
            if (!IsCheckpointRequest(messages)) return new() { ["content"] = "Continuing the scene." };
            var candidates = messages.Single(message => message.GetString("content").StartsWith(ContextCheckpoint.CandidateLabel, StringComparison.Ordinal));
            Assert.AreEqual("user", candidates.GetString("role"));
            CollectionAssert.AreEqual(new[] { key }, JsonNode.Parse(candidates.GetString("content")[ContextCheckpoint.CandidateLabel.Length..])!
                .AsArray().Select(item => item!.GetValue<string>()).ToArray());
            Assert.DoesNotContain(otherFact, JsonValues.Serialize(messages));
            return new() { ["content"] = "An inspection is pending.\r\n## Memory DB index\r\n" + string.Join('\n',
                IndexRow(key, "Read for the exact pending handoff details."), IndexRow(key, "Duplicate label."),
                IndexRow(otherKey, "Other character's private label."), IndexRow("notes/zero", "Empty write."),
                IndexRow("notes/whitespace", "Whitespace-only note."), IndexRow("notes/unknown", "Invented label."),
                IndexRow("_history/imported", "Internal state."), "{\"when\":\"Malformed entry without a key\"}",
                "{\"when\":\"Invalid surrogate\",\"key\":\"\\uD800\"}") };
        }, requests.Add, provider), events.Add))
        {
            for (var current = 0; current < revision; current++) original.Db.Write(key, fact, current);
            original.Db.Write("notes/zero", "");
            original.Db.Write("notes/whitespace", "\t\u2003\n");
            original.Receive("inspection-original", fact);
            var beforePath = Path.Combine(world.ChatRoot, "before-probe.sqlite");
            original.Db.SnapshotSession(beforePath);
            using (var before = TestAgentSession.Open("chat", beforePath, Fixture(_ => new()
            {
                ["content"] = requests[^1].GetArray("messages").Single(message => message.GetString("content") == fact).GetString("content")
            }, requests.Add, provider), _ => { }))
                Assert.AreEqual(fact, (await before.Run("Track the inspection.", probe, CancellationToken.None)).GetString("content"));

            original.Insert(new string('x', 26000), "assistant");
            await original.Run("Track the inspection.", "Move the story forward.", CancellationToken.None);
            Assert.HasCount(1, events.Where(item => item.GetString("kind") == "compacted").ToArray());
            Assert.DoesNotContain(fact, original.Summary);
            Assert.Contains(IndexRow(key, "Read for the exact pending handoff details."), original.Summary);
            foreach (var rejected in new[] { otherKey, "notes/zero", "notes/whitespace", "notes/unknown", "_history/imported", "Duplicate label" })
                Assert.DoesNotContain(rejected, original.Summary);
        }

        requests.Clear();
        events.Clear();
        using var reopened = TestAgentSession.Open("chat", path, Fixture(round => round switch
        {
            0 => Assistant(ReadNote( new() { ["key"] = key }), ReadNote( new() { ["key"] = otherKey }),
                SearchLibrary( new() { ["source"] = "history", ["query"] = "amber-latch" })),
            1 => new() { ["content"] = requests[^1].GetArray("messages").Where(message => message.GetString("role") == "tool")
                .Select(message => JsonValues.ParseObject(message.GetString("content"))).Single(item => item.GetString("key") == key).GetString("content") },
            _ => new() { ["content"] = "Hello." }
        }, requests.Add, provider), events.Add);
        Assert.AreEqual(fact, (await reopened.Run("Track the inspection.", probe, CancellationToken.None)).GetString("content"));
        var first = requests[0].GetArray("messages");
        Assert.AreEqual(1, ReadbackReminders(first));
        Assert.DoesNotContain(fact, JsonValues.Serialize(first));
        Assert.DoesNotContain(otherFact, JsonValues.Serialize(requests[1]));
        StringAssert.Contains(CheckpointData(first), key);
        var reads = requests[1].GetArray("messages").Where(item => item.GetString("role") == "tool").ToArray();
        Assert.IsTrue(reads.Any(item => item.GetString("content").Contains(fact, StringComparison.Ordinal)));
        Assert.IsTrue(reads.Any(item => item.GetString("content").Contains("entry not found", StringComparison.Ordinal)));

        events.Clear();
        reopened.Db.DeleteEntry(key, revision);
        Assert.AreEqual("Hello.", (await reopened.Run("Track the inspection.", "Say hello.", CancellationToken.None)).GetString("content"));
        Assert.HasCount(3, requests);
        var routine = requests[2].GetArray("messages");
        Assert.AreEqual(1, ReadbackReminders(routine));
        Assert.DoesNotContain("Memory DB index", CheckpointData(routine));
        Assert.IsFalse(events.Any(item => item.GetString("kind") == "tool_start"));
    }

    [TestMethod]
    [DataRow(6, true)]
    [DataRow(36, false)]
    public async Task CheckpointToolReadsCanContinueWhileTheyFitTheWindow(int readRounds, bool fillsWindow)
    {
        var requests = new List<JsonObject>();
        var calls = 0;
        var provider = new Provider("fixture", "Fixture", "openai", ProviderEndpoint.Parse("http://fixture.invalid")!, "", "fixture",
            ContextWindow: 24000, MaxOutput: 12000, CompactAt: 8000, BackgroundCompaction: false);
        var model = Fixture(_ =>
        {
            var body = requests[^1];
            var messages = body.GetArray("messages");
            if (!IsCheckpointRequest(messages)) return new() { ["content"] = "Normal answer." };
            CollectionAssert.AreEquivalent(new[] { "exec", "reset" }, body.GetArray("tools")
                .Select(tool => tool.GetObject("function").GetString("name")).ToArray());
            var exec = body.GetArray("tools").Select(tool => tool.GetObject("function"))
                .Single(tool => tool.GetString("name") == CodeMode.Name);
            CollectionAssert.AreEqual(new[] { "code" }, exec.GetObject("parameters").GetObject("properties")
                .Select(property => property.Key).ToArray());
            CollectionAssert.AreEquivalent(Array.Empty<string>(),
                ExtensionTestFixtures.CodeCatalog(body).GetArray(AgentLibrary.Name).Select(item => JsonValues.GetText(item)).ToArray());
            Assert.IsLessThanOrEqualTo(provider.ContextWindow, ContextBudget.Estimate(body) + body.GetInt32("max_tokens"));
            const string finishInstruction = "Write the final checkpoint";
            if (!fillsWindow || calls < readRounds)
                Assert.DoesNotContain(finishInstruction, messages[^1].GetString("content"));
            var results = messages.Where(message => message.GetString("role") == "tool" &&
                message.GetString("name") != AgentSkill.Turn.Activate).ToArray();
            if (calls == 1)
            {
                Assert.HasCount(4, results);
                Assert.AreEqual(2400, JsonValues.ParseObject(results[0].GetString("content")).GetString("content").Length);
                var listing = results[1].GetString("content");
                var entries = JsonValues.ParseObject(listing)["entries"];
                Assert.IsInstanceOfType<JsonArray>(entries, listing);
                CollectionAssert.AreEquivalent(Enumerable.Range(0, 9).Select(index => $"note/{index:D2}").ToArray(),
                    ((JsonArray)entries).Select(entry => entry.GetString("key")).ToArray());
            }
            if (calls == readRounds)
            {
                if (fillsWindow)
                {
                    StringAssert.Contains(results[^1].GetString("content"), "Result shortened");
                    StringAssert.Contains(messages[^1].GetString("content"), finishInstruction);
                }
                Assert.HasCount(readRounds + 3, results);
                return new() { ["content"] = "The green lantern was recorded." };
            }

            return calls++ switch
            {
                0 => Assistant(ReadNote( new() { ["key"] = "note/00", ["length"] = 2400 }),
                    // A checkpoint must return its read even if a model sends the normal exec soft-wait hint.
                    ListNotes(new() { ["prefix"] = "note/", ["limit"] = 9 }, fillsWindow ? CodeMode.MinTimeoutSeconds : null),
                    ReadNote( new() { ["key"] = "note/01" }), ReadNote( new() { ["key"] = "note/02" })),
                5 when fillsWindow => Assistant(ReadNote( new() { ["key"] = "large", ["length"] = 64000 })),
                _ => Assistant(ReadNote( new() { ["key"] = "note/01" }))
            };
        }, requests.Add, provider);
        using var session = TestAgentSession.Open("preset", Path.Combine(NewWorld().ChatRoot, "checkpoint-window.sqlite"), model, _ => { });
        session.Restore(new JsonArray(new JsonObject { ["role"] = "user", ["content"] = new string('x', 27000) }));
        for (var i = 0; i < 9; i++) session.Db.Write($"note/{i:D2}", i == 0 ? new string('n', 2400) : "Short note");
        session.Db.Write("large", new string('光', 32000));
        var reply = await session.Run("Preset task", "Continue", CancellationToken.None);
        Assert.AreEqual("Normal answer.", reply.GetString("content"));
        Assert.AreEqual(readRounds, calls);
        StringAssert.Contains(session.Summary, "green lantern");
    }

    [TestMethod]
    public async Task LegacyInvalidCheckpointsRecoverAndRepeatedInvalidOutputLeavesHistoryIntact()
    {
        var path = Path.Combine(NewWorld().ChatRoot, "checkpoint-recovery.sqlite");
        var latest = "_archive/history/fixture-new";
        var earlier = "_archive/history/fixture-old";
        var original = new string('q', 15600);
        using (var db = new MemoryDb(path))
        {
            db.WriteInternal((earlier, """{"previous_summary":"The lantern is green."}"""),
                (latest, JsonValues.Serialize(new JsonObject { ["previous_summary"] = ContextCheckpoint.WithArchive("<tool_call>", earlier) })),
                ("_context/summary", ContextCheckpoint.WithArchive("<｜DSML｜ calls>", latest)),
                ("_context/history", JsonValues.Serialize(new JsonArray(new JsonObject { ["role"] = "user", ["content"] = original }))));
        }
        var requests = new List<JsonObject>();
        var attempts = 0;
        var provider = new Provider("fixture", "Fixture", "openai", ProviderEndpoint.Parse("http://fixture.invalid")!, "", "fixture",
            ContextWindow: 18000, MaxOutput: 8000, CompactAt: 4000, BackgroundCompaction: false);
        var model = Fixture(_ =>
        {
            var messages = requests[^1].GetArray("messages");
            var summary = CheckpointData(messages);
            StringAssert.Contains(summary, "The lantern is green.");
            StringAssert.Contains(summary, latest);
            Assert.DoesNotContain("DSML", summary);
            Assert.AreEqual(IsCheckpointRequest(messages) ? 0 : 1, ReadbackReminders(messages));
            if (!IsCheckpointRequest(messages)) return new() { ["content"] = "Normal answer." };
            attempts++;
            return new() { ["content"] = attempts == 1 ? "<｜DSML｜ calls>" : "A partial checkpoint." };
        }, requests.Add, provider, finishReason: round => round == 1 ? "length" : "stop");
        using var session = TestAgentSession.Open("preset", path, model, _ => { });
        await session.Run("Preset task", "Continue", CancellationToken.None);
        await session.Run("Preset task", new string('y', 3000), CancellationToken.None);
        Assert.AreEqual(2, attempts);
        Assert.HasCount(4, requests);
        StringAssert.Contains(requests[1].GetArray("messages").Last(message => message.GetString("role") == "system").GetString("content"),
            "The previous attempt did not complete.");
        StringAssert.Contains(session.Summary, "The lantern is green.");
        Assert.IsTrue(session.History.Any(message => message.GetString("content") == original));
    }

    [TestMethod]
    public async Task CheckpointForkKeepsTheModelPrefixAndReadsMemoryWithoutExecutingParentTools()
    {
        var world = NewWorld();
        var requests = new List<JsonObject>();
        var provider = new Provider("fixture", "Fixture", "openai", ProviderEndpoint.Parse("http://fixture.invalid")!, "", "session-model",
            ContextWindow: 18000, MaxOutput: 1000, CompactAt: 5200, BackgroundCompaction: false);
        var checkpointTurns = 0;
        var fixture = Fixture(_ =>
        {
            var messages = requests[^1].GetArray("messages");
            if (!IsCheckpointRequest(messages)) return new() { ["content"] = "Normal reply." };
            if (checkpointTurns++ == 0)
                return Assistant(ReadNote( new() { ["key"] = "note/current" }),
                    WriteNote( new() { ["key"] = "note/forbidden", ["content"] = "must not persist" }),
                    Call("exec", new() { ["code"] = "return await api.Ripgrep.replace({asset:await api.Storage.getLibrary('memory'),pattern:'confirmed',replacement:'modified'});" }));
            var outputs = messages.Where(message => message.GetString("role") == "tool" &&
                message.GetString("name") != AgentSkill.Turn.Activate).ToArray();
            StringAssert.Contains(outputs[0].GetString("content"), "confirmed project state");
            Assert.IsFalse(ExtensionTestFixtures.OffersInBody(requests[^1], "dbWrite"));
            StringAssert.Contains(outputs[1].GetString("content"), "api.Library.transform is not a function");
            StringAssert.Contains(outputs[2].GetString("content"), "access_denied");
            return new() { ["content"] = "Use note/current for the confirmed project state." };
        }, requests.Add, provider);
        using var session = TestAgentSession.Open("preset", Path.Combine(world.ChatRoot, "checkpoint-branch.sqlite"), fixture, _ => { });
        session.Db.Write("note/current", "confirmed project state");
        var skill = new AgentSkill("FixtureTask", "Execute work.", new JsonArray(Tools.Define("modifyWorld", "Change state.")),
            (_, _, _) => throw new AssertFailedException("Checkpoint executed a parent tool."), Required: true);
        var original = "Original instructions from the user. " + new string('x', 11500);
        await session.Run("Preset task.", original, skill, CancellationToken.None);
        session.Db.Write("_context/db-watches", "{\"note/current\":0}", internalWrite: true);
        await session.Run("Preset task.", "Continue. " + new string('y', 4800), skill, CancellationToken.None);

        Assert.AreEqual(2, checkpointTurns);
        var initial = requests[0].GetArray("messages");
        var branch = requests[1].GetArray("messages");
        CollectionAssert.AreEqual(initial.Select(JsonValues.Serialize).ToArray(), branch.Take(initial.Count).Select(JsonValues.Serialize).ToArray());
        Assert.IsFalse(branch.Any(message => message.GetString("content").StartsWith("Watched DB entry note/current", StringComparison.Ordinal)));
        Assert.AreEqual("session-model", requests[1].GetString("model"));
        CollectionAssert.AreEquivalent(Array.Empty<string>(),
            ExtensionTestFixtures.CodeCatalog(requests[1]).GetArray(AgentLibrary.Name).Select(item => JsonValues.GetText(item)).ToArray());
        Assert.IsNull(session.Db.Get("note/forbidden"));
        Assert.IsFalse(session.History.Any(message => message.GetString("content").Contains("Write a continuation checkpoint", StringComparison.Ordinal)));
        StringAssert.Contains(session.Summary, "note/current");
    }

    [TestMethod]
    public async Task SearchReferenceStaysTransientAndInstructionChangesKeepThePreviousPrefix()
    {
        var world = NewWorld();
        var requests = new List<JsonObject>();
        var model = Fixture(_ => new JsonObject { ["content"] = "Done." }, inspect: requests.Add);
        using var session = TestAgentSession.Open("chat", Path.Combine(world.ChatRoot, "search-test.sqlite"), model, _ => { });
        var reference = "Recent chat: " + new string('x', 2400);
        var oldSkill = new AgentSkill("Research", "Find facts.", new(),
            (_, _, _) => Task.FromResult<JsonNode?>(null), Required: true, Important: "Policy one.");
        var newSkill = new AgentSkill("Research", "Find facts.", new JsonArray(Tools.Define("researchNew", "Find sources.")),
            (_, _, _) => Task.FromResult<JsonNode?>(null), Required: true, Important: "Policy two.");

        await session.Run("Old instructions.", "Search first", oldSkill, CancellationToken.None, reference: reference);
        await session.Run("New instructions.", "Search again", newSkill, CancellationToken.None, reference: reference);

        var first = requests[0].GetArray("messages");
        var second = requests[1].GetArray("messages");
        Assert.AreEqual(first[0].GetString("content"), second[0].GetString("content"));
        Assert.AreEqual("Search first", second[1].GetString("content"));
        var delta = second.First(message => message.GetString("content").StartsWith("Session configuration update.", StringComparison.Ordinal));
        Assert.AreEqual("system", delta.GetString("role"));
        StringAssert.Contains(delta.GetString("content"), "New instructions.");
        StringAssert.Contains(delta.GetString("content"), "Policy two.");
        StringAssert.Contains(delta.GetString("content"), "Tool updated: exec");
        Assert.IsTrue(ExtensionTestFixtures.OffersInBody(requests[1], "researchNew"));
        Assert.IsFalse(ExtensionTestFixtures.OffersInBody(requests[1], "researchOld"));
        Assert.AreEqual(1, second.Count(message => message.GetString("content") == reference));
        Assert.IsFalse(session.History.Any(message => message.GetString("content") == reference));
    }

    [TestMethod]
    public async Task HistoryToolsRecallOriginalTextAfterCompactionAndStayInSession()
    {
        var world = NewWorld();
        var path = Path.Combine(world.ChatRoot, "history-test.sqlite");
        var original = "Keep the lantern green 🟢. " + new string('x', 370000);
        var events = new List<JsonObject>();
        using (var initial = TestAgentSession.Open("chat", path,
            Fixture(round => new JsonObject { ["content"] = round == 0 ? "Compressed summary." : "Done." }), events.Add))
        {
            await initial.Run("Test", original, CancellationToken.None);
            Assert.IsFalse(initial.History.Any(item => item.GetString("content") == original));
        }

        var recallRequests = new List<JsonObject>();
        string LastTool() => recallRequests[^1].GetArray("messages").Last(e => e.GetString("role") == "tool").GetString("content");
        string MessageId()
        {
            var text = LastTool(); var matches = JsonValues.ParseObject(text).GetArray("matches");
            Assert.IsNotEmpty(matches, text);
            return matches[0].GetString("id");
        }

        using var resumed = TestAgentSession.Open("chat", path, Fixture(round => round switch
        {
            0 => Assistant(SearchLibrary( new() { ["source"] = "history", ["query"] = "lantern green" })),
            1 => Assistant(ReadHistory( new() { ["id"] = MessageId(), ["length"] = 25 })),
            _ => new JsonObject { ["content"] = "Recovered." }
        }, recallRequests.Add), events.Add);
        await resumed.Run("Test", "Recall the color", CancellationToken.None);
        var recalled = JsonValues.ParseObject(LastTool());
        Assert.AreEqual(original[..25], recalled.GetString("content"));
        Assert.AreEqual(original.Length, recalled.GetInt32("total_chars"));
        Assert.AreEqual(25, recalled.GetInt32("next_offset"));

        using var other = TestAgentSession.Open("env", Path.Combine(world.ChatRoot, "separate-history-test.sqlite"), Fixture(round => round == 0
            ? Assistant(SearchLibrary( new() { ["source"] = "history", ["query"] = "lantern green" })) : new JsonObject { ["content"] = "No match." }, recallRequests.Add), events.Add);
        await other.Run("Test", "Find a lantern", CancellationToken.None);
        Assert.AreEqual(0, JsonValues.ParseObject(LastTool()).GetArray("matches").Count);
    }

    [TestMethod]
    public async Task OwnHistoryAndRetainedResultsSurviveChangingTheSearchMode()
    {
        var world = new Workspace(NewRoot());
        var preset = world.InitialPreset().Id;
        world.UsePreset(preset);
        LibraryProjectionFixture.EditKnowledge(new PresetKnowledge(world.Root, preset), seed => seed.Put(
            KnowledgeLibrary.Store, WorkspaceIds.New(),
            new JsonObject { ["title"] = "Harbor dispatch", ["category"] = "Dispatches", ["body"] = "The dock opens at dawn." }));
        world.Select(preset, null);
        const string original = "Search mode fixture: amber lantern.";
        var requests = new List<JsonObject>();
        var probe = Call("exec", new() { ["code"] = """
            const history = await api.Storage.getLibrary("history");
            const knowledge = await api.Storage.getLibrary("knowledge");
            const prior = await api.Ripgrep.search({asset:history,stores:["messages"],pattern:"amber lantern",limit:3});
            const found = await api.Ripgrep.search({asset:knowledge,stores:["entries"],pattern:"opens at dawn",limit:3});
            await using messages = await api.Library.read(history);
            await using room = await api.Library.read(knowledge);
            const message = await messages.get(prior.matches[0].store, prior.matches[0].key);
            const entry = await room.get(found.matches[0].store, found.matches[0].key);
            return {message:message.content, title:entry.title, body:entry.body};
            """ });
        var model = Fixture(round => round switch
        {
            0 => new JsonObject { ["content"] = "Stored." },
            1 or 3 => Assistant(probe.DeepClone().AsObject()),
            _ => new JsonObject { ["content"] = "Recalled." }
        }, requests.Add);
        await using var plugins = new PluginRuntime(world.Root, model.Port, _ => { }, (_, _, _, _, _) => throw new NotSupportedException());
        plugins.Load();
        var factory = new AgentSession.Factory(model.Port, plugins, Path.Combine(world.Root, "attachments"), () => "", () => world);
        using var session = factory.Open(AgentTemplate.BuiltIn("chat"), Path.Combine(world.ChatRoot, "search-mode-history.sqlite"),
            () => model.SelectedProvider, () => new() { ["agent"] = "chat", ["preset"] = world.PresetId,
                ["chat"] = world.ChatId, ["room"] = world.ChatId }, _ => { });
        var web = new PageSource(model.Port, null, () => new());
        var chat = new ChatAgent(world, session, web);
        world.Config["search_enabled"] = true;
        await chat.Run(original, default);
        var firstPrompt = requests[0].GetArray("messages")[0].GetString("content");
        StringAssert.Contains(firstPrompt, "Save useful notes when the task permits edits.");
        StringAssert.Contains(firstPrompt, "For room evidence, use relevant authorized sources: api.Storage.getLibrary(\"knowledge\")");
        var legacyId = WorkspaceIds.New();
        session.Db.WriteInternal(("_archive/public/tool/" + legacyId, "legacy retained result"));
        var archive = session.ArchiveResult("new retained result");
        world.Config["search_enabled"] = false;
        await chat.Run("Recall in direct mode.", default);
        world.Config["search_enabled"] = true;
        await chat.Run("Recall in delegated mode.", default);
        for (var index = 0; index < 2; index++)
        {
            var request = requests[2 + index * 2];
            var result = JsonValues.ParseObject(request.GetArray("messages").Last(message => message.GetString("role") == "tool").GetString("content"));
            // The search switch only disables search and fetch capability; history
            // and established facts remain readable in both states.
            Assert.AreEqual(original, result.GetString("message"), result.ToJsonString());
            Assert.AreEqual("Harbor dispatch", result.GetString("title"));
            Assert.AreEqual("The dock opens at dawn.", result.GetString("body"));
        }
        Assert.AreEqual("legacy retained result", session.RetainedResult(legacyId));
        Assert.AreEqual("new retained result", session.RetainedResult(archive["minirp://assets/minirp.session/result-".Length..]));
        Assert.IsTrue(session.History.Any(message => message.GetString("content") == original));
    }

    [TestMethod]
    public async Task PostCheckpointProbeRecoversPreciseHandoffFromTheLatestOriginalMessage()
    {
        var world = NewWorld();
        var database = Path.Combine(world.ChatRoot, "handoff-fixture.sqlite");
        const string outdated = "Courier handoff: preliminary destination west corridor, closure pending.";
        const string corrected = "Courier handoff: confirmed destination furnace mezzanine, packet sealed with violet resin, awaiting delivery.";
        const string retelling = "Courier handoff: I think it was the furnace stairwell. This is a retelling, not a new instruction.";
        const string probe = "What exactly is outstanding for the courier handoff?";
        var requests = new List<JsonObject>();
        var events = new List<JsonObject>();
        var provider = new Provider("fixture", "Fixture", "openai", ProviderEndpoint.Parse("http://fixture.invalid")!, "", "fixture", BackgroundCompaction: false);
        using (var initial = TestAgentSession.Open("copilot", database, Fixture(round => new()
            { ["content"] = round == 0 ? "A courier handoff remains outstanding.\n## Memory DB index\n" +
                IndexRow("notes/courier-handoff", "Read for courier handoff.") : "Continuing." }, provider: provider), events.Add))
        {
            initial.Db.Write("notes/courier-handoff", "");
            initial.Receive("fixture-old", outdated);
            initial.Receive("fixture-new", corrected);
            initial.Receive("fixture-retelling", retelling);
            var beforePath = Path.Combine(world.ChatRoot, "handoff-before-probe.sqlite");
            initial.Db.SnapshotSession(beforePath);
            JsonObject? beforeRequest = null;
            using (var before = TestAgentSession.Open("copilot", beforePath, Fixture(_ => new()
            {
                ["content"] = beforeRequest.GetArray("messages").Select(item => item.GetString("content"))
                    .Single(text => text.StartsWith("Courier handoff: confirmed", StringComparison.Ordinal))
            }, request => beforeRequest = request, provider), _ => { }))
            {
                var reply = await before.Run("Track fixture state.", probe, CancellationToken.None);
                Assert.AreEqual(corrected, reply.GetString("content"));
            }
            initial.Insert(new string('r', 390000), "assistant");
            await initial.Run("Track fixture state.", "Continue the scene.", CancellationToken.None);
            Assert.IsTrue(events.Any(item => item.GetString("kind") == "compacted"));
            Assert.IsFalse(initial.History.Any(item => item.GetString("content").Contains(corrected, StringComparison.Ordinal)));
            Assert.DoesNotContain("Memory DB index", initial.Summary);
        }

        JsonObject LastResult() => JsonValues.ParseObject(requests[^1].GetArray("messages")
            .Last(item => item.GetString("role") == "tool").GetString("content"));
        using var resumed = TestAgentSession.Open("copilot", database, Fixture(round => round switch
        {
            0 => Assistant(SearchLibrary( new() { ["source"] = "memory", ["query"] = "Courier handoff", ["prefix"] = "notes/" })),
            1 => Assistant(SearchLibrary( new() { ["source"] = "history", ["query"] = "Courier handoff:", ["limit"] = 3 })),
            2 => Assistant(ReadHistory( new() { ["id"] = LastResult().GetArray("matches")
                .Single(item => item.GetString("snippet").Contains("confirmed", StringComparison.Ordinal)).GetString("id") })),
            _ => new JsonObject { ["content"] = LastResult().GetString("content") }
        }, requests.Add, provider), events.Add);
        Assert.AreEqual(corrected, (await resumed.Run("Track fixture state.", probe, CancellationToken.None)).GetString("content"));
        Assert.AreEqual(1, ReadbackReminders(requests[0].GetArray("messages")));
        Assert.DoesNotContain("furnace mezzanine", JsonValues.Serialize(requests[0]));
        Assert.DoesNotContain("violet resin", JsonValues.Serialize(requests[0]));
        var outputs = requests[^1].GetArray("messages").Where(e => e.GetString("role") == "tool").ToArray();
        Assert.HasCount(0, JsonValues.ParseObject(outputs[^3].GetString("content")).GetArray("matches"));
        var hits = JsonValues.ParseObject(outputs[^2].GetString("content")).GetArray("matches");
        Assert.IsTrue(hits.Any(hit => hit.GetString("snippet").Contains(retelling, StringComparison.Ordinal)));
        Assert.IsTrue(hits.Any(hit => hit.GetString("snippet").Contains(corrected, StringComparison.Ordinal)));
        Assert.IsTrue(hits.Any(hit => hit.GetString("snippet").Contains(outdated, StringComparison.Ordinal)));
        Assert.AreEqual(corrected, LastResult().GetString("content"));
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task AnExpandingCheckpointLeavesTheOriginalPromptIntact(bool background)
    {
        using var db = new MemoryDb(":memory:");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var events = new List<JsonObject>();
        using var compactor = new ContextCompactor(db, "preset", (_, _) => throw new AssertFailedException("History was archived."), events.Add);
        var provider = new Provider("fixture", "Fixture", "openai", ProviderEndpoint.Parse("http://fixture.invalid")!, "", "fixture",
            ContextWindow: 2_048, CompactAtPercent: 60, BackgroundCompaction: background, BackgroundCompactAtPercent: 50);
        var model = new ModelClient(new HostPort(_ => { }), () => provider);
        var budget = new ContextBudget(provider);
        var stored = new JsonObject { ["role"] = "user", ["content"] = new string('x', 1250) };
        var input = new JsonObject { ["role"] = "user", ["content"] = "Continue." };
        var history = new JsonArray(stored, input);
        var verbose = new string('y', 1350);
        int Cost(JsonObject message) => message.GetString("content").Length;
        Task<string> Compact(bool prepareOnly = false) => compactor.Compact(model, history, "", "", budget,
            (items, summary, _) => items.OfType<JsonObject>().Sum(Cost) + summary.Length,
            background ? [] : [input], _ => true, (_, _) => Assert.Fail("An expanding checkpoint was applied."),
            (items, _) => items, (_, _, _) => Task.FromResult(verbose), timeout.Token, prepareOnly);

        if (background)
        {
            await Compact(prepareOnly: true);
            while (db.Get("_context/prepared-compaction") is null) await Task.Delay(10, timeout.Token);
        }

        Assert.AreEqual("", await Compact());
        Assert.AreEqual(2, history.Count);
        Assert.AreSame(stored, history[0]);
        Assert.IsTrue(events.Single(item => item.GetString("kind") == "context_trace" && !item.GetBoolean("running"))
            .GetBoolean("compaction_failed"));
        if (background) Assert.AreEqual("{}", db.Get("_context/prepared-compaction"));
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task ResponsesReservesItsMinimumOutputWithinTheContextWindow(bool useProviderOutputDefault)
    {
        var requests = new List<JsonObject>();
        HostPort? port = null;
        port = new(request =>
        {
            if (request.GetString("kind") != "http_request") return;
            requests.Add(JsonValues.ParseObject(request.GetString("body")));
            const string completed = """{"type":"response.completed","response":{"status":"completed","output":[{"type":"message","content":[{"type":"output_text","text":"Reply."}]}]}}""";
            port!.Reply(new() { ["id"] = request.GetString("id"), ["done"] = true, ["data"] = "data: " + completed + "\n\n" });
        });
        var provider = new Provider("fixture", "Fixture", "responses", ProviderEndpoint.Parse("http://fixture.invalid")!, "", "fixture",
            ContextWindow: 8000, MaxOutput: 1, BackgroundCompaction: false) { UseProviderOutputDefault = useProviderOutputDefault };
        var root = NewRoot();
        var instructions = new string('x', 9000);
        async Task Run(string database)
        {
            using var session = TestAgentSession.Open("preset", Path.Combine(root, database), new ModelClient(port, () => provider), _ => { });
            await session.Run(instructions, "Continue.", CancellationToken.None);
        }

        await Run("measure.sqlite");
        var minimum = ResponsesRequest.MinimumOutputTokens;
        Assert.AreEqual(useProviderOutputDefault ? null : minimum, requests[0]["max_output_tokens"]?.GetValue<int>());
        provider = provider with { ContextWindow = ContextBudget.Estimate(requests[0]) + minimum, MaxOutput = 8192 };
        await Run("fits.sqlite");
        Assert.AreEqual(useProviderOutputDefault ? null : minimum, requests[1]["max_output_tokens"]?.GetValue<int>());

        provider = provider with { ContextWindow = provider.ContextWindow - 1 };
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => Run("over-budget.sqlite"));
        Assert.HasCount(2, requests);
    }

    [TestMethod]
    public async Task BackgroundCheckpointSurvivesReloadAndKeepsMessagesAddedAfterItsCut()
    {
        var world = NewWorld();
        var path = Path.Combine(world.ChatRoot, "background-compaction.sqlite");
        var provider = new Provider("test", "Test", "openai", ProviderEndpoint.Parse("http://fixture.invalid")!, "", "test",
            ContextWindow: 50000, MaxOutput: 19200);
        var largeWindow = new ContextBudget(provider with { ContextWindow = 1_000_000, MaxOutput = 384_000 });
        Assert.IsTrue(largeWindow.Background);
        Assert.AreEqual(700_000, largeWindow.Soft);
        Assert.AreEqual(800_000, largeWindow.Hard);
        var summaryRequest = new TaskCompletionSource<JsonObject>(TaskCreationOptions.RunContinuationsAsynchronously);
        var requests = new System.Collections.Concurrent.ConcurrentQueue<JsonObject>();
        var summaries = 0;
        HostPort? port = null;
        void Reply(JsonObject request, string text)
        {
            var data = new JsonObject { ["choices"] = new JsonArray(new JsonObject { ["delta"] = new JsonObject { ["content"] = text } }) };
            port!.Reply(new() { ["id"] = request.GetString("id"), ["data"] = "data: " + JsonValues.Serialize(data) + "\n\n", ["done"] = true });
        }
        port = new(request =>
        {
            if (request.GetString("kind") == "cancel_io") return;
            var body = JsonValues.ParseObject(request.GetString("body"));
            if (IsCheckpointRequest(body.GetArray("messages")))
            {
                Interlocked.Increment(ref summaries);
                if (!summaryRequest.TrySetResult(request)) Reply(request, "Unexpected second checkpoint.");
                return;
            }
            requests.Enqueue(body);
            Reply(request, "Reply after the cut.");
        });
        var model = new ModelClient(port, () => provider);
        var original = "Original state " + new string('x', 105000);
        const string coveredReply = "An old reply near the end of the snapshot.";
        var appended = "Keep replying above 80% " + new string('z', 18000);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        using (var originalSession = TestAgentSession.Open("chat", path, model, _ => { }))
        {
            originalSession.Db.Write("notes/retained", "Retained note body.");
            originalSession.Db.Write("notes/deleted", "Deleted note body.");
            originalSession.Restore(new JsonArray(new JsonObject { ["role"] = "user", ["content"] = original },
                new JsonObject { ["role"] = "assistant", ["content"] = coveredReply }));
            await originalSession.Run("Test", "Prepare without blocking", timeout.Token);
            Assert.AreEqual("", originalSession.Summary);
            Assert.AreEqual(original, originalSession.History[0].GetString("content"));
            var pending = await summaryRequest.Task.WaitAsync(timeout.Token);
            var snapshot = JsonValues.ParseObject(pending.GetString("body")).GetArray("messages");
            Assert.IsTrue(snapshot.Any(item => item.GetString("content") == coveredReply));
            Assert.IsTrue(snapshot.Any(item => item.GetString("content") == "Prepare without blocking"));
            Assert.IsFalse(snapshot.Any(item => item.GetString("content") == "Reply after the cut."));
            await originalSession.Run("Test", appended, timeout.Token);
            Assert.AreEqual("", originalSession.Summary);
            Reply(pending, "Checkpoint retained the original state.\n## Memory DB index\n" +
                IndexRow("notes/retained", "Read for the active state.") + "\n" + IndexRow("notes/deleted", "Read for the old state."));
            while (originalSession.Db.Get("_context/prepared-compaction") is null)
                await Task.Delay(10, timeout.Token);
            Assert.AreEqual("", originalSession.Summary);
            originalSession.Db.DeleteEntry("notes/deleted", 1);
        }

        var events = new List<JsonObject>();
        using var resumed = TestAgentSession.Open("chat", path, model, events.Add);
        var nextInput = "New input " + new string('y', 21000);
        await resumed.Run("Test", nextInput, timeout.Token);
        Assert.AreEqual(1, summaries);
        Assert.AreEqual(3, requests.Count);
        var pendingReply = requests.ElementAt(1);
        Assert.IsTrue(requests.Take(2).All(request => ReadbackReminders(request.GetArray("messages")) == 0));
        Assert.IsLessThan(provider.MaxOutput, pendingReply.GetInt32("max_tokens"));
        Assert.IsLessThanOrEqualTo(provider.ContextWindow, ContextBudget.Estimate(pendingReply) + pendingReply.GetInt32("max_tokens"));
        var messages = requests.Last().GetArray("messages");
        StringAssert.Contains(CheckpointData(messages), "Checkpoint retained the original state.");
        StringAssert.Contains(CheckpointData(messages), "notes/retained");
        Assert.DoesNotContain("notes/deleted", resumed.Summary);
        Assert.AreEqual(1, ReadbackReminders(messages));
        CollectionAssert.AreEqual(new[] { "Reply after the cut.", appended, "Reply after the cut.", nextInput },
            messages.Skip(3).Select(item => item.GetString("content")).ToArray());
        Assert.IsTrue(events.Any(e => e.GetString("text").StartsWith("Used the background checkpoint.", StringComparison.Ordinal)));
        var key = events.Single(e => e.GetString("kind") == "compacted").GetString("key");
        var archived = JsonValues.ParseObject(resumed.Db.Get(key)!).GetArray("history");
        CollectionAssert.AreEqual(new[] { original, coveredReply, "Prepare without blocking" },
            archived.Select(item => item.GetString("content")).ToArray());
        CollectionAssert.AreEqual(new[] { "Reply after the cut.", appended, "Reply after the cut.", nextInput, "Reply after the cut." },
            AgentSession.ReadHistory(resumed.Db).Select(item => item.GetString("content")).ToArray());
    }

    [TestMethod]
    public async Task BackgroundCheckpointWaitsUntilItsCoveredInputHasBeenProcessed()
    {
        using var db = new MemoryDb(":memory:");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var provider = new Provider("fixture", "Fixture", "openai", ProviderEndpoint.Parse("http://fixture.invalid")!, "", "fixture",
            ContextWindow: 2048, CompactAtPercent: 60, BackgroundCompaction: true, BackgroundCompactAtPercent: 50);
        var model = new ModelClient(new HostPort(_ => { }), () => provider);
        var history = new JsonArray(new JsonObject { ["role"] = "assistant", ["content"] = new string('x', 1100) });
        var undelivered = new JsonObject { ["role"] = "user", ["content"] = "Pending user input." };
        history.AddNode(undelivered);
        JsonArray? archived = null;
        using var compactor = new ContextCompactor(db, "preset", (snapshot, _) =>
        {
            archived = JsonValues.ParseObject(snapshot).GetArray("history");
            return ContextCheckpoint.ArchivePlaceholder;
        }, _ => { });
        const string checkpoint = "Prepared summary.";
        Task<string> Compact(JsonObject[] pending, bool prepareOnly = false) =>
            compactor.Compact(model, history, "", "Instructions.", new ContextBudget(provider),
                (records, summary, _) => records.Sum(item => item.GetString("content").Length) + summary.Length,
                pending, _ => true, (_, _) => { }, (records, _) => (JsonArray)records.DeepClone(),
                (_, _, _) => Task.FromResult(checkpoint), timeout.Token, prepareOnly);

        await Compact([undelivered], prepareOnly: true);
        while (db.Get("_context/prepared-compaction") is null) await Task.Delay(10, timeout.Token);
        var appended = new JsonObject { ["role"] = "user", ["content"] = new string('y', 300) };
        history.AddNode(appended);

        Assert.AreEqual("", await Compact([undelivered]));
        Assert.IsNull(archived);
        Assert.AreSame(undelivered, history[1]);

        StringAssert.Contains(await Compact([appended]), checkpoint);
        Assert.AreSame(appended, history.Single());
        Assert.IsNotNull(archived);
        Assert.AreEqual("Pending user input.", archived[1].GetString("content"));
    }

    [TestMethod]
    public async Task RepeatedCompactionCarriesProgressWithoutReplayingCoveredToolBatches()
    {
        var world = NewWorld();
        var requests = new List<JsonObject>();
        var modelCallIds = new List<string>();
        var checkpointSteps = new List<int>();
        var progress = 0;
        var completed = 0;
        var justCompacted = false;
        var compactedAfterTool = false;
        var model = Fixture(round =>
        {
            var messages = requests[^1].GetArray("messages");
            if (IsCheckpointRequest(messages))
            {
                checkpointSteps.Add(2 * completed);
                if (progress++ > 0)
                    StringAssert.Contains(CheckpointData(messages), "Checkpoint " + (progress - 1));
                Assert.AreEqual(0, ReadbackReminders(messages));
                if (completed > 0)
                {
                    Assert.IsTrue(messages.Any(message => message.GetString("role") == "tool" &&
                        message.GetString("content").StartsWith($"step-{2 * completed}", StringComparison.Ordinal)));
                    compactedAfterTool = true;
                }
                justCompacted = true;
                return new() { ["content"] = $"Checkpoint {progress}. Completed {2 * completed} steps." };
            }
            if (justCompacted)
            {
                Assert.HasCount(4, messages);
                Assert.AreEqual(1, ReadbackReminders(messages));
                StringAssert.Contains(CheckpointData(messages), $"Completed {2 * completed} steps.");
                Assert.AreEqual("user", messages[3].GetString("role"));
                if (completed == 0) Assert.AreEqual("Finish the current job", messages[3].GetString("content"));
                else Assert.AreNotEqual("Finish the current job", messages[3].GetString("content"));
                justCompacted = false;
            }
            var calls = messages.SelectMany(message => message.GetArray("tool_calls")).Select(call => call.GetString("id")).ToArray();
            var results = messages.Where(message => message.GetString("role") == "tool").Select(message => message.GetString("tool_call_id")).ToArray();
            CollectionAssert.AreEqual(calls, results);
            if (completed >= 4) return new() { ["content"] = "Done" };
            var batch = new[] { Call("step", new()), Call("step", new()) };
            modelCallIds.AddRange(batch.Select(call => call.GetString("id")));
            return Assistant(batch);
        }, requests.Add, new Provider("test", "Test", "openai", ProviderEndpoint.Parse("http://fixture.invalid")!, "", "test",
            CompactAt: 5400, BackgroundCompaction: false));
        var trace = new List<JsonObject>();
        using var session = TestAgentSession.Open("chat", Path.Combine(world.ChatRoot, "repeated-compaction.sqlite"), model, trace.Add);
        session.Restore(new JsonArray(new JsonObject { ["role"] = "user", ["content"] = new string('x', 22000) }));
        var callsExecuted = 0;
        var skill = new AgentSkill("FixtureSteps", "Complete the remaining steps.", new JsonArray(Tools.Define("step", "Complete one step.")), (_, _, _) =>
        {
            var step = ++callsExecuted;
            completed = step / 2;
            return Task.FromResult<JsonNode?>(JsonValue.Create($"step-{step} " + new string('p', 1880)));
        }, Required: true);
        await session.Run("Test", "Finish the current job", skill, CancellationToken.None);
        Assert.IsGreaterThanOrEqualTo(2, progress);
        Assert.IsTrue(compactedAfterTool);
        Assert.AreEqual(8, callsExecuted);
        var toolEvents = trace.Where(item => item.GetString("kind") is "tool_start" or "tool_end").ToArray();
        Assert.HasCount(32, toolEvents);
        Assert.HasCount(16, toolEvents.Select(item => item.GetString("block")).Distinct());
        Assert.HasCount(8, modelCallIds);
        for (var i = 0; i < modelCallIds.Count; i++)
        {
            var offset = 4 * i;
            var exec = AssertInvocation(toolEvents[offset], toolEvents[offset + 3], CodeMode.Name, CodeMode.Skill);
            var step = AssertInvocation(toolEvents[offset + 1], toolEvents[offset + 2], "step", skill.Name);
            Assert.AreEqual(modelCallIds[i], exec.GetString("tool_call_id"));
            Assert.AreEqual(modelCallIds[i], step.GetString("parent_tool_call_id"));
            Assert.AreEqual("completed", JsonValues.ParseObject(toolEvents[offset + 3].GetString("text")).GetString("status"));
            Assert.StartsWith($"step-{i + 1} ", toolEvents[offset + 2].GetString("text"));
        }
        var checkpoints = trace.Where(item => item.GetString("kind") == "context_trace").ToArray();
        Assert.HasCount(2 * progress, checkpoints);
        for (var i = 0; i < checkpointSteps.Count; i++)
        {
            var start = checkpoints[2 * i];
            var end = checkpoints[2 * i + 1];
            Assert.IsTrue(start.GetBoolean("running"));
            Assert.IsFalse(end.GetBoolean("running"));
            Assert.IsFalse(end.GetBoolean("compaction_failed"));
            Assert.AreEqual(start.GetString("block"), end.GetString("block"));
            var startIndex = trace.IndexOf(start);
            Assert.HasCount(4 * checkpointSteps[i], trace.Take(startIndex).Intersect(toolEvents));
            Assert.IsEmpty(trace.Skip(startIndex).Take(trace.IndexOf(end) - startIndex).Intersect(toolEvents));
        }
        StringAssert.Contains(session.Summary, "Checkpoint " + progress);

        JsonObject AssertInvocation(JsonObject start, JsonObject end, string name, string owner)
        {
            Assert.AreEqual("tool_start", start.GetString("kind"));
            Assert.AreEqual("tool_end", end.GetString("kind"));
            Assert.AreEqual(name, start.GetString("name"));
            Assert.AreEqual(name, end.GetString("name"));
            Assert.AreEqual(owner, start.GetObject(ToolTrace.Source).GetString("skill"));
            Assert.AreEqual(owner, end.GetObject(ToolTrace.Source).GetString("skill"));
            var block = start.GetString("block");
            Assert.IsTrue(WorkspaceIds.IsValid(block));
            Assert.AreEqual(block, end.GetString("block"));
            var receipt = JsonValues.ParseObject(session.Db.Get(AgentRun.Calls + block)!);
            Assert.AreEqual("completed", receipt.GetString("status"));
            return receipt;
        }
    }

    [TestMethod]
    public async Task CopilotRepliesWhileItsCheckpointIsStillGenerating()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var summaryRequest = new TaskCompletionSource<JsonObject>(TaskCreationOptions.RunContinuationsAsynchronously);
        HostPort? port = null;
        void Reply(JsonObject request, string text)
        {
            var data = new JsonObject { ["choices"] = new JsonArray(new JsonObject { ["delta"] = new JsonObject { ["content"] = text } }) };
            port!.Reply(new() { ["id"] = request.GetString("id"), ["data"] = "data: " + JsonValues.Serialize(data) + "\n\n", ["done"] = true });
        }
        port = new(request =>
        {
            if (request.GetString("kind") == "cancel_io") return;
            var messages = JsonValues.ParseObject(request.GetString("body")).GetArray("messages");
            if (IsCheckpointRequest(messages)) summaryRequest.TrySetResult(request);
            else Reply(request, "The gate is open.");
        });
        var provider = new Provider("test", "Test", "openai", ProviderEndpoint.Parse("http://fixture.invalid")!, "", "test",
            ContextWindow: 32768, MaxOutput: 1024);
        using var session = TestAgentSession.Open("copilot", Path.Combine(NewWorld().ChatRoot, "copilot-compaction.sqlite"),
            new ModelClient(port, () => provider), _ => { });
        session.Restore(new JsonArray(Enumerable.Range(0, 27).Select(index => (JsonNode)new JsonObject
        {
            ["role"] = index % 2 == 0 ? "user" : "assistant", ["content"] = $"Scene event {index} " + new string('s', 2900)
        }).ToArray()));

        var answer = session.Run("Continue the room", "Is the gate open?", timeout.Token);
        var checkpoint = await summaryRequest.Task.WaitAsync(timeout.Token);
        Assert.AreEqual("The gate is open.", (await answer.WaitAsync(timeout.Token)).GetString("content"));
        Reply(checkpoint, "The gate opened during the scene.");
        while (session.Db.Get("_context/prepared-compaction") is null)
            await Task.Delay(10, timeout.Token);
        await session.Run("Continue the room", "What happened?", timeout.Token);
        StringAssert.Contains(session.Summary, "The gate opened during the scene.");
    }

    [TestMethod]
    public async Task PresetEditsReadTheCurrentConfigWithoutFeedingHistoricalSnapshots()
    {
        var world = NewWorld();
        var marker = new string('设', 25000);
        var config = (JsonObject)world.Config.DeepClone();
        config["canon"] = new JsonArray(marker);
        world.CommitConfig(config);
        var path = Path.Combine(world.ChatRoot, "old-preset.sqlite");
        using (var legacy = new MemoryDb(path))
        {
            legacy.WriteInternal(("_context/history", """[{"role":"user","content":"Keep the lantern green."}]"""),
                ("_context/instructions", JsonValues.Serialize(new JsonObject { ["base"] = marker, ["system"] = marker })));
        }
        var requests = new List<JsonObject>();
        var seen = new List<JsonObject>();
        var model = Fixture(round => round % 2 == 0
            ? Assistant(Call("exec", PresetScript.Edit("doc.name = input.value;", new() { ["value"] = "Preset " + round })))
            : new JsonObject { ["content"] = "Saved." },
            inspect: requests.Add, provider: new Provider("fixture", "Fixture", "openai", ProviderEndpoint.Parse("http://fixture.invalid")!, "", "fixture",
                ContextWindow: 16000, MaxOutput: 1000, BackgroundCompaction: false));
        using var session = TestAgentSession.Open("preset", path, model, seen.Add);
        var preset = new PresetAgent(world, session);
        for (var i = 0; i < 6; i++)
            await preset.Run("Rename the preset " + i, CancellationToken.None);

        Assert.AreEqual(12, requests.Count);
        Assert.AreEqual("Preset 10", world.Config.GetString("name"));
        Assert.IsTrue(requests.All(request => !JsonValues.Serialize(request).Contains(marker, StringComparison.Ordinal)));
        Assert.IsTrue(requests.All(request => request.GetArray("messages").Any(item => item.GetString("content") == "Keep the lantern green.")));
        Assert.IsFalse(session.History.Where(SessionInstructions.IsFrame).Any(item => item.GetString("content").Contains(marker, StringComparison.Ordinal)));
        Assert.IsFalse(seen.Any(item => item.GetString("kind") == "context_trace"));
    }

    [TestMethod]
    public async Task EnvAgentKeepsOnlyTheUserRequestsAndUsesTheLatestRoomReference()
    {
        var world = NewWorld();
        var requests = new List<JsonObject>();
        var model = Fixture(_ => new() { ["content"] = "Done." }, requests.Add);
        using var session = TestAgentSession.Open("env", Path.Combine(world.ChatRoot, "env-reference.sqlite"), model, _ => { });
        var agent = new EnvAgent(world, session);
        var initialState = world.State;
        world.Chat["messages"] = new JsonArray(new JsonObject { ["role"] = "user", ["content"] = "Previous room view" });
        await agent.Run("First edit", false, CancellationToken.None);
        world.Chat["messages"] = new JsonArray(new JsonObject { ["role"] = "user", ["content"] = "Current room view" });
        await agent.Run("Second edit", false, CancellationToken.None);
        Assert.AreSame(initialState, world.State);
        var sent = requests[1].GetArray("messages");
        Assert.AreEqual(1, sent.Count(item => item.GetString("content").Contains("Conversation reference:", StringComparison.Ordinal)));
        Assert.IsTrue(sent.Any(item => item.GetString("content").Contains("Current room view", StringComparison.Ordinal)));
        Assert.IsFalse(sent.Any(item => item.GetString("content").Contains("Previous room view", StringComparison.Ordinal)));
        CollectionAssert.AreEqual(new[] { "First edit", "Second edit" }, session.History
            .Where(item => item.GetString("role") == "user").Select(item => item.GetString("content")).ToArray());
    }

    [TestMethod]
    public async Task ProviderUsageSurvivesResumeAndIsDiscardedWithThePricedHistory()
    {
        var world = NewWorld();
        var path = Path.Combine(world.ChatRoot, "usage-anchor.sqlite");
        var requests = new List<JsonObject>();
        var summaries = 0;
        var provider = new Provider("fixture", "Fixture", "openai", ProviderEndpoint.Parse("http://fixture.invalid")!, "", "fixture",
            ContextWindow: 10000, MaxOutput: 1000, CompactAtPercent: 80, BackgroundCompaction: false);
        var model = Fixture(_ =>
        {
            if (IsCheckpointRequest(requests[^1].GetArray("messages")))
            {
                summaries++;
                return new() { ["content"] = "Remember the original status." };
            }
            return new() { ["content"] = "Reply." };
        }, requests.Add, provider, inputUsage: round => round == 0 ? 8400 : 0);
        var original = "Preserve original status " + new string('a', 11250);
        using (var first = TestAgentSession.Open("preset", path, model, _ => { }))
            await first.Run("Test", original, CancellationToken.None);

        using var second = TestAgentSession.Open("preset", path, model, _ => { });
        await second.Run("Test", "Continue", CancellationToken.None);
        await second.Run("Test", "One more turn", CancellationToken.None);
        Assert.AreEqual(1, summaries);
        Assert.AreEqual(4, requests.Count);
        Assert.IsFalse(second.History.Any(item => item.GetString("content") == original));
        Assert.IsFalse(requests[2].GetArray("messages").Any(item => item.GetString("content") == original));
        StringAssert.Contains(CheckpointData(requests[3].GetArray("messages")), "Remember the original status.");
    }

    [TestMethod]
    public async Task FailedTurnDoesNotRestoreTheCompactedCommittedHistory()
    {
        var world = NewWorld();
        var path = Path.Combine(world.ChatRoot, "durable-compaction.sqlite");
        var original = new string('x', 16000);
        var provider = new Provider("fixture", "Fixture", "openai", ProviderEndpoint.Parse("http://fixture.invalid")!, "", "fixture",
            ContextWindow: 12000, MaxOutput: 1000, CompactAt: 4000, BackgroundCompaction: false);
        using (var session = TestAgentSession.Open("preset", path, Fixture(round => round == 0
                   ? new() { ["content"] = "The committed checkpoint." }
                   : throw new IOException("Primary generation failed."), provider: provider), _ => { }))
        {
            session.Restore(new JsonArray(new JsonObject { ["role"] = "user", ["content"] = original }));
            await Assert.ThrowsExactlyAsync<IOException>(() => session.Run("Test", "Uncommitted request", CancellationToken.None));
        }
        var requests = new List<JsonObject>();
        using var resumed = TestAgentSession.Open("preset", path, Fixture(_ => new() { ["content"] = "Reply." }, requests.Add, provider), _ => { });
        Assert.AreEqual("Uncommitted request", resumed.History.Single().GetString("content"));
        StringAssert.Contains(resumed.Summary, "The committed checkpoint.");
        await resumed.Run("Test", "Retry", CancellationToken.None);
        Assert.AreEqual(1, requests.Count);
        var sent = requests[0].GetArray("messages");
        Assert.IsFalse(sent.Any(item => item.GetString("content") == original));
        Assert.HasCount(1, sent.Where(item => item.GetString("content") == "Uncommitted request").ToArray());
    }

    [TestMethod]
    public async Task RecoveryDoesNotReinsertTheActiveInputOnceItsToolBatchIsCompacted()
    {
        var path = Path.Combine(NewWorld().ChatRoot, "covered-input-recovery.sqlite");
        var input = "Record the calibration once. " + new string('c', 1800);
        const string checkpoint = "Calibration was already recorded. Report the completion.";
        var toolOutput = "Calibration recorded.\n" + new string('c', 300);
        var provider = new Provider("fixture", "Fixture", "openai", ProviderEndpoint.Parse("http://fixture.invalid")!, "", "fixture",
            ContextWindow: 12000, MaxOutput: 1000, CompactAt: 1000, BackgroundCompaction: false);
        var requests = new List<JsonObject>();
        var calls = 0;
        var tool = new AgentSkill("Calibration", "Record calibration.", new(Tools.Define("recordCalibration", "Record the result.")),
            (_, _, _) =>
            {
                calls++;
                return Task.FromResult<JsonNode?>(JsonValue.Create(toolOutput));
            }, Required: true);
        using (var first = TestAgentSession.Open("preset", path, Fixture(round =>
        {
            if (round == 0) return Assistant(Call("recordCalibration", new()));
            var messages = requests[^1].GetArray("messages");
            if (IsCheckpointRequest(messages))
            {
                Assert.IsTrue(messages.Any(item => item.GetString("role") == "tool" && item.GetString("content") == toolOutput));
                return new() { ["content"] = checkpoint };
            }
            Assert.HasCount(4, messages);
            Assert.AreEqual(1, ReadbackReminders(messages));
            StringAssert.Contains(CheckpointData(messages), checkpoint);
            Assert.AreNotEqual(input, messages[3].GetString("content"));
            throw new IOException("Fixture failure after checkpoint application.");
        }, requests.Add, provider, inputUsage: round => round == 0 ? 4000 : 0), _ => { }))
        {
            await Assert.ThrowsExactlyAsync<IOException>(() => first.Run("Test", input, tool, CancellationToken.None));
        }

        requests.Clear();
        using var resumed = TestAgentSession.Open("preset", path, Fixture(_ => new() { ["content"] = "Complete." }, requests.Add, provider), _ => { });
        Assert.IsEmpty(resumed.History);
        StringAssert.Contains(resumed.Summary, checkpoint);
        await resumed.Run("Test", "Confirm status.", CancellationToken.None);
        var outgoing = requests.Single().GetArray("messages");
        CollectionAssert.AreEqual(new[] { "system", "system", "user", "user" },
            outgoing.Select(message => message.GetString("role")).ToArray());
        Assert.AreEqual(1, ReadbackReminders(outgoing));
        StringAssert.Contains(CheckpointData(outgoing), checkpoint);
        Assert.AreEqual("Confirm status.", outgoing[3].GetString("content"));
        Assert.DoesNotContain(input, JsonValues.Serialize(outgoing));
        Assert.DoesNotContain(toolOutput, JsonValues.Serialize(outgoing));
        Assert.AreEqual(1, calls);
    }

    [TestMethod]
    public void EstimatesTheProviderProjectionAndCountsUnicodeAndToolSchemas()
    {
        var model = Fixture(_ => new() { ["content"] = "Done." });
        var baseMessage = new JsonObject { ["role"] = "assistant", ["content"] = new string('a', 900) };
        var oldMessage = (JsonObject)baseMessage.DeepClone();
        oldMessage["reasoning_content"] = new string('思', 20000);
        oldMessage["response_items"] = new JsonArray(new JsonObject { ["encrypted_content"] = new string('x', 20000) });
        var baseline = model.EstimateInput(new JsonArray(baseMessage.DeepClone()), new());
        Assert.AreEqual(baseline, model.EstimateInput(new JsonArray(oldMessage), new()));
        Assert.IsGreaterThan(baseline, model.EstimateInput(new JsonArray(new JsonObject
            { ["role"] = "assistant", ["content"] = new string('字', 900) }), new()));
        var tools = new JsonArray(Tools.Define("state", "Report state", new()
            { ["status"] = new JsonObject { ["type"] = "string", ["description"] = new string('a', 3000) } }));
        Assert.IsGreaterThan(baseline + 900, model.EstimateInput(new JsonArray(baseMessage.DeepClone()), tools));
    }

    private static string NewRoot() => Path.Combine(Path.GetTempPath(), "minirp-workspace-" + Guid.NewGuid().ToString("N"));

    private static Workspace NewWorld()
    {
        var world = new Workspace(NewRoot());
        world.Select(world.InitialPreset().Id, null);
        return world;
    }
    private static JsonObject SearchLibrary(JsonObject args)
    {
        var argument = JsonValues.Serialize(args);
        var code = $"const a={argument};const kind=a.source==='history'?'history':'memory';const u=await api.Storage.getLibrary(kind);const r=await api.Ripgrep.search({{asset:u,pattern:a.query,limit:a.limit||100}});await using d=await api.Library.read(u);const store=kind==='history'?'messages':'notes';const matches=[];for(const m of r.matches){{const x=await d.get(store,m.key);matches.push({{id:m.key,snippet:x.content.slice(0,220)}});}}return {{matches}};";
        return Call("exec", new() { ["code"] = code });
    }
    private static JsonObject ReadHistory(JsonObject args)
    {
        var argument = JsonValues.Serialize(args);
        var code = $"const a={argument};await using d=await api.Library.read(await api.Storage.getLibrary('history'));const x=await d.get('messages',a.id);return {{content:x.content.slice(0,a.length||x.content.length),total_chars:x.content.length,next_offset:a.length<x.content.length?a.length:null}};";
        return Call("exec", new() { ["code"] = code });
    }
    private static JsonObject ReadNote(JsonObject args)
    {
        var argument = JsonValues.Serialize(args);
        return Call("exec", new() { ["code"] = $"const a={argument};await using d=await api.Library.read(await api.Storage.getLibrary('memory'));const x=await d.get('notes',a.key);if(!x) throw new Error('entry not found');return {{key:a.key,content:x.content}};" });
    }
    private static JsonObject ListNotes(JsonObject args, double? timeoutSeconds)
    {
        var argument = JsonValues.Serialize(args);
        var exec = new JsonObject { ["code"] = $"const a={argument};await using d=await api.Library.read(await api.Storage.getLibrary('memory'));const entries=[];for await(const c of d.store('notes').iterate()) if(String(c.key).startsWith(a.prefix||'')) entries.push({{key:c.key}});return {{entries}};" };
        if (timeoutSeconds is double softWait) exec["timeoutSeconds"] = softWait;
        return Call(CodeMode.Name, exec);
    }
    private static JsonObject WriteNote(JsonObject args)
    {
        var argument = JsonValues.Serialize(args);
        return Call("exec", new() { ["code"] = $"const a={argument};await using d=await api.Library.transform(await api.Storage.getLibrary('memory'));await d.put('notes',{{content:a.content}},a.key);await d.finish();" });
    }
    private static JsonObject Call(string name, JsonObject args) => new() { ["id"] = JsonValues.NewId(), ["function"] = new JsonObject { ["name"] = name, ["arguments"] = JsonValues.Serialize(args) } };
    private static JsonObject Assistant(params JsonObject[] calls)
    {
        var array = new JsonArray(); foreach (var call in calls)
        {
            array.AddNode(call);
        }

        return new() { ["tool_calls"] = array };
    }
    private static ModelClient Fixture(Func<int, JsonObject> respond, Action<JsonObject>? inspect = null,
        Provider? provider = null, Func<int, int>? inputUsage = null, Func<int, string>? finishReason = null)
    {
        var round = 0;
        var scripts = new PluginScripts();
        HostPort? port = null;
        port = new(request =>
        {
            if (ExtensionTestFixtures.Script(port!, scripts, request)) return;
            if (request.GetString("kind") != "http_request")
            {
                return;
            }

            var body = JsonValues.ParseObject(request.GetString("body"));
            inspect?.Invoke(body);
            var index = round++;
            var choice = new JsonObject { ["delta"] = ExtensionTestFixtures.CodeCalls(respond(index), body) };
            if (finishReason is not null) choice["finish_reason"] = finishReason(index);
            var data = new JsonObject { ["choices"] = new JsonArray(choice) };
            if (inputUsage?.Invoke(index) is > 0 and var tokens)
                data["usage"] = new JsonObject { ["prompt_tokens"] = tokens };
            port!.Reply(new() { ["id"] = request.GetString("id"), ["data"] = "data: " + JsonValues.Serialize(data) + "\n\n", ["done"] = true });
        });
        return new(port, () => provider ?? new("test", "Test", "openai", ProviderEndpoint.Parse("http://fixture.invalid")!, "test", "test"));
    }
}
