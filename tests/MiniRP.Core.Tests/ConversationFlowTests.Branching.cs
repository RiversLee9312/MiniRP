using System.Text.Json.Nodes;
using MiniRP.Core;

namespace MiniRP.Core.Tests;

public sealed partial class ConversationFlowTests
{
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
}
