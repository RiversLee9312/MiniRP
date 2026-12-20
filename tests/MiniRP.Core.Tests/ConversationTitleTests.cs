using System.Text.Json.Nodes;

namespace MiniRP.Core.Tests;

[TestClass]
public sealed class ConversationTitleTests
{
    [TestMethod]
    public void UntitledEnsembleBranchAndUnverifiedCatalogTitlesAreRefreshedPerRoom()
    {
        var workspace = new Workspace(ExtensionTestFixtures.NewRoot());
        var preset = workspace.InitialPreset().Id;
        var config = PresetLibrary.Read(workspace.Root, preset);
        config["chat_mode"] = "ensemble";
        PresetLibrary.Write(workspace.Root, preset, config);
        var directory = Path.Combine(workspace.Root, "conversations", preset);
        Directory.CreateDirectory(directory);
        var ensemble = WorkspaceIds.New();
        var legacy = WorkspaceIds.New();
        var ordinary = WorkspaceIds.New();
        var missing = WorkspaceIds.New();
        void AddRoom(string id, string name = "", bool group = false, bool old = false)
        {
            var room = new JsonObject { ["id"] = id, ["name"] = name, ["blocks"] = new JsonArray(),
                ["mode"] = group ? "ensemble" : "chat", ["title_source"] = group ? "branch" : "manual",
                ["messages"] = new JsonArray(new JsonObject { ["role"] = "user", ["content"] = "Fixture keyword" }) };
            if (old) room.Remove("mode");
            RoomLibrary.Write(Path.Combine(directory, id + ".json"), room);
        }
        AddRoom(ensemble, group: true);
        AddRoom(legacy, group: true, old: true);
        AddRoom(ordinary);
        using (var stale = new WorkspaceCatalog(workspace))
        {
            stale.Chat(preset, ensemble, "", "");
            stale.Chat(preset, missing, "Unverified cached content", "");
        }
        using (var catalog = new WorkspaceCatalog(workspace))
        {
            var rows = catalog.SidebarPage(preset, 0, 20, "").ToDictionary(item => item.GetString("id"));
            Assert.AreEqual("", rows[ensemble].GetString("name"));
            Assert.IsTrue(rows[ensemble].GetBoolean("ensemble"));
            Assert.IsTrue(rows[ensemble].GetBoolean("untitled_branch"));
            Assert.IsTrue(rows[legacy].GetBoolean("ensemble"));
            Assert.IsTrue(rows[legacy].GetBoolean("untitled_branch"));
            Assert.IsFalse(rows[ordinary].GetBoolean("ensemble"));
            Assert.IsFalse(rows[ordinary].GetBoolean("untitled_branch"));
            Assert.AreEqual("", rows[missing].GetString("name"));
            var search = workspace.ChatEntries(preset, "Fixture keyword").Single(item => item.GetString("id") == ensemble);
            Assert.IsTrue(search.GetBoolean("ensemble"));
            Assert.IsTrue(search.GetBoolean("untitled_branch"));
            workspace.Select(preset, legacy);
            Assert.AreEqual("ensemble", workspace.Mode);
            AddRoom(missing, "Recovered real title");
            Assert.AreEqual("Recovered real title", catalog.SidebarPage(preset, 0, 20, "")
                .Single(item => item.GetString("id") == missing).GetString("name"));
        }
    }

    [TestMethod]
    public void LegacyPreviewBranchesRefreshTheExistingCatalogWithoutErasingIntentionalNames()
    {
        var workspace = new Workspace(ExtensionTestFixtures.NewRoot());
        var preset = workspace.InitialPreset().Id;
        const string message = "Synthetic private fixture conversation that happened after the selected branch point.";
        var preview = message[..Math.Min(80, message.Length)];
        string CreateRoom(string name, string? source, string? parent = null, bool hasMessage = false)
        {
            var id = WorkspaceIds.New();
            var room = new JsonObject
            {
                ["id"] = id, ["name"] = name,
                ["messages"] = hasMessage ? new JsonArray(new JsonObject { ["role"] = "user", ["content"] = message }) : new JsonArray(),
                ["blocks"] = new JsonArray()
            };
            if (source is not null) room["title_source"] = source;
            if (parent is not null) room["parent_chat"] = parent;
            RoomLibrary.Write(Path.Combine(workspace.Root, "conversations", preset, id + ".json"), room);
            return id;
        }
        Directory.CreateDirectory(Path.Combine(workspace.Root, "conversations", preset));
        var original = CreateRoom("", null, hasMessage: true);
        var childName = ConversationTitle.Branch(preview, "zh-CN");
        var child = CreateRoom(childName, "branch", original);
        var grandchildName = ConversationTitle.Branch(childName, "ar");
        var grandchild = CreateRoom(grandchildName, "branch", child);
        var manual = CreateRoom(preview, "manual", hasMessage: true);
        var legitimate = CreateRoom(ConversationTitle.Branch(preview, "en"), "branch", manual);
        var unmarked = CreateRoom(message[..40], null, hasMessage: true);
        var changedParent = CreateRoom("A later legitimate parent name", "generated", hasMessage: true);
        var ambiguous = CreateRoom(ConversationTitle.Branch(preview, "en"), "branch", changedParent);

        using (var stale = new WorkspaceCatalog(workspace))
        {
            stale.Chat(preset, original, preview, "");
            stale.Chat(preset, child, childName, "");
            stale.Chat(preset, grandchild, grandchildName, "");
        }
        using (var old = new MemoryDb(Path.Combine(workspace.Root, "catalog-uuid.sqlite")))
            old.Write("indexed/" + preset, "1", internalWrite: true);

        using (var catalog = new WorkspaceCatalog(workspace))
        {
            var entries = catalog.SidebarPage(preset, 0, 20, "").ToDictionary(item => item.GetString("id"));
            Assert.AreEqual("", entries[original].GetString("name"));
            Assert.AreEqual("", entries[child].GetString("name"));
            Assert.AreEqual("", entries[grandchild].GetString("name"));
            Assert.IsTrue(entries[child].GetBoolean("untitled_branch"));
            Assert.AreEqual(preview, entries[manual].GetString("name"));
            Assert.AreEqual(ConversationTitle.Branch(preview, "en"), entries[legitimate].GetString("name"));
            Assert.AreEqual(message[..40], entries[unmarked].GetString("name"));
            Assert.AreEqual(ConversationTitle.Branch(preview, "en"), entries[ambiguous].GetString("name"));
        }
        // The child was forked before the parent's first message. Select it
        // first, then ensure its repaired name does not obscure its own fork.
        workspace.Select(preset, child);
        Assert.AreEqual("", workspace.RoomInfo.GetString("name"));
        workspace.Select(preset, grandchild);
        Assert.AreEqual("", workspace.RoomInfo.GetString("name"));
        workspace.Select(preset, original);
        Assert.AreEqual(message, workspace.Chat.GetArray("messages").Single().GetString("content"));
        Assert.AreEqual("", workspace.RoomInfo.GetString("name"));
    }

    [TestMethod]
    public void RetiredPresetTitleFieldsAreMigratedWithAnOriginalBackup()
    {
        var workspace = new Workspace(ExtensionTestFixtures.NewRoot());
        var preset = workspace.InitialPreset().Id;
        var config = PresetLibrary.Read(workspace.Root, preset);
        var env = config.GetObject("agentTemplates")["env"]!.DeepClone();
        config.GetObject("agentTemplates")["title"] = "minirp://assets/minirp.base/agent-title";
        config["title_agent"] = new JsonObject { ["system_prompt"] = "Retired fixture prompt" };
        config["agentTemplateAssets"] = new JsonObject
        {
            ["minirp://assets/minirp.preset/agent-retired-title"] = new JsonObject { ["role"] = "title", ["instructions"] = "Old fixture" }
        };
        var file = PresetLibrary.Location(workspace.Root, preset);
        File.WriteAllBytes(file, LibraryDb.Document("preset", config));
        var migrated = PresetLibrary.Read(workspace.Root, preset);
        Assert.IsFalse(migrated.ContainsKey("title_agent"));
        Assert.IsFalse(migrated.GetObject("agentTemplates").ContainsKey("title"));
        Assert.AreEqual(0, migrated.GetObject("agentTemplateAssets").Count);
        Assert.IsTrue(JsonNode.DeepEquals(env, migrated.GetObject("agentTemplates")["env"]));
        var backup = LibraryDb.ReadDocument("preset", File.ReadAllBytes(file + ".before-title-retirement"));
        Assert.IsTrue(backup.GetObject("agentTemplates").ContainsKey("title"));
        Assert.IsTrue(JsonNode.DeepEquals(migrated, PresetLibrary.Read(workspace.Root, preset)));
        Assert.IsFalse(PluginRuntime.DefaultAgentTemplates.ContainsKey("title"));
    }

    [TestMethod]
    public void LegacyRetryTitlesAreRepairedThroughTrustedLineageOrMatchingRetryFamily()
    {
        var workspace = new Workspace(ExtensionTestFixtures.NewRoot());
        var preset = workspace.InitialPreset().Id;
        var directory = Path.Combine(workspace.Root, "conversations", preset);
        Directory.CreateDirectory(directory);
        const string message = "Synthetic confidential text from the original conversation.";
        string AddRoom(string name, string? source = null, string? parent = null, string? block = null, bool first = false)
        {
            var id = WorkspaceIds.New();
            var info = new JsonObject
            {
                ["id"] = id, ["name"] = name, ["blocks"] = new JsonArray(),
                ["messages"] = first ? new JsonArray(new JsonObject { ["role"] = "user", ["content"] = message }) : new JsonArray()
            };
            if (source is not null) info["title_source"] = source;
            if (parent is not null) info["parent_chat"] = parent;
            if (block is not null) info["parent_message"] = block;
            RoomLibrary.Write(Path.Combine(directory, id + ".json"), info);
            return id;
        }
        var original = AddRoom("", first: true);
        var polluted = ConversationTitle.Branch(message, "ar");
        var branch = AddRoom(polluted, "branch", original);
        var input = WorkspaceIds.New();
        var retry = AddRoom(polluted, "branch", branch, input);
        var importedRetry = AddRoom(polluted, "branch", branch, input);
        var unrelated = AddRoom(polluted, "branch", branch, input);
        var nested = AddRoom(ConversationTitle.Branch(polluted, "en"), "branch", retry);
        using (var catalog = new WorkspaceCatalog(workspace))
        {
            catalog.RegisterRetryBranch(preset, branch, retry);
            catalog.LinkRetry(new(preset, branch, "chat", "", input), importedRetry, WorkspaceIds.New());
            catalog.Chat(preset, retry, polluted, "");
            catalog.Chat(preset, importedRetry, polluted, "");
        }
        // The migrated index must clean the retry representative even before
        // the parent has been visited. Unrelated matching names are protected.
        using (var catalog = new WorkspaceCatalog(workspace))
        {
            var page = catalog.SidebarPage(preset, 0, 20, retry);
            Assert.AreEqual("", page.Single(item => item.GetString("id") == retry).GetString("name"));
            Assert.IsTrue(page.Single(item => item.GetString("id") == retry).GetBoolean("untitled_branch"));
            Assert.AreEqual(polluted, page.Single(item => item.GetString("id") == unrelated).GetString("name"));
        }
        workspace.Select(preset, branch);
        Assert.AreEqual("", workspace.RoomInfo.GetString("name"));
        foreach (var room in new[] { retry, importedRetry, nested })
        {
            workspace.Select(preset, room);
            Assert.AreEqual("", workspace.RoomInfo.GetString("name"), room);
        }
        using var reopened = new WorkspaceCatalog(workspace);
        Assert.AreEqual("", reopened.SidebarPage(preset, 0, 20, importedRetry).Single(item => item.GetString("id") == importedRetry).GetString("name"));
    }
}
