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
public sealed class RoomPreparationFlowTests
{
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task EnsembleOpeningLetsEachCharacterChooseWhereToPostAndPersistsCompletion(bool resumeLegacyPreparation)
    {
        var root = NewRoot();
        var preset = WriteEnsemblePreset(root);
        var workspace = new Workspace(root, seedDefaultPreset: false);
        workspace.UsePreset(preset);
        var config = (JsonObject)workspace.Config.DeepClone();
        config["chat_agent"] = new JsonObject { ["greeting_system_message"] = "Give a private station welcome." };
        workspace.CommitConfig(config);
        if (resumeLegacyPreparation)
        {
            workspace.Select(preset, null);
            var legacy = new EnsembleConversation(workspace);
            foreach (var participant in new[] { "ada", "bryn" })
            {
                using var db = new MemoryDb(legacy.Database(participant, "chat"));
                db.Write("_room/ready", "true", internalWrite: true);
            }
            workspace.Save();
        }
        await using var engine = new Engine(root);
        using var scripts = new PluginScripts();
        Configure(engine);
        engine.Dispatch(new() { ["op"] = "select_chat", ["preset"] = preset, ["id"] = workspace.ChatId });
        var events = new List<JsonObject>();
        var openings = await NextModels(engine, scripts, 2, events.Add);
        var ada = openings.Single(request => request.GetString("body").Contains("Your character is Ada", StringComparison.Ordinal));
        var bryn = openings.Single(request => request != ada);
        var savedRoom = events.Last(item => item.GetString("kind") == "room_loading").GetString("room");
        var path = Path.Combine(root, "conversations", preset, savedRoom + ".json");
        var children = RoomLibrary.Read(path).GetObject("ensemble").GetArray("chats");
        var bridge = children.Single(entry => entry.GetString("name") == "Bridge").GetString("id");
        var lab = children.Single(entry => entry.GetString("name") == "Lab").GetString("id");
        foreach (var request in openings)
        {
            var messages = JsonValues.ParseObject(request.GetString("body")).GetArray("messages");
            Assert.IsTrue(messages.Any(message => message.GetString("role") == "system" &&
                message.GetString("content").Contains("private station welcome", StringComparison.Ordinal)));
            StringAssert.Contains(request.GetString("body"), "This is your room opening.");
            StringAssert.Contains(request.GetString("body"), "Report full progress only after you finish the opening.");
            Assert.IsTrue(HasSkill(request, "EnsembleChats"));
            Assert.IsTrue(Offers(request, "roomProgress"));
        }
        ReplyTool(engine, ada, "roomProgress", new() { ["percent"] = 30 });
        ada = await NextModel(engine, scripts, events.Add);
        Assert.AreEqual(0.15d, events.Last(item => item.GetString("kind") == "room_loading")["progress"]!.GetValue<double>());
        ReplyTool(engine, ada, "chatSend", new() { ["chat"] = bridge, ["text"] = "Welcome from Ada." });
        var adaFinal = await NextModel(engine, scripts, events.Add);
        ReplyTool(engine, bryn, "my_chats", new());
        var labOpening = await NextModel(engine, scripts, events.Add);
        StringAssert.Contains(labOpening.GetString("body"), "Your character is Bryn");
        StringAssert.Contains(labOpening.GetString("body"), lab);
        StringAssert.Contains(labOpening.GetString("body"), bridge);
        Assert.IsFalse(events.Any(item => item.GetString("kind") == "loaded"));
        Assert.IsTrue(events.Last(item => item.GetString("kind") == "room_loading").GetBoolean("value"));
        CompletePreparation(engine, adaFinal);
        var partial = await Until(engine, "room_loading", scripts, events.Add);
        Assert.AreEqual(1, partial.GetInt32("ready"));
        Assert.AreEqual(0.5d, partial["progress"]!.GetValue<double>());
        ReplyTool(engine, labOpening, "chatSend", new() { ["chat"] = lab, ["text"] = "Welcome from Bryn." });
        CompletePreparation(engine, await NextModel(engine, scripts, events.Add));
        var room = await Until(engine, "loaded", scripts, events.Add);
        var roomId = room.GetObject("chat").GetString("id");
        Assert.AreEqual(savedRoom, roomId);
        var finalLoading = events.Last(item => item.GetString("kind") == "room_loading");
        Assert.IsFalse(finalLoading.GetBoolean("value"));
        Assert.AreEqual(1d, finalLoading["progress"]!.GetValue<double>());
        JsonObject savedEnsemble;
        lock (engine.Workspace.RoomGate)
            savedEnsemble = RoomLibrary.Read(path).GetObject("ensemble");
        CollectionAssert.AreEquivalent(new[] { "ada", "bryn" }, savedEnsemble.GetArray("opened_characters")
            .Select(item => JsonValues.GetText(item)).ToArray());
        var seenOpening = events.FirstOrDefault(item => item.GetString("kind") == "http_request" &&
            item.GetString("body").Contains("Process the messages in your inbox.", StringComparison.Ordinal));
        seenOpening ??= await NextModel(engine, scripts);
        StringAssert.Contains(seenOpening.GetString("body"), "Welcome from Ada.");
        Reply(engine, seenOpening, "");
        using (var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10)))
            while (engine.LoadedCharacterSession("bryn", "chat")!.PendingSteers().Any()) await Task.Delay(10, timeout.Token);
        engine.Dispatch(new() { ["op"] = "home", ["preset"] = preset });
        await Until(engine, "home", scripts);
        await using var reopened = new Engine(root);
        using var reopenedScripts = new PluginScripts();
        Configure(reopened);
        var reopening = new List<JsonObject>();
        reopened.Dispatch(new() { ["op"] = "select_chat", ["chat"] = roomId, ["id"] = roomId, ["preset"] = preset });
        await Until(reopened, "loaded", reopenedScripts, reopening.Add);
        foreach (var (scene, visible) in new[] { (lab, "Welcome from Bryn."), (bridge, "Welcome from Ada."), (lab, "Welcome from Bryn.") })
        {
            reopened.Dispatch(new() { ["op"] = "select_ensemble_chat", ["chat"] = roomId, ["conversation"] = scene });
            var loaded = await Until(reopened, "ensemble_chat_loaded", reopenedScripts, reopening.Add);
            Assert.AreEqual(visible, loaded.GetArray("blocks").Single(block => block.GetString("role") == "assistant").GetString("content"));
        }
        Assert.IsFalse(reopening.Any(item => item.GetString("kind") == "http_request" && Offers(item, "roomProgress")));
        reopened.Dispatch(new() { ["op"] = "select_ensemble_chat", ["chat"] = roomId, ["conversation"] = lab });
        await Until(reopened, "ensemble_chat_loaded", reopenedScripts, reopening.Add);
        if (reopening.LastOrDefault(item => item.GetString("kind") == "generating" && item.GetString("agent") == "env")
                .GetBoolean("value"))
            while ((await Until(reopened, "generating", reopenedScripts)).GetBoolean("value")) { }
        var export = Path.Combine(root, "lab.jsonl");
        reopened.Dispatch(new()
        {
            ["op"] = "archive_export", ["type"] = "transcript", ["agent"] = "chat", ["preset"] = preset,
            ["chat"] = roomId, ["conversation"] = lab, ["path"] = export,
        });
        await Until(reopened, "archive_exported", reopenedScripts);
        var transcript = File.ReadAllLines(export).Select(JsonValues.ParseObject).ToArray();
        Assert.AreEqual(lab, transcript[0].GetString("chat"));
        Assert.IsTrue(transcript.Any(row => row.GetString("content") == "Welcome from Bryn." && row.GetString("speaker") == "Bryn"));
        Assert.IsFalse(transcript.Any(row => row.GetString("content") is "Welcome from Ada." or "Give a private station welcome."));

        reopened.Workspace.Chat["name"] = "Station fixture";
        var quote = new JsonObject { ["id"] = WorkspaceIds.New(), ["kind"] = "quote", ["text"] = "Welcome from Bryn." };
        reopened.Dispatch(new() { ["op"] = "message", ["chat"] = roomId, ["conversation"] = lab,
            ["attachments"] = new JsonArray(quote.DeepClone()) });
        var deliveryEvents = new List<JsonObject>();
        var delivery = await NextModel(reopened, reopenedScripts, deliveryEvents.Add);
        var posted = deliveryEvents.Single(item => item.GetString("kind") == "ensemble_message").GetObject("item");
        Assert.AreEqual("", posted.GetString("content"));
        Assert.IsTrue(JsonNode.DeepEquals(quote, posted.GetArray("attachments").Single()));
        var messagesWithQuotes = JsonValues.ParseObject(delivery.GetString("body")).GetArray("messages")
            .Where(message => message.GetString("content").Contains("\"quotes\":[", StringComparison.Ordinal)).ToArray();
        Assert.AreEqual(1, messagesWithQuotes.Length);
        StringAssert.Contains(messagesWithQuotes[0].GetString("content"), "\"quotes\":[\"Welcome from Bryn.\"]");
        Reply(reopened, delivery, "Bryn has read the excerpt.");
    }

    [TestMethod]
    public void EnsemblePresetCompletionRequiresTheLoadingCopyDecision()
    {
        var config = new JsonObject { ["setup_status"] = "draft" };
        var arguments = JsonValues.ParseObject("""
            {"mode":"ensemble","agentic_search":false,"ensemble":{
              "agents":[{"id":"ada","name":"Ada"},{"id":"bryn","name":"Bryn"}],
              "groups":[{"id":"scenes","name":"Scenes","singleThreaded":false}],
              "chats":[{"name":"Bridge","group":"scenes","members":["ada","bryn"]}]}}
            """);
        PresetDesign.SetExperience(config, arguments, () => false);
        StringAssert.Contains(Assert.ThrowsExactly<InvalidOperationException>(
            () => PresetDesign.RequireSetupChoices(config)).Message, "ensemble.loading_messages");
        var definition = arguments.GetObject("ensemble");
        definition["private_chat_group"] = new JsonObject { ["name"] = "Radio" };
        Assert.ThrowsExactly<ArgumentException>(() => PresetDesign.SetExperience(config, arguments, () => false));
        definition.Remove("private_chat_group");
        definition["loading_messages"] = new JsonArray("Beacons drift past the windows.", "The radio hums.", "Dust settles by the hatch.");
        PresetDesign.SetExperience(config, arguments, () => false);
        PresetDesign.RequireSetupChoices(config);
        definition.Remove("loading_messages");
        PresetDesign.SetExperience(config, arguments, () => false);
        Assert.HasCount(3, config.GetObject("ensemble").GetArray("loading_messages"));
        definition["loading_messages"] = new JsonArray();
        PresetDesign.SetExperience(config, arguments, () => false);
        PresetDesign.RequireSetupChoices(config);
        Assert.HasCount(0, config.GetObject("ensemble").GetArray("loading_messages"));
    }

    [TestMethod]
    public async Task EnsembleRoomRequiresEveryCharacterToReachFullProgressAndResumesPartialPreparation()
    {
        var root = NewRoot();
        var preset = WriteEnsemblePreset(root);
        await using var engine = new Engine(root, seedDefaultPreset: false);
        using var scripts = new PluginScripts();
        engine.Dispatch(new() { ["op"] = "configure",
            ["provider"] = new JsonObject { ["url"] = "http://fixture.invalid/v1", ["model"] = "fixture" },
            ["agents"] = new JsonObject { ["title"] = new JsonObject() } });
        engine.Dispatch(new() { ["op"] = "select_chat", ["preset"] = preset });
        var events = new List<JsonObject>();
        var requests = await NextModels(engine, scripts, 2, events.Add);
        var ada = requests.Single(request => request.GetString("body").Contains("Your character is Ada", StringComparison.Ordinal));
        var bryn = requests.Single(request => request != ada);
        var loading = events.Last(item => item.GetString("kind") == "room_loading");
        var room = loading.GetString("room");
        Assert.IsTrue(loading.GetBoolean("creating"));
        Assert.AreEqual(0, loading.GetInt32("ready"));
        Assert.AreEqual(2, loading.GetInt32("total"));
        CollectionAssert.AreEqual(new[] { "Watch the navigation lights.", "Read the watch roster." },
            loading.GetArray("messages").Select(item => JsonValues.GetText(item)).ToArray());
        var adaPrompt = ada.GetString("body");
        StringAssert.Contains(adaPrompt, "Your character is Ada");
        StringAssert.Contains(adaPrompt, "Your chats: Bridge");
        Assert.IsFalse(adaPrompt.Contains("Lab", StringComparison.Ordinal));
        Assert.IsTrue(Offers(ada, "roomProgress"));
        Assert.IsFalse(Offers(ada, "room_ready"));
        Assert.IsFalse(Offers(ada, "chatSend"));

        ReplyTool(engine, ada, "roomProgress", new() { ["percent"] = 60 });
        var followUp = await NextModel(engine, scripts, events.Add);
        var progress = events.Last(item => item.GetString("kind") == "room_loading");
        Assert.AreEqual(0.3, progress["progress"]!.GetValue<double>());
        Reply(engine, followUp, "I am ready.");
        var retry = await NextModel(engine, scripts, events.Add);
        Assert.IsFalse(events.Any(item => item.GetString("kind") == "loaded"));
        CompletePreparation(engine, retry);

        StringAssert.Contains(bryn.GetString("body"), "Your character is Bryn");
        StringAssert.Contains(bryn.GetString("body"), "Your chats: Bridge, Lab");
        await Until(engine, "room_loading", scripts, events.Add);
        Assert.AreEqual(1, events.Last(item => item.GetString("kind") == "room_loading").GetInt32("ready"));
        Assert.AreEqual(0.5d, events.Last(item => item.GetString("kind") == "room_loading")["progress"]!.GetValue<double>());
        Assert.IsFalse(events.Any(item => item.GetString("kind") == "loaded"));
        engine.Dispatch(new() { ["op"] = "cancel" });
        await Until(engine, "cancelled", scripts);
        Assert.AreEqual("", engine.Workspace.ChatId);

        engine.Dispatch(new() { ["op"] = "select_chat", ["preset"] = preset, ["id"] = room });
        events.Clear();
        var resumed = await NextModel(engine, scripts, events.Add);
        StringAssert.Contains(resumed.GetString("body"), "Your character is Bryn");
        Assert.AreEqual(1, events.Last(item => item.GetString("kind") == "room_loading").GetInt32("ready"));
        CompletePreparation(engine, resumed);
        var loaded = await Until(engine, "loaded", scripts);
        Assert.AreEqual(room, loaded.GetObject("chat").GetString("id"));
        var chat = loaded.GetArray("ensemble_chats").Single(item => item.GetString("name") == "Lab").GetString("id");
        engine.Dispatch(new() { ["op"] = "message", ["chat"] = room, ["conversation"] = chat, ["text"] = "Status?" });
        var regular = await NextModel(engine, scripts);
        Assert.IsFalse(Offers(regular, "room_ready") || Offers(regular, "roomProgress"));
        Assert.IsTrue(Offers(regular, "chatSend"));
        Assert.IsFalse(regular.GetString("body").Contains("I am ready.", StringComparison.Ordinal));
        Reply(engine, regular, "Ready for work.");
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task EnsembleLoadingUsesScopedPluginProgressLimitsAndRejectsOutOfRangeReports(bool brynHasLimit)
    {
        var root = NewRoot();
        var preset = WriteEnsemblePreset(root);
        using var signer = Certificate();
        string LoadingPlugin(string id, string limits) => Pack(root, id, signer, $$"""
            {"id":"{{id}}","packageName":"test.{{id}}","name":"Progress fixture","apiVersion":2,"entry":"index.js",
             "roomLoading": { "progress": {{limits}} } }
            """, "globalThis.handlers = {};");

        await using var engine = new Engine(root, seedDefaultPreset: false);
        using var scripts = new PluginScripts();
        Configure(engine);
        foreach (var path in new[] { LoadingPlugin("crew", """{"ada":4}"""),
            LoadingPlugin("watch", brynHasLimit ? """{"ada":3,"bryn":10,"unassigned":99}""" : """{"ada":3,"unassigned":99}"""),
            LoadingPlugin("outside", """{"ada":100}""") })
        {
            engine.Dispatch(new() { ["op"] = "plugin_install", ["path"] = path });
            await Until(engine, "plugin", scripts);
        }
        engine.Dispatch(new() { ["op"] = "plugin_scope", ["id"] = "outside",
            ["scope"] = new JsonObject { ["mode"] = "exclude", ["presets"] = new JsonArray(preset) } });
        await Until(engine, "plugins", scripts);
        engine.Dispatch(new() { ["op"] = "select_chat", ["preset"] = preset });
        var loading = new List<JsonObject>();
        void Observe(JsonObject item)
        {
            if (item.GetString("kind") == "room_loading") loading.Add(item);
        }
        var requests = await NextModels(engine, scripts, 2, Observe);
        var ada = requests.Single(request => request.GetString("body").Contains("Your character is Ada", StringComparison.Ordinal));
        var bryn = requests.Single(request => request != ada);

        async Task<(JsonObject Request, JsonObject Range)> InspectRange(JsonObject request, string field)
        {
            var catalog = CodeCatalog(JsonValues.ParseObject(request.GetString("body")));
            var skill = catalog.Single(entry => ((JsonArray)entry.Value!).Any(tool => JsonValues.GetText(tool) == "roomProgress")).Key;
            ReplyTool(engine, request, CodeMode.Name, new()
            {
                ["code"] = $"const info = await api.Skills.inspect({JsonValues.Serialize(JsonValue.Create(skill))}); " +
                    "const db = await api.Library.openDB(info.documentation); const tx = db.transaction('methods'); const method = await tx.store.get('roomProgress'); await tx.done; await db.close(); return method.parameters.properties;"
            });
            var followUp = await NextModel(engine, scripts, Observe);
            var result = JsonValues.ParseObject(followUp.GetString("body")).GetArray("messages")
                .Last(message => message.GetString("role") == "tool").GetString("content");
            return (followUp, JsonValues.ParseObject(result).GetObject(field));
        }
        var brynField = brynHasLimit ? "progress" : "percent";
        var brynMaximum = brynHasLimit ? 10 : 100;
        var total = 7 + brynMaximum;
        var adaRange = await InspectRange(ada, "progress");
        ada = adaRange.Request;
        var brynRange = await InspectRange(bryn, brynField);
        bryn = brynRange.Request;
        Assert.AreEqual(7, adaRange.Range.GetInt32("maximum"));
        Assert.AreEqual(brynMaximum, brynRange.Range.GetInt32("maximum"));
        Assert.IsTrue(loading.Last().GetBoolean("declared_progress"));

        ReplyTool(engine, ada, "roomProgress", new() { ["progress"] = 8 });
        var denied = await NextModel(engine, scripts, Observe);
        StringAssert.Contains(denied.GetString("body"), "whole number from 0 to 7");
        Assert.AreEqual(0d, loading.Last()["progress"]!.GetValue<double>());
        ReplyTool(engine, denied, "roomProgress", new() { ["progress"] = 3 });
        var adaReady = await NextModel(engine, scripts, Observe);
        Assert.AreEqual(3d / total, loading.Last()["progress"]!.GetValue<double>(), 1e-10);
        ReplyTool(engine, bryn, "roomProgress", new() { [brynField] = 5 });
        var brynReady = await NextModel(engine, scripts, Observe);
        Assert.AreEqual(8d / total, loading.Last()["progress"]!.GetValue<double>(), 1e-10);
        CompletePreparation(engine, adaReady);
        CompletePreparation(engine, brynReady);
        await Until(engine, "loaded", scripts, Observe);
        Assert.AreEqual(1d, loading.Last()["progress"]!.GetValue<double>());
    }

    [TestMethod]
    public void EnsembleBranchesRestoreTheRoomAtTheSelectedPublicOrPrivateMessage()
    {
        var root = NewRoot();
        var preset = WriteEnsemblePreset(root);
        var world = new Workspace(root, seedDefaultPreset: false);
        world.Select(preset, null);
        var room = new EnsembleConversation(world, reply => ConversationVersions.Capture(world, new Dictionary<string, AgentSession>(), reply));
        foreach (var scene in new[] { room.List()[0].GetString("id"), room.OpenDirectChat("ada") })
        {
            var input = room.Post(scene, "", "user", "A branching point");
            var reply = room.Post(scene, "ada", "assistant", "An answer");
            room.Post(scene, "", "user", "A later message");
            foreach (var after in new[] { false, true })
            {
                var fork = ConversationVersions.Fork(world, (after ? reply : input).GetString("id"), [],
                    afterReply: after, seedDraft: !after, sceneBlocks: room.Blocks(scene), scene: scene);
                var copy = new Workspace(root, seedDefaultPreset: false);
                copy.Select(preset, fork.Id);
                var history = new EnsembleConversation(copy).Blocks(scene);
                Assert.AreEqual(after, history.Any(block => block.GetString("id") == reply.GetString("id")));
                Assert.IsFalse(history.Any(block => block.GetString("content") == "A later message"));
                Assert.AreEqual(after ? "" : "A branching point", copy.Chat.GetObject("draft").GetString("text"));
                Assert.AreEqual(after ? "" : scene, copy.Chat.GetObject("draft").GetString("conversation"));
                if (after)
                {
                    var again = ConversationVersions.Fork(copy, reply.GetString("id"), [],
                        afterReply: true, seedDraft: false, sceneBlocks: history);
                    Assert.AreNotEqual(fork.Id, again.Id);
                }
            }
        }
    }
}
