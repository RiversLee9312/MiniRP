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
public sealed class RoomAgentHistoryTests
{
    [TestMethod]
    [DataRow("chat")]
    [DataRow("env")]
    public async Task SingleChatHistoryToolReadsSavedChatMessagesFromBothRoomAgents(string role)
    {
        var root = NewRoot();
        var preset = WorkspaceIds.New();
        AtomicFile.Write(Path.Combine(root, "presets", preset + ".json"),
            """{"name":"History fixture","chat_mode":"single","agentic_search":false}""");
        var workspace = new Workspace(root, seedDefaultPreset: false);
        workspace.Select(preset, null);
        workspace.Chat["messages"] = JsonNode.Parse("""
            [{"role":"user","content":"Report from the pier."},
             {"role":"assistant","agent":"ChatAgent","content":"The pier is clear."},
             {"role":"user","agent":"env","content":"Private pier instruction."},
             {"role":"tool","agent":"chat","content":"Internal pier result."}]
            """);
        workspace.Save();

        await using var engine = new Engine(root, seedDefaultPreset: false);
        using var scripts = new PluginScripts();
        Configure(engine);
        var room = workspace.ChatId;
        engine.Dispatch(new() { ["op"] = "select_chat", ["preset"] = preset, ["id"] = room });
        await Until(engine, "loaded", scripts);
        engine.Dispatch(new() { ["op"] = "message", ["agent"] = role, ["chat"] = room, ["text"] = "Check the transcript." });
        var request = await NextModel(engine, scripts);
        Assert.IsTrue(HasSkill(request, "EnsembleChats"));
        ReplyTool(engine, request, "chat_history", new() { ["query"] = "PIER" });
        var followUp = await NextModel(engine, scripts);
        var messages = JsonValues.ParseObject(followUp.GetString("body")).GetArray("messages");
        var result = JsonValues.ParseObject(messages.Last().GetString("content"));
        Assert.AreEqual(room, result.GetString("chat"));
        CollectionAssert.AreEqual(new[] { "Report from the pier.", "The pier is clear." },
            result.GetArray("messages").Select(message => message.GetString("content")).ToArray());
        Assert.IsNull(result["next_before"]);
        ReplyTool(engine, followUp, "chat_history", new() { ["chat"] = WorkspaceIds.New() });
        var denied = await NextModel(engine, scripts);
        StringAssert.Contains(denied.GetString("body"), "This agent is not a member of the chat.");
        Reply(engine, denied, "Transcript checked.");
        await Until(engine, "completed", scripts);
    }

    [TestMethod]
    public async Task EnsembleChatHistoryPagesByChatAndEnforcesMembershipAndDirectMessageAccess()
    {
        var root = NewRoot();
        var preset = WriteEnsemblePreset(root);
        var workspace = new Workspace(root, seedDefaultPreset: false);
        workspace.Select(preset, null);
        var room = new EnsembleConversation(workspace);
        var bridge = room.List().Single(chat => chat.GetString("name") == "Bridge").GetString("id");
        var lab = room.List().Single(chat => chat.GetString("name") == "Lab").GetString("id");
        var direct = room.OpenDirectChat("ada");
        room.Post(lab, "", "user", "Relay before Ada joined.");
        var first = room.Post(bridge, "ada", "assistant", "First relay report.");
        room.Post(bridge, "", "user", "I heard you.");
        room.Post(bridge, "", "system", "Second relay report.");
        room.Post(direct, "", "user", "Private relay report.");

        AgentSkill.Turn ToolsFor(string member, bool environment = false) =>
            new([room.CharacterSkill(member, "", (_, _) => { }, (_, _, _) => new(), environment: environment)]);
        var ada = ToolsFor("ada");
        var bryn = ToolsFor("bryn");
        var env = ToolsFor("EnvAgent", true);
        static async Task<JsonObject> Read(AgentSkill.Turn turn, string chat, int? before = null) =>
            (await DataView(turn, "chat_history", new() { ["chat"] = chat, ["query"] = "RELAY",
                ["limit"] = 1, ["before"] = before }, default))!.AsObject();

        var latest = await Read(ada, bridge);
        Assert.AreEqual("Second relay report.", latest.GetArray("messages").Single().GetString("content"));
        var cursor = latest.GetInt32("next_before");
        Assert.IsTrue(cursor > 0);
        room.Post(bridge, "bryn", "assistant", "New relay report.");
        var older = await Read(ada, bridge, cursor);
        var original = older.GetArray("messages").Single();
        Assert.AreEqual(first.GetString("id"), original.GetString("id"));
        Assert.AreEqual("Ada", original.GetString("speaker"));
        Assert.IsNotNull(original!["sent_at_ms"]);
        Assert.IsNull(original["_deliver_to"]);
        Assert.IsNull(older["next_before"]);

        await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(() => Read(ada, lab));
        Assert.AreEqual("Relay before Ada joined.", (await Read(env, lab)).GetArray("messages").Single().GetString("content"));
        Assert.AreEqual("Private relay report.", (await Read(ada, direct)).GetArray("messages").Single().GetString("content"));
        await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(() => Read(bryn, direct));
        await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(() => Read(env, direct));

        var world = new AgentSkill.Turn([room.WorldSkill((_, _) => { }, _ => { })]);
        await DataView(world, "set_chat_members", new() { ["chat"] = lab, ["members"] = new JsonArray("bryn", "ada") }, default);
        room.Post(lab, "", "user", "Relay after Ada joined.");
        var admitted = await Read(ada, lab);
        Assert.AreEqual("Relay after Ada joined.", admitted.GetArray("messages").Single().GetString("content"));
        Assert.IsNull(admitted["next_before"]);
        await DataView(world, "set_chat_members", new() { ["chat"] = lab, ["members"] = new JsonArray("bryn") }, default);
        await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(() => Read(ada, lab));
    }

    [TestMethod]
    public async Task LegacySearchAndBrowserTraceBlocksRemainReadable()
    {
        var root = NewRoot();
        var preset = WriteEnsemblePreset(root);
        var workspace = new Workspace(root, seedDefaultPreset: false);
        workspace.Select(preset, null);
        var room = workspace.ChatId;
        workspace.Chat["blocks"] = new JsonArray(
            new JsonObject { ["kind"] = "tool_start", ["id"] = "old-request", ["agent"] = "search",
                ["speaker"] = "SearchAgent", ["tool"] = "search", ["arguments"] = """{"query":"old query"}""" },
            new JsonObject { ["kind"] = "tool_end", ["id"] = "old-request", ["agent"] = "search",
                ["speaker"] = "SearchAgent", ["tool"] = "search", ["text"] = """{"results":[]}""" },
            new JsonObject { ["kind"] = "tool_end", ["id"] = "old-fetch", ["agent"] = "fetch",
                ["speaker"] = "BrowserAgent", ["parent_agent"] = "SearchAgent", ["tool"] = "capturePage",
                ["text"] = """{"title":"Old page"}""" });
        workspace.Save();
        await using var engine = new Engine(root, seedDefaultPreset: false);
        using var scripts = new PluginScripts();
        Configure(engine);
        engine.Dispatch(new() { ["op"] = "select_chat", ["preset"] = preset, ["id"] = room });
        var loaded = await Until(engine, "loaded", scripts);
        var blocks = loaded.GetObject("chat").GetArray("blocks");
        Assert.IsTrue(blocks.OfType<JsonObject>().Any(block => block.GetString("speaker") == "SearchAgent" ||
            block.GetString("agent") is "search" or "SearchAgent"));
    }
}
