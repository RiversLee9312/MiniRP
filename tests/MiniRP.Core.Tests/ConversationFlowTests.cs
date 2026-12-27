using System.Text.Json.Nodes;
using MiniRP.Core;

namespace MiniRP.Core.Tests;

[TestClass]
public sealed class ConversationFlowTests
{
    [TestMethod]
    public async Task OpeningANewChatFirstImportsPriorPresetMemory()
    {
        var workspace = new Workspace(NewRoot());
        workspace.Select(workspace.InitialPreset().Id, null);
        var legacyPath = Path.Combine(workspace.ChatRoot, "agents", "preset.sqlite");
        using (var legacy = new MemoryDb(legacyPath))
        {
            legacy.Write("preset/preferences", "Use the shorter version.");
        }
        workspace.Save();

        await using var engine = new Engine(workspace.Root);
        await Run(engine, new() { ["op"] = "select_chat", ["preset"] = engine.Workspace.PresetId });
        Assert.AreNotEqual(workspace.ChatId, engine.Workspace.ChatId);
        Assert.AreEqual("Use the shorter version.", await Read(engine, "preset", "preset/preferences"));
        Assert.IsTrue(File.Exists(legacyPath));
    }

    [TestMethod]
    public async Task PresetReplyCanBeResumedAfterStoppingAndReopeningTheEditor()
    {
        const string input = "Develop the next scene.";
        const string firstReply = "I am preparing the setting.";
        const string partial = "The scene starts from an empty station.";
        await using var engine = new Engine(NewRoot());
        Configure(engine);
        using var scripts = new MiniRP.Desktop.PluginScripts();
        engine.Dispatch(new() { ["op"] = "message", ["agent"] = "preset", ["text"] = input, ["editor_turn"] = true });
        void Reply(JsonObject request, JsonObject delta, bool done)
        {
            delta = ExtensionTestFixtures.CodeCalls(delta, JsonValues.ParseObject(request.GetString("body")));
            var frame = new JsonObject { ["choices"] = new JsonArray(new JsonObject { ["delta"] = delta }) };
            engine.Dispatch(new() { ["op"] = "io_reply", ["id"] = request.GetString("id"),
                ["data"] = "data: " + JsonValues.Serialize(frame) + "\n\n", ["done"] = done });
        }
        Reply(await ExtensionTestFixtures.NextModel(engine, scripts), new()
        {
            ["content"] = firstReply,
            ["tool_calls"] = new JsonArray(new JsonObject
            {
                ["id"] = "draft-change", ["index"] = 0, ["type"] = "function",
                ["function"] = new JsonObject { ["name"] = "exec",
                    ["arguments"] = PresetScript.Edit("doc.subtitle = 'A committed subtitle';").ToJsonString() }
            })
        }, done: true);
        Reply(await Wait(engine, "http_request", scripts), new() { ["content"] = partial }, done: false);
        Assert.AreEqual(partial, (await Wait(engine, "delta")).GetString("text"));
        engine.Dispatch(new() { ["op"] = "cancel", ["agent"] = "preset" });
        await Wait(engine, "cancelled");
        engine.Dispatch(new() { ["op"] = "open_preset" });
        var reopened = await Wait(engine, "preset_opened");
        Assert.AreEqual("A committed subtitle", reopened.GetObject("config").GetString("subtitle"));
        CollectionAssert.AreEqual(new[] { input, firstReply, partial }, reopened.GetArray("blocks")
            .Select(item => item.GetString("content")).Where(text => text.Length > 0).ToArray());

        var events = await Run(engine, new()
        {
            ["op"] = "message", ["agent"] = "preset", ["text"] = "Continue the scene.", ["editor_turn"] = true
        }, "The station light came on.");
        var prompt = JsonValues.ParseObject(events.Single(item => item.GetString("kind") == "http_request")
            .GetString("body")).GetArray("messages");
        Assert.HasCount(1, prompt.Where(item => item.GetString("tool_call_id") == "draft-change").ToArray());
        Assert.AreEqual("A committed subtitle", engine.Workspace.Config.GetString("subtitle"));
        CollectionAssert.AreEqual(new[] { input, firstReply, partial, "Continue the scene." }, prompt
            .Where(item => item.GetString("role") is "user" or "assistant")
            .Select(item => item.GetString("content")).Where(text => text.Length > 0).ToArray());
    }

    [TestMethod]
    public async Task BranchRestoresWorldAndAgentSessionsButSharesThePreset()
    {
        using var scripts = new MiniRP.Desktop.PluginScripts();
        await using var engine = new Engine(NewRoot());
        Configure(engine);
        var original = (await Run(engine, new() { ["op"] = "select_chat", ["preset"] = engine.Workspace.PresetId })).Single(IsLoaded).GetObject("chat").GetString("id");
        await Run(engine, new() { ["op"] = "rename", ["name"] = "Original" });
        await Run(engine, new() { ["op"] = "message", ["agent"] = "env", ["text"] = "Before world turn" }, "Before world reply.");
        await Run(engine, new() { ["op"] = "message", ["text"] = "Before chat turn" }, "Before chat reply.");
        await Write(engine, "env", "fact", "before");
        await WriteSearchCache(engine, "before");
        var turn = await Run(engine, new() { ["op"] = "message", ["text"] = "Continue the story" }, "Reply");
        var checkpoint = turn.Single(item => item.GetString("kind") == "user");
        Assert.IsFalse(string.IsNullOrEmpty(checkpoint.GetString("version")));

        await Run(engine, new() { ["op"] = "message", ["agent"] = "env", ["text"] = "Update the world" }, "add_fact", "Added.");
        await Run(engine, new() { ["op"] = "message", ["text"] = "After chat turn" }, "After chat reply.");
        await Run(engine, new() { ["op"] = "message", ["agent"] = "preset", ["text"] = "Shared preset edit" }, "Preset updated.");
        await Write(engine, "env", "fact", "after", 1);
        await WriteSearchCache(engine, "after");
        await Write(engine, "preset", "shared", "same preset");

        var events = await Run(engine, new() { ["op"] = "branch", ["chat"] = original,
            ["block"] = checkpoint.GetString("block"), ["mode"] = "edit" });
        var loaded = events.Single(IsLoaded);
        var branch = loaded.GetObject("chat");
        Assert.AreNotEqual(original, branch.GetString("id"));
        Assert.AreEqual("Branch of Original", branch.GetString("name"));
        Assert.HasCount(2, await Page(engine, 0));
        Assert.AreEqual("Continue the story", loaded.GetObject("draft").GetString("text"));
        Assert.IsFalse(events.Any(item => item.GetString("kind") == "generating"));
        Assert.IsFalse(branch.GetArray("blocks").Any(item => item.GetString("content") == "Continue the story"));
        Assert.IsTrue(branch.GetArray("blocks").Any(item => item.GetString("content") == "Shared preset edit"));
        Assert.IsFalse(branch.GetArray("blocks").Any(item => item.GetString("content") == "Update the world"));
        Assert.IsFalse(new RoomFacts(engine.Workspace).Entries().Any());
        Assert.AreEqual("before", await Read(engine, "env", "fact"));
        Assert.AreEqual("same preset", await Read(engine, "preset", "shared"));
        var branchChat = ReadHistory(engine, "chat");
        StringAssert.Contains(branchChat, "Before chat reply.");
        Assert.IsFalse(branchChat.Contains("After chat turn", StringComparison.Ordinal));
        Assert.IsFalse(branchChat.Contains("Continue the story", StringComparison.Ordinal));
        var branchEnv = ReadHistory(engine, "env");
        StringAssert.Contains(branchEnv, "Before world turn");
        Assert.IsFalse(branchEnv.Contains("Update the world", StringComparison.Ordinal));
        await Write(engine, "env", "fact", "branch only", 1);
        var resumed = await Run(engine, new() { ["op"] = "message", ["text"] = "Continue with a different ending" }, "Branch reply");
        var request = JsonValues.ParseObject(resumed.First(item => item.GetString("kind") == "http_request").GetString("body"));
        Assert.AreEqual("Continue with a different ending", request.GetArray("messages").Last().GetString("content"));
        Assert.IsFalse(engine.Workspace.Chat.ContainsKey("draft"));

        await Run(engine, new() { ["op"] = "select_chat", ["preset"] = engine.Workspace.PresetId, ["id"] = original });
        Assert.AreEqual("after", await Read(engine, "env", "fact"));
        Assert.AreEqual("new fact", new RoomFacts(engine.Workspace).Entries().Single().Body);
        Assert.AreEqual("same preset", await Read(engine, "preset", "shared"));
    }

    [TestMethod]
    public async Task ReplyBranchRestoresTheCompletedTurnAndStartsWithAnEmptyDraft()
    {
        await using var engine = new Engine(NewRoot());
        Configure(engine);
        var original = (await Run(engine, new() { ["op"] = "select_chat", ["preset"] = engine.Workspace.PresetId }))
            .Single(IsLoaded).GetObject("chat").GetString("id");
        await Run(engine, new() { ["op"] = "rename", ["name"] = "Original" });
        var turn = await Run(engine, new() { ["op"] = "message", ["text"] = "Remember the first result" },
            "checkpoint_note", "    **First result**");
        var footer = turn.Single(item => item.GetString("kind") == "reply_end");
        Assert.AreEqual("Checking the result.\n\n    **First result**", footer.GetString("reply"));
        Assert.AreEqual(turn.Single(item => item.GetString("kind") == "user").GetString("block"),
            footer.GetString("first_block"));

        await Run(engine, new() { ["op"] = "message", ["agent"] = "env", ["text"] = "Change the world" }, "add_fact", "Changed.");
        await Run(engine, new() { ["op"] = "message", ["text"] = "Later input" }, "Later answer");
        await Write(engine, "chat", "result", "later", 1);

        var events = await Run(engine, new() { ["op"] = "branch", ["chat"] = original,
            ["block"] = footer.GetString("id"), ["mode"] = "reply" });
        var loaded = events.Single(IsLoaded);
        Assert.IsNull(loaded["draft"]);
        Assert.IsFalse(events.Any(item => item.GetString("kind") is "http_request" or "generating"));
        Assert.AreNotEqual(original, engine.Workspace.ChatId);
        Assert.IsFalse(new RoomFacts(engine.Workspace).Entries().Any());
        Assert.AreEqual("first", await Read(engine, "chat", "result"));
        var history = ReadHistory(engine, "chat");
        StringAssert.Contains(history, "**First result**");
        Assert.IsFalse(history.Contains("Later input", StringComparison.Ordinal));
        var blocks = loaded.GetObject("chat").GetArray("blocks");
        Assert.AreEqual(footer.GetString("id"), blocks.Last().GetString("id"));
        Assert.AreEqual(2, engine.Workspace.Chat.GetArray("messages").Count);
    }

    [TestMethod]
    public async Task EnvBranchRestoresTheWorldAndRoutesTheDraftToEnv()
    {
        await using var engine = new Engine(NewRoot());
        Configure(engine);
        var preset = engine.Workspace.PresetId;
        await Run(engine, new() { ["op"] = "select_chat", ["preset"] = preset });
        var original = engine.Workspace.ChatId;
        var turn = await Run(engine, new() { ["op"] = "message", ["agent"] = "env", ["text"] = "Add a fact" }, "add_fact", "Fact added.");
        var message = turn.Single(item => item.GetString("kind") == "user").GetString("block");
        var reply = turn.Single(item => item.GetString("kind") == "reply_end").GetString("id");
        var edit = (await Run(engine, new() { ["op"] = "branch", ["chat"] = original, ["agent"] = "env",
            ["block"] = message, ["mode"] = "edit" })).Single(IsLoaded);
        Assert.AreNotEqual(original, engine.Workspace.ChatId);
        Assert.AreEqual(preset, engine.Workspace.PresetId);
        Assert.AreEqual("env", edit.GetObject("draft").GetString("agent"));
        Assert.AreEqual("Add a fact", edit.GetObject("draft").GetString("text"));
        Assert.IsFalse(new RoomFacts(engine.Workspace).Entries().Any());
        await Run(engine, new() { ["op"] = "message", ["agent"] = "env", ["text"] = "Leave the world alone" }, "No changes.");
        Assert.IsFalse(engine.Workspace.Chat.ContainsKey("draft"));
        await Run(engine, new() { ["op"] = "select_chat", ["preset"] = preset, ["id"] = original });
        var after = (await Run(engine, new() { ["op"] = "branch", ["chat"] = original, ["agent"] = "env",
            ["block"] = reply, ["mode"] = "reply" })).Single(IsLoaded);
        Assert.IsNull(after["draft"]);
        Assert.AreEqual("new fact", new RoomFacts(engine.Workspace).Entries().Single().Body);
        StringAssert.Contains(ReadHistory(engine, "env"), "Fact added.");
    }

    [TestMethod]
    public async Task PresetBranchCreatesAnIndependentPresetAtTheChosenTurn()
    {
        await using var engine = new Engine(NewRoot());
        Configure(engine);
        var original = engine.Workspace.PresetId;
        engine.Dispatch(new() { ["op"] = "open_preset" });
        await Wait(engine, "preset_opened");
        await Write(engine, "preset", "before", "original memory");
        var turn = await Run(engine, new() { ["op"] = "message", ["agent"] = "preset", ["text"] = "Set the subtitle" }, "preset_subtitle", "Subtitle set.");
        var message = turn.Single(item => item.GetString("kind") == "user").GetString("block");
        var reply = turn.Single(item => item.GetString("kind") == "reply_end").GetString("id");
        var edit = (await Run(engine, new() { ["op"] = "branch", ["preset"] = original, ["agent"] = "preset",
            ["block"] = message, ["mode"] = "edit" })).Single(item => item.GetString("kind") == "preset_opened");
        var editedPreset = edit.GetString("preset");
        Assert.IsTrue(WorkspaceIds.IsValid(editedPreset));
        Assert.AreNotEqual(original, editedPreset);
        Assert.AreEqual("Branch of Default", edit.GetObject("config").GetString("name"));
        Assert.AreEqual("", edit.GetObject("config").GetString("subtitle"));
        Assert.AreEqual("Set the subtitle", edit.GetObject("draft").GetString("text"));
        Assert.AreEqual(0, edit.GetArray("blocks").Count);
        Assert.AreEqual("original memory", await Read(engine, "preset", "before"));
        await Write(engine, "preset", "before", "branch memory", 1);
        engine.Dispatch(new() { ["op"] = "open_preset" });
        var reopened = await Wait(engine, "preset_opened");
        Assert.AreEqual("Set the subtitle", reopened.GetObject("draft").GetString("text"));
        engine.Dispatch(new() { ["op"] = "home", ["preset"] = original });
        await Wait(engine, "home");
        engine.Dispatch(new() { ["op"] = "open_preset" });
        await Wait(engine, "preset_opened");
        Assert.AreEqual("original memory", await Read(engine, "preset", "before"));
        var after = (await Run(engine, new() { ["op"] = "branch", ["preset"] = original, ["agent"] = "preset",
            ["block"] = reply, ["mode"] = "reply" })).Single(item => item.GetString("kind") == "preset_opened");
        Assert.AreNotEqual(editedPreset, after.GetString("preset"));
        Assert.IsNull(after["draft"]);
        Assert.AreEqual("A branched subtitle", after.GetObject("config").GetString("subtitle"));
        Assert.AreEqual(reply, after.GetArray("blocks").Last().GetString("id"));
    }

    [TestMethod]
    public async Task PresetDefaultRoomNameAppliesOnlyToNewRoomsAndCanBeUpdatedByEnvAgent()
    {
        await using var engine = new Engine(NewRoot());
        Configure(engine);
        var preset = engine.Workspace.PresetId;
        await Run(engine, new() { ["op"] = "select_chat", ["preset"] = preset });
        var original = engine.Workspace.ChatId;
        await Run(engine, new() { ["op"] = "rename", ["name"] = "Existing room" });
        await Run(engine, new() { ["op"] = "message", ["agent"] = "preset", ["text"] = "Set the default room name" },
            "preset_default_room_name", "Saved.");
        await Run(engine, new() { ["op"] = "select_chat", ["preset"] = preset });
        Assert.AreEqual("The orchard", engine.Workspace.RoomInfo.GetString("name"));
        Assert.AreEqual("default", engine.Workspace.RoomInfo.GetString("title_source"));
        await Run(engine, new() { ["op"] = "message", ["agent"] = "env", ["text"] = "Name the room" }, "env_title", "Named it.");
        Assert.AreEqual("A good title", engine.Workspace.RoomInfo.GetString("name"));
        await Run(engine, new() { ["op"] = "select_chat", ["preset"] = preset, ["id"] = original });
        Assert.AreEqual("Existing room", engine.Workspace.RoomInfo.GetString("name"));
    }

    [TestMethod]
    public async Task FirstConversationUpdateLetsTheExistingEnvAgentNameTheRoomAndRespectsManualTitles()
    {
        await using var engine = new Engine(NewRoot());
        Configure(engine);
        await Run(engine, new() { ["op"] = "select_chat", ["preset"] = engine.Workspace.PresetId });
        await Run(engine, new() { ["op"] = "message", ["agent"] = "env", ["text"] = "Earlier world context" }, "World reply");
        await Run(engine, new() { ["op"] = "message", ["agent"] = "preset", ["text"] = "Private preset fixture" }, "Preset reply");
        Assert.AreEqual("", engine.Workspace.Chat.GetString("name"));
        var requests = await Run(engine, new() { ["op"] = "message", ["text"] = "Chat subject" }, "Chat answer", "env_title", "");
        var titleRequest = requests.Where(item => item.GetString("kind") == "http_request")
            .Select(item => JsonValues.ParseObject(item.GetString("body"))).First(body => body.GetString("model") == "env-fixture");
        var transcript = JsonValues.Serialize(titleRequest.GetArray("messages"));
        StringAssert.Contains(transcript, "Chat subject");
        StringAssert.Contains(transcript, "Chat answer");
        StringAssert.Contains(transcript, "Earlier world context");
        Assert.DoesNotContain("Private preset fixture", transcript);
        Assert.IsTrue(ExtensionTestFixtures.HasSkillInBody(titleRequest, "WorldState"));
        Assert.AreEqual("A good title", engine.Workspace.Chat.GetString("name"));
        Assert.AreEqual("generated", engine.Workspace.RoomInfo.GetString("title_source"));
        var subsequent = await Run(engine, new() { ["op"] = "message", ["text"] = "More discussion" }, "Another reply");
        Assert.AreEqual(1, subsequent.Count(item => item.GetString("kind") == "http_request"));
        var room = engine.Workspace.ChatId;
        await Run(engine, new() { ["op"] = "select_chat", ["preset"] = engine.Workspace.PresetId, ["id"] = room });
        Assert.AreEqual("A good title", engine.Workspace.RoomInfo.GetString("name"));
        await Run(engine, new() { ["op"] = "rename", ["name"] = "Manual title" });
        await Run(engine, new() { ["op"] = "message", ["agent"] = "env", ["text"] = "Follow-up" }, "env_title", "Preserved the title.");
        Assert.AreEqual("Manual title", engine.Workspace.Chat.GetString("name"));
        await Run(engine, new() { ["op"] = "message", ["agent"] = "env", ["text"] = "Please rename this room." }, "requested_title", "Named it.");
        Assert.AreEqual("New requested title", engine.Workspace.Chat.GetString("name"));
    }

    [TestMethod]
    public async Task SwitchingChatCancelsAnUnansweredEnvironmentConversationUpdate()
    {
        await using var engine = new Engine(NewRoot());
        Configure(engine);
        using var scripts = new MiniRP.Desktop.PluginScripts();
        var preset = engine.Workspace.PresetId;
        await Run(engine, new() { ["op"] = "select_chat", ["preset"] = preset });
        var first = engine.Workspace.ChatId;
        engine.Dispatch(new() { ["op"] = "message", ["text"] = "Ferry crossing" });
        var chatRequest = await ExtensionTestFixtures.NextModel(engine, scripts);
        engine.Dispatch(new() { ["op"] = "io_reply", ["id"] = chatRequest.GetString("id"), ["done"] = true,
            ["data"] = "data: {\"choices\":[{\"delta\":{\"content\":\"Chat answer\"}}]}\n\n" });
        var environmentRequest = await ExtensionTestFixtures.NextModel(engine, scripts, includeBackground: _ => true);
        Assert.AreEqual("env-fixture", JsonValues.ParseObject(environmentRequest.GetString("body")).GetString("model"));
        engine.Dispatch(new() { ["op"] = "select_chat", ["preset"] = preset });
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var cancelled = false;
        var switched = false;
        while (!cancelled || !switched)
        {
            foreach (var item in engine.Poll())
            {
                cancelled |= item.GetString("kind") == "cancel_io" && item.GetString("id") == environmentRequest.GetString("id");
                switched |= item.GetString("kind") == "loaded" && item.GetObject("chat").GetString("id") != first;
            }
            await Task.Delay(10, timeout.Token);
        }
        Assert.AreNotEqual(first, engine.Workspace.ChatId);
        Assert.AreEqual("", engine.Workspace.Chat.GetString("name"));
    }

    [TestMethod]
    public async Task RetiredTitleModelCannotReplaceDisabledEnvironmentRouting()
    {
        await using var engine = new Engine(NewRoot());
        engine.Dispatch(new() { ["op"] = "configure", ["provider"] = new JsonObject
            { ["model"] = "chat-fixture", ["protocol"] = "openai", ["url"] = WebUrl.Parse("http://fixture.invalid/v1")!.ToJson() },
            ["agents"] = new JsonObject { ["env"] = new JsonObject(), ["title"] = new JsonObject
            { ["model"] = "retired-title-model", ["url"] = WebUrl.Parse("http://fixture.invalid/v1")!.ToJson() } } });
        await Run(engine, new() { ["op"] = "select_chat", ["preset"] = engine.Workspace.PresetId });
        var events = await Run(engine, new() { ["op"] = "message", ["text"] = "A private fixture message" }, "Chat answer");
        Assert.AreEqual(1, events.Count(item => item.GetString("kind") == "http_request"));
        Assert.AreEqual("", engine.Workspace.RoomInfo.GetString("name"));
        using var db = MemoryDb.ReadOnly(SessionFiles.Conversation(engine.Workspace.ChatRoot, "env"));
        Assert.IsFalse(SessionNotifications.Knows(db, SessionNotifications.ConversationStartedId(engine.Workspace.ChatId)));
        Assert.AreEqual("", (await Page(engine, 0)).Single().GetString("name"));
    }

    [TestMethod]
    public async Task UntitledBranchesAndRetriesDoNotUseTheInputAsARoomName()
    {
        await using var engine = new Engine(NewRoot());
        Configure(engine, environment: false);
        var preset = engine.Workspace.PresetId;
        await Run(engine, new() { ["op"] = "select_chat", ["preset"] = preset });
        var original = engine.Workspace.ChatId;
        const string userText = "Private synthetic conversation material that must never become the stored or displayed title.";
        var events = await Run(engine, new() { ["op"] = "message", ["text"] = userText }, "A fixture reply.");
        var user = events.Single(item => item.GetString("kind") == "user").GetString("block");
        var reply = events.Single(item => item.GetString("kind") == "reply_end").GetString("id");
        Assert.AreEqual("", (await Page(engine, 0)).Single().GetString("name"));

        foreach (var (mode, block) in new[] { ("edit", user), ("reply", reply), ("replay", user) })
        {
            if (engine.Workspace.ChatId != original)
                await Run(engine, new() { ["op"] = "select_chat", ["preset"] = preset, ["id"] = original });
            var branchEvents = await Run(engine, new() { ["op"] = "branch", ["chat"] = original, ["block"] = block, ["mode"] = mode },
                mode == "replay" ? ["A retried fixture reply."] : []);
            var loaded = branchEvents.Single(IsLoaded);
            Assert.AreEqual("", loaded.GetObject("chat").GetString("name"), mode);
            Assert.AreEqual(mode != "replay", loaded.GetObject("chat").GetBoolean("untitled_branch"), mode);
            Assert.AreEqual("", engine.Workspace.RoomInfo.GetString("name"));
            if (mode == "edit") Assert.AreEqual(userText, loaded.GetObject("draft").GetString("text"));
            if (mode == "reply") Assert.AreEqual("", loaded.GetObject("draft").GetString("text"));
        }
        Assert.IsTrue((await Page(engine, 0)).All(item => item.GetString("name").Length == 0));
    }

    [TestMethod]
    public async Task UnnamedEnvironmentUpdateCompletesOnceEvenWithoutATitle()
    {
        await using var engine = new Engine(NewRoot());
        Configure(engine);
        await Run(engine, new() { ["op"] = "select_chat", ["preset"] = engine.Workspace.PresetId });
        await Run(engine, new() { ["op"] = "message", ["text"] = "A private fixture" }, "First answer", "quiet_env");
        Assert.AreEqual("", engine.Workspace.RoomInfo.GetString("name"));
        var events = await Run(engine, new() { ["op"] = "message", ["text"] = "More fixture material" }, "Second answer");
        Assert.AreEqual(1, events.Count(item => item.GetString("kind") == "http_request"));
        Assert.AreEqual("", engine.Workspace.RoomInfo.GetString("name"));
    }

    [TestMethod]
    public async Task EnvironmentUpdateCannotReplaceAConcurrentManualName()
    {
        await using var engine = new Engine(NewRoot());
        Configure(engine);
        using var scripts = new MiniRP.Desktop.PluginScripts();
        await Run(engine, new() { ["op"] = "select_chat", ["preset"] = engine.Workspace.PresetId });
        engine.Dispatch(new() { ["op"] = "message", ["text"] = "Synthetic subject" });
        ExtensionTestFixtures.Reply(engine, await ExtensionTestFixtures.NextModel(engine, scripts), "A fixture answer.");
        var request = await ExtensionTestFixtures.NextModel(engine, scripts, includeBackground: _ => true);
        Assert.IsTrue(ExtensionTestFixtures.HasSkill(request, "WorldState"));
        await Run(engine, new() { ["op"] = "rename", ["name"] = "Manually chosen name" });
        var body = JsonValues.ParseObject(request.GetString("body"));
        var call = ExtensionTestFixtures.CodeCall("set_room_title", new JsonObject { ["title"] = "Automatic name", ["replace_manual"] = true }, body, "fixture-title");
        var frame = new JsonObject { ["choices"] = new JsonArray(new JsonObject { ["delta"] = new JsonObject { ["tool_calls"] = new JsonArray(call) } }) };
        engine.Dispatch(new() { ["op"] = "io_reply", ["id"] = request.GetString("id"), ["done"] = true,
            ["data"] = "data: " + JsonValues.Serialize(frame) + "\n\n" });
        ExtensionTestFixtures.Reply(engine, await ExtensionTestFixtures.NextModel(engine, scripts, includeBackground: _ => true), "");
        await ExtensionTestFixtures.Until(engine, "completed", scripts, match: item => item.GetString("agent") == "env");
        Assert.AreEqual("Manually chosen name", engine.Workspace.RoomInfo.GetString("name"));
        Assert.AreEqual("manual", engine.Workspace.RoomInfo.GetString("title_source"));
    }

    [TestMethod]
    public async Task FailedEnvironmentUpdateLeavesTheNameEmptyWithoutStartingAnotherModel()
    {
        await using var engine = new Engine(NewRoot());
        Configure(engine);
        using var scripts = new MiniRP.Desktop.PluginScripts();
        await Run(engine, new() { ["op"] = "select_chat", ["preset"] = engine.Workspace.PresetId });
        engine.Dispatch(new() { ["op"] = "message", ["text"] = "Private failure fixture" });
        ExtensionTestFixtures.Reply(engine, await ExtensionTestFixtures.NextModel(engine, scripts), "A fixture answer.");
        var request = await ExtensionTestFixtures.NextModel(engine, scripts, includeBackground: _ => true);
        engine.Dispatch(new() { ["op"] = "io_reply", ["id"] = request.GetString("id"), ["error"] = "Fixture EnvAgent is unavailable." });
        await ExtensionTestFixtures.Until(engine, "error", scripts, match: item => item.GetString("agent") == "env");
        Assert.AreEqual("", engine.Workspace.RoomInfo.GetString("name"));
        var next = await Run(engine, new() { ["op"] = "message", ["text"] = "A later fixture" }, "Next answer");
        Assert.AreEqual(1, next.Count(item => item.GetString("kind") == "http_request"));
        Assert.AreEqual("", engine.Workspace.RoomInfo.GetString("name"));
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task SearchSwitchControlsTheSearchSkillWhileCacheStaysReadable(bool enabled)
    {
        await using var engine = new Engine(NewRoot());
        Configure(engine);
        var config = (JsonObject)engine.Workspace.Config.DeepClone();
        config["search_enabled"] = enabled;
        engine.Workspace.CommitConfig(config);
        await Run(engine, new() { ["op"] = "select_chat", ["preset"] = engine.Workspace.PresetId });
        var events = await Run(engine, new() { ["op"] = "message", ["text"] = "Find it" }, "read_cache", "I checked the cache.");
        var requests = events.Where(item => item.GetString("kind") == "http_request").Select(item => JsonValues.ParseObject(item.GetString("body"))).ToArray();
        Assert.IsTrue(requests.Length >= 2);
        Assert.IsTrue(requests.All(request => request.GetString("model") != "search-fixture"));
        if (enabled)
        {
            Assert.IsTrue(ExtensionTestFixtures.OffersInBody(requests[0], "search"));
            Assert.IsTrue(ExtensionTestFixtures.OffersInBody(requests[0], "openUrl"));
            StringAssert.Contains(requests[0].GetArray("messages")[0].GetString("content"), "Search Skill");
        }
        else
        {
            Assert.IsFalse(ExtensionTestFixtures.OffersInBody(requests[0], "search"));
            Assert.IsFalse(ExtensionTestFixtures.OffersInBody(requests[0], "openUrl"));
            Assert.IsFalse(requests[0].GetArray("messages")[0].GetString("content").Contains("Search Skill", StringComparison.Ordinal));
        }
        foreach (var tool in new[] { "realSearch", "realFetch", "virtual_search", "cache_search_results", "cache_page",
            "submitSearchResults", "submitPage", "failRequest", "finishSearch", "finishFetch" })
            Assert.IsFalse(ExtensionTestFixtures.OffersInBody(requests[0], tool), tool);
        Assert.IsFalse(requests[0].GetString("body").Contains("SearchFull", StringComparison.Ordinal));
        var cacheRead = requests[1].GetArray("messages").Last(item => item.GetString("role") == "tool");
        Assert.AreEqual("0", cacheRead.GetString("content"));
    }

    [TestMethod]
    public async Task LibraryReturnsBoundedDisjointPagesAndNewestFirst()
    {
        var workspace = new Workspace(NewRoot());
        for (var index = 0; index < 71; index++)
        {
            workspace.Select(workspace.InitialPreset().Id, null);
            workspace.Chat["name"] = $"Conversation {index}";
            workspace.Save();
        }
        await using var engine = new Engine(workspace.Root);
        var first = await Page(engine, 0);
        var middle = await Page(engine, 30);
        var last = await Page(engine, 60);
        Assert.AreEqual(30, first.Count);
        Assert.AreEqual(30, middle.Count);
        Assert.AreEqual(11, last.Count);
        Assert.AreEqual("Conversation 70", first[0].GetString("name"));
        Assert.AreEqual(71, first.Concat(middle).Concat(last).Select(row => row.GetString("id")).Distinct().Count());
    }

    [TestMethod]
    public async Task TranscriptExportKeepsOnlyTheSelectedPaneAndRefusesActiveTurns()
    {
        var root = NewRoot();
        await using var engine = new Engine(root);
        Configure(engine);
        var preset = engine.Workspace.PresetId;
        await Run(engine, new() { ["op"] = "select_chat", ["preset"] = preset });
        var chat = engine.Workspace.ChatId;
        await Run(engine, new() { ["op"] = "rename", ["name"] = "Transcript fixture" });
        await Run(engine, new() { ["op"] = "message", ["text"] = "第一行\nSecond line" },
            "checkpoint_note", "activate_assets", "fixture_asset", "Chat answer");
        await Run(engine, new() { ["op"] = "message", ["agent"] = "env", ["text"] = "World question" }, "World answer");
        await Run(engine, new() { ["op"] = "message", ["agent"] = "preset", ["text"] = "Preset question" }, "Preset answer");

        var normal = await Export("chat");
        Assert.AreEqual("transcript", normal[0].GetString("type"));
        Assert.AreEqual(chat, normal[0].GetString("chat"));
        Assert.AreEqual("第一行\nSecond line", normal[1].GetString("content"));
        Assert.AreEqual("user", normal[1].GetString("role"));
        Assert.IsTrue(normal.Any(row => row.GetString("type") == "tool"));
        Assert.IsFalse(normal.Any(row => row.GetString("content") is "World answer" or "Preset answer"));
        Assert.AreEqual("World answer", (await Export("env")).Last().GetString("content"));
        Assert.AreEqual("Preset answer", (await Export("preset")).Last().GetString("content"));

        engine.Dispatch(new() { ["op"] = "message", ["text"] = "Leave the turn active" });
        await Wait(engine, "generating");
        var blocked = Path.Combine(root, "blocked.jsonl");
        Assert.ThrowsExactly<InvalidOperationException>(() => engine.Dispatch(Request("chat", blocked)));
        Assert.IsFalse(File.Exists(blocked));
        engine.Dispatch(new() { ["op"] = "cancel" });
        await Wait(engine, "cancelled");

        JsonObject Request(string role, string path) => new()
        {
            ["op"] = "archive_export", ["type"] = "transcript", ["agent"] = role,
            ["preset"] = preset, ["chat"] = chat, ["path"] = path,
        };
        async Task<JsonObject[]> Export(string role)
        {
            var path = Path.Combine(root, role + ".jsonl");
            engine.Dispatch(Request(role, path));
            await Wait(engine, "archive_exported");
            return File.ReadAllLines(path).Select(JsonValues.ParseObject).ToArray();
        }
    }

    [TestMethod]
    public async Task QuoteOnlyMessageReachesTheModelAndRestoresTheAttachmentInABranch()
    {
        await using var engine = new Engine(NewRoot());
        Configure(engine);
        var preset = engine.Workspace.PresetId;
        await Run(engine, new() { ["op"] = "select_chat", ["preset"] = preset });
        var chat = engine.Workspace.ChatId;
        var quote = new JsonObject
        {
            ["id"] = WorkspaceIds.New(),
            ["kind"] = "quote",
            ["text"] = "第一行\r\nSecond line"
        };
        var turn = await Run(engine, new()
        {
            ["op"] = "message", ["text"] = "", ["attachments"] = new JsonArray(quote.DeepClone())
        }, "Reply to the excerpt");
        var accepted = turn.Single(item => item.GetString("kind") == "user");
        Assert.AreEqual("", accepted.GetString("text"));
        Assert.IsTrue(JsonNode.DeepEquals(quote, accepted.GetArray("attachments").Single()));
        var request = JsonValues.ParseObject(turn.First(item => item.GetString("kind") == "http_request").GetString("body"));
        Assert.AreEqual("Quoted passage (reference):\n> 第一行\n> Second line",
            request.GetArray("messages").Last().GetString("content"));

        var path = Path.Combine(engine.Workspace.Root, "quote-transcript.jsonl");
        engine.Dispatch(new() { ["op"] = "archive_export", ["type"] = "transcript", ["agent"] = "chat",
            ["preset"] = preset, ["chat"] = chat, ["path"] = path });
        await Wait(engine, "archive_exported");
        var exported = File.ReadLines(path).Select(JsonValues.ParseObject).Single(row => row.GetString("role") == "user");
        Assert.IsTrue(JsonNode.DeepEquals(quote, exported.GetArray("attachments").Single()));

        var branch = (await Run(engine, new() { ["op"] = "branch", ["chat"] = chat,
            ["block"] = accepted.GetString("block"), ["mode"] = "edit" })).Single(IsLoaded);
        var draft = branch.GetObject("draft");
        Assert.AreEqual("", draft.GetString("text"));
        Assert.IsTrue(JsonNode.DeepEquals(quote, draft.GetArray("attachments").Single()));
    }

    [TestMethod]
    public async Task GeminiReceivesVideoReferenceWithoutUploadingBytes()
    {
        var root = NewRoot();
        await using var engine = new Engine(root);
        Configure(engine, "gemini");
        await Run(engine, new() { ["op"] = "select_chat", ["preset"] = engine.Workspace.PresetId });
        var attachments = Path.Combine(root, "attachments");
        Directory.CreateDirectory(attachments);
        File.WriteAllBytes(Path.Combine(attachments, "movie"), [1, 2, 3, 4]);
        var result = await Run(engine, new()
        {
            ["op"] = "message",
            ["text"] = "Describe this clip",
            ["attachments"] = new JsonArray(new JsonObject { ["id"] = "movie", ["name"] = "clip.mp4", ["mime"] = "video/mp4" })
        }, "Clip reply");
        var outbound = result.First(item => item.GetString("kind") == "http_request");
        Assert.AreEqual("http://fixture.invalid/v1/models/chat-fixture:streamGenerateContent?alt=sse", SkillUrlValue.Read(outbound["url"], "web"));
        var request = JsonValues.ParseObject(outbound.GetString("body"));
        var parts = request.GetArray("contents").Last().GetArray("parts");
        Assert.IsFalse(parts.Any(part => part?["inlineData"] is not null));
        StringAssert.Contains(parts[0].GetString("text"), "minirp://assets/minirp.attachments/movie");
        Assert.IsFalse(JsonValues.Serialize(engine.Workspace.Chat).Contains("AQIDBA==", StringComparison.Ordinal));
        Assert.AreEqual("movie", engine.Workspace.Chat.GetArray("messages")[0].GetArray("attachments")[0].GetString("id"));
    }

    [TestMethod]
    [DataRow("preset")]
    [DataRow("env")]
    [DataRow("chat")]
    public async Task TextOnlyResponsesAgentsReceiveJpegAsAnAssetReference(string agent)
    {
        var root = NewRoot();
        await using var engine = new Engine(root);
        const string endpoint = "https://opencode.ai/inference/go/openai/v1";
        var provider = new JsonObject
        {
            ["url"] = WebUrl.Parse(endpoint)!.ToJson(), ["protocol"] = "responses", ["model"] = "glm-5.3",
            ["input_modalities"] = new JsonArray("text"), ["reasoning_effort"] = "max"
        };
        engine.Dispatch(new() { ["op"] = "configure", ["provider"] = provider.DeepClone(),
            ["agents"] = new JsonObject { ["preset"] = provider.DeepClone(),
                ["env"] = provider.DeepClone() } });
        await Run(engine, new() { ["op"] = "select_chat", ["preset"] = engine.Workspace.PresetId });
        var directory = Directory.CreateDirectory(Path.Combine(root, "attachments"));
        var id = WorkspaceIds.New();
        File.WriteAllBytes(Path.Combine(directory.FullName, id), [0xff, 0xd8, 0xff, 0xd9]);
        var events = await Run(engine, new() { ["op"] = "message", ["agent"] = agent, ["text"] = "Read this picture",
            ["attachments"] = new JsonArray(new JsonObject { ["id"] = id, ["name"] = "fixture.jpg", ["mime"] = "image/jpeg" }) },
            agent == "chat" ? ["Picture referenced.", "quiet_env"] : ["Picture referenced."]);
        var outbound = events.Single(item => item.GetString("kind") == "http_request" && SkillUrlValue.Read(item["url"], "web") == endpoint + "/responses" &&
            !ExtensionTestFixtures.IsBackgroundEnvRequest(item));
        var body = JsonValues.ParseObject(outbound.GetString("body"));
        var user = body.GetArray("input").Last(item => item.GetString("role") == "user").GetString("content");
        StringAssert.Contains(user, "Read this picture");
        StringAssert.Contains(user, MessageAttachments.AssetPrefix + id);
        StringAssert.Contains(user, "fixture.jpg");
        Assert.IsFalse(outbound.GetString("body").Contains("data:image/", StringComparison.Ordinal));
        if (agent == "chat")
        {
            var notification = events.Single(ExtensionTestFixtures.IsFirstConversationUpdate);
            var environmentBody = notification.GetString("body");
            StringAssert.Contains(environmentBody, "Read this picture");
            Assert.IsFalse(environmentBody.Contains("data:image/", StringComparison.Ordinal));
            Assert.IsFalse(environmentBody.Contains("\"input_image\"", StringComparison.Ordinal));
            Assert.IsFalse(environmentBody.Contains(Convert.ToBase64String([0xff, 0xd8, 0xff, 0xd9]), StringComparison.Ordinal));
        }
        Assert.IsTrue(events.Any(item => item.GetString("kind") == "completed" && item.GetString("text") == "Picture referenced."));
    }

    private static string NewRoot() => Path.Combine(Path.GetTempPath(), "minirp-flow-" + Guid.NewGuid().ToString("N"));
    [TestMethod]
    [DataRow("chat")]
    [DataRow("env")]
    [DataRow("preset")]
    public async Task RetryBranchesBeforeTheUserMessageAndReplaysItExactlyOnce(string role)
    {
        await using var engine = new Engine(NewRoot());
        Configure(engine);
        await Run(engine, new() { ["op"] = "select_chat", ["preset"] = engine.Workspace.PresetId });
        var parent = engine.Workspace.ChatId;
        var original = engine.Workspace.PresetId;
        var events = await Run(engine, new() { ["op"] = "message", ["agent"] = role, ["text"] = "Unique initial request" }, "Parent answer");
        var first = events.Single(item => item.GetString("kind") == "user").GetString("block");
        var owners = new List<string> { role == "preset" ? original : parent };
        async Task AssertSidebar()
        {
            engine.Dispatch(new() { ["op"] = "library_page", ["preset"] = role == "preset" ? "" : engine.Workspace.PresetId, ["limit"] = 30 });
            var rows = (await Wait(engine, "library_page")).GetArray("items");
            var visibleOwners = rows.Where(row => owners.Contains(row.GetString("id"))).ToArray();
            Assert.HasCount(1, visibleOwners);
            Assert.AreEqual(role == "preset" ? engine.Workspace.PresetId : engine.Workspace.ChatId, visibleOwners[0].GetString("id"));
            if (role != "preset")
            {
                engine.Dispatch(new() { ["op"] = "search_chats", ["preset"] = engine.Workspace.PresetId, ["query"] = "Unique initial request" });
                var matches = (await Wait(engine, "chat_search")).GetArray("items");
                Assert.HasCount(1, matches);
                Assert.AreEqual(engine.Workspace.ChatId, matches[0].GetString("id"));
            }
        }
        for (var attempt = 0; attempt < 2; attempt++)
        {
            var input = events.Single(item => item.GetString("kind") == "user").GetString("block");
            events = await Run(engine, new() { ["op"] = "branch", ["preset"] = engine.Workspace.PresetId,
                ["agent"] = role, ["mode"] = "replay", ["chat"] = engine.Workspace.ChatId, ["block"] = input }, "Child answer");
            var request = events.Single(item => item.GetString("kind") == "http_request");
            var messages = JsonValues.ParseObject(request.GetString("body")).GetArray("messages");
            Assert.AreEqual(1, messages.Count(message => message.GetString("content") == "Unique initial request"));
            Assert.IsFalse(messages.Any(message => message.GetString("content") is "Parent answer" or "Child answer"));
            if (role == "preset")
            {
                Assert.AreNotEqual(original, engine.Workspace.PresetId);
                var opened = events.Single(item => item.GetString("kind") == "preset_opened");
                Assert.IsNull(opened["draft"], "Retry input must not appear in the editor's draft.");
            }
            else Assert.AreNotEqual(parent, engine.Workspace.ChatId);
            owners.Add(role == "preset" ? engine.Workspace.PresetId : engine.Workspace.ChatId);
            foreach (var kind in new[] { "user", "reply_end" })
            {
                var row = events.Single(e => e.GetString("kind") == kind);
                Assert.AreEqual(attempt + 1, row.GetInt32("retry_index"));
                CollectionAssert.AreEqual(owners, row.GetArray("retry_branches").Select(id => id!.ToString()).ToList());
            }
            await AssertSidebar();
        }
        async Task Switch(string block, int position)
        {
            var result = await Run(engine, new() { ["op"] = "branch", ["preset"] = engine.Workspace.PresetId,
                ["agent"] = role, ["mode"] = "switch", ["chat"] = engine.Workspace.ChatId, ["block"] = block, ["target"] = owners[position] });
            Assert.IsFalse(result.Any(e => e.GetString("kind") is "user" or "http_request" or "reply_end"));
            Assert.AreEqual(owners[position], role == "preset" ? engine.Workspace.PresetId : engine.Workspace.ChatId);
            var restored = result.SelectMany(e => (role == "preset" ? e : e.GetObject("chat")).GetArray("blocks")).First(e => e.GetString("kind") == "user");
            Assert.AreEqual(position, restored.GetInt32("retry_index"));
            Assert.AreEqual(3, restored.GetArray("retry_branches").Count);
            await AssertSidebar();
        }
        await Switch(events.Single(e => e.GetString("kind") == "reply_end").GetString("id"), 0);
        await Switch(first, 2);
        var current = engine.Workspace.ChatId;
        var preset = engine.Workspace.PresetId;
        var last = events.Single(e => e.GetString("kind") == "user").GetString("block");
        foreach (var (id, target) in new[] { (last, WorkspaceIds.New()), (first, owners[0]), (last, owners[2]) })
        {
            engine.Dispatch(new() { ["op"] = "branch", ["preset"] = preset, ["chat"] = current, ["agent"] = role,
                ["mode"] = "switch", ["block"] = id, ["target"] = target });
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            while (!engine.Poll().Any(e => e.GetString("kind") == "error")) await Task.Delay(10, timeout.Token);
            Assert.AreEqual(current, engine.Workspace.ChatId);
            Assert.AreEqual(preset, engine.Workspace.PresetId);
        }
    }

    [TestMethod]
    public void RetryBranchesAreLocalOrderedAndIsolatedAfterRestartAndDeletion()
    {
        var workspace = new Workspace(NewRoot());
        var preset = workspace.InitialPreset().Id;
        var a = new WorkspaceCatalog.RetryPoint(preset, WorkspaceIds.New(), "chat", WorkspaceIds.New(), "source");
        var b = a with { Owner = WorkspaceIds.New(), Block = "second" };
        var c = a with { Owner = WorkspaceIds.New(), Block = "third" };
        using (var index = new WorkspaceCatalog(workspace))
        {
            index.LinkRetry(a, b.Owner, b.Block);
            index.LinkRetry(b, c.Owner, c.Block);
            index.LinkRetry(a, b.Owner, b.Block);
        }
        using var reopened = new WorkspaceCatalog(workspace);
        CollectionAssert.AreEqual(new[] { a.Owner, b.Owner, c.Owner }, reopened.Variants(b));
        foreach (var invalid in new[] { a with { Scope = WorkspaceIds.New() }, a with { Agent = "env" },
            a with { Scene = "" }, a with { Block = b.Block }, a with { Owner = b.Owner } })
            Assert.AreEqual(0, reopened.Variants(invalid).Length);
        reopened.RemoveChat(preset, a.Owner);
        CollectionAssert.AreEqual(new[] { b.Owner, c.Owner }, reopened.Variants(c));
        reopened.RemovePreset(preset);
        Assert.AreEqual(0, reopened.Variants(c).Length);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void SidebarGroupsTransitiveRetriesAndRemembersTheSelectedVariantAfterRestart(bool presets)
    {
        var workspace = new Workspace(NewRoot());
        var scope = presets ? "" : workspace.InitialPreset().Id;
        var original = WorkspaceIds.New();
        var related = WorkspaceIds.New();
        var retryOfAnotherTurn = WorkspaceIds.New();
        var interruptedRetry = WorkspaceIds.New();
        var explicitBranch = WorkspaceIds.New();
        var ids = new[] { original, related, retryOfAnotherTurn, interruptedRetry, explicitBranch };
        using (var index = new WorkspaceCatalog(workspace))
        {
            foreach (var id in ids)
            {
                if (presets) index.Preset(id, id);
                else index.Chat(scope, id, id, "2026-01-01T00:00:00Z");
            }
            var role = presets ? "preset" : "chat";
            index.LinkRetry(new(scope, original, role, "", "first"), related, "retry-first");
            index.LinkRetry(new(scope, related, role, "", "second"), retryOfAnotherTurn, "retry-second");
            index.RegisterRetryBranch(scope, retryOfAnotherTurn, interruptedRetry);
            index.MarkRetryOpened(scope, original);
        }
        using var reopened = new WorkspaceCatalog(workspace);
        var rows = reopened.SidebarPage(scope, 0, 30, "").Where(row => ids.Contains(row.GetString("id"))).ToArray();
        CollectionAssert.AreEquivalent(new[] { original, explicitBranch }, rows.Select(row => row.GetString("id")).ToArray());
        var otherSelection = reopened.SidebarPage(scope, 0, 30, retryOfAnotherTurn).Where(row => ids.Contains(row.GetString("id"))).ToArray();
        CollectionAssert.AreEquivalent(new[] { retryOfAnotherTurn, explicitBranch }, otherSelection.Select(row => row.GetString("id")).ToArray());
        Assert.IsEmpty(reopened.Variants(new(scope, interruptedRetry, presets ? "preset" : "chat", "", "unrecorded")));
    }

    [TestMethod]
    public async Task RetryBranchSwitchRestoresOnlyTheEnsembleSceneAndNeverReposts()
    {
        var root = NewRoot();
        var preset = ExtensionTestFixtures.WriteEnsemblePreset(root);
        var fixture = new Workspace(root, seedDefaultPreset: false);
        fixture.Select(preset, null);
        var hub = new EnsembleConversation(fixture);
        var scene = hub.List().First(chat => chat.GetString("name") == "Bridge").GetString("id");
        fixture.Chat.GetObject("ensemble")["disabled_characters"] = new JsonObject { ["ada"] = true, ["bryn"] = true };
        if (!hub.PlayerCanRead(scene)) hub.ChangePresence(hub.PlayerId, scene, true, "", _ => { });
        fixture.Save();
        await using var engine = new Engine(root, seedDefaultPreset: false);
        await Run(engine, new() { ["op"] = "select_chat", ["preset"] = preset, ["id"] = fixture.ChatId });
        engine.Dispatch(new() { ["op"] = "message", ["chat"] = fixture.ChatId, ["preset"] = preset,
            ["agent"] = "chat", ["conversation"] = scene, ["text"] = "Open the hatch." });
        var input = (await Wait(engine, "ensemble_message")).GetObject("item");
        var replayed = await Run(engine, new() { ["op"] = "branch", ["chat"] = fixture.ChatId, ["preset"] = preset,
            ["agent"] = "chat", ["conversation"] = scene, ["mode"] = "replay", ["block"] = input.GetString("id") });
        var child = replayed.Single(row => row.GetString("kind") == "ensemble_message").GetObject("item");
        Assert.AreEqual(1, child.GetInt32("retry_index"));
        var restored = await Run(engine, new() { ["op"] = "branch", ["chat"] = engine.Workspace.ChatId, ["preset"] = preset,
            ["agent"] = "chat", ["conversation"] = scene, ["mode"] = "switch", ["target"] = fixture.ChatId, ["block"] = child.GetString("id") });
        Assert.AreEqual(fixture.ChatId, engine.Workspace.ChatId);
        Assert.IsFalse(restored.Any(row => row.GetString("kind") == "ensemble_message"));
        var loaded = restored.Single(row => row.GetString("kind") == "ensemble_chat_loaded" && row.GetString("conversation") == scene);
        var original = loaded.GetArray("blocks").Single(block => block.GetString("content") == "Open the hatch.");
        Assert.AreEqual(input.GetString("id"), original.GetString("id"));
        Assert.AreEqual(2, original.GetArray("retry_branches").Count);
    }

    [TestMethod]
    public async Task RetryBranchNavigationCannotBeInjectedByImportedTranscriptFields()
    {
        var root = NewRoot();
        var workspace = new Workspace(root);
        var preset = workspace.InitialPreset().Id;
        workspace.Select(preset, null);
        var other = workspace.ChatId;
        workspace.Save();
        workspace.Select(preset, null);
        var owner = workspace.ChatId;
        Assert.AreNotEqual(other, owner);
        var block = JsonValues.NewId();
        workspace.Chat["blocks"] = new JsonArray(new JsonObject
        {
            ["kind"] = "user", ["id"] = block, ["agent"] = "chat", ["content"] = "Synthetic input",
            ["version"] = JsonValues.NewId(), ["retry_index"] = 0,
            ["retry_branches"] = new JsonArray(JsonValue.Create(owner), JsonValue.Create(other))
        });
        workspace.Save();
        await using var engine = new Engine(root);
        var loaded = await Run(engine, new() { ["op"] = "select_chat", ["preset"] = preset, ["id"] = owner });
        var input = loaded.Single(IsLoaded).GetObject("chat").GetArray("blocks").OfType<JsonObject>()
            .Single(row => row.GetString("id") == block);
        Assert.IsFalse(input.ContainsKey("retry_branches") || input.ContainsKey("retry_index"));
        engine.Dispatch(new() { ["op"] = "branch", ["mode"] = "switch", ["preset"] = preset, ["chat"] = owner,
            ["agent"] = "chat", ["block"] = block, ["target"] = other });
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (!engine.Poll().Any(e => e.GetString("kind") == "error")) await Task.Delay(10, timeout.Token);
        Assert.AreEqual(owner, engine.Workspace.ChatId);
    }

    private static bool IsLoaded(JsonNode? item) => item.GetString("kind") == "loaded";
    private static void Configure(Engine engine, string protocol = "openai", bool environment = true)
    {
        static JsonObject Model(string name, string protocol) => new() { ["model"] = name, ["protocol"] = protocol, ["url"] = WebUrl.Parse("http://fixture.invalid/v1")!.ToJson() };
        engine.Dispatch(new() { ["op"] = "configure", ["provider"] = Model("chat-fixture", protocol), ["agents"] = new JsonObject
        {
            ["env"] = environment ? Model("env-fixture", "openai") : new JsonObject(), ["search"] = Model("search-fixture", "openai")
        } });
    }

    // Verify the exact branch image without exposing internal records via the host inspector.
    private static string ReadHistory(Engine engine, string role)
    {
        using var snapshot = MemoryDb.ReadOnly(SessionFiles.Conversation(engine.Workspace.ChatRoot, role));
        return snapshot.Get("_context/history") ?? throw new AssertFailedException("Missing conversation history.");
    }

    private static async Task Write(Engine engine, string role, string key, string body, int revision = 0) =>
        await Memory(engine, role, "db_write", new() { ["key"] = key, ["content"] = body, ["expected_revision"] = revision });

    private static Task WriteSearchCache(Engine engine, string query)
    {
        var cache = SearchCache.ForRoom(engine.Workspace);
        cache.EnsureMigrated();
        var text = "# " + query + "\n\nCached body " + query;
        var asset = new SearchCache.CacheAsset(SearchCache.NewAssetUrl(),
            ResearchAssets.Hash(ResearchLibrary.Utf8.GetBytes(text)), true,
            new JsonObject { ["title"] = query, ["url"] = WebUrl.Parse("https://fixture.invalid/" + query)!.ToJson() }, text);
        var record = SearchCache.PublicRecord(asset);
        cache.WriteRetained([asset], new Dictionary<string, JsonObject>(StringComparer.Ordinal) { ["https://fixture.invalid/" + query] = record },
            new Dictionary<string, JsonArray>(StringComparer.Ordinal));
        engine.Workspace.Save();
        return Task.CompletedTask;
    }

    private static async Task<string> Read(Engine engine, string role, string key) =>
        (await Memory(engine, role, "db_read", new() { ["key"] = key })).GetString("content");

    private static async Task<JsonObject> Memory(Engine engine, string role, string tool, JsonObject arguments)
    {
        engine.Dispatch(new() { ["op"] = "memory", ["agent"] = role, ["tool"] = tool, ["arguments"] = arguments });
        return (await Wait(engine, "memory")).GetObject("result");
    }

    private static async Task<JsonArray> Page(Engine engine, int offset)
    {
        engine.Dispatch(new() { ["op"] = "library_page", ["preset"] = engine.Workspace.PresetId, ["offset"] = offset, ["limit"] = 30 });
        return (await Wait(engine, "library_page")).GetArray("items");
    }

    private static async Task<JsonObject> Wait(Engine engine, string kind, MiniRP.Desktop.PluginScripts? scripts = null)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (true)
        {
            foreach (var item in engine.Poll().OfType<JsonObject>())
            {
                if (scripts is not null && ExtensionTestFixtures.Script(engine.Port, scripts, item, timeout.Token)) continue;
                if (kind != "http_request" && item.GetString("kind") == "http_request" && ExtensionTestFixtures.IsFirstConversationUpdate(item))
                {
                    ExtensionTestFixtures.Reply(engine, item, "");
                    continue;
                }
                Assert.AreNotEqual("error", item.GetString("kind"), item.GetString("message"));
                if (item.GetString("kind") == kind)
                {
                    return item;
                }
            }
            await Task.Delay(10, timeout.Token);
        }
    }

    private static async Task<List<JsonObject>> Run(Engine engine, JsonObject command, params string[] responses)
    {
        using var scripts = new MiniRP.Desktop.PluginScripts();
        return await Run(engine, scripts, command, responses);
    }

    private static async Task<List<JsonObject>> Run(Engine engine, MiniRP.Desktop.PluginScripts scripts, JsonObject command, params string[] responses)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var events = new List<JsonObject>();
        var busyFinished = false;
        var expectsEnvironment = command.GetString("op") == "message" && command.GetString("agent", "chat") == "chat" &&
            responses.Any(text => text is "env_title" or "quiet_env");
        var environmentFinished = false;
        var observedIncidentalEnvironment = false;
        var hadPendingEnvironment = PendingConversationStart(engine);
        var response = 0;
        engine.Dispatch(command);
        do
        {
            foreach (var item in engine.Poll().OfType<JsonObject>())
            {
                if (!expectsEnvironment && item.GetString("kind") == "http_request" && ExtensionTestFixtures.IsFirstConversationUpdate(item))
                {
                    observedIncidentalEnvironment = true;
                    ExtensionTestFixtures.Reply(engine, item, "");
                    continue;
                }
                events.Add(item);
                var kind = item.GetString("kind");
                Assert.AreNotEqual("error", kind, item.GetString("message"));
                if (kind == "plugin_script")
                    engine.Dispatch(new() { ["op"] = "io_reply", ["id"] = item.GetString("id"),
                        ["result"] = scripts.Step(item, timeout.Token, engine.Port.TakeBinary, engine.Port.WriteBinary) });
                if (kind == "plugin_isolate_close") scripts.Close(item.GetString("isolate"));
                if (kind == "http_request")
                {
                    var body = JsonValues.ParseObject(item.GetString("body"));
                    Assert.IsLessThan(responses.Length, response, "Unexpected model call.");
                    var text = responses[response];
                    var tool = text switch
                    {
                        "activate_search" => ("activateSkill", """{"name":"Search"}"""),
                        "activate_assets" => ("activateSkill", """{"name":"Assets"}"""),
                        "fixture_asset" => ("create_asset", """{"name":"fixture.txt","text":"Synthetic trace"}"""),
                        "search_before" => ("search", """{"query":"before checkpoint"}"""),
                        "search_after" => ("search", """{"query":"after checkpoint"}"""),
                        "submitSearchResults" => ("submitSearchResults", """{"refs":[]}"""),
                        "checkpoint_note" => ("exec", new JsonObject { ["code"] = "const u=await api.Storage.getLibrary('memory'); await using d=await api.Library.transform(u); await d.put('notes',{content:'first'},'result'); await d.finish();" }.ToJsonString()),
                        "add_fact" => ("exec", new JsonObject { ["code"] = "await using d=await api.Library.transform(await api.Storage.getLibrary('knowledge')); await d.put('entries',{title:'Fact',category:'World facts',body:'new fact'},'7d63ff44-cd10-466e-903b-4f6ac6e58b44'); await d.finish();" }.ToJsonString()),
                        "preset_subtitle" => ("exec", PresetScript.Edit("doc.subtitle = 'A branched subtitle';").ToJsonString()),
                        "preset_default_room_name" => ("exec", PresetScript.Edit("doc.default_room_name = 'The orchard';").ToJsonString()),
                        "read_cache" => ("exec", new JsonObject { ["code"] = "await using d=await api.Library.read(await api.Storage.getLibrary('research')); return await d.count('queries');" }.ToJsonString()),
                        "env_title" => ("set_room_title", """{"title":"A good title"}"""),
                        "requested_title" => ("set_room_title", """{"title":"New requested title","replace_manual":true}"""),
                        _ => ("", "")
                    };
                    response++;
                    var delta = tool.Item1.Length > 0
                        ? new JsonObject { ["tool_calls"] = new JsonArray(ExtensionTestFixtures.CodeCall(tool.Item1,
                            JsonValues.ParseObject(tool.Item2), body, $"tool-{response}")) }
                        : new JsonObject { ["content"] = text == "quiet_env" ? "" : text };
                    if (text == "checkpoint_note") delta["content"] = "Checking the result.";
                    var responseText = text == "quiet_env" ? "" : text;
                    var stream = body switch
                    {
                        _ when body.ContainsKey("input") => new JsonObject { ["type"] = "response.completed", ["response"] = new JsonObject
                        { ["status"] = "completed", ["output"] = new JsonArray(new JsonObject { ["type"] = "message", ["role"] = "assistant",
                            ["content"] = new JsonArray(new JsonObject { ["type"] = "output_text", ["text"] = responseText }) }) } },
                        _ when body.ContainsKey("contents") => new JsonObject { ["candidates"] = new JsonArray(new JsonObject { ["content"] = new JsonObject { ["parts"] = new JsonArray(new JsonObject { ["text"] = responseText }) } }) },
                        _ => new JsonObject { ["choices"] = new JsonArray(new JsonObject { ["delta"] = delta }) }
                    };
                    engine.Dispatch(new() { ["op"] = "io_reply", ["id"] = item.GetString("id"), ["done"] = true, ["data"] = "data: " + JsonValues.Serialize(stream) + "\n\n" });
                }
                busyFinished |= kind == "busy" && !item.GetBoolean("value");
                environmentFinished |= kind == "completed" && item.GetString("agent") == "env";
            }
            if (response == responses.Length && busyFinished && (!(expectsEnvironment || observedIncidentalEnvironment) || environmentFinished) &&
                (hadPendingEnvironment || !PendingConversationStart(engine)))
            {
                return events;
            }
            await Task.Delay(10, timeout.Token);
        } while (true);
    }

    private static bool PendingConversationStart(Engine engine)
    {
        if (engine.Workspace.ChatId.Length == 0) return false;
        var path = SessionFiles.Conversation(engine.Workspace.ChatRoot, "env");
        if (!File.Exists(path)) return false;
        using var db = MemoryDb.ReadOnly(path);
        return db.Get(SessionNotifications.NotificationPrefix + SessionNotifications.ConversationStartedId(engine.Workspace.ChatId)) is not null;
    }
}
