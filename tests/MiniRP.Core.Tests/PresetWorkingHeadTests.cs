using System.Text.Json.Nodes;

namespace MiniRP.Core.Tests;

[TestClass]
public sealed class PresetWorkingHeadTests
{
    [TestMethod]
    public async Task SavedInvalidWorkReopensWithoutReplacingRunnablePresetAndCanBeRepaired()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var world = new Workspace(root.FullName);
            var preset = world.InitialPreset().Id;
            world.UsePreset(preset);
            var live = world.Config.GetString("name");
            var model = new ModelClient(new HostPort(_ => throw new AssertFailedException()),
                () => new("fixture", "Fixture", "openai", ProviderEndpoint.Parse("https://fixture.invalid")!, "", "fixture"));
            var path = Path.Combine(root.FullName, "editor.sqlite");
            async Task Edit(bool repair)
            {
                using var session = TestAgentSession.Open("preset", path, model, _ => { });
                var doc = world.Config.DeepClone().AsObject();
                using var mount = new PresetContainer(world, session, null, doc);
                await mount.OpenEditingHead(default);
                var skills = new AgentSkill.Turn([mount.Editing()]);
                var container = await skills.ManagedFile("getContainer", new(), default);
                var file = await skills.ManagedFile("getFile", new() { ["container"] = container, ["path"] = "preset.library" }, default);
                var asset = JsonValues.GetText(await skills.ManagedFile("open", new() { ["file"] = file }, default));
                using var bridge = new AgentLibraryBridge(async (url, ct) =>
                    await skills.LibraryFile(url, ct) ?? throw new AssertFailedException());
                var scoped = new LibraryProjectionFixture.Invocation(bridge, asset);
                var schema = await scoped.Open("readwrite");
                Assert.AreEqual(repair, schema.GetString("diagnostic").Length > 0);
                await scoped.Begin("preset");
                var entry = (await scoped.Call("get", new() { ["store"] = "preset", ["key"] = "root" }))!.AsObject();
                if (repair)
                {
                    Assert.AreEqual("Unpublished work", entry.GetString("subtitle"));
                    Assert.AreEqual("Independent change", entry.GetString("phase"));
                    entry["name"] = "Repaired";
                }
                else
                {
                    entry["name"] = "";
                    entry["subtitle"] = "Unpublished work";
                }
                await scoped.Call("put", new() { ["store"] = "preset", ["key"] = "root", ["value"] = entry });
                var committed = await scoped.Call("commit");
                Assert.AreEqual(!repair, committed.GetString("diagnostic").Length > 0);
                await scoped.Call("close");
            }
            await Edit(false);
            Assert.AreEqual(live, world.Config.GetString("name"));
            Assert.AreNotEqual("Unpublished work", world.Config.GetString("subtitle"));
            var current = world.Config.DeepClone().AsObject();
            current["phase"] = "Independent change";
            world.CommitConfig(current);
            world = new Workspace(root.FullName);
            world.UsePreset(preset);
            await Edit(true);
            Assert.AreEqual("Repaired", world.Config.GetString("name"));
            Assert.AreEqual("Unpublished work", world.Config.GetString("subtitle"));
            Assert.AreEqual("Independent change", world.Config.GetString("phase"));
        }
        finally { root.Delete(true); }
    }
}
