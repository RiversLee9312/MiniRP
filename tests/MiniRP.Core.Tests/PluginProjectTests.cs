using System.IO.Compression;
using System.Text.Json.Nodes;
using MiniRP.Desktop;
using static MiniRP.Core.Tests.ExtensionTestFixtures;

namespace MiniRP.Core.Tests;

[TestClass]
public sealed class PluginProjectTests
{
    [TestMethod]
    public async Task PresetAgentDevelopsAndPublishesItsActiveProjectWithPluginDev()
    {
        var root = NewRoot();
        try
        {
            await using var engine = new Engine(root, seedDefaultPreset: false);
            using var scripts = new PluginScripts();
            Configure(engine);
            engine.Dispatch(new() { ["op"] = "create_preset", ["name"] = "Developer", ["open"] = true, ["interview"] = false });
            var preset = (await Until(engine, "preset_opened", scripts)).GetString("preset");
            engine.Dispatch(new() { ["op"] = "message", ["agent"] = "preset", ["preset"] = preset,
                ["text"] = "Create and publish a small report plugin." });
            var request = await NextModel(engine, scripts);
            StringAssert.Contains(request.GetString("body"), "PluginDev", "PresetAgent must see PluginDev before selecting a project.");
            ReplyTool(engine, request, "activateSkill", new() { ["names"] = new JsonArray("PluginDev", "Library") });
            request = await NextModel(engine, scripts);
            ReplyTool(engine, request, "exec", new()
            {
                ["code"] = """
                    const fs = api.ContainerFS;
                    const container = await api.Storage.getContainerAssetURL("pluginDraft", {});
                    const presetContainer = await api.Storage.getContainerAssetURL("preset", {});
                    const manifestFile = await fs.getFile(container, "manifest.library");
                    const manifestUrl = await fs.open(manifestFile, ["read", "write"]);
                    let identity;
                    try {
                      await using edit = await api.Library.modify(manifestUrl);
                      const root = Selector.where(Selector.key().eq("root")).select(edit.tables.manifest);
                      const [manifest] = await root.result();
                      manifest.name = "Report fixture";
                      manifest.actions = { handlers: { echo: "echo" } };
                      await Transform.set(Selector.value(), manifest).apply(root);
                      await edit.finish();
                      identity = { id: manifest.id, packageName: manifest.packageName };
                    } finally {
                      await fs.close(manifestUrl);
                    }
                    const entryFile = await fs.getFile(container, "index.ts");
                    const entryUrl = await fs.open(entryFile, ["read", "write"]);
                    try {
                      const bytes = await api.Text.encode("globalThis.handlers = { echo(event) { return { status: event.arguments.status }; } };");
                      await ReadableStream.from([bytes]).pipeTo(await api.Assets.openWrite(entryUrl));
                    } finally {
                      await fs.close(entryUrl);
                    }
                    return { container, presetContainer, ...identity };
                    """
            });
            request = await NextModel(engine, scripts);
            var created = JsonValues.ParseObject(ToolResult(request));
            var container = SkillUrlValue.Read(created["container"], "container");
            var presetContainer = SkillUrlValue.Read(created["presetContainer"], "container");
            Assert.StartsWith("minirp://containers/", container);
            Assert.StartsWith("minirp://containers/", presetContainer);
            var projects = PluginProjects.List(root, preset);
            Assert.HasCount(1, projects);
            var project = projects.Single();
            Assert.IsTrue(project.Legacy == false);
            Assert.AreEqual("draft-" + project.Id, created.GetString("id"));
            Assert.AreEqual(PluginDevelopmentProject.DraftPackageName(project.Id), created.GetString("packageName"));
            Assert.AreEqual("minirp://containers/" + project.Id, container);
            using (var selectedDb = MemoryDb.ReadOnly(SessionFiles.PresetDatabase(SessionFiles.PresetDirectory(root, preset))))
                Assert.AreEqual(project.Id, PluginProjects.StoredSelection(selectedDb));
            var hook = SkillUrlValue.Write("minirp://hooks/" + created.GetString("packageName") + "/echo", "hook");
            var fixture = new JsonObject
            {
                ["handler"] = hook,
                ["event"] = new JsonObject { ["arguments"] = new JsonObject { ["status"] = "observed" } }
            };
            var wrong = (JsonObject)fixture.DeepClone();
            wrong["expectedResultJson"] = JsonValues.Serialize(new JsonObject { ["status"] = "different" });
            ReplyTool(engine, request, "pluginPublish", wrong);
            request = await NextModel(engine, scripts);
            StringAssert.Contains(ToolResult(request), "Draft check before installation");
            var expected = (JsonObject)fixture.DeepClone();
            expected["expectedResult"] = new JsonObject { ["status"] = "observed" };
            ReplyTool(engine, request, "pluginPublish", expected);
            request = await NextModel(engine, scripts);
            var deployed = JsonValues.ParseObject(ToolResult(request));
            Assert.AreEqual("draft-" + project.Id, deployed.GetString("id"));
            Assert.IsTrue(deployed.GetObject("verification").GetBoolean("ok"), deployed.ToJsonString());
            Assert.AreEqual(created.GetString("packageName"), deployed.GetString("packageName"));
            Assert.AreEqual("include", deployed.GetObject("scope").GetString("mode"));
            ReplyTool(engine, request, "pluginVerify", expected);
            request = await NextModel(engine, scripts);
            Assert.IsTrue(JsonValues.ParseObject(ToolResult(request)).GetBoolean("ok"));
            Reply(engine, request, "Published.");
            await Until(engine, "completed", scripts);
            Assert.IsTrue(File.Exists(Path.Combine(root, "plugins", "draft-" + project.Id + ".plugin")));
            using var archive = ZipFile.OpenRead(Path.Combine(root, "plugins", "draft-" + project.Id + ".plugin"));
            Assert.IsNotNull(archive.GetEntry("index.js"));
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, recursive: true); }
    }

    [TestMethod]
    public async Task LegacyDraftRegistrationPreservesIdentitySignerDeploymentHistoryAndIsIdempotent()
    {
        var root = NewRoot();
        try
        {
            var workspace = new Workspace(root);
            var preset = workspace.InitialPreset().Id;
            var other = workspace.CreatePreset("Other preset");
            var worker = CreateLegacyWorker(root, preset, "a1b2c3d4e5f6", "Legacy fixture", malformedManifest: false);
            var damaged = CreateLegacyWorker(root, preset, "b1b2c3d4e5f6", "Damaged fixture", malformedManifest: true);
            var otherWorker = CreateLegacyWorker(root, other, "c1b2c3d4e5f6", "Other fixture", malformedManifest: false);
            var original = SnapshotDirectory(worker.Directory);
            var damagedOriginal = SnapshotDirectory(damaged.Directory);
            var otherOriginal = SnapshotDirectory(otherWorker.Directory);
            var emptyTarget = Directory.CreateDirectory(Path.Combine(PluginProjects.ProjectRoot(root, preset), "d1b2c3d4e5f6"));
            AtomicFile.Write(Path.Combine(emptyTarget.FullName, PluginProjects.MetadataFile), "{");
            var partialSource = CreateLegacyWorker(root, preset, "d1b2c3d4e5f6", "Interrupted fixture", malformedManifest: false);
            Directory.CreateDirectory(Path.Combine(PluginProjects.ProjectRoot(root, preset), ".register-stale"));
            AtomicFile.Write(Path.Combine(PluginProjects.ProjectRoot(root, preset), ".register-stale", "junk"), "partial");

            new Workspace(root, false).UsePreset(preset);
            var projects = PluginProjects.List(root, preset).ToDictionary(item => item.Id);
            CollectionAssert.AreEquivalent(new[] { "a1b2c3d4e5f6", "b1b2c3d4e5f6", "d1b2c3d4e5f6" }, projects.Keys.ToArray());
            Assert.AreEqual("a1b2c3d4e5f6", projects["a1b2c3d4e5f6"].Id);
            Assert.AreEqual("local.minichat.p" + worker.Id, projects["a1b2c3d4e5f6"].PackageName);
            Assert.AreEqual(worker.DeploymentSigner, projects["a1b2c3d4e5f6"].Signer);
            Assert.IsTrue(projects["a1b2c3d4e5f6"].HasDeployment);
            Assert.IsTrue(projects["a1b2c3d4e5f6"].Legacy);
            Assert.IsTrue(projects["b1b2c3d4e5f6"].Legacy);
            AssertFilesEqual(original, SnapshotDirectory(worker.Directory));
            AssertFilesEqual(damagedOriginal, SnapshotDirectory(damaged.Directory));
            AssertFilesEqual(otherOriginal, SnapshotDirectory(otherWorker.Directory));
            var copied = PluginProjects.ProjectDirectory(root, preset, "a1b2c3d4e5f6");
            CollectionAssert.AreEqual(worker.SignerBytes, File.ReadAllBytes(Path.Combine(copied, "signer.json")));
            CollectionAssert.AreEqual(worker.DeploymentBytes, File.ReadAllBytes(Path.Combine(copied, "deployment.json")));
            CollectionAssert.AreEqual(original["source/index.ts"], File.ReadAllBytes(Path.Combine(copied, "source", "index.ts")));
            Assert.IsFalse(File.Exists(Path.Combine(PluginProjects.ProjectRoot(root, preset), ".register-stale", "junk")));
            var recovery = Directory.GetDirectories(Path.Combine(PluginProjects.ProjectRoot(root, preset), ".recovery"));
            Assert.IsNotEmpty(recovery);
            var crashed = PluginProjects.List(root, other).Single();
            Assert.AreEqual("c1b2c3d4e5f6", crashed.Id);
            Assert.IsFalse(PluginProjects.List(root, other).Any(item => item.Id == "a1b2c3d4e5f6"));

            var before = SnapshotDirectory(copied);
            new Workspace(root, false).UsePreset(preset);
            PluginProjects.EnsureLegacyRegistered(root, preset);
            AssertFilesEqual(before, SnapshotDirectory(copied));
            AssertFilesEqual(original, SnapshotDirectory(worker.Directory));
            Assert.HasCount(3, PluginProjects.List(root, preset));
            Assert.IsTrue(Directory.Exists(partialSource.Directory));
            await using var runtime = new PluginRuntime(root, new HostPort(_ => { }), _ => { },
                (_, _, _, _, _) => Task.FromResult<JsonNode?>(null));
            runtime.Load();
            using var database = new MemoryDb(Path.Combine(root, "damaged-check.sqlite"));
            var attachments = Directory.CreateDirectory(Path.Combine(root, "attachments"));
            var assets = new AgentAssets(runtime, database, attachments.FullName,
                () => new JsonObject { ["preset"] = preset, ["agent"] = "preset" });
            using var repairedDraft = assets.BindProject(PluginProjects.ProjectDirectory(root, preset, damaged.Id),
                damaged.Id, preset, "Damaged fixture");
            var container = await repairedDraft.Execute("getContainer", new(), default);
            var entries = await repairedDraft.Execute("entries", new() { ["container"] = container }, default);
            Assert.IsTrue(entries.GetArray("files").Any(item => item.GetString("path") == "manifest.json"));
            await Assert.ThrowsExactlyAsync<InvalidDataException>(() => repairedDraft.Stage(
                Path.Combine(root, "damaged-stage"), default));
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, recursive: true); }
    }

    [TestMethod]
    public async Task PresetAgentFindsAndOpensItsProjectsWithoutUserSelection()
    {
        var root = NewRoot();
        try
        {
            var workspace = new Workspace(root);
            var first = workspace.InitialPreset().Id;
            var second = workspace.CreatePreset("Second");
            var legacy = CreateLegacyWorker(root, first, "e1b2c3d4e5f6", "Legacy fixture", malformedManifest: false);
            var otherLegacy = CreateLegacyWorker(root, second, "f1b2c3d4e5f6", "Other fixture", malformedManifest: false);
            await using var engine = new Engine(root, seedDefaultPreset: false, TimeProvider.System, first);
            using var scripts = new PluginScripts();
            Configure(engine);
            engine.Dispatch(new() { ["op"] = "open_preset", ["preset"] = first });
            await Until(engine, "preset_opened", scripts);
            engine.Dispatch(new() { ["op"] = "plugin_projects", ["preset"] = first });
            var listed = await Until(engine, "plugin_projects", scripts);
            Assert.AreEqual("", listed.GetString("selected"));
            Assert.AreEqual("e1b2c3d4e5f6", listed.GetArray("items").Single()!.GetString("id"));
            using (var firstDb = MemoryDb.ReadOnly(SessionFiles.PresetDatabase(SessionFiles.PresetDirectory(root, first))))
            {
                Assert.ThrowsExactly<ArgumentException>(() => PluginProjects.Select(root, first, firstDb, otherLegacy.Id));
                Assert.IsNull(PluginProjects.Selected(root, first, firstDb));
            }
            engine.Dispatch(new() { ["op"] = "plugin_project_select", ["preset"] = first, ["id"] = otherLegacy.Id });
            var rejected = await Until(engine, "error", scripts);
            StringAssert.Contains(rejected.GetString("message"), "no plugin project", StringComparison.OrdinalIgnoreCase);

            // A PresetAgent turn without an explicit selection creates and binds a new project.
            engine.Dispatch(new() { ["op"] = "message", ["agent"] = "preset", ["preset"] = first,
                ["text"] = "Start a new plugin project without opening the legacy one." });
            var request = await NextModel(engine, scripts);
            ReplyTool(engine, request, "activateSkill", new() { ["names"] = new JsonArray("PluginDev", "Library") });
            request = await NextModel(engine, scripts);
            ReplyTool(engine, request, "exec", new() { ["code"] = "return await api.Storage.getContainerAssetURL(\"pluginDraft\", {});" });
            request = await NextModel(engine, scripts);
            var implicitContainer = SkillUrlValue.Read(JsonValues.ParseObject(ToolResult(request)), "container");
            string selectedAfterImplicit;
            using (var firstDb = MemoryDb.ReadOnly(SessionFiles.PresetDatabase(SessionFiles.PresetDirectory(root, first))))
                selectedAfterImplicit = PluginProjects.Selected(root, first, firstDb)!;
            Assert.AreNotEqual(legacy.Id, selectedAfterImplicit);
            Assert.AreEqual("minirp://containers/" + selectedAfterImplicit, implicitContainer);
            Reply(engine, request, "The new project is selected.");
            await Until(engine, "completed", scripts);

            // The agent opens the old project from its own list and keeps both drafts.
            var original = SnapshotDirectory(legacy.Directory);
            engine.Dispatch(new() { ["op"] = "message", ["agent"] = "preset", ["preset"] = first,
                ["text"] = "Find and open my old plugin." });
            request = await NextModel(engine, scripts);
            ReplyTool(engine, request, "exec", new()
            {
                ["code"] = """
                    const dev = await api.Skills.open("PluginDev");
                    const items = await dev.projectList({});
                    const item = items.find(project => project.name === "Legacy fixture");
                    const opened = await dev.projectOpen({id: item.id});
                    return {items, opened, container: await api.Storage.getContainerAssetURL("pluginDraft", {})};
                    """
            });
            request = await NextModel(engine, scripts);
            var projects = JsonValues.ParseObject(ToolResult(request));
            Assert.HasCount(2, projects.GetArray("items"));
            Assert.IsFalse(projects.GetArray("items").Any(item => item.GetString("id") == otherLegacy.Id));
            Assert.AreEqual(legacy.Id, projects.GetObject("opened").GetString("id"));
            var legacyContainer = SkillUrlValue.Read(projects["container"], "container");
            Assert.StartsWith("minirp://containers/", legacyContainer);
            Assert.AreNotEqual(implicitContainer, legacyContainer);
            var identity = await ReadDraftIdentity(engine, scripts, request);
            Assert.AreEqual("draft-" + legacy.Id, identity.GetString("id"));
            Assert.AreEqual("local.minichat.p" + legacy.Id, identity.GetString("packageName"));
            Assert.AreEqual(first, identity.GetString("presetId"));
            AssertFilesEqual(original, SnapshotDirectory(legacy.Directory));
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, recursive: true); }
    }

    [TestMethod]
    public async Task MigratedLegacyProjectPublishesWithItsOriginalSignerWithoutInheritingLegacyGrants()
    {
        var root = NewRoot();
        try
        {
            var workspace = new Workspace(root);
            var preset = workspace.InitialPreset().Id;
            const string workerId = "ab12cd34ef56";
            var legacyDirectory = Path.Combine(SessionFiles.PluginDirectory(root, preset), workerId);
            var source = Path.Combine(legacyDirectory, "source");
            Directory.CreateDirectory(source);
            var packageName = PluginDevelopmentProject.DraftPackageName(workerId, legacy: true);
            var manifest = new JsonObject
            {
                ["id"] = "draft-" + workerId, ["packageName"] = packageName, ["presetId"] = preset,
                ["name"] = "Legacy publish fixture", ["apiVersion"] = 2, ["entry"] = "index.js",
                ["actions"] = new JsonObject { ["handlers"] = new JsonObject { ["echo"] = "echo" } }
            };
            File.WriteAllText(Path.Combine(source, "manifest.json"), JsonValues.Serialize(manifest));
            File.WriteAllText(Path.Combine(source, "index.js"),
                "globalThis.handlers = { echo(event) { return { legacy: true }; } };\n");
            var seedRoot = Path.Combine(root, "seed-runtime");
            Directory.CreateDirectory(seedRoot);
            await using (var seedRuntime = new PluginRuntime(seedRoot, new HostPort(_ => { }), _ => { },
                             (_, _, _, _, _) => Task.FromResult<JsonNode?>(null)))
            {
                seedRuntime.Load();
                var seedSource = Path.Combine(root, "seed-source");
                Directory.CreateDirectory(seedSource);
                File.WriteAllBytes(Path.Combine(seedSource, PluginPackage.ManifestFile), LibraryDb.Document("manifest", new JsonObject
                {
                    ["id"] = "seed", ["packageName"] = "test.seed", ["name"] = "Seed", ["apiVersion"] = 2, ["entry"] = "index.js"
                }));
                File.WriteAllText(Path.Combine(seedSource, "index.js"), "globalThis.handlers = {};\n");
                var seedArchive = Path.Combine(root, "seed.plugin");
                await seedRuntime.PackDevelopment(seedSource, seedArchive, Path.Combine(legacyDirectory, "signer.json"), default);
                var signer = PluginArchive.Verify(seedArchive).Signer;
                AtomicFile.Write(Path.Combine(legacyDirectory, "deployment.json"), new JsonObject { ["signer"] = signer }.ToJsonString());
                var signerBytes = File.ReadAllBytes(Path.Combine(legacyDirectory, "signer.json"));
                var deploymentBytes = File.ReadAllBytes(Path.Combine(legacyDirectory, "deployment.json"));
                File.WriteAllText(Path.Combine(legacyDirectory, "worker.json"), new JsonObject
                {
                    ["id"] = workerId, ["name"] = "Legacy publish fixture", ["role"] = "plugin", ["status"] = "finished"
                }.ToJsonString());
                var token = WorkspaceIds.New();
                Directory.CreateDirectory(Path.Combine(root, "attachments"));
                File.WriteAllText(Path.Combine(root, "attachments", "asset-owned-" + token), "legacy secret");
                using (var oldDb = new MemoryDb(Path.Combine(legacyDirectory, "session.sqlite")))
                {
                    oldDb.Write("_context/owned-asset/" + token, new JsonObject
                    {
                        ["id"] = "asset-owned-" + token, ["name"] = "secret.txt", ["mime"] = "text/plain", ["size"] = 12
                    }.ToJsonString(), internalWrite: true);
                }
                var original = SnapshotDirectory(legacyDirectory);
                await using var engine = new Engine(root, seedDefaultPreset: false, TimeProvider.System, preset);
                using var scripts = new PluginScripts();
                Configure(engine);
                engine.Dispatch(new() { ["op"] = "open_preset", ["preset"] = preset });
                await Until(engine, "preset_opened", scripts);
                engine.Dispatch(new() { ["op"] = "plugin_project_select", ["preset"] = preset, ["id"] = workerId });
                await Until(engine, "plugin_projects", scripts, match: item => item.GetString("selected") == workerId);
                engine.Dispatch(new() { ["op"] = "message", ["agent"] = "preset", ["preset"] = preset,
                    ["text"] = "Inspect the legacy project without using its old worker grants." });
                var request = await NextModel(engine, scripts);
                ReplyTool(engine, request, "activateSkill", new() { ["names"] = new JsonArray("PluginDev", "Library", "Assets") });
                request = await NextModel(engine, scripts);
                ReplyTool(engine, request, "exec", new()
                {
                    ["code"] = $$"""
                        const url = parseURL("minirp://assets/minirp.agent/{{token}}", "asset");
                        let denied = false;
                        try { await api.Assets.openRead(url); } catch { denied = true; }
                        const container = await api.Storage.getContainerAssetURL("pluginDraft", {});
                        const fs = api.ContainerFS;
                        const file = await fs.open(await fs.getFile(container, "manifest.library"), ["read"]);
                        let identity;
                        try {
                          await using db = await api.Library.read(file);
                          const [manifest] = await Selector.where(Selector.key().eq("root")).select(db.tables.manifest).result();
                          identity = { id: manifest.id, packageName: manifest.packageName };
                        } finally { await fs.close(file); }
                        return { denied, ...identity };
                        """
                });
                request = await NextModel(engine, scripts);
                var inspected = JsonValues.ParseObject(ToolResult(request));
                Assert.IsTrue(inspected.GetBoolean("denied"), "PresetAgent must not inherit the legacy worker's asset grants.");
                Assert.AreEqual("draft-" + workerId, inspected.GetString("id"));
                Assert.AreEqual(packageName, inspected.GetString("packageName"));
                ReplyTool(engine, request, "pluginPublish", new());
                request = await NextModel(engine, scripts);
                var deployed = JsonValues.ParseObject(ToolResult(request));
                Assert.AreEqual("draft-" + workerId, deployed.GetString("id"));
                Assert.AreEqual(signer, deployed.GetString("signer"));
                Assert.IsTrue(deployed.GetObject("verification").GetBoolean("ok"), deployed.ToJsonString());
                Reply(engine, request, "The legacy project was republished with its original signer.");
                await Until(engine, "completed", scripts);
                Assert.AreEqual(signer, JsonValues.ParseObject(
                    File.ReadAllText(Path.Combine(PluginProjects.ProjectDirectory(root, preset, workerId), "deployment.json"))).GetString("signer"));
                CollectionAssert.AreEqual(signerBytes, File.ReadAllBytes(
                    Path.Combine(PluginProjects.ProjectDirectory(root, preset, workerId), "signer.json")));
                CollectionAssert.AreEqual(deploymentBytes, File.ReadAllBytes(Path.Combine(legacyDirectory, "deployment.json")));
                AssertFilesEqual(original, SnapshotDirectory(legacyDirectory));
                Assert.AreEqual(signer, PluginArchive.Verify(Path.Combine(root, "plugins", "draft-" + workerId + ".plugin")).Signer);
            }
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, recursive: true); }
    }

    private static async Task<JsonObject> ReadDraftIdentity(Engine engine, PluginScripts scripts, JsonObject request)
    {
        ReplyTool(engine, request, "exec", new()
        {
            ["code"] = """
                const fs = api.ContainerFS;
                const container = await api.Storage.getContainerAssetURL("pluginDraft", {});
                const file = await fs.open(await fs.getFile(container, "manifest.library"), ["read"]);
                try {
                  await using db = await api.Library.read(file);
                  const [manifest] = await Selector.where(Selector.key().eq("root")).select(db.tables.manifest).result();
                  return { id: manifest.id, packageName: manifest.packageName, presetId: manifest.presetId };
                } finally { await fs.close(file); }
                """
        });
        request = await NextModel(engine, scripts);
        var identity = JsonValues.ParseObject(ToolResult(request));
        Reply(engine, request, "Read.");
        await Until(engine, "completed", scripts);
        return identity;
    }

    private sealed record LegacyFixture(string Id, string Directory, string DeploymentSigner, byte[] SignerBytes, byte[] DeploymentBytes);

    private static LegacyFixture CreateLegacyWorker(string root, string preset, string id, string name, bool malformedManifest)
    {
        var directory = Path.Combine(SessionFiles.PluginDirectory(root, preset), id);
        var source = Path.Combine(directory, "source");
        Directory.CreateDirectory(source);
        var packageName = PluginDevelopmentProject.DraftPackageName(id, legacy: true);
        var manifest = new JsonObject
        {
            ["id"] = "draft-" + id, ["packageName"] = packageName, ["presetId"] = preset,
            ["name"] = name, ["apiVersion"] = 2, ["entry"] = "index.ts",
            ["actions"] = new JsonObject { ["handlers"] = new JsonObject { ["echo"] = "echo" } }
        };
        File.WriteAllText(Path.Combine(source, "manifest.json"), malformedManifest ? "{" : JsonValues.Serialize(manifest));
        File.WriteAllText(Path.Combine(source, "index.ts"),
            "globalThis.handlers = { echo(event: { arguments: { status: string } }) { return event.arguments.status; } };\n");
        var signer = new JsonObject { ["key"] = "opaque-fixture-key", ["certificate"] = "opaque-fixture-certificate" };
        var signerBytes = JsonValues.Serialize(signer).Select(c => (byte)c).ToArray();
        File.WriteAllBytes(Path.Combine(directory, "signer.json"), signerBytes);
        var deploymentSigner = new string('a', 64);
        var deployment = new JsonObject { ["signer"] = deploymentSigner, ["fixture"] = id };
        var deploymentBytes = JsonValues.Serialize(deployment).Select(c => (byte)c).ToArray();
        File.WriteAllBytes(Path.Combine(directory, "deployment.json"), deploymentBytes);
        File.WriteAllText(Path.Combine(directory, "worker.json"), new JsonObject
        {
            ["id"] = id, ["name"] = name, ["role"] = "plugin", ["status"] = "finished", ["result"] = "Old report",
            ["template"] = AssetUrlValue.Write(AgentTemplate.BaseUrl("plugin")), ["profile_version"] = 1
        }.ToJsonString());
        File.WriteAllBytes(Path.Combine(directory, "session.sqlite"), [1, 2, 3, 4, 5, 6, 7, 8]);
        return new(id, directory, deploymentSigner, signerBytes, deploymentBytes);
    }

    private static Dictionary<string, byte[]> SnapshotDirectory(string directory)
    {
        var result = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        foreach (var file in Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories)
                     .Order(StringComparer.Ordinal))
            result[Path.GetRelativePath(directory, file).Replace('\\', '/')] = File.ReadAllBytes(file);
        return result;
    }

    private static void AssertFilesEqual(Dictionary<string, byte[]> expected, Dictionary<string, byte[]> actual)
    {
        CollectionAssert.AreEquivalent(expected.Keys.ToArray(), actual.Keys.ToArray());
        foreach (var pair in expected)
            CollectionAssert.AreEqual(pair.Value, actual[pair.Key], pair.Key);
    }

    private static string ToolResult(JsonObject request) =>
        JsonValues.ParseObject(request.GetString("body")).GetArray("messages")
            .Last(message => message.GetString("role") == "tool").GetString("content");
}
