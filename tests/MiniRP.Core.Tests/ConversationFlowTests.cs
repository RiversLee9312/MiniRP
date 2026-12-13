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
        var savedSubtitle = engine.Workspace.Config.GetString("subtitle");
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
                    ["arguments"] = PresetScript.Edit("doc.subtitle = 'A staged subtitle';").ToJsonString() }
            })
        }, done: true);
        Reply(await Wait(engine, "http_request", scripts), new() { ["content"] = partial }, done: false);
        Assert.AreEqual(partial, (await Wait(engine, "delta")).GetString("text"));
        engine.Dispatch(new() { ["op"] = "cancel", ["agent"] = "preset" });
        await Wait(engine, "cancelled");
        engine.Dispatch(new() { ["op"] = "open_preset" });
        var reopened = await Wait(engine, "preset_opened");
        Assert.AreEqual(savedSubtitle, reopened.GetObject("config").GetString("subtitle"));
        CollectionAssert.AreEqual(new[] { input, firstReply, partial }, reopened.GetArray("blocks")
            .Select(item => item.GetString("content")).Where(text => text.Length > 0).ToArray());

        var events = await Run(engine, new()
        {
            ["op"] = "message", ["agent"] = "preset", ["text"] = "Continue the scene.", ["editor_turn"] = true
        }, "The station light came on.");
        var prompt = JsonValues.ParseObject(events.Single(item => item.GetString("kind") == "http_request")
            .GetString("body")).GetArray("messages");
        Assert.IsFalse(prompt.Any(item => item.GetString("tool_call_id") == "draft-change" ||
            item.GetArray("tool_calls").Any(call => call.GetString("id") == "draft-change")));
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
        await Run(engine, scripts, new() { ["op"] = "message", ["text"] = "Before chat turn" },
            "activate_search", "search_before", "submit_search_results", "Before chat reply.");
        await Write(engine, "env", "fact", "before");
        await Write(engine, "search", "query", "before");
        var turn = await Run(engine, new() { ["op"] = "message", ["text"] = "Continue the story" }, "Reply");
        var checkpoint = turn.Single(item => item.GetString("kind") == "user");
        Assert.IsFalse(string.IsNullOrEmpty(checkpoint.GetString("version")));

        await Run(engine, new() { ["op"] = "message", ["agent"] = "env", ["text"] = "Update the world" }, "add_fact", "Added.");
        await Run(engine, scripts, new() { ["op"] = "message", ["text"] = "After chat turn" },
            "activate_search", "search_after", "submit_search_results", "After chat reply.");
        await Run(engine, new() { ["op"] = "message", ["agent"] = "preset", ["text"] = "Shared preset edit" }, "Preset updated.");
        await Write(engine, "env", "fact", "after", 1);
        await Write(engine, "search", "query", "after", 1);
        await Write(engine, "preset", "shared", "same preset");

        var events = await Run(engine, new() { ["op"] = "branch", ["chat"] = original,
            ["block"] = checkpoint.GetString("block"), ["mode"] = "edit" });
        var loaded = events.Single(IsLoaded);
        var branch = loaded.GetObject("chat");
        Assert.AreNotEqual(original, branch.GetString("id"));
        Assert.AreEqual("Continue the story", loaded.GetObject("draft").GetString("text"));
        Assert.IsFalse(events.Any(item => item.GetString("kind") == "generating"));
        Assert.IsFalse(branch.GetArray("blocks").Any(item => item.GetString("content") == "Continue the story"));
        Assert.IsTrue(branch.GetArray("blocks").Any(item => item.GetString("content") == "Shared preset edit"));
        Assert.IsFalse(branch.GetArray("blocks").Any(item => item.GetString("content") == "Update the world"));
        Assert.AreEqual(0, engine.Workspace.State.GetArray("canon").Count);
        Assert.AreEqual("before", await Read(engine, "env", "fact"));
        Assert.AreEqual("before", await Read(engine, "search", "query"));
        Assert.AreEqual("same preset", await Read(engine, "preset", "shared"));
        var branchChat = await Read(engine, "chat", "_context/history");
        StringAssert.Contains(branchChat, "Before chat reply.");
        Assert.IsFalse(branchChat.Contains("After chat turn", StringComparison.Ordinal));
        Assert.IsFalse(branchChat.Contains("Continue the story", StringComparison.Ordinal));
        var branchEnv = await Read(engine, "env", "_context/history");
        StringAssert.Contains(branchEnv, "Before world turn");
        Assert.IsFalse(branchEnv.Contains("Update the world", StringComparison.Ordinal));
        var branchSearch = await Read(engine, "search", "_context/history");
        StringAssert.Contains(branchSearch, "before checkpoint");
        Assert.IsFalse(branchSearch.Contains("after checkpoint", StringComparison.Ordinal));
        await Write(engine, "env", "fact", "branch only", 1);
        var resumed = await Run(engine, new() { ["op"] = "message", ["text"] = "Continue with a different ending" }, "Branch reply");
        var request = JsonValues.ParseObject(resumed.First(item => item.GetString("kind") == "http_request").GetString("body"));
        Assert.AreEqual("Continue with a different ending", request.GetArray("messages").Last().GetString("content"));
        Assert.IsFalse(engine.Workspace.Chat.ContainsKey("draft"));

        await Run(engine, new() { ["op"] = "select_chat", ["preset"] = engine.Workspace.PresetId, ["id"] = original });
        Assert.AreEqual("after", await Read(engine, "env", "fact"));
        Assert.AreEqual("after", await Read(engine, "search", "query"));
        StringAssert.Contains(await Read(engine, "search", "_context/history"), "after checkpoint");
        Assert.AreEqual("new fact", engine.Workspace.State.GetArray("canon").Single()!.ToString());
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
        Assert.AreEqual(0, engine.Workspace.State.GetArray("canon").Count);
        Assert.AreEqual("first", await Read(engine, "chat", "result"));
        var history = await Read(engine, "chat", "_context/history");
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
        Assert.AreEqual(0, engine.Workspace.State.GetArray("canon").Count);
        await Run(engine, new() { ["op"] = "message", ["agent"] = "env", ["text"] = "Leave the world alone" }, "No changes.");
        Assert.IsFalse(engine.Workspace.Chat.ContainsKey("draft"));
        await Run(engine, new() { ["op"] = "select_chat", ["preset"] = preset, ["id"] = original });
        var after = (await Run(engine, new() { ["op"] = "branch", ["chat"] = original, ["agent"] = "env",
            ["block"] = reply, ["mode"] = "reply" })).Single(IsLoaded);
        Assert.IsNull(after["draft"]);
        Assert.AreEqual("new fact", engine.Workspace.State.GetArray("canon").Single()!.ToString());
        StringAssert.Contains(await Read(engine, "env", "_context/history"), "Fact added.");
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
    public async Task EnvAgentCanNameTheCurrentRoomAndRespectsManualTitles()
    {
        await using var engine = new Engine(NewRoot());
        Configure(engine);
        await Run(engine, new() { ["op"] = "select_chat", ["preset"] = engine.Workspace.PresetId });
        await Run(engine, new() { ["op"] = "message", ["agent"] = "env", ["text"] = "ENV_SECRET" }, "World reply");
        await Run(engine, new() { ["op"] = "message", ["agent"] = "preset", ["text"] = "PRESET_SECRET" }, "Preset reply");
        Assert.AreEqual("", engine.Workspace.Chat.GetString("name"));
        await Run(engine, new() { ["op"] = "message", ["text"] = "Chat subject" }, "Chat answer");
        var requests = await Run(engine, new() { ["op"] = "message", ["agent"] = "env", ["text"] = "Name the room" }, "env_title", "Named it.");
        var titleRequest = requests.Where(item => item.GetString("kind") == "http_request")
            .Select(item => JsonValues.ParseObject(item.GetString("body"))).First(body => body.GetString("model") == "env-fixture");
        StringAssert.Contains(JsonValues.Serialize(titleRequest.GetArray("messages")), "Chat subject");
        StringAssert.Contains(JsonValues.Serialize(titleRequest.GetArray("messages")), "Chat answer");
        Assert.IsTrue(ExtensionTestFixtures.OffersInBody(titleRequest, "set_room_title"));
        Assert.AreEqual("A good title", engine.Workspace.Chat.GetString("name"));
        await Run(engine, new() { ["op"] = "rename", ["name"] = "Manual title" });
        await Run(engine, new() { ["op"] = "message", ["agent"] = "env", ["text"] = "Follow-up" }, "env_title", "Preserved the title.");
        Assert.AreEqual("Manual title", engine.Workspace.Chat.GetString("name"));
        var generated = await Run(engine, new() { ["op"] = "generate_title" }, "New requested title");
        var request = JsonValues.ParseObject(generated.Single(item => item.GetString("kind") == "http_request").GetString("body"));
        Assert.AreEqual("chat-fixture", request.GetString("model"));
        var transcript = JsonValues.Serialize(request.GetArray("messages"));
        StringAssert.Contains(transcript, "Chat subject");
        StringAssert.Contains(transcript, "Chat answer");
        Assert.DoesNotContain("ENV_SECRET", transcript);
        Assert.DoesNotContain("PRESET_SECRET", transcript);
        Assert.AreEqual("New requested title", engine.Workspace.Chat.GetString("name"));
    }

    [TestMethod]
    public async Task SwitchingChatCancelsAnUnansweredTitleRequest()
    {
        await using var engine = new Engine(NewRoot());
        Configure(engine);
        var preset = engine.Workspace.PresetId;
        await Run(engine, new() { ["op"] = "select_chat", ["preset"] = preset });
        await Run(engine, new() { ["op"] = "message", ["text"] = "Ferry crossing" }, "Chat answer");
        var first = engine.Workspace.ChatId;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        async Task<string> WaitFor(string kind, string? id = null)
        {
            while (true)
            {
                foreach (var item in engine.Poll())
                    if (item.GetString("kind") == kind && (id is null || item.GetString("id") == id))
                        return item.GetString("id");
                await Task.Delay(10, timeout.Token);
            }
        }
        engine.Dispatch(new() { ["op"] = "generate_title" });
        var request = await WaitFor("http_request");
        engine.Dispatch(new() { ["op"] = "cancel" });
        await WaitFor("cancel_io", request);
        engine.Dispatch(new() { ["op"] = "generate_title" });
        await WaitFor("http_request");
        await Run(engine, new() { ["op"] = "select_chat", ["preset"] = preset });
        Assert.AreNotEqual(first, engine.Workspace.ChatId);
        Assert.AreEqual("", engine.Workspace.Chat.GetString("name"));
    }

    [TestMethod]
    public async Task ExplicitTitleModelOnlyReceivesChatMessagesWithoutAWorldModel()
    {
        await using var engine = new Engine(NewRoot());
        Configure(engine);
        await Run(engine, new() { ["op"] = "select_chat", ["preset"] = engine.Workspace.PresetId });
        await Run(engine, new() { ["op"] = "message", ["agent"] = "env", ["text"] = "Private world fixture" }, "World reply");
        await Run(engine, new() { ["op"] = "message", ["text"] = "Ferry crossing" }, "Chat answer");
        engine.Dispatch(new() { ["op"] = "configure", ["provider"] = new JsonObject(),
            ["agents"] = new JsonObject { ["title"] = new JsonObject { ["model"] = "title-fixture",
                ["protocol"] = "openai", ["url"] = "https://fixture.invalid/v1" } } });
        var events = await Run(engine, new() { ["op"] = "generate_title" }, "Crossing the river");
        var body = JsonValues.ParseObject(events.Single(item => item.GetString("kind") == "http_request").GetString("body"));
        Assert.AreEqual("title-fixture", body.GetString("model"));
        var messages = JsonValues.Serialize(body.GetArray("messages"));
        StringAssert.Contains(messages, "Ferry crossing");
        Assert.DoesNotContain("Private world fixture", messages);
        Assert.AreEqual("Crossing the river", engine.Workspace.Chat.GetString("name"));
    }

    [TestMethod]
    public async Task DisabledSearchAgentExposesResearchToChatThroughCodeMode()
    {
        await using var engine = new Engine(NewRoot());
        Configure(engine);
        await Run(engine, new() { ["op"] = "select_chat", ["preset"] = engine.Workspace.PresetId });
        await Run(engine, new() { ["op"] = "save_search_mode", ["enabled"] = false });
        var events = await Run(engine, new() { ["op"] = "message", ["text"] = "Find it" }, "virtual_search", "I checked the cache.");
        var requests = events.Where(item => item.GetString("kind") == "http_request").Select(item => JsonValues.ParseObject(item.GetString("body"))).ToArray();
        CollectionAssert.AreEqual(new[] { "activate_skill", "exec" },
            requests[0].GetArray("tools").Select(tool => tool.GetObject("function").GetString("name")).ToArray());
        foreach (var tool in new[] { "search", "open_url", "real_search", "real_fetch", "virtual_search", "cache_search_results", "cache_page" })
            Assert.IsTrue(ExtensionTestFixtures.OffersInBody(requests[0], tool), tool);
        foreach (var tool in new[] { "submit_search_results", "submit_page", "fail_request", "finish_search", "finish_fetch" })
            Assert.IsFalse(ExtensionTestFixtures.OffersInBody(requests[0], tool), tool);
        var prompt = requests[0].GetArray("messages")[0].GetString("content");
        StringAssert.Contains(prompt, "search-full");
        Assert.IsFalse(prompt.Contains("direct-research", StringComparison.Ordinal));
        Assert.IsTrue(requests.All(request => request.GetString("model") != "search-fixture"));
        Assert.IsTrue(events.Any(item => item.GetString("agent") == "ChatAgent" && item.GetString("name") == "virtual_search"));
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
            "checkpoint_note", "Chat answer");
        await Run(engine, new() { ["op"] = "message", ["agent"] = "env", ["text"] = "World question" }, "World answer");
        await Run(engine, new() { ["op"] = "message", ["agent"] = "preset", ["text"] = "Preset question" }, "Preset answer");

        var normal = await Export("chat");
        Assert.AreEqual("transcript", normal[0].GetString("type"));
        Assert.AreEqual(chat, normal[0].GetString("chat"));
        Assert.AreEqual("第一行\nSecond line", normal[1].GetString("content"));
        Assert.AreEqual("user", normal[1].GetString("role"));
        Assert.IsTrue(normal.Any(row => row.GetString("tool") == "db_write" && row.GetString("type") == "tool"));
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
        Assert.AreEqual("http://fixture.invalid/v1/models/chat-fixture:streamGenerateContent?alt=sse", outbound.GetString("url"));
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
            ["url"] = endpoint, ["protocol"] = "responses", ["model"] = "glm-5.3",
            ["input_modalities"] = new JsonArray("text"), ["reasoning_effort"] = "max"
        };
        engine.Dispatch(new() { ["op"] = "configure", ["provider"] = provider.DeepClone(),
            ["agents"] = new JsonObject { ["preset"] = provider.DeepClone(), ["env"] = provider.DeepClone() } });
        await Run(engine, new() { ["op"] = "select_chat", ["preset"] = engine.Workspace.PresetId });
        var directory = Directory.CreateDirectory(Path.Combine(root, "attachments"));
        var id = WorkspaceIds.New();
        File.WriteAllBytes(Path.Combine(directory.FullName, id), [0xff, 0xd8, 0xff, 0xd9]);
        var events = await Run(engine, new() { ["op"] = "message", ["agent"] = agent, ["text"] = "Read this picture",
            ["attachments"] = new JsonArray(new JsonObject { ["id"] = id, ["name"] = "fixture.jpg", ["mime"] = "image/jpeg" }) },
            "Picture referenced.");
        var outbound = events.Single(item => item.GetString("kind") == "http_request" && item.GetString("url") == endpoint + "/responses");
        var body = JsonValues.ParseObject(outbound.GetString("body"));
        var user = body.GetArray("input").Last(item => item.GetString("role") == "user").GetString("content");
        StringAssert.Contains(user, "Read this picture");
        StringAssert.Contains(user, MessageAttachments.AssetPrefix + id);
        StringAssert.Contains(user, "fixture.jpg");
        Assert.IsFalse(outbound.GetString("body").Contains("data:image/", StringComparison.Ordinal));
        Assert.IsTrue(events.Any(item => item.GetString("kind") == "completed" && item.GetString("text") == "Picture referenced."));
    }

    private static string NewRoot() => Path.Combine(Path.GetTempPath(), "minirp-flow-" + Guid.NewGuid().ToString("N"));
    private static bool IsLoaded(JsonNode? item) => item.GetString("kind") == "loaded";
    private static void Configure(Engine engine, string protocol = "openai")
    {
        static JsonObject Model(string name, string protocol) => new() { ["model"] = name, ["protocol"] = protocol, ["url"] = "http://fixture.invalid/v1" };
        engine.Dispatch(new() { ["op"] = "configure", ["provider"] = Model("chat-fixture", protocol), ["agents"] = new JsonObject
        {
            ["env"] = Model("env-fixture", "openai"), ["search"] = Model("search-fixture", "openai")
        } });
    }

    private static async Task Write(Engine engine, string role, string key, string body, int revision = 0) =>
        await Memory(engine, role, "db_write", new() { ["key"] = key, ["content"] = body, ["expected_revision"] = revision });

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
        var receivedTitle = false;
        var response = 0;
        engine.Dispatch(command);
        do
        {
            foreach (var item in engine.Poll().OfType<JsonObject>())
            {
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
                        "activate_search" => ("activate_skill", """{"name":"web-research"}"""),
                        "search_before" => ("search", """{"query":"before checkpoint"}"""),
                        "search_after" => ("search", """{"query":"after checkpoint"}"""),
                        "submit_search_results" => ("submit_search_results", """{"refs":[]}"""),
                        "checkpoint_note" => ("db_write", """{"key":"result","content":"first","expected_revision":0}"""),
                        "add_fact" => ("add_fact", """{"fact":"new fact"}"""),
                        "preset_subtitle" => ("exec", PresetScript.Edit("doc.subtitle = 'A branched subtitle';").ToJsonString()),
                        "virtual_search" => ("virtual_search", "{}"),
                        "env_title" => ("set_room_title", """{"title":"A good title"}"""),
                        _ => ("", "")
                    };
                    response++;
                    var delta = tool.Item1.Length > 0
                        ? new JsonObject { ["tool_calls"] = new JsonArray(ExtensionTestFixtures.CodeCall(tool.Item1,
                            JsonValues.ParseObject(tool.Item2), body, $"tool-{response}")) }
                        : new JsonObject { ["content"] = text };
                    if (text == "checkpoint_note") delta["content"] = "Checking the result.";
                    var stream = body switch
                    {
                        _ when body.ContainsKey("input") => new JsonObject { ["type"] = "response.completed", ["response"] = new JsonObject
                        { ["status"] = "completed", ["output"] = new JsonArray(new JsonObject { ["type"] = "message", ["role"] = "assistant",
                            ["content"] = new JsonArray(new JsonObject { ["type"] = "output_text", ["text"] = text }) }) } },
                        _ when body.ContainsKey("contents") => new JsonObject { ["candidates"] = new JsonArray(new JsonObject { ["content"] = new JsonObject { ["parts"] = new JsonArray(new JsonObject { ["text"] = text }) } }) },
                        _ => new JsonObject { ["choices"] = new JsonArray(new JsonObject { ["delta"] = delta }) }
                    };
                    engine.Dispatch(new() { ["op"] = "io_reply", ["id"] = item.GetString("id"), ["done"] = true, ["data"] = "data: " + JsonValues.Serialize(stream) + "\n\n" });
                }
                busyFinished |= kind == "busy" && !item.GetBoolean("value");
                receivedTitle |= kind == "title";
            }
            if (response == responses.Length && (command.GetString("op") == "generate_title" ? receivedTitle : busyFinished))
            {
                return events;
            }
            await Task.Delay(10, timeout.Token);
        } while (true);
    }
}
