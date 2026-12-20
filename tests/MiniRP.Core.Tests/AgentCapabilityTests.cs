using MiniRP.Desktop;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json.Nodes;

namespace MiniRP.Core.Tests;

[TestClass]
public sealed class AgentCapabilityTests
{
    [TestMethod]
    public async Task OpenAssetStreamStopsWhenItsSessionGrantIsRemoved()
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            await using var runtime = new PluginRuntime(directory.FullName, new HostPort(_ => { }), _ => { },
                (_, _, _, _, _) => throw new InvalidOperationException());
            runtime.Load();
            using var db = new MemoryDb(":memory:");
            var assets = new AgentAssets(runtime, db, Path.Combine(directory.FullName, "attachments"), () => new());
            var created = await assets.Files.CreateFile(new() { ["name"] = "fixture.txt", ["text"] = new string('x', 140000) }, default);
            var url = created.GetString("url");
            var skill = new AgentSkill("Assets", "Fixture", new(), (_, _, _) => throw new InvalidOperationException(), Required: true)
                { FileAssets = assets, OwnFiles = true };
            var turn = new AgentSkill.Turn([skill]);
            await using var bridge = new AgentFileBridge(turn);
            var opened = await bridge.Call("assets.open", new() { ["url"] = url }, default);
            var handle = opened.GetString("handle");
            Assert.IsNotNull(await bridge.Call("assets.pull", new() { ["handle"] = handle }, default));
            assets.Files.Remove(url);
            await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(() => bridge.Call("assets.pull", new() { ["handle"] = handle }, default));
            await Assert.ThrowsExactlyAsync<IOException>(() => bridge.Call("assets.pull", new() { ["handle"] = handle }, default));
        }
        finally { directory.Delete(true); }
    }

    [TestMethod]
    public async Task GeneratedCurlKeepsHostProtocolAndReturnsTypedResult()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            HostPort? port = null;
            port = new(request =>
            {
                Assert.AreEqual("curl_download", request.GetString("kind"));
                Assert.AreEqual("curl", request.GetString("tool"));
                CollectionAssert.AreEqual(new[] { "--version" }, request.GetArray("args").Select(item => JsonValues.GetText(item)).ToArray());
                File.WriteAllText(Path.Combine(root.FullName, "curl-runs", request.GetString("run"), "stdout"), "fixture");
                port!.Reply(new() { ["id"] = request.GetString("id"), ["result"] = new JsonObject { ["exit_code"] = 0, ["stderr"] = "" } });
            });
            var commands = new AgentAssetCommand(port, root.FullName, _ => throw new UnauthorizedAccessException(),
                _ => throw new UnauthorizedAccessException(), (_, _, _) => Task.FromResult("minirp://assets/minirp.agent/" + WorkspaceIds.New()));
            var turn = new AgentSkill.Turn([commands.Curl("chat")], ["Curl"]);
            var result = await turn.Invoke("run", new() { ["args"] = new JsonArray("--version") }, default, "Curl");
            Assert.IsNotNull(result);
            Assert.AreEqual(0, result.GetInt32("exitCode", -1));
            Assert.StartsWith("minirp://assets/", AssetUrlValue.Read(result["assetUrl"]));
            Assert.AreEqual(7, result.GetInt32("bytes"));
        }
        finally { root.Delete(true); }
    }

    [TestMethod]
    public async Task CodeModeWorkspaceUsesIsolatedHandlesAndDiscardsCancelledUploads()
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            await using var runtime = new PluginRuntime(dir.FullName, new HostPort(_ => { }), _ => { },
                (_, _, _, _, _) => throw new InvalidOperationException());
            runtime.Load();
            using var db = new MemoryDb(":memory:");
            var assets = new AgentAssets(runtime, db, dir.FullName, () => new());
            byte[] contents = [1, 2];
            var guest = new AgentWorkspace((_, _) => throw new AssertFailedException(), async (request, staging, token) =>
            {
                Assert.AreEqual("filesystem", request.GetString("op"));
                Assert.AreEqual("test.bin", request.GetString("path"));
                switch (request.GetString("method"))
                {
                    case "file": break;
                    case "read": await File.WriteAllBytesAsync(staging!, contents, token); break;
                    case "write":
                        Assert.AreEqual("1", request.GetString("version"));
                        contents = await File.ReadAllBytesAsync(staging!, token);
                        break;
                    default: Assert.Fail(); break;
                }
                return new JsonObject { ["version"] = "1" };
            });
            AgentSkill Skill(string name) => new(name, name, new(), (_, _, _) => throw new AssertFailedException(), Required:true)
            {
                FileAssets = name == "Assets" ? assets : null,
                LinuxFiles = name == "Workspace" ? guest : null
            };
            var enabled = new AgentSkill.Turn([Skill("Assets"), Skill("Workspace")]);
            await using var first = new AgentFileBridge(enabled);
            await using var second = new AgentFileBridge(enabled);
            Assert.ThrowsExactly<UnauthorizedAccessException>(() => first.Root("session"));
            var root = first.Root("workspace");
            var file = JsonValues.GetText(await first.Call("containerFS.file", new() { ["url"] = root, ["path"] = "test.bin" }, default));
            var args = new JsonObject { ["url"] = file, ["access"] = new JsonArray("read", "write") };
            var url = JsonValues.GetText(await first.Call("containerFS.open", args, default));
            await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(() => second.Call("containerFS.open", args, default));
            var write = new JsonObject { ["url"] = url, ["base64"] = "AAH/" };
            await first.Call("assets.writeStart", write, default);
            await first.Call("assets.writeChunk", write, default);
            await Assert.ThrowsAsync<OperationCanceledException>(() => first.Call("assets.writeCommit", write, new(true)));
            await first.Call("assets.writeAbort", write, default);
            CollectionAssert.AreEqual(new byte[] { 1, 2 }, contents);
            await first.Call("assets.writeStart", write, default);
            await first.Call("assets.writeChunk", write, default);
            await first.Call("assets.writeCommit", write, default);
            CollectionAssert.AreEqual(new byte[] { 0, 1, 255 }, contents);
            await first.Call("containerFS.close", write, default);
            await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(() => first.Call("assets.writeStart", write, default));
        }
        finally { dir.Delete(true); }
    }

    [TestMethod]
    public async Task LegacyDraftCanBeRepairedBeforeBuildingAndKeepsItsOwner()
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var root = directory.FullName;
            await using var runtime = new PluginRuntime(root, new HostPort(_ => { }), _ => { },
                (_, _, _, _, _) => throw new InvalidOperationException());
            runtime.Load();
            var preset = WorkspaceIds.Preset("legacy-owner");
            using var db = new MemoryDb(Path.Combine(root, "preset.sqlite"));
            foreach (var input in new[] { "{", "null", "[]", """{"x":1,"x":2}""", """{"presetId":"legacy-owner"}""" })
            {
                var id = WorkspaceIds.New();
                var path = Path.Combine(root, id);
                var file = Path.Combine(path, "source", "manifest.json");
                AtomicFile.Write(file, input);
                var assets = new AgentAssets(runtime, db, Path.Combine(root, "attachments"),
                    () => new() { ["preset"] = preset, ["agent"] = "plugin" });
                using var draft = assets.BindProject(path, id, preset, "Fixture");
                var container = await draft.Execute("getContainer", new(), default);
                var list = await draft.Execute("entries", new() { ["container"] = container }, default);
                var entry = list.GetArray("files").Single();
                var output = Path.Combine(path, "build");
                if (input.Contains("legacy-owner", StringComparison.Ordinal))
                {
                    Assert.AreEqual("manifest.library", entry.GetString("path"));
                    await draft.Stage(output, default);
                    Assert.AreEqual(preset, LibraryDb.ReadDocument("manifest",
                        File.ReadAllBytes(Path.Combine(output, "manifest.library"))).GetString("presetId"));
                }
                else
                {
                    Assert.AreEqual("manifest.json", entry.GetString("path"));
                    await Assert.ThrowsExactlyAsync<InvalidDataException>(() => draft.Stage(output, default));
                    await draft.Execute("remove", new() { ["file"] = entry.GetString("file") }, default);
                }
                Assert.AreEqual(input, AtomicFile.Read(file));
            }
        }
        finally { directory.Delete(true); }
    }

    [TestMethod]
    public async Task LegacyPluginAssetsJoinOnlyTheirOwnPresetAndDeletedAssetsStayDeleted()
    {
        var root = Directory.CreateTempSubdirectory("minirp-preset-assets-").FullName;
        try
        {
            var port = new HostPort(_ => { });
            await using var runtime = new PluginRuntime(root, port, _ => { },
                (_, _, _, _, _) => throw new InvalidOperationException());
            runtime.Load();
            var preset = WorkspaceIds.New();
            var workers = SessionFiles.PluginDirectory(root, preset);
            var directory = Path.Combine(root, "attachments");
            using var legacy = new MemoryDb(Path.Combine(workers, WorkspaceIds.New(), "session.sqlite"));
            var old = new AgentAssets(runtime, legacy, directory, () => new() { ["preset"] = preset, ["agent"] = "plugin" });
            var environment = new JsonObject { ["preset"] = preset };
            var oldTools = new AgentSkill.Turn(runtime.Skills("plugin", environment, assets: old, manageAssets: true), ["asset_storage"]);
            var created = await oldTools.Files("Assets").FileAssets!.Files.CreateFile(new() { ["name"] = "existing.txt", ["text"] = "Existing" },
                CancellationToken.None);
            var url = created.GetString("url");

            using var primary = new MemoryDb(SessionFiles.PresetDatabase(SessionFiles.PresetDirectory(root, preset)));
            using var shared = MemoryDb.OpenScratch(primary.Path);
            var parent = new AgentAssets(runtime, primary, directory, () => new() { ["preset"] = preset, ["agent"] = "preset" });
            var worker = new AgentAssets(runtime, shared, directory, () => new() { ["preset"] = preset, ["agent"] = "plugin" });
            using var unrelated = new MemoryDb(":memory:");
            var other = new AgentAssets(runtime, unrelated, directory, () => new() { ["preset"] = WorkspaceIds.New() });

            AgentAssets.ImportPluginGrants(primary, workers);
            Assert.AreEqual(8L, parent.Open(url, new()).Length);
            Assert.AreEqual(8L, worker.Open(url, new()).Length);
            Assert.ThrowsExactly<UnauthorizedAccessException>(() => other.Open(url, new()));

            var currentTools = new AgentSkill.Turn(runtime.Skills("plugin", environment, assets: worker, manageAssets: true), ["Assets"]);
            currentTools.Files("Assets").FileAssets!.Files.Remove(url);
            AgentAssets.ImportPluginGrants(primary, workers);
            Assert.ThrowsExactly<UnauthorizedAccessException>(() => parent.Open(url, new()));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [TestMethod]
    public async Task DraftAliasesHaveIndependentLifetimesAndGateBuilds()
    {
        var root = Directory.CreateTempSubdirectory("minirp-draft-assets-").FullName;
        try
        {
            var port = new HostPort(_ => { });
            await using var runtime = new PluginRuntime(root, port, _ => { },
                (_, _, _, _, _) => throw new InvalidOperationException());
            runtime.Load();
            var preset = WorkspaceIds.New();
            using var db = new MemoryDb(Path.Combine(root, "preset.sqlite"));
            using var connection = MemoryDb.OpenScratch(db.Path);
            var directory = Path.Combine(root, "attachments");
            var parent = new AgentAssets(runtime, db, directory, () => new() { ["preset"] = preset, ["agent"] = "preset" },
                protectDraftAssets: true);
            var worker = new AgentAssets(runtime, connection, directory, () => new() { ["preset"] = preset, ["agent"] = "plugin" });
            var parentTools = new AgentSkill.Turn(runtime.Skills("preset", new() { ["preset"] = preset },
                assets: parent, manageAssets: true), ["Assets"]);
            var created = await parentTools.Files("Assets").FileAssets!.Files.CreateFile(new() { ["name"] = "fixture.txt", ["text"] = "original" }, default);
            var source = created.GetString("url");
            var project = WorkspaceIds.New();
            var path = Path.Combine(root, "draft");
            using var draft = worker.BindProject(path, project, preset, "Fixture");
            Assert.ThrowsExactly<IOException>(() => parent.BindProject(path, project, preset, "Fixture"));
            var draftTools = new AgentSkill.Turn(runtime.Skills("plugin", new() { ["preset"] = preset },
                assets: worker, manageAssets: true), ["PluginDev", "Assets"]);
            Assert.IsNull(parentTools.OwnerOf("getContainer"));
            Assert.IsNull(draftTools.OwnerOf("plugin_file_add"));
            var container = (await draftTools.ManagedFile("getContainer", new(), default))!.GetValue<string>();
            async Task<string> Copy(string path) => (await draftTools.ManagedFile("getFile",
                new() { ["container"] = container, ["path"] = path, ["create"] = true, ["source"] = source }, default))!.GetValue<string>();
            async Task<string> Open(string file) => (await draftTools.ManagedFile("open", new() { ["file"] = file }, default))!.GetValue<string>();
            var file = await Copy("lib/fixture.txt");
            await using var bridge = new AgentFileBridge(draftTools);
            var draftRoot = JsonValues.GetText(await bridge.Call("containerFS.directory", new() { ["url"] = container, ["path"] = "" }, default));
            Assert.StartsWith("minirp://files/", draftRoot);
            Assert.AreEqual("directory", (await bridge.Call("containerFS.stat", new() { ["url"] = draftRoot }, default)).GetString("kind"));
            var children = await bridge.Call("containerFS.list", new() { ["url"] = container }, default);
            Assert.IsTrue(children!.AsArray().Any(item => item.GetString("kind") == "directory" && item.GetString("name") == "lib"));
            var readOnly = JsonValues.GetText(await bridge.Call("containerFS.open", new()
                { ["url"] = file, ["access"] = new JsonArray("read") }, default));
            var reader = await bridge.Call("assets.open", new() { ["url"] = readOnly }, default);
            await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(() =>
                bridge.Call("assets.writeStart", new() { ["url"] = readOnly }, default));
            await bridge.Call("containerFS.close", new() { ["url"] = readOnly }, default);
            await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(() =>
                bridge.Call("assets.pull", new() { ["handle"] = reader.GetString("handle") }, default));
            var first = await Open(file);
            var other = await Open(file);
            var outsideFile = await Copy("library/unchanged.txt");
            var outside = await Open(outsideFile);
            Assert.AreNotEqual(source, first);
            Assert.AreNotEqual(first, other);
            Assert.IsTrue(worker.Open(first, new()).Writable);
            Assert.ThrowsExactly<UnauthorizedAccessException>(() => parent.Open(first, new()));
            var revision = worker.Watch(other).Revision;
            var flow = draftTools.ResolveFlow(other);
            flow.Admit!("shared");
            using var watch = flow.Topic.Open("shared", () => { }, flow.Authorize);
            var error = await Assert.ThrowsExactlyAsync<ToolFailure>(() => draft.WithClosedFiles(
                () => throw new AssertFailedException("A build started with open files."), default));
            Assert.AreEqual("draft_files_open", error.Code);
            CollectionAssert.AreEquivalent(new[] { first, other, outside },
                error.Details.GetArray("open_files").Select(item => AssetUrlValue.Read(item?["url"])).ToArray());
            Assert.HasCount(2, error.Details.GetArray("open_files").Where(item => item.GetString("path") == "lib/fixture.txt").ToArray());

            await worker.Edit("ripgrep", first, new() { ["edits"] = new JsonArray(new JsonObject { ["find"] = "original", ["replace"] = "edited" }) }, default);
            Assert.AreNotEqual(revision, worker.Watch(other).Revision);
            Assert.IsTrue(watch.Read(out var change));
            Assert.AreEqual(other, AssetUrlValue.Read(flow.Project!(change)!["url"]));
            Assert.AreEqual(worker.Watch(other).Revision, change!.Revision);
            Assert.AreEqual(6L, worker.Open(other, new()).Length);
            Assert.AreEqual(8L, worker.Open(outside, new()).Length);
            Assert.AreEqual(8L, parent.Open(source, new()).Length);
            Assert.IsTrue(parent.Open(source, new()).Writable);

            await draftTools.ManagedFile("close", new() { ["container"] = container, ["url"] = first }, default);
            Assert.ThrowsExactly<UnauthorizedAccessException>(() => worker.Open(first, new()));
            Assert.IsTrue(worker.Open(other, new()).Writable);
            var third = await Open(file);
            var closed = await draftTools.ManagedFile("close", new() { ["container"] = container, ["path"] = "lib/" }, default);
            Assert.HasCount(2, closed.GetArray("closed"));
            Assert.ThrowsExactly<UnauthorizedAccessException>(() => worker.Open(other, new()));
            Assert.ThrowsExactly<UnauthorizedAccessException>(() => worker.Open(third, new()));
            Assert.ThrowsExactly<UnauthorizedAccessException>(() => worker.Watch(other));
            Assert.ThrowsExactly<InvalidOperationException>(() => watch.Read(out _));
            Assert.IsTrue(worker.Open(outside, new()).Writable);

            var outsideAlias = await Open(outsideFile);
            closed = await draftTools.ManagedFile("close", new() { ["container"] = container, ["path"] = "library/unchanged.txt" }, default);
            CollectionAssert.AreEquivalent(new[] { outside, outsideAlias },
                closed.GetArray("closed").Select(item => item.GetString("url")).ToArray());
            Assert.ThrowsExactly<UnauthorizedAccessException>(() => worker.Open(outsideAlias, new()));
            var libraryFile = JsonValues.GetText(await draftTools.ManagedFile("getFile",
                new() { ["container"] = container, ["path"] = "test.library", ["create"] = true }, default));
            var libraryUrl = await Open(libraryFile);
            var libraryFlow = worker.WatchFlow(libraryUrl, library: true);
            libraryFlow.Admit!("shared");
            using var observer = libraryFlow.Topic.Open("shared", () => { }, libraryFlow.Authorize);
            using var library = new AgentLibraryBridge(draft.OpenLibrary);
            var transaction = new LibraryProjectionFixture.Invocation(library, libraryUrl);
            await transaction.Start("readwrite");
            await transaction.Call("upgrade", new() { ["version"] = 1 });
            await transaction.Call("createStore", new() { ["store"] = "records" });
            Assert.IsFalse(observer.Read(out _));
            await transaction.Finish();
            Assert.IsTrue(observer.Read(out var committed));
            Assert.AreEqual("invalidate", libraryFlow.Project!(committed).GetString("kind"));
            Assert.AreEqual(libraryUrl, AssetUrlValue.Read(libraryFlow.Project(committed)!["url"]));
            await transaction.Start("readwrite", "records");
            await transaction.Call("put", new() { ["store"] = "records", ["key"] = "key", ["value"] = "discarded" });
            await transaction.Call("abort");
            await transaction.Call("close");
            Assert.IsFalse(observer.Read(out _));
            Assert.IsNull(libraryFlow.Durable);
            await draftTools.ManagedFile("close", new() { ["container"] = container, ["url"] = libraryUrl }, default);
            var staged = Path.Combine(root, "staged");
            await draft.WithClosedFiles(async () =>
            {
                await draft.Stage(staged, default);
                return null;
            }, default);
            Assert.AreEqual("edited", await File.ReadAllTextAsync(Path.Combine(staged, "lib", "fixture.txt")));
            Assert.AreEqual("original", await File.ReadAllTextAsync(Path.Combine(staged, "library", "unchanged.txt")));
            await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(() => Open("minirp://files/other/fixture"));
            await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(() => draftTools.ManagedFile("getFile",
                new() { ["container"] = "minirp://containers/other", ["path"] = "manifest.library" }, default));
            var abandoned = await Open(file);
            draft.Dispose();
            using var resumed = worker.BindProject(path, project, preset, "Fixture");
            Assert.ThrowsExactly<UnauthorizedAccessException>(() => worker.Open(abandoned, new()));
            await resumed.WithClosedFiles(() => Task.FromResult<JsonNode?>(null), default);
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [TestMethod]
    public async Task UnifiedAssetSkillKeepsLegacyActivationsAndTraceCardsAndRespectsSessionCapabilities()
    {
        var root = Directory.CreateTempSubdirectory("minirp-skill-").FullName;
        try
        {
            var port = new HostPort(_ => { });
            await using var runtime = new PluginRuntime(root, port, _ => { },
                (_, _, _, _, _) => throw new InvalidOperationException());
            runtime.Load();
            var preset = WorkspaceIds.New();
            var environment = new JsonObject { ["preset"] = preset };
            using var db = new MemoryDb(":memory:");
            var assets = new AgentAssets(runtime, db, Path.Combine(root, "attachments"), () => environment);
            var provider = new Provider("fixture", "Fixture", "openai", ProviderEndpoint.Parse("https://fixture.invalid")!, "", "fixture");
            AgentSkill.Turn Turn(bool persistent, string? retained = null, string? role = null) => new(runtime.Skills(
                role ?? (persistent ? "chat" : "temporary"), environment, assets: assets, provider: provider, attach: _ => { },
                manageAssets: persistent), retained is null ? null : [retained]);

            foreach (var legacy in new[] { "view_asset", "edit_asset", "asset_storage" })
            {
                var turn = Turn(true);
                await Assert.ThrowsExactlyAsync<ToolFailure>(() =>
                    turn.Invoke("activateSkill", new() { ["names"] = new JsonArray(legacy) }, default));
                var result = (await turn.Invoke("activateSkill", new() { ["names"] = new JsonArray(
                    ExtensionTestFixtures.FixtureSkillUrl("Assets")) }, default)).GetArray("skills")[0];
                Assert.AreEqual("Assets", result.GetString("name"));
                Assert.IsFalse(result!.AsObject().ContainsKey("methods"));
                Assert.StartsWith("minirp://assets/", result.GetObject("documentation").GetString("href"));
                Assert.IsFalse(turn.Offers("grep"));
                Assert.IsFalse(turn.Offers("watch_asset"));
                var restored = Turn(true, legacy);
                CollectionAssert.AreEquivalent(new[] { "Assets", CodeMode.Skill, "Harness", "Actions", "Hooks", "Storage", "ContainerFS", "Text", "Ripgrep" }, restored.ActiveNames.ToArray());
                Assert.IsFalse(restored.Offers("grep"));
                Assert.IsFalse(restored.Offers("text_edit"));
                Assert.IsTrue(restored.Files("Assets").OwnFiles);
            }

            var temporary = Turn(false, "Assets");
            Assert.IsFalse(temporary.Offers("grep"));
            Assert.IsFalse(temporary.Offers("text_edit"));
            Assert.IsFalse(temporary.Files("Assets").OwnFiles);
            Assert.IsFalse(temporary.Offers("delete_asset"));
            foreach (var role in new[] { "chat", "env", "preset", "search", "fetch", "temporary", "plugin" })
            {
                var enabled = Turn(role != "temporary", "Assets", role);
                Assert.IsNotNull(enabled.Files("Assets").FileAssets);
                Assert.IsFalse(enabled.Offers("unwatch_asset"));
            }

            var current = Turn(true, "Assets");
            Assert.IsFalse(current.Offers("create_asset"));
            var viewActions = current.InspectSkill("Assets").GetObject("actions")
                .Where(action => action.Key.StartsWith("view", StringComparison.Ordinal)).ToArray();
            Assert.HasCount(10, viewActions);
            const string viewUrl = "minirp://assets/test.fixture/guide";
            foreach (var action in viewActions)
            {
                var args = action.Value.GetObject("argTypes");
                var url = args.GetObject("properties").GetObject("url");
                Assert.AreEqual("typed-url", url.GetString("format"), action.Key);
                Assert.AreEqual("asset", url.GetString("kind"), action.Key);
                ToolArguments.Validate(new() { ["url"] = AssetUrlValue.Write(viewUrl) }, args);
                Assert.ThrowsExactly<ToolFailure>(() => ToolArguments.Validate(new() { ["url"] = viewUrl }, args), action.Key);
            }
            foreach (var (tool, legacy) in new[] { ("viewImage", "view_asset") })
            {
                var origin = current.TraceSource(tool)!;
                Assert.AreEqual("plugin", origin.GetString("kind"));
                Assert.AreEqual("Assets", origin.GetString("skill"));
                var reference = current.Presentation(tool, ToolPresentation.Arguments, "{}")!.Reference;
                origin["skill"] = legacy;
                reference["skill"] = legacy;
                Assert.AreEqual("资源", runtime.ReadToolTraceLabels(origin, preset, tool, "chat", "zh-Hans")?.SkillTitle);
                Assert.IsNotNull(runtime.ReadToolPresentation(reference, preset, tool, ToolPresentation.Arguments, "{}", "zh-Hans", "chat"));
            }
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [TestMethod]
    public async Task TemporaryAgentActivatesBothMediaSkillsAndCanReadTheirOutput()
    {
        var root = Directory.CreateTempSubdirectory("minirp-temporary-media-").FullName;
        try
        {
            using var scripts = new PluginScripts();
            var calls = new List<string>();
            var outputs = new List<string>();
            var round = 0;
            HostPort? port = null;
            port = new(request =>
            {
                if (ExtensionTestFixtures.Script(port!, scripts, request)) return;
                var id = request.GetString("id");
                if (request.GetString("kind") == "ffmpeg_run")
                {
                    calls.Add(request.GetString("tool"));
                    File.WriteAllText(Path.Combine(root, "ffmpeg-runs", request.GetString("run"), "stdout"), "fixture");
                    port!.Reply(new() { ["id"] = id, ["result"] = new JsonObject { ["exit_code"] = 0 } });
                    return;
                }
                if (request.GetString("kind") != "http_request") return;

                var body = JsonValues.ParseObject(request.GetString("body"));
                var names = ExtensionTestFixtures.CodeCatalog(body).SelectMany(entry => (JsonArray)entry.Value!).Select(item => JsonValues.GetText(item)).ToArray();
                var messages = body.GetArray("messages");
                string tool;
                JsonObject arguments;
                switch (round++)
                {
                    case 0:
                        CollectionAssert.DoesNotContain(names, "run");
                        tool = "activateSkill";
                        arguments = new() { ["name"] = "FFprobe" };
                        break;
                    case 1:
                        CollectionAssert.Contains(names, "run");
                        tool = "exec";
                        arguments = new() { ["code"] = "return await (await api.Skills.open('FFprobe')).run({args:['-version']});" };
                        break;
                    case 2:
                        outputs.Add(JsonValues.ParseObject(messages.Last(item => item.GetString("role") == "tool")
                            .GetString("content")).GetObject("assetUrl").GetString("href"));
                        tool = "activateSkill";
                        arguments = new() { ["name"] = "FFmpeg" };
                        break;
                    case 3:
                        CollectionAssert.Contains(names, "run");
                        tool = "exec";
                        arguments = new() { ["code"] = "return await (await api.Skills.open('FFmpeg')).run({args:['-version']});" };
                        break;
                    case 4:
                        outputs.Add(JsonValues.ParseObject(messages.Last(item => item.GetString("role") == "tool")
                            .GetString("content")).GetObject("assetUrl").GetString("href"));
                        port!.Reply(new() { ["id"] = id, ["done"] = true,
                            ["data"] = "data: {\"choices\":[{\"delta\":{\"content\":\"Done\"}}]}\n\n" });
                        return;
                    default:
                        throw new InvalidOperationException("Unexpected fixture request.");
                }
                var call = ExtensionTestFixtures.CodeCall(tool, arguments, body, $"media-{round}");
                var choice = new JsonObject { ["delta"] = new JsonObject { ["tool_calls"] = new JsonArray(call) } };
                port!.Reply(new() { ["id"] = id, ["done"] = true,
                    ["data"] = "data: " + JsonValues.Serialize(new JsonObject { ["choices"] = new JsonArray(choice) }) + "\n\n" });
            });
            await using var runtime = new PluginRuntime(root, port, _ => { },
                (_, _, _, _, _) => throw new InvalidOperationException());
            runtime.Load();
            var factory = new AgentSession.Factory(port, runtime, Path.Combine(root, "attachments"), () => "",
                mediaAvailable: () => true);
            using var session = factory.Open(AgentTemplate.BuiltIn("temporary"), ":memory:",
                () => new("fixture", "Fixture", "openai", ProviderEndpoint.Parse("https://fixture.invalid")!, "", "fixture"),
                () => new() { ["agent"] = "temporary" }, _ => { });
            var result = await session.Run("Use the media tools.", "Verify both media skills.", default);
            Assert.AreEqual("Done", result.GetString("content"));
            CollectionAssert.AreEqual(new[] { "ffprobe", "ffmpeg" }, calls);
            Assert.HasCount(2, outputs);
            foreach (var url in outputs)
                Assert.AreEqual(7L, session.Assets!.Open(url, new()).Length);
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [TestMethod]
    public async Task DirectMediaUsesTheSelectedModelAndKeepsASampleUrl()
    {
        var root = Directory.CreateTempSubdirectory("minirp-media-").FullName;
        try
        {
            var directory = Path.Combine(root, "attachments");
            Directory.CreateDirectory(directory);
            await File.WriteAllBytesAsync(Path.Combine(directory, "clip"), [1, 2, 3, 4]);
            var port = new HostPort(_ => { });
            await using var runtime = new PluginRuntime(root, port, _ => { },
                (_, _, _, _, _) => throw new InvalidOperationException());
            using var db = new MemoryDb(Path.Combine(root, "session.sqlite"));
            var assets = new AgentAssets(runtime, db, directory, () => new());
            var file = new JsonObject { ["id"] = "clip", ["name"] = "clip.mp4", ["mime"] = "video/mp4" };
            var url = assets.StoreFile(file);
            var video = assets.Open(url, new());
            var textOnly = new Provider("text", "Text", "gemini", ProviderEndpoint.Parse("https://example.invalid")!, "", "text", InputModalities: ["text"]);
            await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => assets.Present(video, textOnly, url, port, CancellationToken.None));
            var provider = textOnly with { InputModalities = ["text", "video"] };
            var sample = await assets.Present(video, provider, url, port, CancellationToken.None);
            var model = new ModelClient(port, () => provider, directory);
            var messages = new JsonArray(new JsonObject { ["role"] = "user", ["content"] = "Video sample",
                ["_harness_asset"] = true, ["attachments"] = new JsonArray(sample.Attachment) });
            var body = JsonValues.ParseObject(model.Request(provider, messages, null).GetString("body"));
            var inline = body.GetArray("contents")[0].GetArray("parts")[1].GetObject("inlineData");
            Assert.AreEqual("video/mp4", inline.GetString("mimeType"));
            Assert.AreEqual("AQIDBA==", inline.GetString("data"));
            var saved = assets.Open(sample.Result.GetString("sample_url"), new());
            Assert.AreEqual(4L, saved.Length);
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [TestMethod]
    public async Task SkillToolsFollowHostCapabilitiesAndRecheckStatelessCardsAfterRevocation()
    {
        const string Skill = "minirp://skills/test.agentcaps/Display";
        const string CardTool = "plugin_caps_display-card";
        const string AssetTool = "provide";
        var root = Directory.CreateTempSubdirectory("minirp-agent-capability-").FullName;
        try
        {
            var port = new HostPort(_ => { });
            await using var runtime = new PluginRuntime(root, port, _ => { }, (_, _, _, _, _) =>
                throw new InvalidOperationException("This fixture does not call the harness."));
            runtime.Load();
            var preset = WorkspaceIds.New();
            runtime.Install(CreateArchive(root), inspect: false, initialScope: PluginScope.Include(preset));
            var environment = new JsonObject { ["preset"] = preset };
            using var db = new MemoryDb(":memory:");
            var assets = new AgentAssets(runtime, db, Path.Combine(root, "attachments"), () => environment);

            var searchSkill = runtime.Skills("search", environment, assets: assets).Single(skill => skill.Name == Skill);
            CollectionAssert.DoesNotContain(ToolNames(searchSkill), CardTool);
            CollectionAssert.Contains(ToolNames(searchSkill), AssetTool);
            var reading = new List<JsonObject>();
            var chatSkill = runtime.Skills("chat", environment, showCard: reading.Add).Single(skill => skill.Name == Skill);
            CollectionAssert.DoesNotContain(ToolNames(chatSkill), CardTool);
            CollectionAssert.Contains(ToolNames(chatSkill), "show");
            CollectionAssert.DoesNotContain(ToolNames(chatSkill), AssetTool);

            var arguments = new JsonObject { ["skill"] = SkillUrl.Write(Skill), ["id"] = "summary" };
            var active = new AgentSkill.Turn([chatSkill], [chatSkill.BindingId]);
            await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(() =>
                active.Invoke("show", new() { ["skill"] = SkillUrl.Write(Skill), ["id"] = "undeclared" }, default, "OpenUI"));
            var result = await active.Invoke("show", arguments, CancellationToken.None, "OpenUI");
            Assert.IsTrue(result.GetBoolean("shown"));
            Assert.AreEqual("Session summary", reading.Single().GetString("open_ui_title"));

            runtime.SetScope("caps", PluginScope.Include(WorkspaceIds.New()));
            Assert.IsFalse(runtime.Skills("chat", environment, showCard: reading.Add).Any(skill => skill.Name == Skill));
            await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(() =>
                active.Invoke("show", arguments, CancellationToken.None, "OpenUI"));
            Assert.HasCount(1, reading);
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    private static string[] ToolNames(AgentSkill skill) =>
        new AgentSkill.Turn([skill], [skill.BindingId]).Definitions()
            .Select(tool => tool.GetObject("function").GetString("name")).ToArray();

    private static string CreateArchive(string root)
    {
        var source = Directory.CreateDirectory(Path.Combine(root, "source")).FullName;
        ExtensionTestFixtures.WriteManifest(source, """
            {
              "id": "caps", "packageName": "test.agentcaps", "name": "Agent capability test",
              "apiVersion": 2, "entry": "index.js",
              "actions": {"handlers": {"provide": "provide"}},
              "assets": [{"id": "file", "type": "file", "mimeType": "text/plain", "accessibility": "public", "path": "file.txt"}],
              "cards": [{"id": "summary", "title": "Session summary", "program": "root = Text(\"Summary\")"}],
              "skills": [{"name":"Display","description":"Display an available result.","cards":["summary"],"access":{"agents":["chat","search"]},"assetResults":["provide"]}]
            }
            """);
        File.WriteAllText(Path.Combine(source, "file.txt"), "Fixture");
        File.WriteAllText(Path.Combine(source, "index.js"),
            "globalThis.handlers = { provide() { return parseURL('minirp://assets/test.agentcaps/file', 'asset'); } };");
        ExtensionTestFixtures.WriteService(source, "provide(): Promise<AssetURL>", "provide");
        using var key = RSA.Create(2048);
        var request = new CertificateRequest("CN=Agent capability fixture", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using var certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
        var archive = Path.Combine(root, "caps.plugin");
        PluginArchive.Pack(source, archive, certificate);
        return archive;
    }
}
