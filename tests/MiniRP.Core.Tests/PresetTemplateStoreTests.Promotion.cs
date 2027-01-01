using System.IO.Compression;
using System.Text.Json.Nodes;

namespace MiniRP.Core.Tests;

public sealed partial class PresetTemplateStoreTests
{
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
                    var document = (await edit.ReadOne("template", "root"))!.AsObject();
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
                    var document = (await edit.ReadOne("template", "root"))!.AsObject();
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
                var document = (await edit.ReadOne("template", "root"))!.AsObject();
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
}
