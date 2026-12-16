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
public sealed class AgentInterjectionFlowTests
{
    [TestMethod]
    public async Task DelegatedPromptHidesWorldAndSteerReachesTheNextRequestAsSystem()
    {
        var root = NewRoot();
        var workspace = new Workspace(root);
        workspace.UsePreset(workspace.InitialPreset().Id);
        var config = (JsonObject)workspace.Config.DeepClone();
        config["world"] = new JsonObject { ["summary"] = "HIDDEN_WORLD", ["rules"] = new JsonArray("HIDDEN_RULE") };
        config["sim_date"] = "2001-01-01";
        workspace.CommitConfig(config);
        await using var engine = new Engine(root);
        Configure(engine);
        engine.Dispatch(new() { ["op"] = "message", ["text"] = "Start" });
        var first = await Until(engine, "http_request");
        var body = first.GetString("body");
        Assert.IsFalse(body.Contains("HIDDEN_WORLD") || body.Contains("HIDDEN_RULE") || body.Contains("current_state") || body.Contains("2001-01-01"));
        Assert.IsTrue(Offers(first, "search") && Offers(first, "openUrl"));
        foreach (var tool in new[] { "realSearch", "realFetch", "virtual_search", "cache_search_results", "cache_page" })
            Assert.IsFalse(Offers(first, tool), tool);
        Assert.IsFalse(body.Contains("search-full", StringComparison.Ordinal));
        engine.Dispatch(new() { ["op"] = "steer", ["chat"] = engine.Workspace.ChatId, ["agent"] = "chat", ["role"] = "system", ["text"] = "New instruction" });
        var second = await Until(engine, "http_request");
        var messages = JsonValues.ParseObject(second.GetString("body")).GetArray("messages");
        Assert.AreEqual("system", messages.Last().GetString("role"));
        Assert.AreEqual("New instruction", messages.Last().GetString("content"));
        Reply(engine, second, "Done");
        Assert.AreEqual("Done", (await Until(engine, "completed")).GetString("text"));
    }

    [TestMethod]
    [DataRow("user")]
    [DataRow("system")]
    public async Task SteerIsVisibleWhileAHostToolIsStillRunning(string role)
    {
        const string text = "Keep going with this direction.";
        var root = NewRoot();
        await using var engine = new Engine(root);
        using var scripts = new PluginScripts();
        Configure(engine);
        engine.Dispatch(new() { ["op"] = "_curl_available" });
        engine.Dispatch(new() { ["op"] = "message", ["text"] = "Start." });
        ReplyTool(engine, await Until(engine, "http_request"), "activateSkill", new() { ["name"] = "Curl" });
        ReplyTool(engine, await NextModel(engine, scripts), "exec", new() { ["code"] = "return await (await api.Skills.open('Curl')).run({args:['--version']});" });
        var blocked = await Until(engine, "curl_download", scripts);

        var file = WorkspaceIds.New();
        Directory.CreateDirectory(Path.Combine(root, "attachments"));
        File.WriteAllText(Path.Combine(root, "attachments", file), "Fixture interjection resource.");
        engine.Dispatch(new() { ["op"] = "steer", ["chat"] = engine.Workspace.ChatId, ["role"] = role, ["text"] = text,
            ["attachments"] = new JsonArray(new JsonObject { ["id"] = file, ["name"] = "interjection.txt", ["mime"] = "text/plain" }) });
        JsonObject? queuedEvent = null;
        JsonObject? delivered = null;
        var continued = await NextModel(engine, scripts, item =>
        {
            if (item.GetString("kind") == "steer_queued")
            {
                queuedEvent = item;
                engine.Dispatch(new() { ["op"] = "io_reply", ["id"] = blocked.GetString("id"), ["error"] = "Fixture tool finished." });
            }
            if (item.GetString("kind") == role && item.GetString("text") == text) delivered = item;
        });
        Assert.IsNotNull(queuedEvent);
        var queued = queuedEvent.GetObject("item");
        Assert.AreEqual(role, queued.GetString("kind"));
        Assert.AreEqual(text, queued.GetString("content"));
        Assert.AreEqual(role == "user", queued.GetBoolean("interjection"));
        Assert.IsNotNull(delivered);
        Assert.AreEqual(queued.GetString("id"), delivered.GetString("block"));
        Assert.AreEqual(role == "user", delivered.GetBoolean("interjection"));
        var messages = JsonValues.ParseObject(continued.GetString("body")).GetArray("messages");
        var input = messages.Single(message => message.GetString("content").StartsWith(text, StringComparison.Ordinal));
        Assert.AreEqual(role, input.GetString("role"));
        StringAssert.Contains(input.GetString("content"), MessageAttachments.AssetPrefix + file);
        Assert.IsFalse(((JsonObject)input!).ContainsKey("interjection"));
        var saved = engine.Workspace.Chat.GetArray("blocks").Single(block => block.GetString("content") == text);
        Assert.AreEqual(queued.GetString("id"), saved.GetString("id"));
        Assert.AreEqual(role == "user", saved.GetBoolean("interjection"));
        Assert.AreEqual(file, saved.GetArray("attachments").Single().GetString("id"));
        StringAssert.Contains(continued.GetString("body"), "Fixture tool finished.");
        Reply(engine, continued, "Done.");
        await Until(engine, "completed");
    }

    [TestMethod]
    public async Task InterruptedDraftBootstrapRestartsWithoutRepeatingItsCommittedReply()
    {
        var root = NewRoot();
        var workspace = new Workspace(root, seedDefaultPreset: false);
        var preset = workspace.CreatePreset("Interrupted draft", interview: true);
        workspace.UsePreset(preset);
        var previous = new PresetConversation(workspace);
        previous.Blocks.AddNode(new JsonObject
        {
            ["id"] = WorkspaceIds.New(), ["agent"] = "PresetAgent", ["content"] = "The interrupted setup began."
        });
        previous.Blocks.AddNode(new JsonObject
        {
            ["id"] = WorkspaceIds.New(), ["agent"] = "PluginAgent", ["plugin_status"] = "running", ["content"] = "Preparing a plugin."
        });
        previous.Save();

        using (var scripts = new PluginScripts())
        await using (var engine = new Engine(root, seedDefaultPreset: false))
        {
            Configure(engine);
            engine.Dispatch(new() { ["op"] = "home", ["preset"] = preset, ["restore"] = true, ["locale"] = "en" });
            var opened = await Until(engine, "preset_opened", scripts);
            Assert.IsTrue(opened.GetBoolean("selected"));
            Assert.AreEqual("interrupted", opened.GetArray("blocks")[1].GetString("plugin_status"));
            engine.Dispatch(new() { ["op"] = "list_presets" });
            await Until(engine, "presets", scripts, item => Assert.AreNotEqual("http_request", item.GetString("kind")));
            engine.Dispatch(new() { ["op"] = "resume_preset_interview", ["preset"] = preset });
            var first = await NextModel(engine, scripts);
            StringAssert.Contains(first.GetString("body"), "A previous setup attempt was interrupted");
            engine.Dispatch(new() { ["op"] = "io_reply", ["id"] = first.GetString("id"),
                ["error"] = "Fixture setup failure.", ["done"] = true });
            Assert.IsTrue((await Until(engine, "error", scripts)).GetBoolean("preset_interview"));

            engine.Dispatch(new() { ["op"] = "resume_preset_interview", ["preset"] = preset });
            Reply(engine, await NextModel(engine, scripts), "What should we configure next?");
            await Until(engine, "completed", scripts);
        }

        using (var scripts = new PluginScripts())
        await using (var engine = new Engine(root, seedDefaultPreset: false))
        {
            Configure(engine);
            engine.Dispatch(new() { ["op"] = "home", ["preset"] = preset, ["restore"] = true });
            var opened = await Until(engine, "preset_opened", scripts);
            Assert.IsTrue(opened.GetArray("blocks").Any(item => item.GetString("content") == "What should we configure next?"));
            for (var pass = 0; pass < 2; pass++)
            {
                engine.Dispatch(new() { ["op"] = "list_presets" });
                await Until(engine, "presets", scripts, item =>
                    Assert.AreNotEqual("http_request", item.GetString("kind"), "A completed interview opening must not be repeated."));
            }
        }
    }
}
