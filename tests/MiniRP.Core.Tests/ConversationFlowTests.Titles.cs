using System.Text.Json.Nodes;
using MiniRP.Core;

namespace MiniRP.Core.Tests;

public sealed partial class ConversationFlowTests
{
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
}
