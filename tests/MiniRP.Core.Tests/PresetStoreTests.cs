using System.Text.Json.Nodes;

namespace MiniRP.Core.Tests;

[TestClass]
public sealed class PresetStoreTests
{
    private static DirectoryInfo Temp() => Directory.CreateTempSubdirectory("minirp-preset-store-");

    private static ModelClient Model() => new(new HostPort(_ => throw new AssertFailedException()),
        () => new("fixture", "Fixture", "openai", ProviderEndpoint.Parse("https://fixture.invalid")!, "", "fixture"));

    private sealed class Editor : IDisposable
    {
        private readonly List<string> assets = [];
        internal AgentSession Session { get; }
        internal PresetContainer Mount { get; }
        internal AgentSkill.Turn Skills { get; }
        internal JsonNode Container { get; }

        private Editor(AgentSession session, PresetContainer mount, AgentSkill.Turn skills, JsonNode container)
        {
            Session = session;
            Mount = mount;
            Skills = skills;
            Container = container;
        }

        internal static async Task<Editor> Open(Workspace world, string sessionPath)
        {
            var session = TestAgentSession.Open("preset", sessionPath, Model(), _ => { });
            PresetContainer? mount = null;
            try
            {
                var document = (JsonObject)world.Config.DeepClone();
                mount = new PresetContainer(world, session, null, document);
                await mount.OpenEditingHead(default);
                var skills = new AgentSkill.Turn([mount.Editing()]);
                var container = (await skills.ManagedFile("getContainer", new(), default))!;
                return new(session, mount, skills, container);
            }
            catch
            {
                mount?.Dispose();
                session.Dispose();
                throw;
            }
        }

        internal async Task<string> OpenAsset(string path)
        {
            var file = await Skills.ManagedFile("getFile", new() { ["container"] = Container.DeepClone(), ["path"] = path }, default);
            var asset = JsonValues.GetText(await Skills.ManagedFile("open", new() { ["file"] = file!.DeepClone() }, default));
            assets.Add(asset);
            return asset;
        }

        internal AgentLibraryBridge Bridge() => new(async (url, ct) =>
            await Skills.LibraryFile(url, ct) ?? throw new AssertFailedException());

        public void Dispose()
        {
            try
            {
                foreach (var asset in assets)
                    try { Skills.ManagedFile("close", new() { ["url"] = asset }, default).GetAwaiter().GetResult(); }
                    catch { }
                Mount.Dispose();
            }
            finally { Session.Dispose(); }
        }
    }

    [TestMethod]
    public async Task PresetEditingUsesManagedRealStoreAndKeepsInvalidWorkingRepairable()
    {
        var directory = Temp();
        try
        {
            var root = directory.FullName;
            var world = new Workspace(root);
            var preset = world.InitialPreset().Id;
            world.UsePreset(preset);
            var liveName = world.Config.GetString("name");
            var liveSubtitle = world.Config.GetString("subtitle");
            var location = PresetLibrary.Location(root, preset);
            var sessionPath = Path.Combine(root, "preset-session.sqlite");
            using (var editor = await Editor.Open(world, sessionPath))
            {
                var asset = await editor.OpenAsset("preset.library");
                using (var bridge = editor.Bridge())
                {
                    var schema = await new LibraryProjectionFixture.Invocation(bridge, asset).Open("readwrite");
                    Assert.IsTrue(schema.GetObject("stores").ContainsKey(PresetStore.Store));
                    Assert.HasCount(1, schema.GetObject("stores"));
                    Assert.IsFalse(schema.GetObject("stores").ContainsKey(PresetStore.RunnableStore));
                }
                using (var bridge = editor.Bridge())
                {
                    var edit = new LibraryProjectionFixture.Invocation(bridge, asset);
                    await edit.Start("readwrite", PresetStore.Store);
                    var entry = (await edit.Call("get", new() { ["store"] = PresetStore.Store, ["key"] = PresetStore.Key }))!.AsObject();
                    Assert.AreEqual(preset, entry.GetString("id"));
                    entry["subtitle"] = "First write";
                    await edit.Call("put", new() { ["store"] = PresetStore.Store, ["key"] = PresetStore.Key, ["value"] = entry.DeepClone() });
                    entry["subtitle"] = "Working head";
                    await edit.Call("put", new() { ["store"] = PresetStore.Store, ["key"] = PresetStore.Key, ["value"] = entry.DeepClone() });
                    var committed = await edit.Call("commit");
                    await edit.Call("close");
                    Assert.AreEqual("", committed.GetString("diagnostic"));
                }
                Assert.AreEqual("Working head", PresetStore.ReadWorking(location).GetString("subtitle"));
                Assert.AreEqual("Working head", PresetStore.ReadRunnable(location).GetString("subtitle"));
                Assert.AreEqual("Working head", world.Config.GetString("subtitle"));
                Assert.AreEqual("Working head", PresetLibrary.Read(root, preset).GetString("subtitle"));
                var reopened = new Workspace(root);
                reopened.UsePreset(preset);
                Assert.AreEqual("Working head", reopened.Config.GetString("subtitle"));

                async Task Rejected(Action<JsonObject> edit, Type expected)
                {
                    using var bridge = editor.Bridge();
                    var attempt = new LibraryProjectionFixture.Invocation(bridge, asset);
                    await attempt.Start("readwrite", PresetStore.Store);
                    var entry = (await attempt.Call("get", new() { ["store"] = PresetStore.Store, ["key"] = PresetStore.Key }))!.AsObject();
                    edit(entry);
                    Exception? failure = null;
                    try
                    {
                        await attempt.Call("put", new() { ["store"] = PresetStore.Store, ["key"] = PresetStore.Key, ["value"] = entry.DeepClone() });
                    }
                    catch (Exception error) { failure = error; }
                    finally { await attempt.Call("abort", new() { ["close"] = true }); }
                    Assert.IsNotNull(failure);
                    Assert.IsTrue(expected.IsInstanceOfType(failure), failure.GetType().FullName + ": " + failure.Message);
                }
                await Rejected(value => value["id"] = WorkspaceIds.New(), typeof(UnauthorizedAccessException));
                await Rejected(value => value["unexpected_field"] = true, typeof(UnauthorizedAccessException));
                await Rejected(value => value["search_enabled"] = "yes", typeof(ArgumentException));
                using (var bridge = editor.Bridge())
                {
                    var attempt = new LibraryProjectionFixture.Invocation(bridge, asset);
                    await attempt.Start("readwrite", PresetStore.Store);
                    var entry = (await attempt.Call("get", new() { ["store"] = PresetStore.Store, ["key"] = PresetStore.Key }))!.AsObject();
                    entry.Remove("id");
                    await attempt.Call("put", new() { ["store"] = PresetStore.Store, ["key"] = PresetStore.Key, ["value"] = entry.DeepClone() });
                    var kept = (await attempt.Call("get", new() { ["store"] = PresetStore.Store, ["key"] = PresetStore.Key }))!.AsObject();
                    Assert.AreEqual(preset, kept.GetString("id"));
                    await attempt.Call("abort", new() { ["close"] = true });
                }
                using (var bridge = editor.Bridge())
                {
                    var attempt = new LibraryProjectionFixture.Invocation(bridge, asset);
                    await attempt.Start("readwrite", PresetStore.Store);
                    await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(() =>
                        attempt.Call("delete", new() { ["store"] = PresetStore.Store, ["key"] = PresetStore.Key }));
                    await attempt.Call("abort", new() { ["close"] = true });
                }
                using (var bridge = editor.Bridge())
                {
                    var attempt = new LibraryProjectionFixture.Invocation(bridge, asset);
                    await attempt.Start("readwrite", PresetStore.Store);
                    var error = await Assert.ThrowsAsync<Exception>(() =>
                        attempt.Call("clear", new() { ["store"] = PresetStore.Store }));
                    Assert.IsTrue(error is UnauthorizedAccessException or InvalidOperationException, error.GetType().FullName);
                    await attempt.Call("abort", new() { ["close"] = true });
                }
                Assert.AreEqual("Working head", PresetStore.ReadWorking(location).GetString("subtitle"));
                var resource = await editor.Skills.LibraryFile(asset, default);
                Assert.IsNotNull(resource);
                using (var raw = resource.Open())
                    Assert.ThrowsExactly<UnauthorizedAccessException>(() => raw.Image());

                using (var bridge = editor.Bridge())
                {
                    var edit = new LibraryProjectionFixture.Invocation(bridge, asset);
                    await edit.Start("readwrite", PresetStore.Store);
                    var entry = (await edit.Call("get", new() { ["store"] = PresetStore.Store, ["key"] = PresetStore.Key }))!.AsObject();
                    entry["name"] = "";
                    entry["subtitle"] = "Unpublished work";
                    await edit.Call("put", new() { ["store"] = PresetStore.Store, ["key"] = PresetStore.Key, ["value"] = entry.DeepClone() });
                    var committed = await edit.Call("commit");
                    await edit.Call("close");
                    Assert.IsTrue(committed.GetString("diagnostic").Length > 0);
                }
                Assert.AreEqual("", PresetStore.ReadWorking(location).GetString("name"));
                Assert.AreEqual("Unpublished work", PresetStore.ReadWorking(location).GetString("subtitle"));
                Assert.AreEqual(liveName, PresetStore.ReadRunnable(location).GetString("name"));
                Assert.AreEqual("Working head", PresetStore.ReadRunnable(location).GetString("subtitle"));
                Assert.AreEqual(liveName, world.Config.GetString("name"));
                Assert.AreEqual("Working head", world.Config.GetString("subtitle"));
            }
            var current = (JsonObject)world.Config.DeepClone();
            current["phase"] = "Independent change";
            world.CommitConfig(current);
            var reopenedWorld = new Workspace(root);
            reopenedWorld.UsePreset(preset);
            Assert.AreEqual("Independent change", reopenedWorld.Config.GetString("phase"));
            Assert.AreEqual(liveName, reopenedWorld.Config.GetString("name"));
            using (var editor = await Editor.Open(reopenedWorld, Path.Combine(root, "repair-session.sqlite")))
            {
                var asset = await editor.OpenAsset("preset.library");
                using var bridge = editor.Bridge();
                var edit = new LibraryProjectionFixture.Invocation(bridge, asset);
                var schema = await edit.Open("readwrite");
                Assert.IsTrue(schema.GetString("diagnostic").Length > 0);
                await edit.Begin(PresetStore.Store);
                var entry = (await edit.Call("get", new() { ["store"] = PresetStore.Store, ["key"] = PresetStore.Key }))!.AsObject();
                Assert.AreEqual("Unpublished work", entry.GetString("subtitle"));
                Assert.AreEqual("Independent change", entry.GetString("phase"));
                entry["name"] = "Repaired";
                await edit.Call("put", new() { ["store"] = PresetStore.Store, ["key"] = PresetStore.Key, ["value"] = entry.DeepClone() });
                var committed = await edit.Call("commit");
                await edit.Call("close");
                Assert.AreEqual("", committed.GetString("diagnostic"));
            }
            Assert.AreEqual("Repaired", reopenedWorld.Config.GetString("name"));
            Assert.AreEqual("Unpublished work", reopenedWorld.Config.GetString("subtitle"));
            Assert.AreEqual("Independent change", reopenedWorld.Config.GetString("phase"));
            var verified = new Workspace(root);
            verified.UsePreset(preset);
            Assert.AreEqual("Repaired", verified.Config.GetString("name"));
            Assert.AreEqual("Unpublished work", verified.Config.GetString("subtitle"));
            Assert.AreEqual("Independent change", verified.Config.GetString("phase"));
        }
        finally { directory.Delete(true); }
    }

    [TestMethod]
    public async Task LegacyPresetStructureAndLegacySessionEditsMigrateOnceWithFallback()
    {
        var directory = Temp();
        try
        {
            var root = directory.FullName;
            var workspace = new Workspace(root, seedDefaultPreset: false);
            var id = WorkspaceIds.New();
            var legacy = Workspace.Default();
            legacy["id"] = id;
            legacy["name"] = "Legacy working";
            AgentTemplate.Migrate(legacy);
            var path = PresetLibrary.Location(root, id);
            var original = LibraryDb.Document("preset", legacy);
            File.WriteAllBytes(path, original);
            PresetStore.EnsureStructure(path);
            var backup = path + PresetStore.EditingBackupSuffix;
            CollectionAssert.AreEqual(original, File.ReadAllBytes(backup));
            var migratedBytes = File.ReadAllBytes(path);
            var (working, runnable, hasRunnable) = PresetStore.ReadState(path);
            Assert.IsTrue(hasRunnable);
            Assert.IsTrue(JsonNode.DeepEquals(legacy, working));
            Assert.IsTrue(JsonNode.DeepEquals(legacy, runnable));
            PresetStore.EnsureStructure(path);
            CollectionAssert.AreEqual(migratedBytes, File.ReadAllBytes(path));
            CollectionAssert.AreEqual(original, File.ReadAllBytes(backup));

            workspace.UsePreset(id);
            var before = (JsonObject)workspace.Config.DeepClone();
            var after = (JsonObject)before.DeepClone();
            after["subtitle"] = "Pending change";
            const string Stage = InteractiveRun.Pending + "/stage/active";
            const string Archive = AgentRun.Prefix + "legacy-stages/active";
            var payload = new JsonObject { ["initial"] = before, ["staged"] = after }.ToJsonString();
            var sessionPath = Path.Combine(root, "legacy-session.sqlite");
            using (var db = new MemoryDb(sessionPath))
                db.WriteInternal((InteractiveRun.Pending, """{"id":"active","text":"resume"}"""),
                    (Stage, payload), ("_inbox/accepted", "1"));
            using (var editor = await Editor.Open(workspace, sessionPath))
            {
                Assert.AreEqual("Pending change", PresetStore.ReadWorking(path).GetString("subtitle"));
                Assert.AreEqual("Pending change", PresetStore.ReadRunnable(path).GetString("subtitle"));
                Assert.AreEqual("Pending change", workspace.Config.GetString("subtitle"));
                Assert.IsNull(editor.Session.Db.Get(Stage));
                Assert.AreEqual(payload, editor.Session.Db.Get(Archive));
                Assert.AreEqual("1", editor.Session.Db.Get("_inbox/accepted"));
                var asset = await editor.OpenAsset("preset.library");
                using var bridge = editor.Bridge();
                var edit = new LibraryProjectionFixture.Invocation(bridge, asset);
                await edit.Start("readwrite", PresetStore.Store);
                var entry = (await edit.Call("get", new() { ["store"] = PresetStore.Store, ["key"] = PresetStore.Key }))!.AsObject();
                entry["subtitle"] = "After migration";
                await edit.Call("put", new() { ["store"] = PresetStore.Store, ["key"] = PresetStore.Key, ["value"] = entry.DeepClone() });
                var committed = await edit.Call("commit");
                await edit.Call("close");
                Assert.AreEqual("", committed.GetString("diagnostic"));
            }
            CollectionAssert.AreEqual(original, File.ReadAllBytes(backup));
            var reopened = new Workspace(root, seedDefaultPreset: false);
            reopened.UsePreset(id);
            Assert.AreEqual("After migration", reopened.Config.GetString("subtitle"));
        }
        finally { directory.Delete(true); }
    }

    [TestMethod]
    public async Task DamagedPresetIsIsolatedAndRepairKeepsCorruptFallback()
    {
        var directory = Temp();
        try
        {
            var root = directory.FullName;
            var world = new Workspace(root);
            var good = world.InitialPreset().Id;
            world.UsePreset(good);
            var broken = world.CreatePreset("Broken");
            var brokenPath = PresetLibrary.Location(root, broken);
            var goodPath = PresetLibrary.Location(root, good);
            var goodBytes = File.ReadAllBytes(goodPath);
            var corrupt = "not a sqlite preset library"u8.ToArray();
            File.WriteAllBytes(brokenPath, corrupt);
            var failure = Assert.Throws<Exception>(() => PresetLibrary.Read(root, broken));
            Assert.IsTrue(PresetLibrary.IsUnreadable(failure), failure.GetType().FullName);
            Assert.AreEqual(good, new Workspace(root).InitialPreset().Id);
            Assert.AreEqual(1, new Workspace(root).Presets().Count);
            CollectionAssert.AreEqual(corrupt, File.ReadAllBytes(brokenPath));
            CollectionAssert.AreEqual(goodBytes, File.ReadAllBytes(goodPath));
            Assert.AreEqual("Default", PresetLibrary.Read(root, good).GetString("name"));
            var repaired = Workspace.Default();
            repaired["id"] = broken;
            repaired["name"] = "Recovered";
            AgentTemplate.Migrate(repaired);
            PresetLibrary.Write(root, broken, repaired);
            Assert.AreEqual("Recovered", PresetLibrary.Read(root, broken).GetString("name"));
            CollectionAssert.AreEqual(corrupt, File.ReadAllBytes(brokenPath + PresetStore.RepairBackupSuffix));

            using var editor = await Editor.Open(world, Path.Combine(root, "good-session.sqlite"));
            var asset = await editor.OpenAsset("preset.library");
            using var bridge = editor.Bridge();
            var edit = new LibraryProjectionFixture.Invocation(bridge, asset);
            await edit.Start("readwrite", PresetStore.Store);
            var entry = (await edit.Call("get", new() { ["store"] = PresetStore.Store, ["key"] = PresetStore.Key }))!.AsObject();
            entry["subtitle"] = "Other preset still edits";
            await edit.Call("put", new() { ["store"] = PresetStore.Store, ["key"] = PresetStore.Key, ["value"] = entry.DeepClone() });
            await edit.Finish();
            Assert.AreEqual("Other preset still edits", world.Config.GetString("subtitle"));
        }
        finally { directory.Delete(true); }
    }

    [TestMethod]
    public async Task PresetTemplateEditAndBuiltInTemplateBootstrapStillWork()
    {
        var directory = Temp();
        try
        {
            var root = directory.FullName;
            var world = new Workspace(root);
            var preset = world.InitialPreset().Id;
            world.UsePreset(preset);
            var location = PresetLibrary.Location(root, preset);
            using (var editor = await Editor.Open(world, Path.Combine(root, "template-session.sqlite")))
            {
                var template = await editor.OpenAsset("templates/chat.library");
                using (var bridge = editor.Bridge())
                {
                    var edit = new LibraryProjectionFixture.Invocation(bridge, template);
                    await edit.Start("readwrite", "template");
                    var document = (await edit.Call("get", new() { ["store"] = "template", ["key"] = "root" }))!.AsObject();
                    document["instructions"] = "Keep the voice through the managed preset store.";
                    await edit.Call("put", new() { ["store"] = "template", ["key"] = "root", ["value"] = document.DeepClone() });
                    await edit.Finish();
                }
                Assert.AreEqual("Keep the voice through the managed preset store.", world.AgentPrompt("chat"));
                Assert.AreNotEqual(AgentTemplate.BaseUrl("chat"),
                    AssetUrlValue.Read(world.Config.GetObject("agentTemplates")["chat"]));
                var stored = PresetStore.ReadRunnable(location);
                Assert.AreEqual("Keep the voice through the managed preset store.", world.AgentPrompt("chat"));
                Assert.IsTrue(JsonNode.DeepEquals(world.Config, stored));
            }
            foreach (var role in AgentTemplate.Roles)
            {
                Assert.AreEqual(AgentTemplate.BaseUrl(role), AgentTemplate.BuiltIn(role).Url);
                var resolved = await AgentTemplate.Resolve(AgentTemplate.BaseUrl(role), world, world.Config, null, default);
                Assert.AreEqual(role, resolved.Role);
            }
            var session = new AgentSession.Factory(new HostPort(_ => { }), null, null, () => "")
                .Open(AgentTemplate.BuiltIn("chat"), ":memory:", () => throw new AssertFailedException(),
                    () => new JsonObject { ["agent"] = "chat" }, _ => { });
            using (session) Assert.AreEqual("chat", session.Template.Role);
        }
        finally { directory.Delete(true); }
    }
}
