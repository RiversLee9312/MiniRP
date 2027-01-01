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
    public async Task BundledKnowledgeAndMarkdownAssetsAgreeWithTheCompiledTopics()
    {
        using var library = LibraryDb.ReadImage(PluginDevelopmentDocs.LibraryImage());
        CollectionAssert.AreEqual(new[] { "knowledge" }, library.Schema().GetObject("stores").Select(item => item.Key).ToArray());
        library.Begin(["knowledge"], "readonly");
        var index = library.Scan("knowledge", new());
        var keys = index.Select(row => row.GetString("key")).ToArray();
        CollectionAssert.IsSubsetOf(new[] { "codemode", "harness", "runtime", "skills-settings", "packaging",
            "development", "api", "skills", "state", "storage", "rooms", "preset", "preset-creation" }, keys);
        CollectionAssert.AllItemsAreUnique(keys);
        foreach (var item in index)
        {
            var key = item.GetString("key");
            var entry = item.GetObject("value");
            var url = PluginDevelopmentDocs.Prefix + key;
            Assert.AreEqual(key, entry.GetString("id"));
            Assert.IsNotEmpty(entry.GetString("title"));
            Assert.IsNotEmpty(entry.GetString("summary"));
            CollectionAssert.AreEquivalent(new[] { "id", "title", "summary", "content", "order" },
                entry.Select(field => field.Key).ToArray());
            await using var stream = new AssetStream(PluginDevelopmentDocs.Open(url), default);
            using var reader = new StreamReader(stream);
            Assert.AreEqual(entry.GetString("content"), await reader.ReadToEndAsync(), key);
        }
        foreach (var (topic, target) in new[]
        {
            ("codemode", "storage"), ("assets", "codemode"), ("preset-creation", "rooms"), ("runtime", "sdk")
        })
        {
            var url = PluginDevelopmentDocs.Prefix + target;
            Assert.IsNotNull(MiniRP.Protocol.AssetUrl.Parse(url));
            StringAssert.Contains(library.Get("knowledge", topic).GetString("content"), "](" + url + ")");
            await using var stream = new AssetStream(PluginDevelopmentDocs.Open(url), default);
            using var reader = new StreamReader(stream);
            Assert.IsFalse(string.IsNullOrWhiteSpace(await reader.ReadToEndAsync()));
        }
        library.Commit();
    }

    [TestMethod]
    public async Task PresetAgentCanReadTheRoleplayDialogueFromTheLibrary()
    {
        using var library = LibraryDb.ReadImage(PluginDevelopmentDocs.LibraryImage());
        library.Begin(["knowledge"], "readonly");
        var guide = library.Get("knowledge", "roleplay-dialogue");
        StringAssert.Contains(guide.GetString("content"), "Give each speaker a playable voice");
        var asset = PluginDevelopmentDocs.Open(PluginDevelopmentDocs.Prefix + guide.GetString("id"));
        await using var stream = new AssetStream(asset, CancellationToken.None);
        using var reader = new StreamReader(stream);
        StringAssert.Contains(await reader.ReadToEndAsync(), "Test the result in play");
        var interview = library.Get("knowledge", "preset-creation");
        StringAssert.Contains(interview.GetString("content"), "copilot.enabled");
        library.Commit();
    }

    [TestMethod]
    public async Task TemporarySubagentReplyReachesItsInitiatorBeforeTheTaskEnds()
    {
        await using var engine = new Engine(NewRoot());
        using var scripts = new PluginScripts();
        Configure(engine);
        var preset = engine.Workspace.PresetId;
        engine.Dispatch(new() { ["op"] = "open_preset", ["preset"] = preset });
        await Until(engine, "preset_opened", scripts);
        engine.Dispatch(new() { ["op"] = "message", ["agent"] = "preset", ["preset"] = preset, ["text"] = "Delegate a status check." });
        ReplyTool(engine, await NextModel(engine, scripts), "activateSkill", new() { ["name"] = "Subagents" });
        ReplyTool(engine, await NextModel(engine, scripts), "subagentSpawn", new() { ["template"] = AssetUrlValue.Write(AgentTemplate.BaseUrl("temporary")), ["name"] = "Status check", ["message"] = "Check the status." });
        var running = await NextModels(engine, scripts, 2);
        var child = running.Single(request => !Offers(request, "subagentSpawn"));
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
    public async Task PresetAgentDevelopsAndPublishesPluginProjectWithBaseSkills()
    {
        var root = NewRoot();
        try
        {
            await using var engine = new Engine(root);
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
            engine.Dispatch(new() { ["op"] = "message", ["agent"] = "preset", ["text"] = "Develop and publish a plugin project." });
            var request = await NextModel(engine, scripts);
            var firstBody = JsonValues.ParseObject(request.GetString("body"));
            Assert.AreEqual("preset-model", firstBody.GetString("model"));
            StringAssert.Contains(request.GetString("body"), "PluginDev", "PresetAgent must see PluginDev.");
            ReplyTool(engine, request, "activateSkill", new() { ["names"] = new JsonArray("PluginDev", "Assets", "Library") });
            request = await NextModel(engine, scripts);
            var activeBody = JsonValues.ParseObject(request.GetString("body"));
            Assert.IsTrue(CodeCatalog(activeBody).ContainsKey("PluginDev"));
            Assert.IsTrue(CodeCatalog(activeBody).ContainsKey("Assets"));
            Assert.IsTrue(CodeCatalog(activeBody).ContainsKey("Library"));

            ReplyTool(engine, request, "exec", new() { ["code"] = """
                const fs = api.ContainerFS;
                const container = await api.Storage.getContainerAssetURL("pluginDraft", {});
                const manifestFile = await fs.getFile(container, "manifest.library");
                const manifestUrl = await fs.open(manifestFile, ["read", "write"]);
                let identity;
                try {
                  await using edit = await api.Library.modify(manifestUrl);
                  const [manifest] = await Selector.where(Selector.key().eq("root")).select(edit.tables.manifest).result();
                  manifest.name = "Direct fixture";
                  manifest.actions = { handlers: { echo: "echo" } };
                  manifest.assets = [
                    { id: "live-notes", type: "file", mimeType: "text/plain", path: "legacy.txt", accessibility: "public" },
                    { id: "private-notes", type: "file", mimeType: "text/plain", path: "legacy.txt" }
                  ];
                  await Transform.set(Selector.value(), manifest).apply(Selector.where(Selector.key().eq("root")).select(edit.tables.manifest));
                  await edit.finish();
                  identity = { id: manifest.id, packageName: manifest.packageName };
                } finally {
                  await fs.close(manifestUrl);
                }
                const entryFile = await fs.getFile(container, "index.ts");
                const entryUrl = await fs.open(entryFile, ["read", "write"]);
                try {
                  const bytes = await api.Text.encode("globalThis.handlers = { echo(event: { arguments: { status: string } }) { return { status: event.arguments.status }; } };");
                  await ReadableStream.from([bytes]).pipeTo(await api.Assets.openWrite(entryUrl));
                } finally {
                  await fs.close(entryUrl);
                }
                const legacyFile = await fs.getFile(container, "legacy.txt", { create: true });
                const legacyUrl = await fs.open(legacyFile, ["read", "write"]);
                try {
                  const bytes = await api.Text.encode("Retain this draft file.");
                  await ReadableStream.from([bytes]).pipeTo(await api.Assets.openWrite(legacyUrl));
                } finally {
                  await fs.close(legacyUrl);
                }
                const manual = await api.Storage.getLibraryAssetURL("manual", {});
                let hasSchema, hasEncode;
                await using doc = await api.Library.read(manual);
                hasSchema = ((await Selector.where(Selector.key().eq("schema")).select(doc.tables.knowledge).result())[0]).content.includes("skillContractVersion");
                hasEncode = ((await Selector.where(Selector.key().eq("assets")).select(doc.tables.knowledge).result())[0]).content.includes("api.Text.encode");
                return { container, ...identity, hasSchema, hasEncode };
                """ });
            request = await NextModel(engine, scripts);
            var created = JsonValues.ParseObject(ToolResult(request));
            var project = PluginProjects.List(root, engine.Workspace.PresetId).Single();
            Assert.IsFalse(project.Legacy);
            Assert.AreEqual("draft-" + project.Id, created.GetString("id"));
            Assert.AreEqual(PluginDevelopmentProject.DraftPackageName(project.Id), created.GetString("packageName"));
            var packageName = created.GetString("packageName");
            Assert.IsTrue(created.GetBoolean("hasSchema"));
            Assert.IsTrue(created.GetBoolean("hasEncode"));

            ReplyTool(engine, request, "exec", new() { ["code"] = """
                const fs = api.ContainerFS;
                const container = await api.Storage.getContainerAssetURL("pluginDraft", {});
                const readme = await fs.getFile(container, "README.md", { create: true });
                const url = await fs.open(readme, ["read", "write"]);
                await api.Assets.write(url, new Blob(["Plugin documentation"]));
                const linked = await fs.getFile(container, "linked.md", { create: true });
                const linkedUrl = await fs.open(linked, ["read", "write"]);
                await api.Assets.write(linkedUrl, new Blob(["linked"]));
                await fs.close(linkedUrl);
                const removed = await fs.remove(linked);
                return { url, removed };
                """ });
            request = await NextModel(engine, scripts);
            var fileResult = JsonValues.ParseObject(ToolResult(request));
            Assert.AreEqual(1, fileResult.GetObject("removed").GetInt32("removed"));
            var draftAsset = AssetUrlValue.Read(fileResult["url"]);
            ReplyRipgrep(engine, request, "replace", new() { ["asset"] = AssetUrlValue.Write(draftAsset),
                ["edits"] = new JsonArray(new JsonObject { ["find"] = "Plugin", ["replace"] = "Updated" }) });
            request = await NextModel(engine, scripts);
            var replaceResult = JsonValues.ParseObject(ToolResult(request));
            Assert.AreEqual(1, replaceResult.GetInt32("changes"));

            ReplyTool(engine, request, "pluginPublish", new());
            request = await NextModel(engine, scripts);
            var blocked = JsonValues.ParseObject(ToolResult(request));
            Assert.AreEqual("draft_files_open", blocked.GetString("code"), blocked.ToJsonString());
            StringAssert.Contains(blocked.ToJsonString(), "api.ContainerFS.close(entry.url)");
            var openFiles = blocked.GetObject("diagnostic").GetObject("details").GetArray("open_files");
            Assert.HasCount(1, openFiles);
            Assert.AreEqual("README.md", openFiles[0]!.GetString("path"));
            Assert.AreEqual(draftAsset, AssetUrlValue.Read(openFiles[0]!["url"]));
            Files(request, "const open=" + JsonValues.Serialize(openFiles) + "; for(const file of open) await fs.close(file.url); return {closed:open};");
            request = await NextModel(engine, scripts);
            Assert.HasCount(1, JsonValues.ParseObject(ToolResult(request)).GetArray("closed"));

            ReplyTool(engine, request, "pluginDebug", new());
            request = await NextModel(engine, scripts);
            Assert.IsTrue(JsonValues.ParseObject(ToolResult(request)).GetBoolean("ok"), ToolResult(request));

            ReplyTool(engine, request, "pluginPublish", Fixture("different"));
            request = await NextModel(engine, scripts);
            var mismatch = ToolResult(request);
            StringAssert.Contains(mismatch, "Draft check before installation");
            StringAssert.Contains(mismatch, "expectedResult");
            StringAssert.Contains(mismatch, "Expected (Object)");
            StringAssert.Contains(mismatch, "Actual handler result");
            StringAssert.Contains(mismatch, "different");
            StringAssert.Contains(mismatch, "observed");
            var longActual = "observed-" + string.Concat(Enumerable.Repeat("值😀", 300)) + "-ACTUAL-END";
            var longExpected = "different-" + string.Concat(Enumerable.Repeat("期望🙂", 300)) + "-EXPECTED-END";
            var longMismatch = new JsonObject
            {
                ["handler"] = SkillUrlValue.Write("minirp://hooks/" + packageName + "/echo", "hook"),
                ["event"] = new JsonObject { ["arguments"] = new JsonObject { ["status"] = longActual } },
                ["expectedResult"] = new JsonObject { ["status"] = longExpected },
            };
            Assert.IsTrue(longActual.Length > 512 && longExpected.Length > 512);
            ReplyTool(engine, request, "pluginPublish", longMismatch);
            request = await NextModel(engine, scripts);
            var completeMismatch = JsonValues.ParseObject(ToolResult(request)).GetString("error");
            StringAssert.Contains(completeMismatch, "Draft check before installation");
            StringAssert.Contains(completeMismatch, JsonValues.Serialize(new JsonObject { ["status"] = longExpected }));
            StringAssert.Contains(completeMismatch, JsonValues.Serialize(new JsonObject { ["status"] = longActual }));
            var installedDirectory = Path.Combine(root, "plugins");
            Assert.IsFalse(Directory.Exists(installedDirectory) &&
                Directory.EnumerateFiles(installedDirectory, "draft-*.plugin").Any());
            var badJson = Fixture("observed", serialized: true);
            badJson["expectedResultJson"] = "{";
            ReplyTool(engine, request, "pluginPublish", badJson);
            request = await NextModel(engine, scripts);
            var badJsonError = ToolResult(request);
            StringAssert.Contains(badJsonError, "expectedResultJson must contain valid JSON");
            StringAssert.Contains(badJsonError, "line 1, byte");

            ReplyTool(engine, request, "pluginPublish", Fixture("observed", serialized: true));
            request = await NextModel(engine, scripts);
            var deployment = JsonValues.ParseObject(ToolResult(request));
            var deployed = deployment.GetString("id");
            Assert.AreEqual("draft-" + project.Id, deployed);
            Assert.AreEqual(packageName, deployment.GetString("packageName"));
            Assert.AreEqual("include", deployment.GetObject("scope").GetString("mode"));
            Assert.AreEqual(engine.Workspace.PresetId, JsonValues.GetText(deployment.GetObject("scope").GetArray("presets")[0]));
            var verification = deployment.GetObject("verification");
            Assert.IsTrue(verification.GetBoolean("ok"), deployment.ToJsonString());
            Assert.AreEqual(deployment.GetString("generation"), verification.GetString("generation"));
            Assert.AreEqual("observed", verification.GetObject("result").GetString("status"));

            ReplyTool(engine, request, "pluginVerify", Fixture("observed"));
            request = await NextModel(engine, scripts);
            Assert.IsTrue(JsonValues.ParseObject(ToolResult(request)).GetBoolean("ok"), ToolResult(request));

            ReplyRipgrep(engine, request, "search", new() { ["asset"] = AssetUrlValue.Write("minirp://assets/" + packageName + "/live-notes"),
                ["pattern"] = "Retain this draft file" });
            request = await NextModel(engine, scripts);
            Assert.AreEqual(1, JsonValues.ParseObject(ToolResult(request)).GetInt32("total"), ToolResult(request));
            ReplyRipgrep(engine, request, "search", new() { ["asset"] = AssetUrlValue.Write("minirp://assets/" + packageName + "/private-notes"),
                ["pattern"] = "Retain this draft file" });
            request = await NextModel(engine, scripts);
            StringAssert.Contains(ToolResult(request), "public Asset declared by this project");
            ReplyRipgrep(engine, request, "search", new() { ["asset"] = AssetUrlValue.Write("minirp://assets/minirp.base/project-license"),
                ["pattern"] = "MIT License" });
            request = await NextModel(engine, scripts);
            StringAssert.Contains(ToolResult(request), "Use an Asset URL supplied in this session");
            Reply(engine, request, "Published.");
            await Until(engine, "completed", scripts);

            using (var archive = ZipFile.OpenRead(Path.Combine(root, "plugins", deployed + ".plugin")))
            {
                Assert.IsNull(archive.GetEntry("linked.md"));
                using var legacy = new StreamReader(archive.GetEntry("legacy.txt")!.Open());
                Assert.AreEqual("Retain this draft file.", legacy.ReadToEnd());
                using var reader = new StreamReader(archive.GetEntry("README.md")!.Open());
                Assert.AreEqual("Updated documentation", reader.ReadToEnd());
                Assert.IsNotNull(archive.GetEntry("index.js"));
            }
            var preset = engine.Workspace.PresetId;
            engine.Dispatch(new() { ["op"] = "home", ["preset"] = preset });
            await Until(engine, "home", scripts);
            engine.Dispatch(new() { ["op"] = "open_preset", ["preset"] = preset });
            var reopened = (await Until(engine, "preset_opened", scripts)).GetArray("blocks");
            Assert.IsFalse(reopened.Any(block => block.GetString("agent") is "PluginAgent" or "plugin"));
            Assert.IsTrue(reopened.Any(block => block.GetString("tool") == "pluginPublish"));

            JsonObject Fixture(string expected, bool serialized = false) => new()
            {
                ["handler"] = SkillUrlValue.Write("minirp://hooks/" + packageName + "/echo", "hook"),
                ["event"] = new JsonObject { ["arguments"] = new JsonObject { ["status"] = "observed" } },
                [serialized ? "expectedResultJson" : "expectedResult"] = serialized
                    ? JsonValue.Create(JsonValues.Serialize(new JsonObject { ["status"] = expected }))
                    : new JsonObject { ["status"] = expected },
            };

            void Files(JsonObject modelRequest, string code) => ReplyTool(engine, modelRequest, "exec", new()
            {
                ["code"] = "const fs = api.ContainerFS;\nconst container = await api.Storage.getContainerAssetURL(\"pluginDraft\", {});\n" + code
            });

            static string ToolResult(JsonObject modelRequest) => JsonValues.ParseObject(modelRequest.GetString("body"))
                .GetArray("messages").Last(message => message.GetString("role") == "tool").GetString("content");
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, recursive: true); }
    }
}
