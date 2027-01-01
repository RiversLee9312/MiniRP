using MiniRP.Desktop;
using System.Text.Json.Nodes;
using MiniRP.Core;

namespace MiniRP.Core.Tests;

[TestClass]
public sealed partial class WorkspaceAgentTests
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
                await using f=await api.Library.modify(await api.Storage.getLibraryAssetURL('knowledge', {context:"room"}));
                await Transform.insert({title:'Fact',category:'World facts',body:'Established fact'}, '7d63ff44-cd10-466e-903b-4f6ac6e58b44').apply(f.tables['entries']); await f.finish();
                await using d=await api.Library.modify(await api.Storage.getLibraryAssetURL('world', {}));
                const x=(await Selector.where(Selector.key().eq('root')).select(d.tables.world).result())[0]; x.phase='Updated phase'; await Transform.set(Selector.value(), x).apply(Selector.where(Selector.key().eq('root')).select(d.tables['world'])); await d.finish();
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
        var code = $"const a={argument};const kind=a.source==='history'?'history':'memory';const u=await api.Storage.getLibraryAssetURL(kind, {{}});const r=await api.Ripgrep.search({{asset:u,pattern:a.query,limit:a.limit||100}});await using d=await api.Library.read(u);const store=kind==='history'?'messages':'notes';const matches=[];for(const m of r.matches){{const x=(await Selector.where(Selector.key().eq(m.key)).select(d.tables[store]).result())[0];matches.push({{id:m.key,snippet:x.content.slice(0,220)}});}}return {{matches}};";
        return Call("exec", new() { ["code"] = code });
    }
    private static JsonObject ReadHistory(JsonObject args)
    {
        var argument = JsonValues.Serialize(args);
        var code = $"const a={argument};await using d=await api.Library.read(await api.Storage.getLibraryAssetURL('history', {{}}));const x=(await Selector.where(Selector.key().eq(a.id)).select(d.tables.messages).result())[0];return {{content:x.content.slice(0,a.length||x.content.length),total_chars:x.content.length,next_offset:a.length<x.content.length?a.length:null}};";
        return Call("exec", new() { ["code"] = code });
    }
    private static JsonObject ReadNote(JsonObject args)
    {
        var argument = JsonValues.Serialize(args);
        return Call("exec", new() { ["code"] = $"const a={argument};await using d=await api.Library.read(await api.Storage.getLibraryAssetURL('memory', {{}}));const x=(await Selector.where(Selector.key().eq(a.key)).select(d.tables.notes).result())[0];if(!x) throw new Error('entry not found');return {{key:a.key,content:x.content}};" });
    }
    private static JsonObject ListNotes(JsonObject args, double? timeoutSeconds)
    {
        var argument = JsonValues.Serialize(args);
        var exec = new JsonObject { ["code"] = $"const a={argument};await using d=await api.Library.read(await api.Storage.getLibraryAssetURL('memory', {{}}));const query=a.prefix?Selector.where(Selector.key().startsWith(a.prefix)):Selector.all();const entries=await query.select(d.tables.notes).result({{key:Selector.key()}});return {{entries}};" };
        if (timeoutSeconds is double softWait) exec["timeoutSeconds"] = softWait;
        return Call(CodeMode.Name, exec);
    }
    private static JsonObject WriteNote(JsonObject args)
    {
        var argument = JsonValues.Serialize(args);
        return Call("exec", new() { ["code"] = $"const a={argument};await using d=await api.Library.modify(await api.Storage.getLibraryAssetURL('memory', {{}}));await Transform.insert({{content:a.content}}, a.key).apply(d.tables['notes']);await d.finish();" });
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
