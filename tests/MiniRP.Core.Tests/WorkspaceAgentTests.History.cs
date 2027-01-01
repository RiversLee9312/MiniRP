using MiniRP.Desktop;
using System.Text.Json.Nodes;
using MiniRP.Core;

namespace MiniRP.Core.Tests;

public sealed partial class WorkspaceAgentTests
{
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
            const history = await api.Storage.getLibraryAssetURL("history", {});
            const knowledge = await api.Storage.getLibraryAssetURL("knowledge", {context:"room"});
            const prior = await api.Ripgrep.search({asset:history,stores:["messages"],pattern:"amber lantern",limit:3});
            const found = await api.Ripgrep.search({asset:knowledge,stores:["entries"],pattern:"opens at dawn",limit:3});
            await using messages = await api.Library.read(history);
            await using room = await api.Library.read(knowledge);
            const [message] = await Selector.where(Selector.key().eq(prior.matches[0].key)).select(messages.tables[prior.matches[0].store]).result();
            const [entry] = await Selector.where(Selector.key().eq(found.matches[0].key)).select(room.tables[found.matches[0].store]).result();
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
        StringAssert.Contains(firstPrompt, "authorized knowledge entries, history messages or attachments");
        StringAssert.Contains(firstPrompt, "api.Storage.listLibraries() for the available kind, scope and modes");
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
}
