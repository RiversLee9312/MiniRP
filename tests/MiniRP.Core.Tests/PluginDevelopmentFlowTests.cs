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
    public async Task BundledManualIndexAndMarkdownAssetsAgreeWithTheCompiledTopics()
    {
        using var library = LibraryDb.ReadImage(PluginDevelopmentDocs.LibraryImage());
        library.Begin(["topics", "index"], "readonly");
        var index = library.Get("index", "root")!.AsArray();
        var keys = index.Select(row => row.GetString("key")).ToArray();
        CollectionAssert.IsSubsetOf(new[] { "codemode", "harness", "runtime", "skills-settings", "packaging",
            "development", "api", "skills", "state", "storage", "rooms", "preset", "preset-creation" }, keys);
        CollectionAssert.AllItemsAreUnique(keys);
        foreach (var item in index)
        {
            var key = item.GetString("key");
            var entry = library.Get("topics", key);
            var url = AssetUrlValue.Read(item?["assetUrl"]);
            Assert.AreEqual(url, AssetUrlValue.Read(entry?["assetUrl"]));
            await using var stream = new AssetStream(PluginDevelopmentDocs.Open(url), default);
            using var reader = new StreamReader(stream);
            Assert.AreEqual(entry.GetString("text"), await reader.ReadToEndAsync(), key);
            Assert.IsFalse(item!.AsObject().ContainsKey("text"));
        }
        library.Commit();
    }

    [TestMethod]
    public async Task PresetAndPluginAgentsCanReadTheRoleplayDialogueFromTheLibrary()
    {
        using var library = LibraryDb.ReadImage(PluginDevelopmentDocs.LibraryImage());
        library.Begin(["topics"], "readonly");
        var guide = library.Get("topics", "roleplay-dialogue");
        StringAssert.Contains(guide.GetString("text"), "Give each speaker a playable voice");
        var asset = PluginDevelopmentDocs.Open(AssetUrlValue.Read(guide?["assetUrl"]));
        await using var stream = new AssetStream(asset, CancellationToken.None);
        using var reader = new StreamReader(stream);
        StringAssert.Contains(await reader.ReadToEndAsync(), "Test the result in play");
        var interview = library.Get("topics", "preset-creation");
        StringAssert.Contains(interview.GetString("text"), "copilot.enabled");
        library.Commit();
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
        ReplyTool(engine, await NextModel(engine, scripts), "activateSkill", new() { ["name"] = "Subagents" });
        ReplyTool(engine, await NextModel(engine, scripts), "subagentSpawn", new() { ["template"] = AssetUrlValue.Write(AgentTemplate.BaseUrl("plugin")), ["name"] = "Status check", ["message"] = "Check the status." });
        var running = await NextModels(engine, scripts, 2);
        var child = running.Single(request => request.GetString("body").Contains("You are PluginAgent working on Status check", StringComparison.Ordinal));
        Assert.IsTrue(Offers(child, "sendMessage"));
        const string update = "Still working on the wiring.";
        ReplyTool(engine, child, "sendMessage", new() { ["to"] = "PresetAgent", ["text"] = update });
        var continued = await NextModels(engine, scripts, 2);
        var parent = continued.Single(request => Offers(request, "subagentSpawn"));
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
            ["provider"] = new JsonObject { ["url"] = WebUrl.Parse("http://fixture.invalid/v1")!.ToJson(), ["model"] = "chat-model" },
            ["agents"] = new JsonObject
            {
                ["preset"] = new JsonObject { ["url"] = WebUrl.Parse("http://fixture.invalid/v1")!.ToJson(), ["model"] = "preset-model" }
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
                    Assert.IsFalse(CodeCatalog(body).ContainsKey("PluginDev"));
                    Assert.IsFalse(system.Contains("plugin-docs", StringComparison.Ordinal));
                    switch (round)
                    {
                        case 0: Tool(item, "activateSkill", new() { ["name"] = "Subagents" }); break;
                        case 1: Tool(item, "subagentSpawn", new() { ["template"] = AssetUrlValue.Write(AgentTemplate.BaseUrl("plugin")), ["name"] = "Writer", ["message"] = "Write and publish the project." }); break;
                        case 2:
                            children = [JsonValues.ParseObject(result).GetString("id")];
                            Tool(item, "subagentSpawn", new() { ["template"] = AssetUrlValue.Write(AgentTemplate.BaseUrl("plugin")), ["name"] = "Reader", ["message"] = "Read the manifest schema." });
                            break;
                        case 3:
                            children = [..children, JsonValues.ParseObject(result).GetString("id")];
                            Tool(item, "subagentList", new());
                            break;
                        case 4:
                            Assert.IsInstanceOfType<JsonArray>(JsonNode.Parse(result), result);
                            var statuses = (JsonArray)JsonNode.Parse(result)!;
                            if (statuses.Any(child => child.GetString("status") == "running"))
                            {
                                rounds[role] = round;
                                Tool(item, "subagentList", new());
                                break;
                            }
                            CollectionAssert.AreEquivalent(new[] { "Published.", "Schema read." },
                                statuses.Select(child => child.GetString("result")).ToArray(), result);
                            Tool(item, "activateSkill", new() { ["name"] = "Assets" });
                            break;
                        case 5:
                            ReplyRipgrep(engine, item, "search", new() { ["asset"] = AssetUrlValue.Write(draftAsset), ["pattern"] = "Updated documentation" });
                            break;
                        case 6:
                            StringAssert.Contains(result, "Use an Asset URL supplied in this session");
                            Tool(item, "subagentArchive", new() { ["id"] = children[0] });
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
                        case 0: Tool(item, "activateSkill", new() { ["name"] = "Library" }); break;
                        case 1: Tool(item, "exec", new() { ["code"] = "const u=await api.Storage.getLibrary('manual'); await using d=await api.Library.read(u); const x=await d.get('topics','schema'); return x.text.includes('skillAccess');" }); break;
                        case 2:
                            StringAssert.Contains(result, "true");
                            Tool(item, "exec", new() { ["code"] = "const u=await api.Storage.getLibrary('manual'); await using d=await api.Library.read(u); const x=await d.get('topics','assets'); return x.text.includes('api.Text.encode');" });
                            break;
                        case 3:
                            StringAssert.Contains(result, "true");
                            Reply(engine, item, "Schema read.");
                            break;
                        default: Assert.Fail("Unexpected reader request."); break;
                    }
                }
                else
                {
                    switch (round)
                    {
                        case 0: Tool(item, "activateSkill", new() { ["name"] = "PluginDev" }); break;
                        case 1:
                            var workers = SessionFiles.PluginDirectory(engine.Workspace.Root, engine.Workspace.PresetId);
                            Assert.IsNotNull(writer, "The Writer must publish its identity before its first request.");
                            var workerId = writer;
                            var folder = Path.Combine(workers, workerId);
                            var source = Path.Combine(folder, "source");
                            AtomicFile.Write(Path.Combine(source, "manifest.json"), JsonValues.Serialize(new JsonObject
                            {
                                ["id"] = "draft-" + workerId, ["packageName"] = PluginDevelopmentProject.DraftPackageName(workerId, legacy: true),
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
                            Files(item, "return await fs.entries(container);");
                            break;
                        case 2:
                            var files = JsonNode.Parse(result)!.AsArray();
                            CollectionAssert.AreEqual(new[] { "format.mjs", "index.mjs", "legacy.txt", "lib", "manifest.library" },
                                files.Select(file => file.GetString("path")).ToArray(), result);
                            Tool(item, "activateSkill", new() { ["names"] = new JsonArray("Assets") });
                            break;
                        case 3:
                            Tool(item, "exec", new() { ["code"] = """
                                const root=await api.Storage.getContainer("session");
                                const file=await api.ContainerFS.getFile(root,"README.md",{create:true,mime:"text/markdown"});
                                const url=await api.ContainerFS.open(file,["read","write"]);
                                await api.Assets.write(url,new Blob(["Plugin documentation"]));
                                return {url};
                                """ });
                            break;
                        case 4:
                            sourceAsset = AssetUrlValue.Read(JsonValues.ParseObject(result)["url"]);
                            Files(item, "return await openFile(\"README.md\", " + JsonValues.Serialize(AssetUrlValue.Write(sourceAsset)) + ");");
                            break;
                        case 5:
                            draftAsset = AssetUrlValue.Read(JsonValues.ParseObject(result)["url"]);
                            Assert.StartsWith("minirp://assets/minirp.draft/file-", draftAsset);
                            Assert.AreEqual("README.md", JsonValues.ParseObject(result).GetString("path"));
                            Files(item, "return await openFile(\"linked.md\", " + JsonValues.Serialize(AssetUrlValue.Write(sourceAsset)) + ");");
                            break;
                        case 6:
                            Files(item, "return await fs.remove(await fs.getFile(container,\"linked.md\"));");
                            break;
                        case 7:
                            Assert.AreEqual(1, JsonValues.ParseObject(result).GetInt32("removed"), result);
                            Files(item, "return await openFile(\"README.md\");");
                            break;
                        case 8:
                            var second = AssetUrlValue.Read(JsonValues.ParseObject(result)["url"]);
                            Assert.AreNotEqual(draftAsset, second);
                            ReplyRipgrep(engine, item, "replace", new() { ["asset"] = AssetUrlValue.Write(second),
                                ["edits"] = new JsonArray(new JsonObject { ["find"] = "Plugin", ["replace"] = "Updated" }) });
                            break;
                        case 9:
                            Assert.AreEqual(1, JsonValues.ParseObject(result).GetInt32("changes"), result);
                            Tool(item, "pluginPublish", new());
                            break;
                        case 10:
                            var blocked = JsonValues.ParseObject(result);
                            Assert.AreEqual("draft_files_open", blocked.GetString("code"), result);
                            StringAssert.Contains(blocked.ToJsonString(), "api.ContainerFS.close(entry.url)");
                            var openFiles = blocked.GetObject("diagnostic").GetObject("details").GetArray("open_files");
                            Assert.HasCount(2, openFiles);
                            Assert.IsTrue(openFiles.All(entry => entry.GetString("path") == "README.md"));
                            Assert.IsTrue(openFiles.Any(entry => AssetUrlValue.Read(entry?["url"]) == draftAsset));
                            Files(item, "const open=" + JsonValues.Serialize(openFiles) + "; for(const file of open) await fs.close(file.url); return {closed:open};");
                            break;
                        case 11:
                            Assert.HasCount(2, JsonValues.ParseObject(result).GetArray("closed"));
                            Tool(item, "pluginDebug", new());
                            break;
                        case 12:
                            Assert.IsTrue(JsonValues.ParseObject(result).GetBoolean("ok"), result);
                            Tool(item, "pluginPublish", Fixture(expected: "different"));
                            break;
                        case 13:
                            StringAssert.Contains(result, "Draft check before installation");
                            StringAssert.Contains(result, "expectedResult");
                            StringAssert.Contains(result, "Expected (Object)");
                            StringAssert.Contains(result, "Actual handler result");
                            StringAssert.Contains(result, "different");
                            StringAssert.Contains(result, "observed");
                            var installedDirectory = Path.Combine(engine.Workspace.Root, "plugins");
                            Assert.IsFalse(Directory.Exists(installedDirectory) &&
                                Directory.EnumerateFiles(installedDirectory, "draft-*.plugin").Any());
                            var badJson = Fixture(expected: "observed", serialized: true);
                            badJson["expectedResultJson"] = "{";
                            Tool(item, "pluginPublish", badJson);
                            break;
                        case 14:
                            StringAssert.Contains(result, "expectedResultJson must contain valid JSON");
                            StringAssert.Contains(result, "line 1, byte");
                            Tool(item, "pluginPublish", Fixture(expected: "observed", serialized: true));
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
                            Tool(item, "pluginVerify", Fixture(expected: "observed"));
                            break;
                        case 16:
                            Assert.IsTrue(JsonValues.ParseObject(result).GetBoolean("ok"), result);
                            Tool(item, "activateSkill", new() { ["name"] = "Assets" });
                            break;
                        case 17:
                            ReplyRipgrep(engine, item, "search", new() { ["asset"] = AssetUrlValue.Write("minirp://assets/" + PluginDevelopmentProject.DraftPackageName(children[0], legacy: true) + "/live-notes"),
                                ["pattern"] = "Retain this draft file" });
                            break;
                        case 18:
                            Assert.AreEqual(1, JsonValues.ParseObject(result).GetInt32("total"), result);
                            ReplyRipgrep(engine, item, "search", new() { ["asset"] = AssetUrlValue.Write("minirp://assets/" + PluginDevelopmentProject.DraftPackageName(children[0], legacy: true) + "/private-notes"),
                                ["pattern"] = "Retain this draft file" });
                            break;
                        case 19:
                            StringAssert.Contains(result, "public Asset declared by this project");
                            ReplyRipgrep(engine, item, "search", new() { ["asset"] = AssetUrlValue.Write("minirp://assets/minirp.base/project-license"),
                                ["pattern"] = "MIT License" });
                            break;
                        case 20:
                            StringAssert.Contains(result, "Use an Asset URL supplied in this session");
                            var diagnostic = JsonValues.ParseObject(result).GetObject("diagnostic");
                            Assert.AreEqual("access_denied", diagnostic.GetString("code"));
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
            ("Writer", "Published.", "pluginPublish"),
            ("Reader", "Schema read.", "activateSkill")
        })
        {
            var panel = panels.Single(group => group.First().GetString("plugin_agent_name") == name);
            Assert.IsFalse(string.IsNullOrEmpty(panel.Key));
            Assert.AreEqual("finished", panel.First().GetString("plugin_status"));
            Assert.IsTrue(panel.Any(block => block.GetString("content") == reply));
            Assert.IsTrue(panel.Any(block => block.GetString("tool") == tool), name + ": " + string.Join(",", panel.Select(block => block.GetString("tool"))));
        }

        JsonObject Fixture(string expected, bool serialized = false) => new()
        {
            ["handler"] = SkillUrlValue.Write("minirp://hooks/" + PluginDevelopmentProject.DraftPackageName(children[0], legacy: true) + "/echo", "hook"),
            ["event"] = new JsonObject { ["arguments"] = new JsonObject { ["status"] = "observed" } },
            [serialized ? "expectedResultJson" : "expectedResult"] = serialized
                ? JsonValue.Create(JsonValues.Serialize(new JsonObject { ["status"] = expected }))
                : new JsonObject { ["status"] = expected },
        };

        void Files(JsonObject request, string code) => Tool(request, "exec", new()
        {
            ["code"] = """
                const container = await api.Storage.getContainer("pluginDraft");
                const fs = api.ContainerFS;
                const openFile = async (path, source) => {
                    const file = await fs.getFile(container,path,{create:!!source});
                    const url = await fs.open(file,["read","write"]);
                    if (source) { const input=await api.Assets.open(source); try { await api.Assets.write(url,input.body); } finally { await input.close(); } }
                    return {path,url};
                };
                """ + code
        });

        void Tool(JsonObject request, string name, JsonObject args) => ReplyTool(engine, request, name, args);
    }
}
