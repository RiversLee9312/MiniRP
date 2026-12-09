using System.Text.Json.Nodes;
using MiniRP.Core;

namespace MiniRP.Core.Tests;

[TestClass]
public sealed class WorkspaceAgentTests
{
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
    public async Task WorldChangesCommitOnlyAfterACompletedTurn()
    {
        var world = NewWorld();
        var model = Fixture(round => round == 0
            ? Assistant(Call("add_fact", new()
            {
                ["fact"] = "Established fact"
            }), Call("set_phase", new()
            {
                ["phase"] = "Updated phase"
            }))
            : new JsonObject { ["content"] = "Updated." });
        using var session = TestAgentSession.Open("env", Path.Combine(world.ChatRoot, "env-test.sqlite"), model, _ => { });
        await new EnvAgent(world, session).Run("Update facts", false, CancellationToken.None);
        Assert.AreEqual("Updated phase", world.State.GetString("phase"));
        Assert.AreEqual("Established fact", world.State.GetArray("canon")[0]!.ToString());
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
            ? Assistant(Call("configure_date", new() { ["mode"] = "plugin", ["initial_date"] = "2032-02-29" }))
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
            ? Assistant(Call("set_value", new()
            {
                ["path"] = "chat_agent.system_prompt",
                ["value"] = "Date: {date}"
            }))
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
            {"mode":"ensemble","agentic_search":false,"ensemble":{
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
            0 => Assistant(Call("configure_experience", update)),
            1 => Assistant(Call("configure_copilot", new() { ["enabled"] = true })),
            _ => new JsonObject { ["content"] = "Saved." }
        }, requests.Add);
        using var session = TestAgentSession.Open("preset", Path.Combine(world.ChatRoot, "ensemble-update.sqlite"), model, _ => { });
        await new PresetAgent(world, session).Run("Use Lead as my playable character.", CancellationToken.None);
        var result = requests[1].GetArray("messages").Single(item => item.GetString("role") == "tool");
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
    public void EditingAnEnsembleRevalidatesTheExistingPlayerAgainstTheProposedCast()
    {
        var config = JsonValues.ParseObject("""
            {"chat_mode":"ensemble","setup_status":"complete","ensemble":{
              "player":{"id":"lead","name":"Lead"},"private_chat_group":null}}
            """);
        var update = JsonValues.ParseObject("""
            {"mode":"ensemble","agentic_search":false,"ensemble":{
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
        var model = Fixture(round => round == 0 ? Assistant(Call("configure_experience",
            new() { ["mode"] = requested, ["agentic_search"] = true })) : new JsonObject { ["content"] = "Create a new preset." },
            requests.Add);
        using var session = TestAgentSession.Open("preset", Path.Combine(world.ChatRoot, "mode-test.sqlite"), model, _ => { });
        await new PresetAgent(world, session).Run("Change the chat structure.", CancellationToken.None);
        Assert.AreEqual(current, world.Config.GetString("chat_mode"));
        var result = requests[1].GetArray("messages").Single(message => message.GetString("role") == "tool");
        StringAssert.Contains(result.GetString("content"), "Create a new preset to use the other format.");
    }

    [TestMethod]
    public async Task CompactionArchivesFullHistoryAndRetainsAnActiveRequest()
    {
        var world = NewWorld();
        var model = Fixture(round => new JsonObject { ["content"] = round == 0 ? "Preserved key: note/task. Continue the request." : "Done." });
        using var session = TestAgentSession.Open("chat", Path.Combine(world.ChatRoot, "compact-test.sqlite"), model, _ => { });
        var original = new string('x', 330000);
        session.Restore(new JsonArray(new JsonObject { ["role"] = "user", ["content"] = original }));
        await session.Run("Test", "Continue", CancellationToken.None);
        var archives = session.Db.Call("db_list", new() { ["prefix"] = "_archive/history/" }).GetArray("entries");
        Assert.AreEqual(1, archives.Count);
        Assert.IsTrue(session.Db.Get(archives[0].GetString("key"))!.Contains(original, StringComparison.Ordinal));
        Assert.AreEqual("Continue", session.History[0].GetString("content"));
        Assert.IsTrue(session.Summary.Contains("note/task", StringComparison.Ordinal));
    }

    private static bool IsCheckpointRequest(JsonArray messages) => messages.Skip(1).Any(message =>
        message.GetString("role") == "system" &&
        message.GetString("content").StartsWith("Write a continuation checkpoint", StringComparison.Ordinal));

    [TestMethod]
    public async Task CheckpointForkKeepsTheModelPrefixAndReadsMemoryWithoutExecutingParentTools()
    {
        var world = NewWorld();
        var requests = new List<JsonObject>();
        var provider = new Provider("fixture", "Fixture", "openai", "http://fixture.invalid", "", "session-model",
            ContextWindow: 18000, MaxOutput: 1000, CompactAt: 5200, BackgroundCompaction: false);
        var checkpointTurns = 0;
        var fixture = Fixture(_ =>
        {
            var messages = requests[^1].GetArray("messages");
            if (!IsCheckpointRequest(messages)) return new() { ["content"] = "Normal reply." };
            if (checkpointTurns++ == 0)
                return Assistant(Call("db_read", new() { ["key"] = "note/current" }),
                    Call("db_write", new() { ["key"] = "note/forbidden", ["content"] = "must not persist" }));
            StringAssert.Contains(messages.Single(message => message.GetString("name") == "db_read").GetString("content"), "confirmed project state");
            StringAssert.Contains(messages.Single(message => message.GetString("name") == "db_write").GetString("content"), "tool_unavailable");
            return new() { ["content"] = "Use note/current for the confirmed project state." };
        }, requests.Add, provider);
        using var session = TestAgentSession.Open("preset", Path.Combine(world.ChatRoot, "checkpoint-branch.sqlite"), fixture, _ => { });
        session.Db.Write("note/current", "confirmed project state");
        var skill = new AgentSkill("fixture-task", "Execute work.", new JsonArray(Tools.Define("modify_world", "Change state.")),
            (_, _, _) => throw new AssertFailedException("Checkpoint executed a parent tool."), Required: true);
        var original = "Original instructions from the user. " + new string('x', 11500);
        await session.Run("Preset task.", original, skill, CancellationToken.None);
        session.Db.Write("_context/db-watches", "{\"note/current\":0}", internalWrite: true);
        await session.Run("Preset task.", "Continue. " + new string('y', 4800), skill, CancellationToken.None);

        Assert.AreEqual(2, checkpointTurns);
        var initial = requests[0].GetArray("messages");
        var branch = requests[1].GetArray("messages");
        CollectionAssert.AreEqual(initial.Select(JsonValues.Serialize).ToArray(), branch.Take(initial.Count).Select(JsonValues.Serialize).ToArray());
        Assert.AreEqual(1, branch.Count(message => message.GetString("content").StartsWith("Watched DB entry note/current", StringComparison.Ordinal)));
        Assert.AreEqual("session-model", requests[1].GetString("model"));
        CollectionAssert.AreEquivalent(new[] { "db_list", "db_read", "db_search", "history_search", "history_recall" },
            requests[1].GetArray("tools").Select(tool => tool.GetObject("function").GetString("name")).ToArray());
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
        using var session = TestAgentSession.Open("search", Path.Combine(world.ChatRoot, "search-test.sqlite"), model, _ => { });
        var reference = "Recent chat: " + new string('x', 2400);
        var oldSkill = new AgentSkill("research", "Find facts.", new(),
            (_, _, _) => Task.FromResult<JsonNode?>(null), Required: true, Instructions: "Policy one.");
        var newSkill = new AgentSkill("research", "Find facts.", new JsonArray(Tools.Define("research_new", "Find sources.")),
            (_, _, _) => Task.FromResult<JsonNode?>(null), Required: true, Instructions: "Policy two.");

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
        StringAssert.Contains(delta.GetString("content"), "Tool added: research_new");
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

        string MessageId() => JsonValues.ParseObject(events.Last(e => e.GetString("name") == "history_search" && e.GetString("kind") == "tool_end").GetString("text"))
            .GetArray("matches")[0].GetString("id");

        using var resumed = TestAgentSession.Open("chat", path, Fixture(round => round switch
        {
            0 => Assistant(Call("history_search", new() { ["query"] = "lantern green" })),
            1 => Assistant(Call("history_recall", new() { ["id"] = MessageId(), ["length"] = 25 })),
            _ => new JsonObject { ["content"] = "Recovered." }
        }), events.Add);
        await resumed.Run("Test", "Recall the color", CancellationToken.None);
        var recalled = JsonValues.ParseObject(events.Single(e => e.GetString("name") == "history_recall" && e.GetString("kind") == "tool_end").GetString("text"));
        Assert.AreEqual(original[..25], recalled.GetString("content"));
        Assert.AreEqual(original.Length, recalled.GetInt32("total_chars"));
        Assert.AreEqual(25, recalled.GetInt32("next_offset"));

        using var other = TestAgentSession.Open("env", Path.Combine(world.ChatRoot, "separate-history-test.sqlite"), Fixture(round => round == 0
            ? Assistant(Call("history_search", new() { ["query"] = "lantern green" })) : new JsonObject { ["content"] = "No match." }), events.Add);
        await other.Run("Test", "Find a lantern", CancellationToken.None);
        var otherSearch = events.Last(e => e.GetString("name") == "history_search" && e.GetString("kind") == "tool_end");
        Assert.AreEqual(0, JsonValues.ParseObject(otherSearch.GetString("text")).GetArray("matches").Count);
    }

    [TestMethod]
    public async Task BackgroundCheckpointSurvivesReloadAndKeepsMessagesAddedAfterItsCut()
    {
        var world = NewWorld();
        var path = Path.Combine(world.ChatRoot, "background-compaction.sqlite");
        var provider = new Provider("test", "Test", "openai", "http://fixture.invalid", "", "test",
            ContextWindow: 50000, MaxOutput: 2000);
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
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        using (var originalSession = TestAgentSession.Open("chat", path, model, _ => { }))
        {
            originalSession.Restore(new JsonArray(new JsonObject { ["role"] = "user", ["content"] = original }));
            await originalSession.Run("Test", "Prepare without blocking", timeout.Token);
            Assert.AreEqual("", originalSession.Summary);
            Assert.AreEqual(original, originalSession.History[0].GetString("content"));
            Reply(await summaryRequest.Task.WaitAsync(timeout.Token), "Checkpoint retained the original state.");
            while (originalSession.Db.Get("_context/prepared-compaction") is null)
                await Task.Delay(10, timeout.Token);
            Assert.AreEqual("", originalSession.Summary);
        }

        var events = new List<JsonObject>();
        using var resumed = TestAgentSession.Open("chat", path, model, events.Add);
        var nextInput = "New input " + new string('y', 21000);
        await resumed.Run("Test", nextInput, timeout.Token);
        Assert.AreEqual(1, summaries);
        Assert.AreEqual(2, requests.Count);
        var messages = requests.Last().GetArray("messages");
        StringAssert.Contains(messages[0].GetString("content"), "Checkpoint retained the original state.");
        Assert.IsTrue(messages.Any(message => message.GetString("content") == "Reply after the cut."));
        Assert.AreEqual(nextInput, messages.Last().GetString("content"));
        Assert.IsTrue(events.Any(e => e.GetString("text").StartsWith("Used the background checkpoint.", StringComparison.Ordinal)));
        var key = events.Single(e => e.GetString("kind") == "compacted").GetString("key");
        Assert.AreEqual(original, JsonValues.ParseObject(resumed.Db.Get(key)!).GetArray("history")[0].GetString("content"));
    }

    [TestMethod]
    public async Task RepeatedCompactionCarriesProgressAndKeepsCompleteRecentToolBatches()
    {
        var world = NewWorld();
        var requests = new List<JsonObject>();
        var progress = 0;
        var completed = 0;
        var model = Fixture(round =>
        {
            var messages = requests[^1].GetArray("messages");
            if (IsCheckpointRequest(messages))
            {
                if (progress++ > 0)
                    StringAssert.Contains(messages[0].GetString("content"), "Checkpoint " + (progress - 1));
                return new() { ["content"] = "Checkpoint " + progress };
            }
            Assert.IsTrue(messages.Any(message => message.GetString("content") == "Finish the current job"));
            var calls = messages.SelectMany(message => message.GetArray("tool_calls")).Select(call => call.GetString("id")).ToArray();
            var results = messages.Where(message => message.GetString("role") == "tool").Select(message => message.GetString("tool_call_id")).ToArray();
            CollectionAssert.AreEqual(calls, results);
            if (completed >= 4)
            {
                Assert.IsTrue(messages.Any(message => message.GetString("role") == "tool" &&
                    message.GetString("content").StartsWith("step-8", StringComparison.Ordinal)));
                return new() { ["content"] = "Done" };
            }
            return Assistant(Call("step", new()), Call("step", new()));
        }, requests.Add, new Provider("test", "Test", "openai", "http://fixture.invalid", "", "test",
            CompactAt: 5400, BackgroundCompaction: false));
        var trace = new List<JsonObject>();
        using var session = TestAgentSession.Open("chat", Path.Combine(world.ChatRoot, "repeated-compaction.sqlite"), model, trace.Add);
        session.Restore(new JsonArray(new JsonObject { ["role"] = "user", ["content"] = new string('x', 22000) }));
        var callsExecuted = 0;
        var skill = new AgentSkill("fixture-steps", "Complete the remaining steps.", new JsonArray(Tools.Define("step", "Complete one step.")), (_, _, _) =>
        {
            var step = ++callsExecuted;
            completed = step / 2;
            return Task.FromResult<JsonNode?>(JsonValue.Create($"step-{step} " + new string('p', 1880)));
        }, Required: true);
        await session.Run("Test", "Finish the current job", skill, CancellationToken.None);
        Assert.IsGreaterThanOrEqualTo(2, progress);
        Assert.AreEqual(8, callsExecuted);
        Assert.IsTrue(trace.Any(item => item.GetString("kind") == "context_trace" && !item.GetBoolean("running")));
        Assert.IsTrue(trace.Where(item => item.GetString("kind") is "tool_start" or "tool_end").All(item => item.GetString("name") == "step"));
        StringAssert.Contains(session.Summary, "Checkpoint " + progress);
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
        var provider = new Provider("test", "Test", "openai", "http://fixture.invalid", "", "test",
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
            ? Assistant(Call("set_value", new() { ["path"] = "name", ["value"] = "Preset " + round }))
            : new JsonObject { ["content"] = "Saved." },
            inspect: requests.Add, provider: new Provider("fixture", "Fixture", "openai", "http://fixture.invalid", "", "fixture",
                ContextWindow: 16000, MaxOutput: 1000, BackgroundCompaction: false));
        using var session = TestAgentSession.Open("preset", path, model, seen.Add);
        var preset = new PresetAgent(world, session);
        for (var i = 0; i < 6; i++)
            await preset.Run("Rename the preset " + i, CancellationToken.None);

        Assert.AreEqual(12, requests.Count);
        Assert.AreEqual("Preset 10", world.Config.GetString("name"));
        Assert.IsTrue(requests.All(request => !JsonValues.Serialize(request).Contains(marker, StringComparison.Ordinal)));
        Assert.IsTrue(requests.All(request => request.GetArray("messages").Any(item => item.GetString("content") == "Keep the lantern green.")));
        Assert.IsFalse(session.History.Any(SessionInstructions.IsFrame));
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
        var provider = new Provider("fixture", "Fixture", "openai", "http://fixture.invalid", "", "fixture",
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
        StringAssert.Contains(requests[3].GetArray("messages")[0].GetString("content"), "Remember the original status.");
    }

    [TestMethod]
    public async Task FailedTurnDoesNotRestoreTheCompactedCommittedHistory()
    {
        var world = NewWorld();
        var path = Path.Combine(world.ChatRoot, "durable-compaction.sqlite");
        var original = new string('x', 16000);
        var provider = new Provider("fixture", "Fixture", "openai", "http://fixture.invalid", "", "fixture",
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
        Provider? provider = null, Func<int, int>? inputUsage = null)
    {
        var round = 0;
        HostPort? port = null;
        port = new(request =>
        {
            if (request.GetString("kind") == "cancel_io")
            {
                return;
            }

            inspect?.Invoke(JsonValues.ParseObject(request.GetString("body")));
            var index = round++;
            var data = new JsonObject { ["choices"] = new JsonArray(new JsonObject { ["delta"] = respond(index) }) };
            if (inputUsage?.Invoke(index) is > 0 and var tokens)
                data["usage"] = new JsonObject { ["prompt_tokens"] = tokens };
            port!.Reply(new() { ["id"] = request.GetString("id"), ["data"] = "data: " + JsonValues.Serialize(data) + "\n\n", ["done"] = true });
        });
        return new(port, () => provider ?? new("test", "Test", "openai", "http://fixture.invalid", "test", "test"));
    }
}
