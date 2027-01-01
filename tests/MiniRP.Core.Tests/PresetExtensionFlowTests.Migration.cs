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

public sealed partial class PresetExtensionFlowTests
{
    [TestMethod]
    [DataRow("running", false)]
    [DataRow("running", true)]
    [DataRow("failed", true)]
    [DataRow("finished", true)]
    [DataRow("archived", true)]
    [DataRow("idle", false)]
    public async Task LegacyPortablePresetRepairUsesPresetAgentAndReadOnlyWorkers(string priorStatus, bool missingTemplate)
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var id = WorkspaceIds.New();
            var source = Path.Combine(directory.FullName, "preset.zip");
            using (var zip = ZipFile.Open(source, ZipArchiveMode.Create))
            {
                void Add(string path, JsonObject doc)
                {
                    using var writer = new StreamWriter(zip.CreateEntry(path).Open());
                    writer.Write(doc.ToJsonString());
                }
                Add("archive.json", new() { ["version"] = 1, ["kind"] = "preset", ["preset"] = id });
                Add($"presets/{id}.json", new()
                {
                    ["id"] = id, ["name"] = "Legacy", ["chat_mode"] = "character", ["setup_status"] = "complete",
                    ["appearance"] = new JsonObject { ["background_url"] = "minirp://assets/local.minirp.pfixture/sky" },
                    ["chat_agent"] = new JsonObject { ["system_prompt"] = "Fixture" }
                });
            }
            using var scripts = new PluginScripts();
            await using var engine = new Engine(directory.FullName, false);
            Configure(engine);
            engine.Dispatch(new() { ["op"] = "archive_import", ["type"] = "preset", ["path"] = source });
            var preset = (await Until(engine, "archive_imported", scripts)).GetString("preset");
            Assert.IsTrue(engine.Workspace.UpgradeRequired);
            var worker = JsonValues.NewId();
            var project = Path.Combine(SessionFiles.PluginDirectory(directory.FullName, preset), worker);
            AtomicFile.Write(Path.Combine(project, "worker.json"), new JsonObject
            {
                ["id"] = worker, ["status"] = priorStatus, ["name"] = "Upgrade fixture", ["role"] = "plugin",
                ["template"] = missingTemplate ? "minirp://assets/local.minirp.pmissing/worker.library" : AgentTemplate.BaseUrl("plugin")
            }.ToJsonString());
            var original = Path.Combine(project, "session.sqlite");
            File.WriteAllBytes(original, new byte[4096]);
            var legacySource = Path.Combine(project, "source");
            var packageName = PluginDevelopmentProject.DraftPackageName(worker, legacy: true);
            AtomicFile.Write(Path.Combine(legacySource, "manifest.json"), new JsonObject
            {
                ["id"] = "draft-" + worker, ["packageName"] = packageName, ["presetId"] = preset,
                ["name"] = "Upgrade fixture", ["apiVersion"] = 1, ["entry"] = "index.js"
            }.ToJsonString());
            AtomicFile.Write(Path.Combine(legacySource, "index.js"), "globalThis.handlers = {};\n");
            var originalManifest = File.ReadAllBytes(Path.Combine(legacySource, "manifest.json"));
            engine.Dispatch(new() { ["op"] = "open_preset", ["preset"] = preset });
            await Until(engine, "preset_opened", scripts);

            // The user explicitly selects the registered legacy project; the old
            // worker remains read-only history and its session file is untouched.
            engine.Dispatch(new() { ["op"] = "plugin_project_select", ["preset"] = preset, ["id"] = worker });
            var selected = await Until(engine, "plugin_projects", scripts, match: item => item.GetString("selected") == worker);
            Assert.AreEqual(worker, selected.GetString("selected"));
            var listedProject = selected.GetArray("items").Single()!;
            Assert.IsTrue(listedProject.GetBoolean("legacy"));
            Assert.AreEqual(worker, listedProject.GetString("id"));
            Assert.IsTrue(File.Exists(Path.Combine(PluginProjects.ProjectDirectory(directory.FullName, preset, worker), "source", "manifest.json")));

            engine.Dispatch(new() { ["op"] = "message", ["agent"] = "preset", ["text"] = "Check the legacy plugin",
                ["editor_turn"] = true, ["preset_upgrade"] = true });
            ReplyTool(engine, await NextModel(engine, scripts), "activateSkill",
                new() { ["names"] = new JsonArray("PluginDev", "Library", "Subagents") });
            var request = await NextModel(engine, scripts);
            ReplyTool(engine, request, "exec", new()
            {
                ["code"] = """
                    const container = await api.Storage.getContainerAssetURL("pluginDraft", {});
                    const file = await api.ContainerFS.getFile(container, "manifest.library");
                    const url = await api.ContainerFS.open(file, ["read"]);
                    try {
                        await using db = await api.Library.read(url);
                        const [manifest] = await Selector.where(Selector.key().eq("root")).select(db.tables.manifest).result();
                        return { container, file, id: manifest.id, packageName: manifest.packageName };
                    } finally {
                        await api.ContainerFS.close(url);
                    }
                    """
            });
            request = await NextModel(engine, scripts);
            var draft = JsonValues.ParseObject(ToolResult(request));
            var container = SkillUrlValue.Read(draft["container"], "container");
            AssertCanonicalUuid(PluginUrls.Route(container, "containers"));
            Assert.AreEqual("minirp://files/" + PluginUrls.Route(container, "containers") + "/manifest.library",
                SkillUrlValue.Read(draft["file"], "path"));
            Assert.AreEqual("draft-" + worker, draft.GetString("id"));
            Assert.AreEqual(packageName, draft.GetString("packageName"));
            CollectionAssert.AreEqual(new byte[4096], File.ReadAllBytes(original));
            Assert.IsFalse(File.Exists(Path.Combine(project, "repair-v1.sqlite")));
            CollectionAssert.AreEqual(originalManifest, File.ReadAllBytes(Path.Combine(legacySource, "manifest.json")));

            // Ordinary subagents cannot resume or wake the read-only legacy worker.
            ReplyTool(engine, request, "subagentResume", new() { ["id"] = worker });
            request = await NextModel(engine, scripts);
            StringAssert.Contains(ToolResult(request), "Legacy plugin workers are read-only history.");
            Reply(engine, request, "Checked.");
            await Until(engine, "error", scripts);
            Assert.IsTrue(engine.Workspace.UpgradeRequired);

            static string ToolResult(JsonObject modelRequest) => JsonValues.ParseObject(modelRequest.GetString("body"))
                .GetArray("messages").Last(message => message.GetString("role") == "tool").GetString("content");
        }
        finally { directory.Delete(true); }
    }

    [TestMethod]
    public async Task LegacyUpgradeIsolatedFromBrokenWorkerAndMissingBackground()
    {
        var root = NewRoot();
        var id = WorkspaceIds.New();
        var path = Path.Combine(root, "presets", id + ".json");
        var config = new JsonObject
        {
            ["id"] = id, ["name"] = "Legacy", ["setup_status"] = "complete",
            ["appearance"] = new JsonObject { ["background_url"] = "minirp://assets/local.minirp.pfixture/sky" }
        };
        AtomicFile.Write(path, config.ToJsonString());
        var worker = Directory.CreateDirectory(Path.Combine(SessionFiles.PluginDirectory(root, id), "broken"));
        File.WriteAllBytes(Path.Combine(worker.FullName, "session.sqlite"), new byte[4096]);
        var database = SessionFiles.PresetDatabase(SessionFiles.PresetDirectory(root, id));
        const string brokenCache = """{"pages":{"https://fixture.invalid/missing":{"type":"asset","href":"minirp://assets/minirp.base/research-00000000000000000000000000000000"}}}""";
        using (var db = new MemoryDb(database)) db.WriteInternal((PresetResearch.StateKey, brokenCache));
        using var scripts = new PluginScripts();
        await using (var engine = new Engine(root, false))
        {
            Configure(engine);
            engine.Dispatch(new() { ["op"] = "start_chat", ["preset"] = id });
            Assert.IsTrue((await Until(engine, "home", scripts)).GetBoolean("upgrade_required"));
            Assert.AreEqual("", engine.Workspace.ChatId);
            engine.Dispatch(new() { ["op"] = "open_preset", ["preset"] = id });
            await Until(engine, "preset_opened", scripts);
            engine.Dispatch(new() { ["op"] = "message", ["agent"] = "preset", ["text"] = "Verify compatibility",
                ["editor_turn"] = true, ["preset_upgrade"] = true });
            Reply(engine, await NextModel(engine, scripts), "Checked.");
            await Until(engine, "error", scripts);
            Assert.IsTrue(engine.Workspace.UpgradeRequired);
            Assert.IsTrue(File.Exists(path));
        }
        // A verified edit removes the unavailable dependency. A subsequent request can now complete.
        var world = new Workspace(root, false);
        world.UsePreset(id);
        var revised = world.Config.DeepClone().AsObject();
        revised.Remove("appearance");
        world.CommitConfig(revised);
        await using (var engine = new Engine(root, false))
        {
            Configure(engine);
            engine.Dispatch(new() { ["op"] = "open_preset", ["preset"] = id });
            await Until(engine, "preset_opened", scripts);
            engine.Dispatch(new() { ["op"] = "message", ["agent"] = "preset", ["text"] = "Verify compatibility",
                ["editor_turn"] = true, ["preset_upgrade"] = true });
            Reply(engine, await NextModel(engine, scripts), "Verified.");
            Assert.IsFalse((await Until(engine, "preset_config", scripts)).GetBoolean("upgrade_required"));
        }
        world.UsePreset(id);
        Assert.IsFalse(world.UpgradeRequired);
        Assert.IsTrue(File.Exists(path));
        using var research = MemoryDb.ReadOnly(database);
        Assert.AreEqual(brokenCache, research.Get(PresetResearch.StateKey));
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task ReleasedPresetLibraryRequiresRepairOnlyForAnUnavailableDependency(bool previouslyVerified)
    {
        var root = NewRoot();
        var workspace = new Workspace(root, false);
        var legacy = workspace.CreatePreset("Needs repair");
        var compatible = workspace.CreatePreset("Compatible");
        workspace.UsePreset(legacy);
        var legacyConfig = workspace.Config.DeepClone().AsObject();
        legacyConfig["setup_status"] = "complete";
        legacyConfig["chat_agent"] = new JsonObject { ["greeting_system_message"] = "Greet the guest." };
        legacyConfig.GetObject("agentTemplates")["chat"] = "minirp://assets/test.removed/chat";
        workspace.CommitConfig(legacyConfig);
        Assert.IsFalse(File.Exists(Path.ChangeExtension(PresetLibrary.Location(root, legacy), ".json")));
        if (previouslyVerified)
            AtomicFile.Write(Path.Combine(SessionFiles.PresetDirectory(root, legacy), "verified-library-v1"), "1");
        workspace.UsePreset(compatible);
        var availableConfig = workspace.Config.DeepClone().AsObject();
        availableConfig["setup_status"] = "complete";
        // A preset without a greeting or Copilot intentionally opens home until the first send.
        availableConfig["chat_agent"] = new JsonObject { ["greeting_system_message"] = "Greet the guest." };
        AgentTemplate.Save(availableConfig, AgentTemplate.BuiltIn("chat"), "Use the preset's custom instructions.");
        workspace.CommitConfig(availableConfig);

        try
        {
            using var scripts = new PluginScripts();
            await using var engine = new Engine(root, false, TimeProvider.System, legacy);
            Configure(engine);
            Assert.IsTrue((await Until(engine, "preset_config", scripts)).GetBoolean("upgrade_required"));
            engine.Dispatch(new() { ["op"] = "start_chat", ["preset"] = legacy });
            Assert.IsTrue((await Until(engine, "home", scripts)).GetBoolean("upgrade_required"));
            engine.Dispatch(new() { ["op"] = "start_chat", ["preset"] = compatible });
            var loaded = await Until(engine, "loaded", scripts);
            Assert.AreEqual(compatible, loaded.GetString("preset"));
            Assert.IsFalse(loaded.GetBoolean("upgrade_required"));

            // The repair gate survives edits and a restart until verification.
            workspace.UsePreset(legacy);
            legacyConfig.GetObject("agentTemplates")["chat"] = AgentTemplate.BaseUrl("chat");
            workspace.CommitConfig(legacyConfig);
            Assert.IsTrue(new Workspace(root, false).NeedsUpgrade(legacy));
        }
        finally { Directory.Delete(root, recursive: true); }
    }
}
