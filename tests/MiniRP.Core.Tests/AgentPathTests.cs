using System.Text.Json.Nodes;

namespace MiniRP.Core.Tests;

[TestClass]
public sealed class AgentPathTests
{
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task DraftPathsInspectAndRenameOnlyWithinTheirOwner(bool legacyWorker)
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            var root = folder.FullName;
            await using var runtime = new PluginRuntime(root, new HostPort(_ => { }), _ => { },
                (_, _, _, _, _) => throw new InvalidOperationException());
            runtime.Load();
            var preset = WorkspaceIds.New();
            using var db = new MemoryDb(Path.Combine(root, "drafts.sqlite"));
            var assets = new AgentAssets(runtime, db, Path.Combine(root, "attachments"), () => new() { ["preset"] = preset, ["agent"] = "preset" });
            var id = legacyWorker ? JsonValues.NewId() : WorkspaceIds.New();
            using var draft = assets.BindProject(Path.Combine(root, id), id, preset, "Fixture");
            var container = await draft.Execute("getContainer", new(), default);
            var containerUrl = SkillUrlValue.Read(GuestResourceUrls.WriteResult("storage.getContainerAssetURL", container), "container");
            Assert.IsTrue(WorkspaceIds.IsValid(PluginUrls.Route(containerUrl, "containers")));
            if (!legacyWorker) Assert.AreEqual("minirp://containers/" + id, containerUrl);
            var rootPath = await draft.Execute("getDirectory", new() { ["container"] = container!.DeepClone(), ["path"] = "" }, default);
            Assert.AreEqual(JsonValues.GetText(rootPath), SkillUrlValue.Read(GuestResourceUrls.WriteResult("containerFS.directory", rootPath), "path"));
            Assert.AreEqual("directory", (await draft.Execute("stat", new() { ["file"] = rootPath }, default)).GetString("kind"));
            var file = await draft.Execute("getFile", new() { ["container"] = container.DeepClone(), ["path"] = "src/first.ts", ["create"] = true }, default);
            Assert.AreEqual(JsonValues.GetText(file), SkillUrlValue.Read(GuestResourceUrls.WriteResult("containerFS.file", file), "path"));
            var parent = await draft.Execute("getDirectory", new() { ["container"] = container.DeepClone(), ["path"] = "src" }, default);
            Assert.AreEqual("directory", (await draft.Execute("stat", new() { ["file"] = parent }, default)).GetString("kind"));
            var opened = await draft.Execute("open", new() { ["file"] = file!.DeepClone() }, default);
            await Assert.ThrowsExactlyAsync<IOException>(() => draft.Execute("rename", new() { ["file"] = file.DeepClone(), ["newName"] = "second.ts" }, default));
            await draft.Execute("close", new() { ["url"] = opened }, default);
            var renamed = await draft.Execute("rename", new() { ["file"] = file.DeepClone(), ["newName"] = "second.ts" }, default);
            Assert.AreEqual("src/second.ts", (await draft.Execute("stat", new() { ["file"] = renamed }, default)).GetString("path"));
            var moved = await draft.Execute("move", new() { ["file"] = renamed!.DeepClone(), ["path"] = "other/second.ts" }, default);
            Assert.AreEqual("other/second.ts", (await draft.Execute("stat", new() { ["file"] = moved }, default)).GetString("path"));
            await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(() => draft.Execute("move", new() { ["file"] = rootPath!.DeepClone(), ["path"] = "outside" }, default));
            await Assert.ThrowsExactlyAsync<FileNotFoundException>(() => draft.Execute("stat", new() { ["file"] = file.DeepClone() }, default));
            await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(() => draft.Execute("stat", new() { ["file"] = "minirp://files/other/file" }, default));
        }
        finally { folder.Delete(true); }
    }

    [TestMethod]
    public async Task PresetPathsExposeFixedDirectoriesWithoutAllowingRename()
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            var world = new Workspace(folder.FullName);
            world.UsePreset(world.InitialPreset().Id);
            var document = (JsonObject)world.Config.DeepClone();
            document["subtitle"] = "Original fixture subtitle";
            using var mount = new PresetContainer(world, null, null, document);
            var tools = new AgentSkill.Turn([mount.Editing()]);
            var container = await tools.ManagedFile("getContainer", new(), default);
            var root = await tools.ManagedFile("getDirectory", new() { ["container"] = container!.DeepClone(), ["path"] = "" }, default);
            Assert.AreEqual("directory", (await tools.ManagedFile("stat", new() { ["file"] = root }, default)).GetString("kind"));
            var file = await tools.ManagedFile("getFile", new() { ["container"] = container.DeepClone(), ["path"] = "preset.library" }, default);
            Assert.AreEqual("file", (await tools.ManagedFile("stat", new() { ["file"] = file!.DeepClone() }, default)).GetString("kind"));
            await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(() => tools.ManagedFile("rename", new() { ["file"] = file.DeepClone(), ["newName"] = "other" }, default));
            Assert.IsFalse(tools.Offers("getContainer"));
            Assert.IsFalse(tools.Offers("open", "containerFS"));
            await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(() =>
                tools.ManagedFile("getContainer", new(), default, BuiltInSkillIds.PluginDev));
            string readOnly;
            await using (var first = new AgentFileBridge(tools))
                readOnly = JsonValues.GetText(await first.Call("containerFS.open",
                    new() { ["url"] = file.DeepClone(), ["access"] = new JsonArray("read") }, default));
            await using (var later = new AgentFileBridge(tools))
            {
                later.Require(readOnly, ResourceAccess.Read);
                Assert.ThrowsExactly<UnauthorizedAccessException>(() => later.Require(readOnly, ResourceAccess.Write));
                await later.Call("containerFS.close", new() { ["url"] = readOnly }, default);
            }
            await using (var afterClose = new AgentFileBridge(tools))
                Assert.ThrowsExactly<UnauthorizedAccessException>(() => afterClose.Require(readOnly, ResourceAccess.Read));
            var asset = await tools.ManagedFile("open", new() { ["file"] = file.DeepClone() }, default);
            Assert.IsNull(await tools.RipgrepFile(new() { ["asset"] = "minirp://assets/other/file", ["pattern"] = "fixture" }, false, default));
            await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(() => tools.RipgrepFile(
                new() { ["asset"] = "minirp://assets/minirp.preset/file-" + WorkspaceIds.New(), ["pattern"] = "fixture" }, false, default));
            var search = await tools.RipgrepFile(new() { ["asset"] = asset!.DeepClone(), ["pattern"] = "Original fixture subtitle" }, false, default);
            Assert.AreEqual(1, search.GetInt32("total"));
            var hit = search.GetArray("matches").Single();
            var edit = new JsonObject { ["asset"] = asset.DeepClone(), ["edits"] = new JsonArray(new JsonObject {
                ["store"] = "preset", ["key"] = "root", ["pointer"] = "/subtitle", ["version"] = hit.GetString("version"),
                ["find"] = "Original fixture subtitle", ["replace"] = "Updated fixture subtitle" }) };
            var preview = edit.DeepClone().AsObject();
            preview["dryRun"] = true;
            Assert.AreEqual(1, (await tools.RipgrepFile(preview, true, default)).GetInt32("changes"));
            Assert.AreEqual("Original fixture subtitle", document.GetString("subtitle"));
            var stale = await tools.LibraryFile(JsonValues.GetText(asset), default);
            Assert.IsNotNull(stale);
            Assert.IsEmpty(stale.Image);
            Assert.IsNotNull(stale.Connect);
            Assert.AreEqual(1, (await tools.RipgrepFile(edit, true, default)).GetInt32("changes"));
            await Assert.ThrowsExactlyAsync<IOException>(() => stale.Ripgrep(edit, true, default));
            Assert.AreEqual("Updated fixture subtitle", document.GetString("subtitle"));
            await Assert.ThrowsExactlyAsync<IOException>(() => tools.RipgrepFile(edit, true, default));
            await tools.ManagedFile("close", new() { ["url"] = asset.DeepClone() }, default);
            await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(() => tools.RipgrepFile(new() { ["asset"] = asset.DeepClone(), ["pattern"] = "fixture" }, false, default));
            var catalog = await tools.ManagedFile("getFile", new() { ["container"] = container.DeepClone(), ["path"] = "catalog.library" }, default);
            var catalogAsset = await tools.ManagedFile("open", new() { ["file"] = catalog }, default);
            await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(() => tools.RipgrepFile(new() { ["asset"] = catalogAsset, ["edits"] = new JsonArray() }, true, default));
            await tools.ManagedFile("close", new() { ["url"] = catalogAsset!.DeepClone() }, default);
            var templateFile = await tools.ManagedFile("getFile", new() { ["container"] = container.DeepClone(), ["path"] = "templates/chat.library" }, default);
            var templateAsset = await tools.ManagedFile("open", new() { ["file"] = templateFile }, default);
            var invalid = new JsonObject { ["asset"] = templateAsset!.DeepClone(), ["edits"] = new JsonArray(new JsonObject {
                ["store"] = "template", ["key"] = "root", ["pointer"] = "/role", ["find"] = "chat", ["replace"] = "world" }) };
            await Assert.ThrowsAsync<Exception>(() => tools.RipgrepFile(invalid, true, default));
            var role = await tools.RipgrepFile(new() { ["asset"] = templateAsset.DeepClone(), ["pattern"] = "chat" }, false, default);
            Assert.IsTrue(role.GetArray("matches").Any(match => match.GetString("pointer") == "/role"));
        }
        finally { folder.Delete(true); }
    }
}
