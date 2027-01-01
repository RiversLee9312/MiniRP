using System.IO.Compression;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.ClearScript;
using MiniRP.Desktop;
using MiniRP.Core;

using static MiniRP.Core.Tests.ExtensionTestFixtures;

namespace MiniRP.Core.Tests;

[TestClass]
public sealed class RoomAgentFlowTests
{
    [TestMethod]
    public async Task ExistingEnsembleUsesPublishedCharacterInstructionsOnTheNextTurn()
    {
        const string oldShared = "SHARED-VOICE-OLD";
        const string newShared = "SHARED-VOICE-PUBLISHED";
        const string oldAda = "ADA-VOICE-OLD";
        const string newAda = "ADA-VOICE-PUBLISHED";
        const string brynVoice = "BRYN-VOICE-STABLE";
        const string draftAda = "ADA-VOICE-UNPUBLISHED";
        const string firstMessage = "Preserve this original room message.";
        const string firstReply = "Preserve this original character reply.";
        var root = NewRoot();
        var seed = new Workspace(root, seedDefaultPreset: false);
        var preset = seed.CreatePreset("Cast");
        seed.UsePreset(preset);
        var initial = seed.Config.DeepClone().AsObject();
        initial["chat_mode"] = "ensemble";
        initial["search_enabled"] = false;
        initial["ensemble"] = PresetDesign.EnsembleDefinition(new()
        {
            ["agents"] = new JsonArray(
                new JsonObject { ["id"] = "ada", ["name"] = "Ada", ["prompt"] = oldAda },
                new JsonObject { ["id"] = "bryn", ["name"] = "Bryn", ["prompt"] = brynVoice }),
            ["chats"] = new JsonArray(new JsonObject { ["name"] = "Bridge", ["members"] = new JsonArray("ada", "bryn") })
        });
        AgentTemplate.Save(initial, AgentTemplate.BuiltIn("chat"), oldShared);
        seed.CommitConfig(initial);

        static string SystemPrompt(JsonObject request) => string.Join("\n",
            JsonValues.ParseObject(request.GetString("body")).GetArray("messages")
                .Where(message => message.GetString("role") == "system").Select(message => message.GetString("content")));
        static JsonObject AsCharacter(IEnumerable<JsonObject> requests, string id) =>
            requests.Single(request => SystemPrompt(request).Contains($"Your agent ID is {id}.", StringComparison.Ordinal));
        static JsonNode? Bridge(JsonObject room) =>
            room.GetArray("chats").Single(chat => chat.GetString("name") == "Bridge");

        using var scripts = new PluginScripts();
        async Task<JsonObject> Edit(Engine engine, string code)
        {
            engine.Dispatch(new() { ["op"] = "open_preset", ["preset"] = preset, ["chat"] = engine.Workspace.ChatId });
            await Until(engine, "preset_opened", scripts);
            engine.Dispatch(new() { ["op"] = "message", ["agent"] = "preset", ["preset"] = preset, ["text"] = "Edit the fixture voices." });
            var request = await NextModel(engine, scripts);
            ReplyTool(engine, request, CodeMode.Name, new() { ["code"] = """
                async function edit(path, store, change) {
                    const dir = await api.Storage.getContainerAssetURL("preset", {});
                    const fs = api.ContainerFS;
                    const asset = await fs.open(await fs.getFile(dir, path), ["read", "write"]);
                    try {
                        await using db = await api.Library.modify(asset);
                        const [doc] = await Selector.where(Selector.key().eq("root")).select(db.tables[store]).result();
                        change(doc);
                        await Transform.set(Selector.value(), doc).apply(Selector.where(Selector.key().eq("root")).select(db.tables[store]));
                        await db.finish();
                        return db.diagnostic ?? null;
                    } finally { await fs.close(asset); }
                }
                """ + "\n" + code });
            var result = await NextModel(engine, scripts);
            var history = JsonValues.ParseObject(result.GetString("body")).GetArray("messages");
            var reply = history.Last(item => item.GetString("role") == "tool").GetString("content");
            Reply(engine, result, "Fixture edit saved.");
            await Until(engine, "completed", scripts, match: item => item.GetString("agent") == "preset");
            return JsonValues.ParseObject(reply);
        }

        string roomId;
        string scene;
        JsonNode? savedAgents;
        JsonNode? savedGroups;
        JsonNode? savedMembers;
        JsonNode? savedFirst;
        string versionSnapshot;
        byte[] savedVersion;
        JsonNode? savedWorld;
        async Task<List<JsonObject>> StartCharacters(Engine engine, string room, string chat, string text)
        {
            engine.Dispatch(new() { ["op"] = "message", ["chat"] = room, ["conversation"] = chat, ["text"] = text });
            return await NextModels(engine, scripts, 2);
        }
        async Task FinishCharacters(Engine engine, List<JsonObject> requests, string reply = "Fixture response.")
        {
            var stopped = new HashSet<string>(StringComparer.Ordinal);
            foreach (var request in requests) Reply(engine, request, reply);
            await Until(engine, "ensemble_activity", scripts, match: item =>
            {
                if (!item.GetBoolean("running") && item.GetString("participant") is "ada" or "bryn")
                    stopped.Add(item.GetString("participant"));
                return stopped.Count == 2;
            });
        }

        try
        {
            await using (var engine = new Engine(root, seedDefaultPreset: false))
            {
                Configure(engine);
                engine.Dispatch(new() { ["op"] = "select_chat", ["preset"] = preset });
                var preparing = await NextModels(engine, scripts, 2);
                StringAssert.Contains(SystemPrompt(AsCharacter(preparing, "ada")), oldAda);
                foreach (var request in preparing) CompletePreparation(engine, request);
                var loaded = await Until(engine, "loaded", scripts);
                roomId = loaded.GetObject("chat").GetString("id");
                scene = loaded.GetArray("ensemble_chats").Single(chat => chat.GetString("name") == "Bridge").GetString("id");
                var inFlight = await StartCharacters(engine, roomId, scene, firstMessage);
                StringAssert.Contains(SystemPrompt(AsCharacter(inFlight, "ada")), oldShared);
                StringAssert.Contains(SystemPrompt(AsCharacter(inFlight, "ada")), oldAda);
                var opened = engine.Workspace;
                var original = StoredEnsemble(opened);
                savedAgents = original["agents"]?.DeepClone();
                savedGroups = original["groups"]?.DeepClone();
                savedMembers = Bridge(original)?["members"]?.DeepClone();
                savedFirst = Bridge(original).GetArray("messages").Single()!.DeepClone();
                savedWorld = opened.State.DeepClone();
                versionSnapshot = Path.Combine(ConversationVersions.VersionRoot(opened, savedFirst.GetString("version")),
                    "world.json" + VersionBlocks.Extension);
                savedVersion = File.ReadAllBytes(versionSnapshot);

                var published = await Edit(engine, $$"""
                    const preset = await edit("preset.library", "preset", p => {
                        p.ensemble.agents.find(a => a.id === "ada").prompt = "{{newAda}}";
                        delete p.ensemble.agents.find(a => a.id === "bryn").prompt;
                    });
                    const template = await edit("templates/chat.library", "template", t => t.instructions = "{{newShared}}");
                    return {preset, template};
                    """);
                Assert.IsNull(published["preset"]);
                Assert.IsNull(published["template"]);
                Assert.AreSame(opened, engine.Workspace);
                Assert.AreEqual(newAda, opened.Config.GetObject("ensemble").GetArray("agents")[0].GetString("prompt"));
                Assert.IsFalse(opened.Config.GetObject("ensemble").GetArray("agents")[1]!.AsObject().ContainsKey("prompt"));
                Assert.AreEqual(newShared, opened.AgentPrompt("chat"));

                var ada = AsCharacter(inFlight, "ada");
                ReplyTool(engine, ada, CodeMode.Name, new() { ["code"] = """return "Continue the same turn.";""" });
                inFlight.Remove(ada);
                var continuation = await NextModel(engine, scripts);
                StringAssert.Contains(SystemPrompt(continuation), oldShared);
                StringAssert.Contains(SystemPrompt(continuation), oldAda);
                Assert.DoesNotContain(newAda, SystemPrompt(continuation));
                inFlight.Add(continuation);
                await FinishCharacters(engine, inFlight, firstReply);

                var next = await StartCharacters(engine, roomId, scene, "Use the published voices.");
                var adaRequest = AsCharacter(next, "ada");
                StringAssert.Contains(SystemPrompt(adaRequest), newShared);
                StringAssert.Contains(SystemPrompt(adaRequest), newAda);
                Assert.DoesNotContain(oldShared, SystemPrompt(adaRequest));
                Assert.DoesNotContain(oldAda, SystemPrompt(adaRequest));
                StringAssert.Contains(adaRequest.GetString("body"), firstMessage);
                StringAssert.Contains(adaRequest.GetString("body"), firstReply);
                StringAssert.Contains(SystemPrompt(AsCharacter(next, "bryn")), brynVoice);
                await FinishCharacters(engine, next);

                var rejected = await Edit(engine, $$"""
                    const preset = await edit("preset.library", "preset", p => {
                        p.name = "";
                        p.ensemble.agents.find(a => a.id === "ada").prompt = "{{draftAda}}";
                    });
                    return {preset};
                    """);
                StringAssert.StartsWith(rejected.GetString("preset"), "Unpublished working version:");
                var live = await StartCharacters(engine, roomId, scene, "Use the saved voices while the edit is unpublished.");
                StringAssert.Contains(SystemPrompt(AsCharacter(live, "ada")), newAda);
                Assert.DoesNotContain(draftAda, SystemPrompt(AsCharacter(live, "ada")));
                await FinishCharacters(engine, live);
            }

            await using var reopened = new Engine(root, seedDefaultPreset: false);
            Configure(reopened);
            reopened.Dispatch(new() { ["op"] = "select_chat", ["preset"] = preset, ["id"] = roomId });
            var restored = await Until(reopened, "loaded", scripts);
            Assert.AreEqual(roomId, restored.GetObject("chat").GetString("id"));
            Assert.AreEqual(scene, restored.GetArray("ensemble_chats").Single(chat => chat.GetString("name") == "Bridge").GetString("id"));
            var reopenedTurn = await StartCharacters(reopened, roomId, scene, "Use the published voices after reopening.");
            var reopenedPrompt = SystemPrompt(AsCharacter(reopenedTurn, "ada"));
            StringAssert.Contains(reopenedPrompt, newShared);
            StringAssert.Contains(reopenedPrompt, newAda);
            Assert.DoesNotContain(draftAda, reopenedPrompt);
            Assert.DoesNotContain(oldAda, reopenedPrompt);
            Assert.DoesNotContain(oldShared, reopenedPrompt);
            await FinishCharacters(reopened, reopenedTurn);

            var cleared = await Edit(reopened, """
                const preset = await edit("preset.library", "preset", p => {
                    p.name = "Cast";
                    p.ensemble.agents.find(a => a.id === "ada").prompt = "";
                    p.ensemble.agents[p.ensemble.agents.findIndex(a => a.id === "bryn")] = {id: "new-role", name: "New role"};
                    for (const chat of p.ensemble.chats)
                        chat.members = chat.members.map(id => id === "bryn" ? "new-role" : id);
                });
                return {preset};
                """);
            Assert.IsNull(cleared["preset"]);
            var current = await StartCharacters(reopened, roomId, scene, "Keep the original room members.");
            var clearedPrompt = SystemPrompt(AsCharacter(current, "ada"));
            StringAssert.Contains(clearedPrompt, newShared);
            foreach (var obsolete in new[] { oldAda, newAda, draftAda }) Assert.DoesNotContain(obsolete, clearedPrompt);
            StringAssert.Contains(SystemPrompt(AsCharacter(current, "bryn")), brynVoice);
            await FinishCharacters(reopened, current);

            var retained = StoredEnsemble(reopened.Workspace);
            Assert.IsTrue(JsonNode.DeepEquals(savedAgents, retained["agents"]));
            Assert.IsTrue(JsonNode.DeepEquals(savedGroups, retained["groups"]));
            Assert.IsTrue(JsonNode.DeepEquals(savedMembers, Bridge(retained)?["members"]));
            Assert.IsTrue(JsonNode.DeepEquals(savedFirst, Bridge(retained).GetArray("messages")[0]));
            Assert.IsTrue(JsonNode.DeepEquals(savedWorld, reopened.Workspace.State));
            CollectionAssert.AreEqual(savedVersion, File.ReadAllBytes(versionSnapshot));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task EnsembleTurnsUseChatMembershipAndSeparateCharacterSessions(bool changeModelWhileHidden)
    {
        static string SystemPrompt(JsonObject request) => string.Join("\n", JsonValues.ParseObject(request.GetString("body"))
            .GetArray("messages").Where(message => message.GetString("role") == "system").Select(message => message.GetString("content")));
        static bool IsCharacter(JsonObject request, string name) =>
            SystemPrompt(request).Contains("Your character is " + name + ".", StringComparison.Ordinal);

        var root = NewRoot();
        var preset = WriteEnsemblePreset(root);
        await using var engine = new Engine(root, seedDefaultPreset: false);
        using var scripts = new PluginScripts();
        engine.Dispatch(new() { ["op"] = "configure",
            ["provider"] = new JsonObject { ["url"] = WebUrl.Parse("http://fixture.invalid/v1")!.ToJson(), ["model"] = "fixture" },
            ["agents"] = new JsonObject { ["title"] = new JsonObject() },
            ["settings"] = new JsonObject { ["search_key"] = "fixture", ["search_url"] = WebUrl.Parse("http://research.fixture.invalid")!.ToJson() } });
        engine.Dispatch(new() { ["op"] = "select_chat", ["preset"] = preset });
        var loaded = await Until(engine, "loaded", scripts);
        var chats = loaded.GetArray("ensemble_chats");
        Assert.AreEqual(2, chats.Count(chat => chat.GetString("private_participant").Length == 0));
        var room = loaded.GetObject("chat").GetString("id");
        var bridgeId = chats.Single(item => item.GetString("name") == "Bridge").GetString("id");
        var labId = chats.Single(item => item.GetString("name") == "Lab").GetString("id");
        foreach (var id in new[] { room, bridgeId, labId }) AssertCanonicalUuid(id);
        Assert.HasCount(3, new[] { room, bridgeId, labId }.Distinct());
        engine.Dispatch(new() { ["op"] = "message", ["chat"] = room, ["conversation"] = bridgeId, ["text"] = "Status?" });

        var ongoing = new List<JsonObject>();
        var requests = await NextModels(engine, scripts, 2, ongoing.Add);
        var playerPost = ongoing.Single(item => item.GetString("kind") == "ensemble_message" &&
            item.GetObject("item").GetString("content") == "Status?").GetObject("item");
        Assert.IsGreaterThan(0, playerPost.GetInt32("reveal_ms"));
        var ada = requests.Single(request => IsCharacter(request, "Ada"));
        var bryn = requests.Single(request => IsCharacter(request, "Bryn"));
        StringAssert.Contains(ada.GetString("body"), "Your character is Ada");
        // Refreshing the model list and saving settings must leave active character turns intact.
        for (var refresh = 0; refresh < 3; refresh++)
        {
            if (changeModelWhileHidden)
                engine.Dispatch(new() { ["op"] = "agent_foreground", ["visible"] = false, ["protected_run"] = true });
            engine.Dispatch(new() { ["op"] = "configure",
                ["provider"] = new JsonObject { ["url"] = WebUrl.Parse("http://fixture.invalid/v1")!.ToJson(),
                    ["model"] = changeModelWhileHidden ? $"replacement-{refresh}" : "fixture" },
                ["agents"] = new JsonObject { ["title"] = new JsonObject() },
                ["settings"] = new JsonObject { ["search_key"] = "fixture", ["search_url"] = WebUrl.Parse("http://research.fixture.invalid")!.ToJson() } });
            if (changeModelWhileHidden)
                engine.Dispatch(new() { ["op"] = "agent_foreground", ["visible"] = true });
        }
        CollectionAssert.AreEquivalent(new[] { "ada", "bryn" }, ongoing.Where(e => e.GetString("kind") == "ensemble_activity" &&
            e.GetBoolean("running") && e.GetString("conversation") == bridgeId).Select(e => e.GetString("participant")).ToArray());
        engine.Dispatch(new() { ["op"] = "select_ensemble_chat", ["conversation"] = bridgeId, ["chat"] = room });
        var bridgeActivity = (await Until(engine, "ensemble_chat_loaded", scripts, ongoing.Add)).GetArray("activity");
        CollectionAssert.AreEquivalent(new[] { "ada", "bryn" }, bridgeActivity.Select(item => item.GetString("participant")).ToArray());
        engine.Dispatch(new() { ["op"] = "message", ["chat"] = room, ["conversation"] = bridgeId,
            ["request"] = "second-message", ["text"] = "Check the forecast." });
        var accepted = await Until(engine, "message_accepted", scripts, ongoing.Add);
        Assert.AreEqual("second-message", accepted.GetString("request"));
        engine.Dispatch(new() { ["op"] = "select_ensemble_chat", ["conversation"] = labId, ["chat"] = room });
        await Until(engine, "ensemble_chat_loaded", scripts, ongoing.Add);
        engine.Dispatch(new() { ["op"] = "select_ensemble_chat", ["chat"] = room });
        var overview = await Until(engine, "ensemble_chat_loaded", scripts, ongoing.Add);
        Assert.AreEqual("", overview.GetString("conversation"));
        Assert.IsFalse(ongoing.Any(item => item.GetString("kind") == "busy" && item.GetBoolean("value")));
        foreach (var request in requests)
        {
            StringAssert.Contains(request.GetString("body"), "Status?");
            Assert.IsTrue(Offers(request, "search") && Offers(request, "openUrl"));
            var character = IsCharacter(request, "Ada") ? "Ada" : "Bryn";
            ReplyTool(engine, request, "search", new() { ["query"] = character + " forecast" });
        }
        var searches = await NextModels(engine, scripts, 2);
        foreach (var search in searches.OrderBy(item => item.GetString("body")))
        {
            StringAssert.EndsWith(SkillUrlValue.Read(search["url"], "web"), "/v1/tools/search");
            var query = JsonValues.ParseObject(search.GetString("body")).GetString("query");
            var name = query.Split(' ')[0];
            engine.Dispatch(new() { ["op"] = "io_reply", ["id"] = search.GetString("id"), ["done"] = true,
                ["data"] = JsonValues.Serialize(new JsonObject { ["results"] = new JsonArray(new JsonObject
                {
                    ["url"] = "https://fixture.invalid/" + name, ["title"] = name + " forecast", ["snippet"] = "Forecast for " + name + "."
                }) }) });
        }
        requests = await NextModels(engine, scripts, 2);
        Assert.IsTrue(requests.All(request => Offers(request, "chatSend")),
            "Both cached searches must return to their own character sessions.");
        ada = requests.Single(request => IsCharacter(request, "Ada"));
        bryn = requests.Single(request => IsCharacter(request, "Bryn"));
        StringAssert.Contains(bryn.GetString("body"), "Forecast for Bryn.");
        StringAssert.Contains(ada.GetString("body"), "Forecast for Ada.");
        var searchCache = SearchCache.ForRoom(engine.Workspace);
        CollectionAssert.AreEquivalent(new[] { "Ada forecast", "Bryn forecast" },
            searchCache.QueryRecords().Keys.ToArray());
        Assert.IsFalse(engine.Workspace.State.ContainsKey("search_cache"));
        Assert.IsFalse(engine.Workspace.State.ContainsKey(ResearchAssets.Index));
        ReplyTool(engine, ada, "chatSend", new() { ["chat"] = labId, ["text"] = "Unauthorized" });
        var denied = await NextModel(engine, scripts);
        StringAssert.Contains(denied.GetString("body"), "not a member");
        var messages = JsonValues.ParseObject(bryn.GetString("body")).GetArray("messages");
        StringAssert.Contains(SystemPrompt(bryn), "Your character is Bryn");
        Assert.IsFalse(messages.Any(message => message.GetString("content").Contains("Ada reported in.", StringComparison.Ordinal)));
        ReplyTool(engine, bryn, "chatSend", new() { ["chat"] = labId, ["text"] = "Lab note." });
        var brynFinal = await NextModel(engine, scripts);
        StringAssert.Contains(brynFinal.GetString("body"), "Check the forecast.");
        Reply(engine, brynFinal, "Done.");
        StringAssert.Contains(denied.GetString("body"), "Check the forecast.");
        ReplyTool(engine, denied, "chatSend", new() { ["chat"] = bridgeId, ["text"] = "Ada reported in." });
        requests = await NextModels(engine, scripts, 2);
        var adaFinal = requests.Single(request => IsCharacter(request, "Ada"));
        var peer = requests.Single(request => IsCharacter(request, "Bryn"));
        Reply(engine, adaFinal, "Private continuation.");
        StringAssert.Contains(peer.GetString("body"), "Your character is Bryn");
        StringAssert.Contains(peer.GetString("body"), "Ada reported in.");
        var peerTrigger = JsonValues.ParseObject(peer.GetString("body")).GetArray("messages")
            .Single(message => message.GetString("content").Contains("Ada reported in.", StringComparison.Ordinal));
        JsonObject savedRoom;
        lock (engine.Workspace.RoomGate)
            savedRoom = StoredEnsemble(engine.Workspace);
        var adaPost = savedRoom.GetArray("chats").Single(chat => chat.GetString("id") == bridgeId)
            .GetArray("messages").Single(message => message.GetString("content") == "Ada reported in.");
        StringAssert.Contains(peerTrigger.GetString("content"), adaPost.GetString("id"));
        var checkpoint = ConversationVersions.VersionRoot(engine.Workspace, adaPost.GetString("version"));
        var copiedSession = Path.Combine(root, "reply-checkpoint.sqlite");
        ConversationVersions.Restore(Path.Combine(checkpoint, "actor-ada-chat.sqlite"), copiedSession);
        using (var database = MemoryDb.ReadOnly(copiedSession))
        {
            var result = AgentSession.ReadHistory(database).Last();
            Assert.AreEqual("tool", result.GetString("role"));
            Assert.AreEqual(adaPost.GetString("id"), JsonValues.ParseObject(result.GetString("content")).GetString("id"));
            Assert.IsFalse(AgentSession.HasPendingSteers(database));
        }
        ReplyTool(engine, peer, "chatSend", new() { ["chat"] = bridgeId, ["text"] = "Bryn acknowledges Ada." });
        var acknowledgements = await NextModels(engine, scripts, 2);
        var adaReceived = acknowledgements.Single(request => IsCharacter(request, "Ada"));
        StringAssert.Contains(adaReceived.GetString("body"), "Bryn acknowledges Ada.");
        Reply(engine, adaReceived, "");
        Reply(engine, acknowledgements.Single(request => IsCharacter(request, "Bryn")), "Acknowledged.");

        engine.Dispatch(new() { ["op"] = "select_ensemble_chat", ["conversation"] = labId, ["chat"] = room });
        var lab = await Until(engine, "ensemble_chat_loaded", scripts);
        var labNote = lab.GetArray("blocks").Single(block => block.GetString("role") == "assistant");
        Assert.AreEqual("Lab note.", labNote.GetString("content"));
        Assert.AreEqual("Bryn", labNote.GetString("speaker"));
        JsonObject roomDocument;
        lock (engine.Workspace.RoomGate)
            roomDocument = RoomLibrary.Read(Path.Combine(root, "conversations", preset, room + ".json"));
        Assert.IsFalse(roomDocument.ContainsKey("ensemble"));
        Assert.IsFalse(roomDocument.GetArray("messages").Any(item => item.GetString("content") == "Check the forecast."));
        Assert.IsTrue(StoredEnsemble(engine.Workspace).GetArray("chats").SelectMany(chat => chat.GetArray("messages"))
            .Any(item => item.GetString("content") == "Check the forecast."));
        var adaSession = engine.LoadedCharacterSession("ada", "chat");
        var brynSession = engine.LoadedCharacterSession("bryn", "chat");
        Assert.IsNotNull(adaSession);
        Assert.IsNotNull(brynSession);
        Assert.IsNull(engine.LoadedCharacterSession("bryn", "search"));
        Assert.AreNotSame(adaSession, brynSession);
        engine.Dispatch(new() { ["op"] = "message", ["chat"] = room, ["conversation"] = labId, ["text"] = "Anything from the bridge?" });
        var followUp = await NextModel(engine, scripts);
        var labPrompt = followUp.GetString("body");
        StringAssert.Contains(labPrompt, "Your character is Bryn");
        StringAssert.Contains(labPrompt, "The triggering chat is Lab (" + labId + ")");
        StringAssert.Contains(labPrompt, "Ada reported in.");
        Assert.AreEqual(1, labPrompt.Split("Ada reported in.", StringSplitOptions.None).Length - 1);
        Assert.AreSame(adaSession, engine.LoadedCharacterSession("ada", "chat"));
        Assert.AreSame(brynSession, engine.LoadedCharacterSession("bryn", "chat"));
        Reply(engine, followUp, "Private lab follow-up.");
        engine.Dispatch(new() { ["op"] = "select_chat", ["preset"] = preset, ["id"] = room });
        await Until(engine, "loaded", scripts);
        Assert.AreSame(brynSession, engine.LoadedCharacterSession("bryn", "chat"));
        foreach (var character in new[] { "ada", "bryn" })
            Assert.IsTrue(File.Exists(Path.Combine(engine.Workspace.ChatRoot, "ensemble", character, "chat.sqlite")));

        engine.Dispatch(new() { ["op"] = "message", ["chat"] = room, ["conversation"] = labId, ["text"] = "Check before departure." });
        var pending = await NextModel(engine, scripts);
        StringAssert.Contains(pending.GetString("body"), "Private lab follow-up.");
        engine.Dispatch(new() { ["op"] = "select_chat", ["preset"] = preset });
        var departure = new List<JsonObject>();
        var newRoom = await Until(engine, "loaded", scripts, departure.Add);
        Assert.IsTrue(departure.Any(item => item.GetString("kind") == "cancel_io" && item.GetString("id") == pending.GetString("id")));
        Assert.AreNotEqual(room, newRoom.GetObject("chat").GetString("id"));
        var freshSession = engine.LoadedCharacterSession("bryn", "chat");
        Assert.IsNotNull(freshSession);
        Assert.AreNotSame(brynSession, freshSession);
        Assert.IsFalse(freshSession.Db.Query("SELECT content FROM entries WHERE key = '_context/history'")
            .Any(row => row["content"].Contains("Private lab follow-up.", StringComparison.Ordinal)));
        engine.Dispatch(new() { ["op"] = "select_chat", ["preset"] = preset, ["id"] = room });
        await Until(engine, "loaded", scripts);
        engine.Dispatch(new() { ["op"] = "message", ["chat"] = room, ["conversation"] = labId, ["text"] = "Reopened lab." });
        var reopened = await NextModel(engine, scripts);
        StringAssert.Contains(reopened.GetString("body"), "Private lab follow-up.");
        Assert.AreNotSame(brynSession, engine.LoadedCharacterSession("bryn", "chat"));
        Reply(engine, reopened, "Restored the room.");
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task PresetEnvChatIdentityControlsVisiblePostsAndIsDeliveredToTheCharacter(bool ensemble)
    {
        var root = NewRoot();
        var preset = ensemble ? WriteEnsemblePreset(root) : WorkspaceIds.New();
        if (!ensemble)
            AtomicFile.Write(Path.Combine(root, "presets", preset + ".json"), """{"name":"Test tabletop","chat_mode":"tabletop"}""");
        await using var engine = new Engine(root, seedDefaultPreset: false);
        using var scripts = new PluginScripts();
        Configure(engine);
        engine.Dispatch(new() { ["op"] = "open_preset", ["preset"] = preset });
        await Until(engine, "preset_opened", scripts);
        engine.Dispatch(new() { ["op"] = "message", ["agent"] = "preset", ["preset"] = preset, ["text"] = "Set the narrator's label." });
        var editing = await NextModel(engine, scripts);
        Assert.IsTrue(HasSkill(editing, "PresetEditing") && !Offers(editing, "configure_env_chat"));
        const string identity = "The Narrator";
        ReplyTool(engine, editing, "exec", PresetScript.Edit("doc.env_agent = {chat_identity:input.identity};",
            new() { ["identity"] = "  " + identity + "  " }));
        Reply(engine, await NextModel(engine, scripts), "Saved the narrator.");
        await Until(engine, "completed", scripts);
        engine.Dispatch(new() { ["op"] = "select_chat", ["preset"] = preset });
        var loaded = await Until(engine, "loaded", scripts);
        var room = loaded.GetObject("chat").GetString("id");
        var chat = ensemble ? loaded.GetArray("ensemble_chats").Single(item => item.GetString("name") == "Lab").GetString("id") : room;
        var sent = new List<JsonObject>();
        engine.Dispatch(new() { ["op"] = "message", ["agent"] = "env", ["chat"] = room, ["text"] = "Open the next scene." });
        var env = await NextModel(engine, scripts);
        Assert.IsTrue(Offers(env, "chatSend"));
        const string announcement = "The shutters open.";
        ReplyTool(engine, env, "chatSend", new() { ["chat"] = chat, ["text"] = announcement, ["speaker"] = "Spoofed" });
        var rejected = await NextModel(engine, scripts);
        StringAssert.Contains(JsonValues.ParseObject(rejected.GetString("body")).GetArray("messages").Last().GetString("content"), "speaker");
        ReplyTool(engine, rejected, "chatSend", new() { ["chat"] = chat, ["text"] = announcement });
        var replies = await NextModels(engine, scripts, 2, sent.Add);
        var playerMessage = ensemble
            ? sent.Single(item => item.GetString("kind") == "ensemble_message").GetObject("item")
            : sent.Single(item => item.GetString("kind") == "system" && item.GetString("text") == announcement);
        Assert.AreEqual(identity, playerMessage.GetString("speaker"));
        var recipient = replies.Single(item => !HasSkill(item, "WorldState"));
        StringAssert.Contains(recipient.GetString("body"), identity);
        StringAssert.Contains(recipient.GetString("body"), announcement);
        Reply(engine, recipient, "");
        var continued = replies.Single(item => item != recipient);
        ReplyTool(engine, continued, "chat_history", new() { ["chat"] = chat, ["query"] = announcement });
        var history = await NextModel(engine, scripts);
        var result = JsonValues.ParseObject(history.GetString("body")).GetArray("messages").Last().GetString("content");
        Assert.AreEqual(identity, JsonValues.ParseObject(result).GetArray("messages").Single().GetString("speaker"));
        Reply(engine, history, "Scene opened.");
        await Until(engine, "completed", scripts);
    }

    [TestMethod]
    public async Task EnsembleEnvChatIdentityRevokesBothPostingToolsAndLeavesPrivateMessagingAvailable()
    {
        var root = NewRoot();
        var preset = WriteEnsemblePreset(root);
        var workspace = new Workspace(root, seedDefaultPreset: false);
        workspace.Select(preset, null);
        var room = new EnsembleConversation(workspace);
        var bridge = room.List().Single(item => item.GetString("name") == "Bridge").GetString("id");
        var direct = room.OpenDirectChat("ada");
        var posts = new List<JsonObject>();
        AgentSkill.Turn ToolsForEnv() => new([
            room.CharacterSkill("EnvAgent", "", (_, message) => posts.Add(message), (_, _, _) => new(), environment: true),
            room.WorldSkill((_, message) => posts.Add(message), _ => { })]);
        var off = ToolsForEnv();
        string[] Names(AgentSkill.Turn turn) => turn.Definitions().Select(tool => tool.GetObject("function").GetString("name")).ToArray();
        CollectionAssert.Contains(Names(off), "sendMessage");
        CollectionAssert.DoesNotContain(Names(off), "chatSend");
        CollectionAssert.DoesNotContain(Names(off), "notify_chat");
        var env = new JsonObject { ["chat_identity"] = "Guide" };
        workspace.Config["env_agent"] = env;
        var on = ToolsForEnv();
        CollectionAssert.Contains(Names(on), "chatSend");
        CollectionAssert.DoesNotContain(Names(on), "notify_chat");
        await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(() => on.Invoke("chatSend",
            new() { ["chat"] = direct, ["text"] = "Private scene." }, default));
        await on.Invoke("chatSend", new() { ["chat"] = bridge, ["text"] = "Welcome." }, default);
        Assert.AreEqual("Guide", posts.Single().GetString("speaker"));
        env.Remove("chat_identity");
        await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(() => on.Invoke("chatSend",
                new() { ["chat"] = bridge, ["text"] = "Disabled." }, default));
        Assert.HasCount(1, posts);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task RoomAgentsExchangeMessagesWhileTheSenderIsStillRunning(bool ensemble)
    {
        var root = NewRoot();
        var preset = ensemble ? WriteEnsemblePreset(root) : new Workspace(root).InitialPreset().Id;
        await using var engine = new Engine(root);
        using var scripts = new PluginScripts();
        Configure(engine);
        engine.Dispatch(new() { ["op"] = "select_chat", ["preset"] = preset });
        var loaded = await Until(engine, "loaded", scripts);
        var room = loaded.GetObject("chat").GetString("id");
        var target = ensemble ? "ada" : "ChatAgent";
        engine.Dispatch(new() { ["op"] = "message", ["agent"] = "env", ["chat"] = room, ["text"] = "Coordinate the change." });
        var start = await NextModel(engine, scripts);
        ReplyTool(engine, start, "sendMessage", new() { ["to"] = target, ["text"] = "Request from EnvAgent." });

        var active = await NextModels(engine, scripts, 2);
        var character = active.Single(request => !HasSkill(request, "WorldState"));
        var env = active.Single(request => HasSkill(request, "WorldState"));
        StringAssert.Contains(character.GetString("body"), "Request from EnvAgent.");
        if (!ensemble)
        {
            ReplyTool(engine, character, "my_chats", new());
            character = await NextModel(engine, scripts);
            var result = JsonValues.ParseObject(character.GetString("body")).GetArray("messages").Last().GetString("content");
            Assert.AreEqual(room, JsonNode.Parse(result)!.AsArray().Single().GetString("id"));
        }
        ReplyTool(engine, character, "sendMessage", new() { ["to"] = "EnvAgent", ["text"] = "Reply from the character." });
        var followUps = await NextModels(engine, scripts, 2);
        var resumed = followUps.Single(request => HasSkill(request, "WorldState"));
        Assert.AreNotEqual(env.GetString("id"), resumed.GetString("id"));
        StringAssert.Contains(resumed.GetString("body"), "Reply from the character.");
        Reply(engine, followUps.Single(request => request != resumed), "");
        Reply(engine, resumed, "Coordination finished.");
        await Until(engine, "completed", scripts);
        Assert.IsFalse(engine.Workspace.Chat.GetArray("messages").Any(message =>
            message.GetString("content") is "Reply from the character." or "Request from EnvAgent."));
    }

    [TestMethod]
    public async Task EnsembleEnvReceivesChatPostsAndAgentMailOnceWithoutConversationReference()
    {
        var root = NewRoot();
        var preset = WriteEnsemblePreset(root);
        await using var engine = new Engine(root, seedDefaultPreset: false);
        using var scripts = new PluginScripts();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(25));
        var requests = new List<JsonObject>();
        async Task<JsonObject> Model(Func<JsonObject, bool> matches)
        {
            while (true)
            {
                foreach (var item in engine.Poll().OfType<JsonObject>())
                    if (item.GetString("kind") == "http_request") requests.Add(item);
                    else Process(engine, item, scripts, timeout.Token);
                if (requests.FindIndex(item => matches(item)) is var index && index >= 0)
                {
                    var request = requests[index];
                    requests.RemoveAt(index);
                    return request;
                }
                await Task.Delay(8, timeout.Token);
            }
        }
        static bool Has(JsonObject item, string text) => item.GetString("body").Contains(text, StringComparison.Ordinal);
        Task<JsonObject> Bryn(string text) => Model(item => Has(item, "Your character is Bryn.") && Has(item, text));
        Configure(engine);
        engine.Dispatch(new() { ["op"] = "select_chat", ["preset"] = preset });
        var loaded = await Until(engine, "loaded", scripts);
        var room = loaded.GetObject("chat").GetString("id");
        var lab = loaded.GetArray("ensemble_chats").Single(item => item.GetString("name") == "Lab").GetString("id");
        engine.Dispatch(new() { ["op"] = "message", ["chat"] = room, ["conversation"] = lab, ["text"] = "Check the circuit." });
        ReplyTool(engine, await Bryn("Check the circuit."), "chatSend", new() { ["chat"] = lab, ["text"] = "The circuit is open." });
        ReplyTool(engine, await Bryn("The circuit is open."), "sendMessage", new() { ["to"] = "ada", ["text"] = "Check the relay." });
        ReplyTool(engine, await Bryn("Check the relay."), "sendMessage", new() { ["to"] = "EnvAgent", ["text"] = "The relay is damaged." });
        var env = await Model(item => HasSkill(item, "WorldState") && Has(item, "The relay is damaged.") && Has(item, "Check the relay."));
        var body = env.GetString("body");
        CollectionAssert.AreEqual(new[] { 1, 1, 1 }, new[] { "The circuit is open.", "Check the relay.", "The relay is damaged." }
            .Select(text => body.Split(text, StringSplitOptions.None).Length - 1).ToArray());
        Assert.IsFalse(Has(env, "Conversation reference:"));
        ReplyTool(engine, env, "sendMessage", new() { ["to"] = "bryn", ["text"] = "The spare relay is in storage." });
        var nextBryn = await Bryn("The relay is damaged.");
        Reply(engine, nextBryn, "");
        Reply(engine, await Model(item => Has(item, "Your character is Ada.") && Has(item, "Check the relay.")), "");
        // The notification can reach Bryn before its next request, or interrupt that request.
        var delivery = Has(nextBryn, "The spare relay is in storage.") ? nextBryn : await Bryn("The spare relay is in storage.");
        StringAssert.Contains(delivery.GetString("body"), "Direct message from a room agent.");
        if (delivery != nextBryn) Reply(engine, delivery, "");
        Reply(engine, await Model(item => HasSkill(item, "WorldState") && Has(item, "The spare relay is in storage.")), "");
    }
}
