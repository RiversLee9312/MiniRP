using System.IO.Compression;
using System.Text.Json.Nodes;

namespace MiniRP.Core.Tests;

[TestClass]
public sealed partial class PresetTemplateStoreTests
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
            var value = (await call.ReadOne(store, key))!.AsObject();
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
                    var document = (await edit.ReadOne("template", "root"))!.AsObject();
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
                    var document = (await edit.ReadOne("template", "root"))!.AsObject();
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
                var document = (await attempt.ReadOne("template", "root"))!.AsObject();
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
                var document = (await attempt.ReadOne("template", "root"))!.AsObject();
                document.Remove("role");
                await attempt.Call("put", new() { ["store"] = "template", ["key"] = "root", ["value"] = document.DeepClone() });
                var kept = (await attempt.ReadOne("template", "root"))!.AsObject();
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
                try { await attempt.ReadOne("runnable", "root"); }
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
                    var catalog = (await read.ReadOne("catalog", "root"))!.AsObject();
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
}
