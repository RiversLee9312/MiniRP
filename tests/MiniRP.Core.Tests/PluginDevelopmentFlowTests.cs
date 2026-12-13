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
public sealed class PluginDevelopmentFlowTests
{
    [TestMethod]
    public async Task PresetAndPluginAgentsCanReadTheRoleplayDialogueFromTheLibrary()
    {
        var request = new JsonObject { ["topic"] = "roleplay-dialogue" };
        var guide = PluginDevelopmentDocs.Read(request, presetOnly: true);
        Assert.AreEqual(guide.GetString("text"), PluginDevelopmentDocs.Read(request).GetString("text"));
        StringAssert.Contains(guide.GetString("text"), "Give each speaker a playable voice");
        var asset = PluginDevelopmentDocs.Open(guide.GetString("asset_url"));
        await using var stream = new AssetStream(asset, CancellationToken.None);
        using var reader = new StreamReader(stream);
        StringAssert.Contains(await reader.ReadToEndAsync(), "Test the result in play");
        var interview = PluginDevelopmentDocs.Read(new() { ["topic"] = "preset-creation" }, presetOnly: true);
        StringAssert.Contains(interview.GetString("text"), "copilot.enabled");
    }

    [TestMethod]
    public async Task PluginSubagentReplyReachesItsInitiatorBeforeTheTaskEnds()
    {
        await using var engine = new Engine(NewRoot());
        using var scripts = new PluginScripts();
        Configure(engine);
        var preset = engine.Workspace.PresetId;
        engine.Dispatch(new() { ["op"] = "open_preset", ["preset"] = preset });
        await Until(engine, "preset_opened", scripts);
        engine.Dispatch(new() { ["op"] = "message", ["agent"] = "preset", ["preset"] = preset, ["text"] = "Delegate a status check." });
        ReplyTool(engine, await NextModel(engine, scripts), "activate_skill", new() { ["name"] = "subagents" });
        ReplyTool(engine, await NextModel(engine, scripts), "subagent_spawn", new() { ["template"] = AgentTemplate.BaseUrl("plugin"), ["name"] = "Status check", ["message"] = "Check the status." });
        var running = await NextModels(engine, scripts, 2);
        var child = running.Single(request => request.GetString("body").Contains("You are PluginAgent working on Status check", StringComparison.Ordinal));
        Assert.IsTrue(Offers(child, "send_message"));
        const string update = "Still working on the wiring.";
        ReplyTool(engine, child, "send_message", new() { ["to"] = "PresetAgent", ["text"] = update });
        var continued = await NextModels(engine, scripts, 2);
        var parent = continued.Single(request => Offers(request, "subagent_spawn"));
        var messages = JsonValues.ParseObject(parent.GetString("body")).GetArray("messages");
        var delivery = messages.Single(message => message.GetString("content").Contains(update, StringComparison.Ordinal));
        StringAssert.Contains(delivery.GetString("content"), "Direct message from a room agent.");
        StringAssert.Contains(delivery.GetString("content"), "PresetAgent");
        Reply(engine, parent, "I received the update.");
        Reply(engine, continued.Single(request => request != parent), "The task is done.");
    }

    [TestMethod]
    public async Task PresetDelegatesIndependentPluginProjectsThroughBaseSkills()
    {
        await using var engine = new Engine(NewRoot());
        using var scripts = new PluginScripts();
        engine.Dispatch(new()
        {
            ["op"] = "configure",
            ["provider"] = new JsonObject { ["url"] = "http://fixture.invalid/v1", ["model"] = "chat-model" },
            ["agents"] = new JsonObject
            {
                ["preset"] = new JsonObject { ["url"] = "http://fixture.invalid/v1", ["model"] = "preset-model" }
            }
        });
        engine.Dispatch(new() { ["op"] = "message", ["agent"] = "preset", ["text"] = "Delegate two projects." });
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var rounds = new Dictionary<string, int>();
        string[] children = [];
        string? writer = null;
        string deployed = "";
        string draftAsset = "";
        string sourceAsset = "";
        var completed = false;
        while (!completed)
        {
            foreach (var item in engine.Poll().OfType<JsonObject>())
            {
                if (item.GetString("kind") == "plugin_agent_status" && item.GetString("plugin_agent_name") == "Writer")
                    writer = item.GetString("plugin_agent");
                if (item.GetString("kind") == "completed")
                {
                    Assert.AreEqual("Both projects finished.", item.GetString("text"));
                    completed = true;
                }
                if (item.GetString("kind") != "http_request")
                {
                    Process(engine, item, scripts, timeout.Token);
                    continue;
                }
                var body = JsonValues.ParseObject(item.GetString("body"));
                var messages = body.GetArray("messages");
                var system = messages[0].GetString("content");
                var role = system.StartsWith("You are PluginAgent working on Writer", StringComparison.Ordinal) ? "writer" :
                    system.StartsWith("You are PluginAgent working on Reader", StringComparison.Ordinal) ? "reader" : "preset";
                Assert.AreEqual("preset-model", body.GetString("model"), role);
                var round = rounds.GetValueOrDefault(role);
                rounds[role] = round + 1;
                var result = messages.LastOrDefault(message => message.GetString("role") == "tool").GetString("content");
                if (role == "preset")
                {
                    if (result.StartsWith('{') && JsonNode.Parse(result) is JsonObject pendingResult &&
                        pendingResult.GetString("status") == "pending")
                    {
                        var completion = messages.Select(message => message.GetString("content"))
                            .Where(content => content.StartsWith("Background tool completed.", StringComparison.Ordinal))
                            .Select(content => JsonValues.ParseObject(content[(content.IndexOf('\n') + 1)..]))
                            .LastOrDefault(message => message.GetString("tool_call_id") == pendingResult.GetString("tool_call_id"));
                        if (completion is null)
                        {
                            rounds[role] = round;
                            Reply(engine, item, "");
                            continue;
                        }
                        result = completion.GetString("result");
                    }
                    Assert.IsFalse(CodeCatalog(body).ContainsKey("plugin-dev"));
                    Assert.IsFalse(system.Contains("plugin-docs", StringComparison.Ordinal));
                    switch (round)
                    {
                        case 0: Tool(item, "activate_skill", new() { ["name"] = "subagents" }); break;
                        case 1: Tool(item, "subagent_spawn", new() { ["template"] = AgentTemplate.BaseUrl("plugin"), ["name"] = "Writer", ["message"] = "Write and publish the project." }); break;
                        case 2:
                            children = [JsonValues.ParseObject(result).GetString("id")];
                            Tool(item, "subagent_spawn", new() { ["template"] = AgentTemplate.BaseUrl("plugin"), ["name"] = "Reader", ["message"] = "Read the manifest schema." });
                            break;
                        case 3:
                            children = [..children, JsonValues.ParseObject(result).GetString("id")];
                            Tool(item, "subagent_list", new());
                            break;
                        case 4:
                            Assert.IsInstanceOfType<JsonArray>(JsonNode.Parse(result), result);
                            var statuses = (JsonArray)JsonNode.Parse(result)!;
                            if (statuses.Any(child => child.GetString("status") == "running"))
                            {
                                rounds[role] = round;
                                Tool(item, "subagent_list", new());
                                break;
                            }
                            CollectionAssert.AreEquivalent(new[] { "Published.", "Schema read." },
                                statuses.Select(child => child.GetString("result")).ToArray(), result);
                            Tool(item, "activate_skill", new() { ["name"] = "view_asset" });
                            break;
                        case 5:
                            Tool(item, "grep", new() { ["url"] = draftAsset, ["pattern"] = "Updated documentation", ["literal"] = true });
                            break;
                        case 6:
                            StringAssert.Contains(result, "Use an Asset URL supplied in this session");
                            Tool(item, "subagent_archive", new() { ["id"] = children[0] });
                            break;
                        case 7:
                            Assert.IsTrue(JsonValues.ParseObject(result).GetBoolean("archived"));
                            Reply(engine, item, "Both projects finished.");
                            break;
                        default: Assert.Fail("Unexpected PresetAgent request."); break;
                    }
                }
                else if (role == "reader")
                {
                    switch (round)
                    {
                        case 0: Tool(item, "activate_skill", new() { ["name"] = "library" }); break;
                        case 1: Tool(item, "read_manual", new() { ["topic"] = "schema", ["query"] = "skillAccess" }); break;
                        case 2:
                            StringAssert.Contains(result, "skillAccess");
                            Tool(item, "read_manual", new() { ["topic"] = "assets", ["query"] = "## Assets", ["length"] = 2400 });
                            break;
                        case 3:
                            StringAssert.Contains(JsonValues.ParseObject(result).GetString("text"), "api.text.encode");
                            Reply(engine, item, "Schema read.");
                            break;
                        default: Assert.Fail("Unexpected reader request."); break;
                    }
                }
                else
                {
                    switch (round)
                    {
                        case 0: Tool(item, "activate_skill", new() { ["name"] = "plugin-dev" }); break;
                        case 1:
                            var workers = SessionFiles.PluginDirectory(engine.Workspace.Root, engine.Workspace.PresetId);
                            Assert.IsNotNull(writer, "The Writer must publish its identity before its first request.");
                            var workerId = writer;
                            var folder = Path.Combine(workers, workerId);
                            var source = Path.Combine(folder, "source");
                            AtomicFile.Write(Path.Combine(source, "manifest.json"), JsonValues.Serialize(new JsonObject
                            {
                                ["id"] = "draft-" + workerId, ["packageName"] = "local.minichat.p" + workerId,
                                ["name"] = "Writer", ["entry"] = "index.mjs", ["apiVersion"] = 2,
                                ["actions"] = new JsonObject { ["handlers"] = new JsonObject { ["echo"] = "echo" } },
                                ["assets"] = new JsonArray(
                                    new JsonObject { ["id"] = "live-notes", ["type"] = "file", ["mimeType"] = "text/plain",
                                        ["path"] = "legacy.txt", ["accessibility"] = "public" },
                                    new JsonObject { ["id"] = "private-notes", ["type"] = "file", ["mimeType"] = "text/plain", ["path"] = "legacy.txt" })
                            }));
                            AtomicFile.Write(Path.Combine(source, "index.mjs"),
                                "import { echo } from './lib/echo.js'; globalThis.handlers = { echo };");
                            AtomicFile.Write(Path.Combine(source, "lib", "echo.js"),
                                "import { format } from '../format.mjs'; export function echo(event) { return format(event.arguments); }");
                            AtomicFile.Write(Path.Combine(source, "format.mjs"), "export const format = value => value;");
                            AtomicFile.Write(Path.Combine(source, "legacy.txt"), "Retain this draft file.");
                            Files(item, "return await fs.entries({container});");
                            break;
                        case 2:
                            var files = JsonValues.ParseObject(result).GetArray("files");
                            CollectionAssert.AreEqual(new[] { "format.mjs", "index.mjs", "legacy.txt", "lib/echo.js", "manifest.library" },
                                files.Select(file => file.GetString("path")).ToArray(), result);
                            Assert.IsTrue(files.All(file => file.GetArray("open_urls").Count == 0));
                            Tool(item, "activate_skill", new() { ["names"] = new JsonArray("assets") });
                            break;
                        case 3:
                            Tool(item, "create_asset", new() { ["name"] = "README.md", ["mime"] = "text/markdown", ["text"] = "Plugin documentation" });
                            break;
                        case 4:
                            sourceAsset = JsonValues.ParseObject(result).GetString("url");
                            Files(item, "return await openFile(\"README.md\", " + JsonValues.Serialize(JsonValue.Create(sourceAsset)) + ");");
                            break;
                        case 5:
                            draftAsset = JsonValues.ParseObject(result).GetString("url");
                            Assert.StartsWith("minirp://assets/minirp.draft/file-", draftAsset);
                            Assert.AreEqual("README.md", JsonValues.ParseObject(result).GetString("path"));
                            Files(item, "return await openFile(\"linked.md\", " + JsonValues.Serialize(JsonValue.Create(sourceAsset)) + ");");
                            break;
                        case 6:
                            Files(item, "return await fs.remove({file:await fs.getFile({container,path:\"linked.md\"})});");
                            break;
                        case 7:
                            Assert.AreEqual(1, JsonValues.ParseObject(result).GetInt32("removed"), result);
                            Files(item, "return await openFile(\"README.md\");");
                            break;
                        case 8:
                            var second = JsonValues.ParseObject(result).GetString("url");
                            Assert.AreNotEqual(draftAsset, second);
                            Tool(item, "text_edit", new() { ["url"] = second, ["old_string"] = "Plugin", ["new_string"] = "Updated" });
                            break;
                        case 9:
                            Assert.AreEqual(1, JsonValues.ParseObject(result).GetInt32("changes"), result);
                            Tool(item, "plugin_publish", new());
                            break;
                        case 10:
                            var blocked = JsonValues.ParseObject(result);
                            Assert.AreEqual("draft_files_open", blocked.GetString("code"), result);
                            var openFiles = blocked.GetObject("diagnostic").GetObject("details").GetArray("open_files");
                            Assert.HasCount(2, openFiles);
                            Assert.IsTrue(openFiles.All(entry => entry.GetString("path") == "README.md"));
                            Assert.IsTrue(openFiles.Any(entry => entry.GetString("url") == draftAsset));
                            Files(item, "return await fs.close({container,path:\".\"});");
                            break;
                        case 11:
                            Assert.HasCount(2, JsonValues.ParseObject(result).GetArray("closed"));
                            Tool(item, "plugin_debug", new());
                            break;
                        case 12:
                            Assert.IsTrue(JsonValues.ParseObject(result).GetBoolean("ok"), result);
                            Tool(item, "plugin_publish", Fixture(expected: "different"));
                            break;
                        case 13:
                            StringAssert.Contains(result, "Draft check before installation");
                            StringAssert.Contains(result, "expected_result");
                            StringAssert.Contains(result, "Expected (Object)");
                            StringAssert.Contains(result, "Actual handler result");
                            StringAssert.Contains(result, "different");
                            StringAssert.Contains(result, "observed");
                            var installedDirectory = Path.Combine(engine.Workspace.Root, "plugins");
                            Assert.IsFalse(Directory.Exists(installedDirectory) &&
                                Directory.EnumerateFiles(installedDirectory, "draft-*.plugin").Any());
                            var badJson = Fixture(expected: "observed", serialized: true);
                            badJson["expected_result_json"] = "{";
                            Tool(item, "plugin_publish", badJson);
                            break;
                        case 14:
                            StringAssert.Contains(result, "expected_result_json must contain valid JSON");
                            StringAssert.Contains(result, "line 1, byte");
                            Tool(item, "plugin_publish", Fixture(expected: "observed", serialized: true));
                            break;
                        case 15:
                            var deployment = JsonValues.ParseObject(result);
                            deployed = deployment.GetString("id");
                            Assert.AreEqual("include", deployment.GetObject("scope").GetString("mode"), result);
                            Assert.AreEqual(engine.Workspace.PresetId, JsonValues.GetText(deployment.GetObject("scope").GetArray("presets")[0]));
                            var verification = deployment.GetObject("verification");
                            Assert.IsTrue(verification.GetBoolean("ok"), result);
                            Assert.AreEqual(deployment.GetString("generation"), verification.GetString("generation"));
                            Assert.AreEqual("observed", verification.GetObject("result").GetString("status"));
                            Tool(item, "plugin_verify", Fixture(expected: "observed"));
                            break;
                        case 16:
                            Assert.IsTrue(JsonValues.ParseObject(result).GetBoolean("ok"), result);
                            Tool(item, "activate_skill", new() { ["name"] = "view_asset" });
                            break;
                        case 17:
                            Tool(item, "grep", new() { ["url"] = "minirp://assets/local.minichat.p" + children[0] + "/live-notes",
                                ["pattern"] = "Retain this draft file", ["literal"] = true });
                            break;
                        case 18:
                            Assert.AreEqual(1, JsonValues.ParseObject(result).GetInt32("match_count"), result);
                            Tool(item, "grep", new() { ["url"] = "minirp://assets/local.minichat.p" + children[0] + "/private-notes",
                                ["pattern"] = "Retain this draft file", ["literal"] = true });
                            break;
                        case 19:
                            StringAssert.Contains(result, "public Asset declared by this project");
                            Tool(item, "grep", new() { ["url"] = "minirp://assets/minirp.base/project-license",
                                ["pattern"] = "MIT License", ["literal"] = true });
                            break;
                        case 20:
                            StringAssert.Contains(result, "Use an Asset URL supplied in this session");
                            var diagnostic = JsonValues.ParseObject(result).GetObject("diagnostic");
                            Assert.AreEqual("access_denied", diagnostic.GetString("code"));
                            Assert.AreEqual("host_api", diagnostic.GetString("phase"));
                            Assert.AreEqual("assetView.grep", diagnostic.GetObject("details").GetString("api"));
                            Reply(engine, item, "Published.");
                            break;
                        default: Assert.Fail("Unexpected writer request."); break;
                    }
                }
            }
            if (!completed) await Task.Delay(8, timeout.Token);
        }
        Assert.StartsWith("draft-", deployed);
        using (var archive = ZipFile.OpenRead(Path.Combine(engine.Workspace.Root, "plugins", deployed + ".plugin")))
        {
            Assert.IsNull(archive.GetEntry("linked.md"));
            using var legacy = new StreamReader(archive.GetEntry("legacy.txt")!.Open());
            Assert.AreEqual("Retain this draft file.", legacy.ReadToEnd());
            using var reader = new StreamReader(archive.GetEntry("README.md")!.Open());
            Assert.AreEqual("Updated documentation", reader.ReadToEnd());
        }
        Assert.AreNotEqual(children[0], children[1]);
        var preset = engine.Workspace.PresetId;
        engine.Dispatch(new() { ["op"] = "home", ["preset"] = preset });
        await Until(engine, "home", scripts);
        engine.Dispatch(new() { ["op"] = "open_preset", ["preset"] = preset });
        var reopened = (await Until(engine, "preset_opened", scripts)).GetArray("blocks");
        using var presetDb = MemoryDb.ReadOnly(SessionFiles.PresetDatabase(SessionFiles.PresetDirectory(engine.Workspace.Root, preset)));
        Assert.IsFalse(AgentSession.HasPendingSystemMessages(presetDb), "A committed wait clears the pending notifications.");
        var panels = reopened.Where(block => block.GetString("agent") == "PluginAgent")
            .GroupBy(block => block.GetString("plugin_run")).ToArray();
        Assert.HasCount(2, panels);
        foreach (var (name, reply, tool) in new[]
        {
            ("Writer", "Published.", "plugin_publish"),
            ("Reader", "Schema read.", "read_manual")
        })
        {
            var panel = panels.Single(group => group.First().GetString("plugin_agent_name") == name);
            Assert.IsFalse(string.IsNullOrEmpty(panel.Key));
            Assert.AreEqual("finished", panel.First().GetString("plugin_status"));
            Assert.IsTrue(panel.Any(block => block.GetString("content") == reply));
            Assert.IsTrue(panel.Any(block => block.GetString("tool") == tool));
        }

        JsonObject Fixture(string expected, bool serialized = false) => new()
        {
            ["handler"] = "minirp://actions/local.minichat.p" + children[0] + "/hooks/echo",
            ["event"] = new JsonObject { ["arguments"] = new JsonObject { ["status"] = "observed" } },
            [serialized ? "expected_result_json" : "expected_result"] = serialized
                ? JsonValue.Create(JsonValues.Serialize(new JsonObject { ["status"] = expected }))
                : new JsonObject { ["status"] = expected },
        };

        void Files(JsonObject request, string code) => Tool(request, "exec", new()
        {
            ["code"] = """
                const container = await skills["plugin-dev"].getContainer({});
                const fs = skills.containerFS;
                const openFile = async (path, source) => {
                    const file = await fs.getFile(source ? {container,path,create:true,source} : {container,path});
                    return {path,url:await fs.open({file})};
                };
                """ + code
        });

        void Tool(JsonObject request, string name, JsonObject args) => ReplyTool(engine, request, name, args);
    }
}
