using System.IO.Compression;
using System.Text.Json.Nodes;

namespace MiniRP.Core.Tests;

[TestClass]
public sealed class PresetTemplateStoreTests
{
    private static DirectoryInfo Temp() => Directory.CreateTempSubdirectory("minirp-template-store-");

    private static ModelClient Model() => new(new HostPort(_ => throw new AssertFailedException()),
        () => new("fixture", "Fixture", "openai", ProviderEndpoint.Parse("https://fixture.invalid")!, "", "fixture"));

    private static PluginRuntime Runtime(Workspace workspace)
    {
        var runtime = new PluginRuntime(workspace.Root, new HostPort(_ => { }), _ => { },
            (_, _, _, _, _) => throw new InvalidOperationException("Template transfer needs no Harness calls."));
        runtime.Load();
        return runtime;
    }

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

        internal static async Task<Editor> Open(Workspace world, string sessionPath, PluginRuntime? plugins = null)
        {
            var session = TestAgentSession.Open("preset", sessionPath, Model(), _ => { });
            PresetContainer? mount = null;
            try
            {
                var document = (JsonObject)world.Config.DeepClone();
                mount = new PresetContainer(world, session, plugins, document);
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

        public static async Task<JsonObject> Get(Editor editor, string asset, string store, string key = "root")
        {
            using var bridge = editor.Bridge();
            var call = new LibraryProjectionFixture.Invocation(bridge, asset);
            await call.Start("readonly", store);
            var value = (await call.Call("get", new() { ["store"] = store, ["key"] = key }))!.AsObject();
            await call.Call("commit");
            await call.Call("close");
            return value;
        }

        public static async Task<JsonObject> Put(Editor editor, string asset, string store, JsonObject value, string key = "root")
        {
            using var bridge = editor.Bridge();
            var call = new LibraryProjectionFixture.Invocation(bridge, asset);
            await call.Start("readwrite", store);
            await call.Call("put", new() { ["store"] = store, ["key"] = key, ["value"] = value.DeepClone() });
            var committed = (await call.Call("commit"))!.AsObject();
            await call.Call("close");
            return committed;
        }

        public static async Task<JsonObject?> Open(Editor editor, string asset, string mode)
        {
            using var bridge = editor.Bridge();
            var call = new LibraryProjectionFixture.Invocation(bridge, asset);
            JsonObject? schema = null;
            try { schema = (JsonObject?)(await call.Open(mode)); }
            catch
            {
                try { await call.Call("abort", new() { ["close"] = true }); } catch { }
                throw;
            }
            try { await call.Call("close"); } catch { }
            return schema;
        }
    }

    [TestMethod]
    public async Task TemplateEditingUsesManagedRealStoreAndKeepsWorkingRunnableSeparation()
    {
        var directory = Temp();
        try
        {
            var root = directory.FullName;
            var world = new Workspace(root);
            var preset = world.InitialPreset().Id;
            world.UsePreset(preset);
            var path = PresetTemplateStore.Location(root, preset, "chat");
            using (var editor = await Editor.Open(world, Path.Combine(root, "template-session.sqlite")))
            {
                var asset = await editor.OpenAsset("templates/chat.library");
                using (var bridge = editor.Bridge())
                {
                    var schema = (await new LibraryProjectionFixture.Invocation(bridge, asset).Open("readwrite"))!.AsObject();
                    Assert.IsTrue(schema.GetObject("stores").ContainsKey("template"));
                    Assert.IsFalse(schema.GetObject("stores").ContainsKey("runnable"));
                    Assert.IsFalse(schema.GetObject("stores").ContainsKey("preset"));
                }
                using (var bridge = editor.Bridge())
                {
                    var edit = new LibraryProjectionFixture.Invocation(bridge, asset);
                    await edit.Start("readwrite", "template");
                    var document = (await edit.Call("get", new() { ["store"] = "template", ["key"] = "root" }))!.AsObject();
                    Assert.AreEqual("chat", document.GetString("role"));
                    Assert.AreEqual(AgentTemplate.BaseUrl("chat"), AssetUrlValue.Read(document["url"]));
                    document["name"] = "Managed Chat";
                    document["instructions"] = "First managed voice.";
                    await edit.Call("put", new() { ["store"] = "template", ["key"] = "root", ["value"] = document.DeepClone() });
                    var committed = (await edit.Call("commit"))!.AsObject();
                    Assert.AreEqual("", committed.GetString("diagnostic"));
                    await edit.Call("close");
                }
                var local = AssetUrlValue.Read(world.Config.GetObject("agentTemplates")["chat"]);
                Assert.AreNotEqual(AgentTemplate.BaseUrl("chat"), local);
                Assert.IsTrue(PresetTemplateStore.IsLocalUrl(local));
                Assert.AreEqual(local, AssetUrlValue.Read(PresetTemplateStore.ReadWorking(path)["url"]));
                Assert.AreEqual(local, AssetUrlValue.Read(PresetTemplateStore.ReadRunnable(path)["url"]));
                Assert.AreEqual("First managed voice.", PresetTemplateStore.ReadWorking(path).GetString("instructions"));
                Assert.AreEqual("First managed voice.", PresetTemplateStore.ReadRunnable(path).GetString("instructions"));
                Assert.AreEqual("First managed voice.", world.AgentPrompt("chat"));
                var resource = await editor.Skills.LibraryFile(asset, default);
                Assert.IsNotNull(resource);
                using (var raw = resource.Open())
                    Assert.ThrowsExactly<UnauthorizedAccessException>(() => raw.Image());

                using (var bridge = editor.Bridge())
                {
                    var edit = new LibraryProjectionFixture.Invocation(bridge, asset);
                    await edit.Start("readwrite", "template");
                    var document = (await edit.Call("get", new() { ["store"] = "template", ["key"] = "root" }))!.AsObject();
                    Assert.AreEqual(local, AssetUrlValue.Read(document["url"]));
                    document["instructions"] = "Second managed voice.";
                    await edit.Call("put", new() { ["store"] = "template", ["key"] = "root", ["value"] = document.DeepClone() });
                    var committed = (await edit.Call("commit"))!.AsObject();
                    Assert.AreEqual("", committed.GetString("diagnostic"));
                    await edit.Call("close");
                }
                Assert.AreEqual(local, AssetUrlValue.Read(world.Config.GetObject("agentTemplates")["chat"]));
                Assert.AreEqual("Second managed voice.", world.AgentPrompt("chat"));
            }
            var reopened = new Workspace(root);
            reopened.UsePreset(preset);
            Assert.AreEqual("Second managed voice.", reopened.AgentPrompt("chat"));
            var localUrl = AssetUrlValue.Read(reopened.Config.GetObject("agentTemplates")["chat"]);
            var resolved = await AgentTemplate.Resolve(localUrl, reopened, reopened.Config, null, default);
            Assert.AreEqual(localUrl, resolved.Url);
            Assert.AreEqual("Second managed voice.", resolved.Instructions);
            Assert.AreEqual("Second managed voice.", PresetTemplateStore.ReadRunnable(PresetTemplateStore.Location(root, preset, "chat")).GetString("instructions"));
        }
        finally { directory.Delete(true); }
    }

    [TestMethod]
    public async Task TemplatePolicyRejectsIdentityFieldsAndStoreWritesWithoutPersisting()
    {
        var directory = Temp();
        try
        {
            var root = directory.FullName;
            var world = new Workspace(root);
            var preset = world.InitialPreset().Id;
            world.UsePreset(preset);
            var path = PresetTemplateStore.Location(root, preset, "chat");
            using var editor = await Editor.Open(world, Path.Combine(root, "template-acl.sqlite"));
            var asset = await editor.OpenAsset("templates/chat.library");
            var initial = await Editor.Get(editor, asset, "template");
            initial["instructions"] = "Published voice.";
            Assert.AreEqual("", (await Editor.Put(editor, asset, "template", initial)).GetString("diagnostic"));
            var local = AssetUrlValue.Read(world.Config.GetObject("agentTemplates")["chat"]);
            var baseline = PresetTemplateStore.ReadWorking(path);
            Assert.AreEqual("Published voice.", baseline.GetString("instructions"));

            async Task Rejected(Action<JsonObject> change, Type expected)
            {
                using var bridge = editor.Bridge();
                var attempt = new LibraryProjectionFixture.Invocation(bridge, asset);
                await attempt.Start("readwrite", "template");
                var document = (await attempt.Call("get", new() { ["store"] = "template", ["key"] = "root" }))!.AsObject();
                change(document);
                Exception? failure = null;
                try
                {
                    await attempt.Call("put", new() { ["store"] = "template", ["key"] = "root", ["value"] = document.DeepClone() });
                }
                catch (Exception error) { failure = error; }
                finally { await attempt.Call("abort", new() { ["close"] = true }); }
                Assert.IsNotNull(failure);
                Assert.IsTrue(expected.IsInstanceOfType(failure), failure.GetType().FullName + ": " + failure.Message);
            }
            await Rejected(document => document["role"] = "world", typeof(UnauthorizedAccessException));
            await Rejected(document => document["url"] = AssetUrlValue.Write(AgentTemplate.BaseUrl("world")), typeof(UnauthorizedAccessException));
            await Rejected(document => document["unexpected"] = true, typeof(UnauthorizedAccessException));
            local = AssetUrlValue.Read(world.Config.GetObject("agentTemplates")["chat"]);
            using (var bridge = editor.Bridge())
            {
                var attempt = new LibraryProjectionFixture.Invocation(bridge, asset);
                await attempt.Start("readwrite", "template");
                var document = (await attempt.Call("get", new() { ["store"] = "template", ["key"] = "root" }))!.AsObject();
                document.Remove("role");
                await attempt.Call("put", new() { ["store"] = "template", ["key"] = "root", ["value"] = document.DeepClone() });
                var kept = (await attempt.Call("get", new() { ["store"] = "template", ["key"] = "root" }))!.AsObject();
                Assert.AreEqual("chat", kept.GetString("role"));
                await attempt.Call("abort", new() { ["close"] = true });
            }

            using (var bridge = editor.Bridge())
            {
                var attempt = new LibraryProjectionFixture.Invocation(bridge, asset);
                await attempt.Start("readwrite", "template");
                await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(() =>
                    attempt.Call("delete", new() { ["store"] = "template", ["key"] = "root" }));
                await attempt.Call("abort", new() { ["close"] = true });
            }
            using (var bridge = editor.Bridge())
            {
                var attempt = new LibraryProjectionFixture.Invocation(bridge, asset);
                await attempt.Start("readwrite", "template");
                var error = await Assert.ThrowsAsync<Exception>(() =>
                    attempt.Call("clear", new() { ["store"] = "template" }));
                Assert.IsTrue(error is UnauthorizedAccessException or InvalidOperationException, error.GetType().FullName);
                await attempt.Call("abort", new() { ["close"] = true });
            }
            using (var bridge = editor.Bridge())
            {
                var attempt = new LibraryProjectionFixture.Invocation(bridge, asset);
                await attempt.Start("readwrite", "template");
                Exception? denied = null;
                try { await attempt.Call("get", new() { ["store"] = "runnable", ["key"] = "root" }); }
                catch (Exception error) { denied = error; }
                finally { await attempt.Call("abort", new() { ["close"] = true }); }
                Assert.IsNotNull(denied);
                Assert.IsTrue(denied is UnauthorizedAccessException or InvalidOperationException, denied.GetType().FullName);
            }
            Assert.IsTrue(JsonNode.DeepEquals(baseline, PresetTemplateStore.ReadWorking(path)));
            Assert.IsTrue(JsonNode.DeepEquals(baseline, PresetTemplateStore.ReadRunnable(path)));
            Assert.AreEqual(local, AssetUrlValue.Read(world.Config.GetObject("agentTemplates")["chat"]));
            Assert.AreEqual("Published voice.", world.AgentPrompt("chat"));
        }
        finally { directory.Delete(true); }
    }

    [TestMethod]
    public async Task SchemaValidUnpublishedTemplateWorkingHeadIsDurableDiagnosedAndRepairable()
    {
        var directory = Temp();
        try
        {
            var root = directory.FullName;
            var world = new Workspace(root);
            var preset = world.InitialPreset().Id;
            world.UsePreset(preset);
            var path = PresetTemplateStore.Location(root, preset, "chat");
            using (var editor = await Editor.Open(world, Path.Combine(root, "template-valid.sqlite")))
            {
                var asset = await editor.OpenAsset("templates/chat.library");
                var baseline = await Editor.Get(editor, asset, "template");
                baseline["name"] = "Published Chat";
                baseline["instructions"] = "Published voice.";
                Assert.AreEqual("", (await Editor.Put(editor, asset, "template", baseline)).GetString("diagnostic"));
                var local = AssetUrlValue.Read(world.Config.GetObject("agentTemplates")["chat"]);
                using (var bridge = editor.Bridge())
                {
                    var edit = new LibraryProjectionFixture.Invocation(bridge, asset);
                    await edit.Start("readwrite", "template");
                    var document = (await edit.Call("get", new() { ["store"] = "template", ["key"] = "root" }))!.AsObject();
                    document["name"] = "";
                    document["instructions"] = "Unpublished draft.";
                    await edit.Call("put", new() { ["store"] = "template", ["key"] = "root", ["value"] = document.DeepClone() });
                    var committed = (await edit.Call("commit"))!.AsObject();
                    StringAssert.StartsWith(committed.GetString("diagnostic"), "Unpublished template working version:");
                    await edit.Call("close");
                }
                Assert.AreEqual("", PresetTemplateStore.ReadWorking(path).GetString("name"));
                Assert.AreEqual("Unpublished draft.", PresetTemplateStore.ReadWorking(path).GetString("instructions"));
                Assert.AreEqual("Published Chat", PresetTemplateStore.ReadRunnable(path).GetString("name"));
                Assert.AreEqual("Published voice.", PresetTemplateStore.ReadRunnable(path).GetString("instructions"));
                Assert.AreEqual(local, AssetUrlValue.Read(world.Config.GetObject("agentTemplates")["chat"]));
                Assert.AreEqual("Published voice.", world.AgentPrompt("chat"));
            }
            var reopened = new Workspace(root);
            reopened.UsePreset(preset);
            Assert.AreEqual("Published voice.", reopened.AgentPrompt("chat"));
            using (var editor = await Editor.Open(reopened, Path.Combine(root, "template-repair.sqlite")))
            {
                var asset = await editor.OpenAsset("templates/chat.library");
                using (var bridge = editor.Bridge())
                {
                    var edit = new LibraryProjectionFixture.Invocation(bridge, asset);
                    var schema = (await edit.Open("readwrite"))!.AsObject();
                    StringAssert.StartsWith(schema.GetString("diagnostic"), "Unpublished template working version:");
                    await edit.Begin("template");
                    var document = (await edit.Call("get", new() { ["store"] = "template", ["key"] = "root" }))!.AsObject();
                    Assert.AreEqual("Unpublished draft.", document.GetString("instructions"));
                    document["name"] = "Repaired Chat";
                    document["instructions"] = "Repaired voice.";
                    await edit.Call("put", new() { ["store"] = "template", ["key"] = "root", ["value"] = document.DeepClone() });
                    var committed = (await edit.Call("commit"))!.AsObject();
                    Assert.AreEqual("", committed.GetString("diagnostic"));
                    await edit.Call("close");
                }
            }
            Assert.AreEqual("Repaired Chat", PresetTemplateStore.ReadWorking(path).GetString("name"));
            Assert.AreEqual("Repaired voice.", PresetTemplateStore.ReadRunnable(path).GetString("instructions"));
            Assert.AreEqual("Repaired voice.", reopened.AgentPrompt("chat"));
            var verified = new Workspace(root);
            verified.UsePreset(preset);
            Assert.AreEqual("Repaired voice.", verified.AgentPrompt("chat"));
        }
        finally { directory.Delete(true); }
    }

    [TestMethod]
    public async Task PresetDiagnosticsBlockTemplatePublicationUntilPresetRepairRecoversIt()
    {
        var directory = Temp();
        try
        {
            var root = directory.FullName;
            var world = new Workspace(root);
            var preset = world.InitialPreset().Id;
            world.UsePreset(preset);
            var presetPath = PresetLibrary.Location(root, preset);
            var templatePath = PresetTemplateStore.Location(root, preset, "chat");
            using var editor = await Editor.Open(world, Path.Combine(root, "template-blocked.sqlite"));
            var presetAsset = await editor.OpenAsset("preset.library");
            var presetDocument = await Editor.Get(editor, presetAsset, "preset");
            presetDocument["name"] = "";
            var presetCommitted = await Editor.Put(editor, presetAsset, "preset", presetDocument);
            StringAssert.StartsWith(presetCommitted.GetString("diagnostic"), "Unpublished working version:");
            Assert.AreEqual("", PresetStore.ReadWorking(presetPath).GetString("name"));
            Assert.AreNotEqual("", PresetStore.ReadRunnable(presetPath).GetString("name"));

            var templateAsset = await editor.OpenAsset("templates/chat.library");
            using (var bridge = editor.Bridge())
            {
                var edit = new LibraryProjectionFixture.Invocation(bridge, templateAsset);
                await edit.Start("readwrite", "template");
                var document = (await edit.Call("get", new() { ["store"] = "template", ["key"] = "root" }))!.AsObject();
                document["instructions"] = "Waiting for preset repair.";
                await edit.Call("put", new() { ["store"] = "template", ["key"] = "root", ["value"] = document.DeepClone() });
                var committed = (await edit.Call("commit"))!.AsObject();
                StringAssert.Contains(committed.GetString("diagnostic"), "Resolve preset diagnostics before assigning a template.");
                await edit.Call("close");
            }
            Assert.AreEqual("Waiting for preset repair.", PresetTemplateStore.ReadWorking(templatePath).GetString("instructions"));
            Assert.AreNotEqual("Waiting for preset repair.", PresetTemplateStore.ReadRunnable(templatePath).GetString("instructions"));
            Assert.AreEqual(AgentTemplate.BaseUrl("chat"), AssetUrlValue.Read(world.Config.GetObject("agentTemplates")["chat"]));
            Assert.AreNotEqual("Waiting for preset repair.", world.AgentPrompt("chat"));

            presetDocument = await Editor.Get(editor, presetAsset, "preset");
            Assert.AreEqual("", presetDocument.GetString("name"));
            presetDocument["name"] = "Repaired Preset";
            var repaired = await Editor.Put(editor, presetAsset, "preset", presetDocument);
            Assert.AreEqual("", repaired.GetString("diagnostic"));
            var local = AssetUrlValue.Read(world.Config.GetObject("agentTemplates")["chat"]);
            Assert.AreNotEqual(AgentTemplate.BaseUrl("chat"), local);
            Assert.AreEqual("Waiting for preset repair.", PresetTemplateStore.ReadRunnable(templatePath).GetString("instructions"));
            Assert.AreEqual(local, AssetUrlValue.Read(PresetTemplateStore.ReadRunnable(templatePath)["url"]));
            Assert.AreEqual(local, AssetUrlValue.Read(PresetTemplateStore.ReadWorking(templatePath)["url"]));
            Assert.AreEqual("Waiting for preset repair.", world.AgentPrompt("chat"));
            Assert.AreEqual("Repaired Preset", world.Config.GetString("name"));
        }
        finally { directory.Delete(true); }
    }

    [TestMethod]
    public async Task InterruptedTemplatePromotionCompletesWhenThePresetReopens()
    {
        var directory = Temp();
        try
        {
            var root = directory.FullName;
            var world = new Workspace(root);
            var preset = world.InitialPreset().Id;
            world.UsePreset(preset);
            var path = PresetTemplateStore.Location(root, preset, "chat");
            var baseUrl = AgentTemplate.BaseUrl("chat");
            var local = AgentTemplate.LocalUrl(preset, "chat", baseUrl);
            var working = AgentTemplate.BuiltIn("chat").Document();
            working["url"] = AssetUrlValue.Write(baseUrl);
            working["instructions"] = "Interrupted template edit.";
            var runnable = AgentTemplate.BuiltIn("chat").Document();
            runnable["url"] = AssetUrlValue.Write(baseUrl);
            PresetTemplateStore.WriteNew(path, working, runnable);
            var config = (JsonObject)world.Config.DeepClone();
            config.GetObject("agentTemplates")["chat"] = AssetUrlValue.Write(local);
            world.CommitConfig(config);
            Assert.AreEqual(local, AssetUrlValue.Read(world.Config.GetObject("agentTemplates")["chat"]));
            Assert.AreNotEqual("Interrupted template edit.", world.AgentPrompt("chat"));
            Assert.AreEqual("Interrupted template edit.", PresetTemplateStore.ReadWorking(path).GetString("instructions"));
            Assert.AreNotEqual("Interrupted template edit.", PresetTemplateStore.ReadRunnable(path).GetString("instructions"));

            var reopened = new Workspace(root);
            reopened.UsePreset(preset);
            using (await Editor.Open(reopened, Path.Combine(root, "template-recovery.sqlite"))) { }
            Assert.AreEqual("Interrupted template edit.", reopened.AgentPrompt("chat"));
            Assert.AreEqual("Interrupted template edit.", PresetTemplateStore.ReadRunnable(path).GetString("instructions"));
            Assert.AreEqual(local, AssetUrlValue.Read(PresetTemplateStore.ReadRunnable(path)["url"]));
            Assert.AreEqual(local, AssetUrlValue.Read(PresetTemplateStore.ReadWorking(path)["url"]));
        }
        finally { directory.Delete(true); }
    }

    [TestMethod]
    public async Task CatalogIsReadOnlyDerivedAndCorruptCatalogIsBackedUpAndRebuilt()
    {
        var directory = Temp();
        try
        {
            var root = directory.FullName;
            var world = new Workspace(root);
            var preset = world.InitialPreset().Id;
            world.UsePreset(preset);
            string local;
            using (var editor = await Editor.Open(world, Path.Combine(root, "catalog.sqlite")))
            {
                var templateAsset = await editor.OpenAsset("templates/chat.library");
                var document = await Editor.Get(editor, templateAsset, "template");
                document["instructions"] = "Catalog voice.";
                Assert.AreEqual("", (await Editor.Put(editor, templateAsset, "template", document)).GetString("diagnostic"));
                local = AssetUrlValue.Read(world.Config.GetObject("agentTemplates")["chat"]);
                var catalogAsset = await editor.OpenAsset("catalog.library");
                await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(() => Editor.Open(editor, catalogAsset, "readwrite"));
                using (var bridge = editor.Bridge())
                {
                    var read = new LibraryProjectionFixture.Invocation(bridge, catalogAsset);
                    var schema = (await read.Open("readonly"))!.AsObject();
                    Assert.IsTrue(schema.GetObject("stores").ContainsKey("catalog"));
                    Assert.HasCount(1, schema.GetObject("stores"));
                    await read.Begin("catalog");
                    var catalog = (await read.Call("get", new() { ["store"] = "catalog", ["key"] = "root" }))!.AsObject();
                    var urls = catalog.GetArray("templates").Select(AssetUrlValue.Read).ToArray();
                    CollectionAssert.Contains(urls, local);
                    foreach (var role in AgentTemplate.Roles)
                        CollectionAssert.Contains(urls, AgentTemplate.BaseUrl(role));
                    CollectionAssert.DoesNotContain(urls, AgentTemplate.BaseUrl("search"));
                    CollectionAssert.DoesNotContain(urls, AgentTemplate.BaseUrl("plugin"));
                    CollectionAssert.AreEquivalent(new[] { "templates", "backgrounds" }, catalog.Select(pair => pair.Key).ToArray());
                    await read.Call("commit");
                    await read.Call("close");
                }
                var resource = await editor.Skills.LibraryFile(catalogAsset, default);
                Assert.IsNotNull(resource);
                using (var raw = resource.Open())
                    Assert.ThrowsExactly<UnauthorizedAccessException>(() => raw.Image());
            }
            var catalogPath = PresetTemplateStore.CatalogLocation(root, preset);
            Assert.IsTrue(File.Exists(catalogPath));
            var corrupt = "not a sqlite catalog"u8.ToArray();
            File.WriteAllBytes(catalogPath, corrupt);
            var reopened = new Workspace(root);
            reopened.UsePreset(preset);
            using (var editor = await Editor.Open(reopened, Path.Combine(root, "catalog-repair.sqlite")))
            {
                var catalogAsset = await editor.OpenAsset("catalog.library");
                var catalog = await Editor.Get(editor, catalogAsset, "catalog");
                CollectionAssert.Contains(catalog.GetArray("templates").Select(AssetUrlValue.Read).ToArray(), local);
                CollectionAssert.AreEqual(corrupt, File.ReadAllBytes(catalogPath + PresetTemplateStore.CatalogRepairBackupSuffix));
                var rebuilt = File.ReadAllBytes(catalogPath);
                await Editor.Get(editor, catalogAsset, "catalog");
                CollectionAssert.AreEqual(rebuilt, File.ReadAllBytes(catalogPath));
            }
        }
        finally { directory.Delete(true); }
    }

    [TestMethod]
    public async Task DamagedTemplateIsIsolatedBackedUpRepairedAndOtherPresetStaysUsable()
    {
        var directory = Temp();
        try
        {
            var root = directory.FullName;
            var world = new Workspace(root);
            var good = world.InitialPreset().Id;
            world.UsePreset(good);
            using (var editor = await Editor.Open(world, Path.Combine(root, "good.sqlite")))
            {
                var asset = await editor.OpenAsset("templates/chat.library");
                var document = await Editor.Get(editor, asset, "template");
                document["instructions"] = "Good preset voice.";
                Assert.AreEqual("", (await Editor.Put(editor, asset, "template", document)).GetString("diagnostic"));
            }
            var broken = world.CreatePreset("Broken");
            world.UsePreset(broken);
            using (var editor = await Editor.Open(world, Path.Combine(root, "broken.sqlite")))
            {
                var asset = await editor.OpenAsset("templates/chat.library");
                var document = await Editor.Get(editor, asset, "template");
                document["instructions"] = "Broken preset voice.";
                Assert.AreEqual("", (await Editor.Put(editor, asset, "template", document)).GetString("diagnostic"));
            }
            var brokenPath = PresetTemplateStore.Location(root, broken, "chat");
            var corrupt = "not a sqlite template"u8.ToArray();
            File.WriteAllBytes(brokenPath, corrupt);

            var damaged = new Workspace(root);
            Assert.HasCount(2, damaged.Presets());
            damaged.UsePreset(broken);
            Assert.AreNotEqual("Broken preset voice.", damaged.AgentPrompt("chat"));
            var damagedCatalog = PresetTemplateStore.EnsureCatalog(root, broken, damaged.Config, null);
            using (var catalogDb = new LibraryDb(damagedCatalog, false))
            {
                catalogDb.Begin(["catalog"], "readonly");
                Assert.IsNotNull(catalogDb.Get("catalog", "root") as JsonObject);
                catalogDb.Commit();
            }
            CollectionAssert.AreEqual(corrupt, File.ReadAllBytes(brokenPath));

            var unaffected = new Workspace(root);
            unaffected.UsePreset(good);
            Assert.AreEqual("Good preset voice.", unaffected.AgentPrompt("chat"));
            using (var editor = await Editor.Open(unaffected, Path.Combine(root, "good-update.sqlite")))
            {
                var asset = await editor.OpenAsset("templates/chat.library");
                var document = await Editor.Get(editor, asset, "template");
                document["instructions"] = "Good preset voice updated.";
                Assert.AreEqual("", (await Editor.Put(editor, asset, "template", document)).GetString("diagnostic"));
            }
            Assert.AreEqual("Good preset voice updated.", unaffected.AgentPrompt("chat"));

            var repairedWorld = new Workspace(root);
            repairedWorld.UsePreset(broken);
            using (var editor = await Editor.Open(repairedWorld, Path.Combine(root, "broken-repair.sqlite")))
            {
                var asset = await editor.OpenAsset("templates/chat.library");
                var recovered = await Editor.Get(editor, asset, "template");
                CollectionAssert.AreEqual(corrupt, File.ReadAllBytes(brokenPath + PresetTemplateStore.RepairBackupSuffix));
                Assert.AreEqual("chat", recovered.GetString("role"));
                recovered["name"] = "Recovered Chat";
                recovered["instructions"] = "Recovered preset voice.";
                Assert.AreEqual("", (await Editor.Put(editor, asset, "template", recovered)).GetString("diagnostic"));
            }
            Assert.AreEqual("Recovered preset voice.", repairedWorld.AgentPrompt("chat"));
            CollectionAssert.AreEqual(corrupt, File.ReadAllBytes(brokenPath + PresetTemplateStore.RepairBackupSuffix));
        }
        finally { directory.Delete(true); }
    }

    [TestMethod]
    public void LegacyTemplatesMigrateOnceWithFallbackPreserveExistingFilesAndDropRetiredRoles()
    {
        var directory = Temp();
        try
        {
            var root = directory.FullName;
            var workspace = new Workspace(root, seedDefaultPreset: false);
            var id = WorkspaceIds.New();
            var config = Workspace.Default();
            config["id"] = id;
            config["name"] = "Legacy Templates";
            AgentTemplate.Migrate(config);
            var url = AgentTemplate.LocalUrl(id, "chat", AgentTemplate.BaseUrl("chat"));
            config.GetObject("agentTemplates")["chat"] = AssetUrlValue.Write(url);
            config["agentTemplateAssets"] = new JsonObject
            {
                [url] = new JsonObject
                {
                    ["url"] = AssetUrlValue.Write(url), ["role"] = "chat", ["name"] = "Legacy Chat",
                    ["instructions"] = "Legacy chat voice."
                }
            };
            var presetPath = PresetLibrary.Location(root, id);
            var original = LibraryDb.Document("preset", config);
            File.WriteAllBytes(presetPath, original);

            var read = PresetLibrary.Read(root, id);
            Assert.IsFalse(read.ContainsKey("agentTemplateAssets"));
            Assert.AreEqual(url, AssetUrlValue.Read(read.GetObject("agentTemplates")["chat"]));
            CollectionAssert.AreEqual(original, File.ReadAllBytes(presetPath + PresetTemplateStore.PresetMigrationBackupSuffix));
            var templatePath = PresetTemplateStore.Location(root, id, "chat");
            Assert.IsTrue(File.Exists(templatePath));
            Assert.AreEqual("Legacy chat voice.", PresetTemplateStore.ReadWorking(templatePath).GetString("instructions"));
            Assert.AreEqual("Legacy chat voice.", PresetTemplateStore.ReadRunnable(templatePath).GetString("instructions"));
            Assert.AreEqual(url, AssetUrlValue.Read(PresetTemplateStore.ReadRunnable(templatePath)["url"]));

            var working = PresetTemplateStore.ReadWorking(templatePath);
            working["name"] = "Edited Chat";
            working["instructions"] = "Edited after migration.";
            PresetTemplateStore.SetBoth(templatePath, working, working);
            var fileBytes = File.ReadAllBytes(templatePath);
            CollectionAssert.AreEqual(original, File.ReadAllBytes(presetPath + PresetTemplateStore.PresetMigrationBackupSuffix));
            _ = PresetLibrary.Read(root, id);
            CollectionAssert.AreEqual(fileBytes, File.ReadAllBytes(templatePath));
            workspace.UsePreset(id);
            Assert.AreEqual("Edited after migration.", workspace.AgentPrompt("chat"));
            Assert.IsFalse(workspace.Config.ContainsKey("agentTemplateAssets"));
            CollectionAssert.AreEqual(fileBytes, File.ReadAllBytes(templatePath));

            // Interrupted legacy migration: an existing template file must win
            // over the embedded fallback and remain untouched on repeated read.
            var second = WorkspaceIds.New();
            var secondConfig = Workspace.Default();
            secondConfig["id"] = second;
            secondConfig["name"] = "Interrupted Legacy";
            AgentTemplate.Migrate(secondConfig);
            var secondUrl = AgentTemplate.LocalUrl(second, "chat", AgentTemplate.BaseUrl("chat"));
            secondConfig.GetObject("agentTemplates")["chat"] = AssetUrlValue.Write(secondUrl);
            secondConfig["agentTemplateAssets"] = new JsonObject
            {
                [secondUrl] = new JsonObject
                {
                    ["url"] = AssetUrlValue.Write(secondUrl), ["role"] = "chat", ["name"] = "Old Embedded",
                    ["instructions"] = "Old embedded instructions."
                }
            };
            var secondPath = PresetLibrary.Location(root, second);
            var secondOriginal = LibraryDb.Document("preset", secondConfig);
            File.WriteAllBytes(secondPath, secondOriginal);
            var existingPath = PresetTemplateStore.Location(root, second, "chat");
            var existing = new JsonObject
            {
                ["url"] = AssetUrlValue.Write(secondUrl), ["role"] = "chat", ["name"] = "Existing Working",
                ["instructions"] = "Existing working instructions."
            };
            PresetTemplateStore.WriteNew(existingPath, (JsonObject)existing.DeepClone(), (JsonObject)existing.DeepClone());
            var existingBytes = File.ReadAllBytes(existingPath);
            var secondRead = PresetLibrary.Read(root, second);
            Assert.IsFalse(secondRead.ContainsKey("agentTemplateAssets"));
            CollectionAssert.AreEqual(secondOriginal, File.ReadAllBytes(secondPath + PresetTemplateStore.PresetMigrationBackupSuffix));
            CollectionAssert.AreEqual(existingBytes, File.ReadAllBytes(existingPath));
            Assert.AreEqual("Existing working instructions.", PresetTemplateStore.ReadRunnable(existingPath).GetString("instructions"));
            _ = PresetLibrary.Read(root, second);
            CollectionAssert.AreEqual(existingBytes, File.ReadAllBytes(existingPath));
        }
        finally { directory.Delete(true); }
    }

    [TestMethod]
    public async Task RetiredRoleLegacyTemplateDoesNotRestoreRoleOrTemplateFile()
    {
        var directory = Temp();
        try
        {
            var root = directory.FullName;
            _ = new Workspace(root, seedDefaultPreset: false);
            var id = WorkspaceIds.New();
            var config = Workspace.Default();
            config["id"] = id;
            config["name"] = "Retired Legacy";
            AgentTemplate.Migrate(config);
            var searchUrl = AgentTemplate.BaseUrl("search");
            config.GetObject("agentTemplates")["search"] = AssetUrlValue.Write(searchUrl);
            config["agentTemplateAssets"] = new JsonObject
            {
                [searchUrl] = new JsonObject
                {
                    ["url"] = AssetUrlValue.Write(searchUrl), ["role"] = "search",
                    ["name"] = "Legacy Search", ["instructions"] = "Retired instructions."
                }
            };
            var path = PresetLibrary.Location(root, id);
            var original = LibraryDb.Document("preset", config);
            File.WriteAllBytes(path, original);
            var read = PresetLibrary.Read(root, id);
            Assert.IsFalse(read.ContainsKey("agentTemplateAssets"));
            Assert.IsFalse(read.GetObject("agentTemplates").ContainsKey("search"));
            Assert.IsFalse(AgentTemplate.Roles.Contains("search"));
            Assert.IsFalse(File.Exists(Path.Combine(PresetTemplateStore.Directory(root, id), "search.library")));
            Assert.ThrowsExactly<ArgumentException>(() => PresetTemplateStore.Location(root, id, "search"));
            await Assert.ThrowsExactlyAsync<ArgumentException>(() =>
                AgentTemplate.Resolve(searchUrl, new Workspace(root, false), read, null, default));
            CollectionAssert.AreEqual(original, File.ReadAllBytes(path + ".before-search-migration"));
        }
        finally { directory.Delete(true); }
    }

    [TestMethod]
    public void LegacyTemplateStructureMigratesWithExactFallbackCopy()
    {
        var directory = Temp();
        try
        {
            var root = directory.FullName;
            var id = WorkspaceIds.New();
            var path = PresetTemplateStore.Location(root, id, "chat");
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var document = new JsonObject
            {
                ["url"] = AssetUrlValue.Write(AgentTemplate.BaseUrl("chat")), ["role"] = "chat",
                ["name"] = "Legacy file", ["instructions"] = "Legacy structure."
            };
            var original = LibraryDb.Document("template", document);
            File.WriteAllBytes(path, original);
            PresetTemplateStore.EnsureStructure(path);
            var backup = path + PresetTemplateStore.EditingBackupSuffix;
            CollectionAssert.AreEqual(original, File.ReadAllBytes(backup));
            var (working, runnable, hasRunnable) = PresetTemplateStore.ReadState(path);
            Assert.IsTrue(hasRunnable);
            Assert.IsTrue(JsonNode.DeepEquals(document, working));
            Assert.IsTrue(JsonNode.DeepEquals(document, runnable));
            var migrated = File.ReadAllBytes(path);
            PresetTemplateStore.EnsureStructure(path);
            CollectionAssert.AreEqual(migrated, File.ReadAllBytes(path));
            CollectionAssert.AreEqual(original, File.ReadAllBytes(backup));
        }
        finally { directory.Delete(true); }
    }

    [TestMethod]
    public async Task TemplateArchiveAndBranchUseJsonTicketsRemapIdentityAndRejectDamage()
    {
        var directory = Temp();
        try
        {
            var parent = directory.FullName;
            var sourceRoot = Path.Combine(parent, "source");
            var targetRoot = Path.Combine(parent, "target");
            var source = new Workspace(sourceRoot);
            var preset = source.InitialPreset().Id;
            source.UsePreset(preset);
            using (var editor = await Editor.Open(source, Path.Combine(sourceRoot, "archive-source.sqlite")))
            {
                var asset = await editor.OpenAsset("templates/chat.library");
                var document = await Editor.Get(editor, asset, "template");
                document["name"] = "Archive Chat";
                document["instructions"] = "Archive voice.";
                Assert.AreEqual("", (await Editor.Put(editor, asset, "template", document)).GetString("diagnostic"));
            }
            var localSource = AssetUrlValue.Read(source.Config.GetObject("agentTemplates")["chat"]);
            var archive = Path.Combine(parent, "preset.minirp-preset");
            var target = new Workspace(targetRoot, seedDefaultPreset: false);
            await using (var runtime = Runtime(target))
            {
                await new WorkspaceTransfer(source, runtime).Export("preset", preset, "", "", archive, default);
                using (var zip = ZipFile.OpenRead(archive))
                {
                    var ticketEntry = zip.GetEntry($"preset_sessions/{preset}/templates/chat.json");
                    Assert.IsNotNull(ticketEntry);
                    Assert.IsNull(zip.GetEntry($"preset_sessions/{preset}/templates/chat.library"));
                    using var reader = new StreamReader(ticketEntry.Open());
                    var ticket = JsonValues.ParseObject(reader.ReadToEnd());
                    Assert.AreEqual("Archive Chat", ticket.GetObject("working").GetString("name"));
                    Assert.AreEqual("Archive voice.", ticket.GetObject("runnable").GetString("instructions"));
                }
                await new WorkspaceTransfer(target, runtime).Import("preset", archive, default);
            }
            target.UsePreset(preset);
            Assert.AreEqual("Archive voice.", target.AgentPrompt("chat"));
            Assert.AreEqual(localSource, AssetUrlValue.Read(target.Config.GetObject("agentTemplates")["chat"]));
            var importedPath = PresetTemplateStore.Location(targetRoot, preset, "chat");
            Assert.AreEqual("Archive voice.", PresetTemplateStore.ReadRunnable(importedPath).GetString("instructions"));
            Assert.AreEqual("Archive voice.", PresetTemplateStore.ReadWorking(importedPath).GetString("instructions"));

            var version = JsonValues.NewId();
            var versionRoot = ConversationVersions.VersionRoot(source, version);
            Directory.CreateDirectory(versionRoot);
            using (var db = new MemoryDb(Path.Combine(versionRoot, "preset.sqlite"))) db.Write("fixture", "branch");
            var snapshot = PresetTemplateStore.CaptureRunnables(sourceRoot, preset, source.Config);
            Assert.AreEqual("Archive voice.", snapshot.GetObject("chat").GetString("instructions"));
            ConversationStorage.WriteWorld(Path.Combine(versionRoot, "preset-templates.json"), JsonValues.Serialize(snapshot));
            var branch = WorkspaceIds.New();
            var fork = (JsonObject)source.Config.DeepClone();
            fork["id"] = branch;
            fork["name"] = "Template Branch";
            await WorkspaceTransfer.PublishPresetFork(source, versionRoot, fork, new JsonArray(), null, default);
            var branched = new Workspace(sourceRoot);
            branched.UsePreset(branch);
            Assert.AreEqual("Archive voice.", branched.AgentPrompt("chat"));
            var branchUrl = AssetUrlValue.Read(branched.Config.GetObject("agentTemplates")["chat"]);
            Assert.AreNotEqual(localSource, branchUrl);
            StringAssert.StartsWith(branchUrl, AgentTemplate.Preset + "agent-" + branch.Replace("-", "") + "-");
            var branchPath = PresetTemplateStore.Location(sourceRoot, branch, "chat");
            Assert.AreEqual("Archive voice.", PresetTemplateStore.ReadRunnable(branchPath).GetString("instructions"));
            Assert.AreEqual(branchUrl, AssetUrlValue.Read(PresetTemplateStore.ReadRunnable(branchPath)["url"]));
            Assert.AreEqual("Archive voice.", source.AgentPrompt("chat"));
            Assert.AreEqual(localSource, AssetUrlValue.Read(source.Config.GetObject("agentTemplates")["chat"]));

            var damaged = Path.Combine(parent, "damaged.minirp-preset");
            File.Copy(archive, damaged);
            using (var zip = ZipFile.Open(damaged, ZipArchiveMode.Update))
            {
                var path = $"preset_sessions/{preset}/templates/chat.json";
                zip.GetEntry(path)!.Delete();
                using var writer = new StreamWriter(zip.CreateEntry(path).Open());
                writer.Write(new JsonObject
                {
                    ["working"] = new JsonObject
                    {
                        ["url"] = AssetUrlValue.Write(localSource), ["role"] = "world",
                        ["name"] = "Wrong role", ["instructions"] = "Invalid ticket."
                    },
                    ["runnable"] = new JsonObject
                    {
                        ["url"] = AssetUrlValue.Write(localSource), ["role"] = "chat",
                        ["name"] = "Archive Chat", ["instructions"] = "Archive voice."
                    }
                }.ToJsonString());
            }
            var rejected = new Workspace(Path.Combine(parent, "rejected"), seedDefaultPreset: false);
            await using (var runtime = Runtime(rejected))
                await Assert.ThrowsExactlyAsync<InvalidDataException>(() =>
                    new WorkspaceTransfer(rejected, runtime).Import("preset", damaged, default));
            Assert.HasCount(0, rejected.Presets());
        }
        finally { directory.Delete(true); }
    }
}
