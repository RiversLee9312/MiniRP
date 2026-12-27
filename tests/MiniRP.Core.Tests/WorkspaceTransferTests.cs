using System.IO.Compression;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json.Nodes;

namespace MiniRP.Core.Tests;

[TestClass]
public sealed class WorkspaceTransferTests
{
    public TestContext TestContext { get; set; } = null!;

    [TestMethod]
    public void ImportAndExportAgreeAtEveryArchiveLimit()
    {
        var preset = WorkspaceIds.New();
        var id = WorkspaceIds.New();
        var hash = new string('a', 64);
        foreach (var (name, kind, maximum) in new (string, string, long)[]
        {
            ($"version-blocks/{hash}", "save", VersionBlocks.Size + 1024),
            ($"attachments/{id}", "preset", PresetAvatars.MaxBytes),
            ($"containers/{preset}/{hash}", "room", AgentContainer.MaxChunkFileBytes),
            ($"research-assets/{preset}/{hash}", "save", MessageAttachments.MaxAssetBytes),
            ($"preset_sessions/{preset}/library/{id}.json", "save", PresetKnowledge.MaxFileBytes),
            ($"conversations/{preset}/{id}.json", "room", 256L << 20),
            ("plugins/fixture.plugin", "preset", PluginPackage.MaxPackageBytes),
            ("retry-branches.json", "save", 16L << 20)
        })
        {
            var parts = name.Split('/');
            WorkspaceTransfer.RequireEntrySize(parts, kind, preset, maximum);
            Assert.ThrowsExactly<InvalidDataException>(() =>
                WorkspaceTransfer.RequireEntrySize(parts, kind, preset, maximum + 1), name);
        }
        WorkspaceTransfer.RequireEntrySize(["attachments", id], "room", preset, PresetAvatars.MaxBytes + 1);
        Assert.ThrowsExactly<InvalidDataException>(() => WorkspaceTransfer.RequireEntrySize(["attachments", id], "preset", preset, 0));
        WorkspaceTransfer.RequireEntryCount(1);
        WorkspaceTransfer.RequireEntryCount(50000);
        foreach (var count in new[] { -1, 0, 50001, int.MaxValue })
            Assert.ThrowsExactly<InvalidDataException>(() => WorkspaceTransfer.RequireEntryCount(count));
        Assert.AreEqual(8L << 30, WorkspaceTransfer.ArchiveSize((8L << 30) - 1, 1));
        foreach (var size in new[] { long.MinValue, -1, (8L << 30) + 1, long.MaxValue })
        {
            Assert.ThrowsExactly<InvalidDataException>(() => WorkspaceTransfer.ArchiveSize(size, 0));
            Assert.ThrowsExactly<InvalidDataException>(() => WorkspaceTransfer.ArchiveSize(1, size));
        }
    }

    [TestMethod]
    public async Task ArchiveLimitsUseTheSameExpandedBudgetAndRejectShortOrLongStreams()
    {
        const long maxJson = 256L << 20;
        const long max = VersionBlocks.Limit;
        Assert.AreEqual(max, WorkspaceTransfer.ExpandedSize(max - maxJson, "world.json", maxJson));
        Assert.AreEqual(max, WorkspaceTransfer.ExpandedSize(0, "chat.sqlite", max));
        Assert.ThrowsExactly<InvalidDataException>(() => WorkspaceTransfer.ExpandedSize(max, "chat.sqlite", 1));
        Assert.ThrowsExactly<InvalidDataException>(() => WorkspaceTransfer.ExpandedSize(0, "world.json", maxJson + 1));
        Assert.ThrowsExactly<InvalidDataException>(() => WorkspaceTransfer.ExpandedSize(0, "chat.sqlite", -1));
        var random = new Random(7802);
        var buffer = new byte[37];
        foreach (var size in new[] { 0, 1, 36, 37, 38, 65535, 65536, 65537 })
        {
            var bytes = new byte[size];
            random.NextBytes(bytes);
            using var source = new MemoryStream(bytes);
            using var destination = new MemoryStream();
            await WorkspaceTransfer.CopyEntry(source, destination, size, buffer, TestContext.CancellationToken);
            CollectionAssert.AreEqual(bytes, destination.ToArray());
            foreach (var length in new[] { size - 1, size + 1 })
            {
                source.Position = 0;
                destination.SetLength(0);
                await Assert.ThrowsExactlyAsync<InvalidDataException>(() =>
                    WorkspaceTransfer.CopyEntry(source, destination, length, buffer, TestContext.CancellationToken));
                Assert.IsTrue(destination.Length <= Math.Max(0L, length));
            }
        }
        await Assert.ThrowsExactlyAsync<ArgumentOutOfRangeException>(() =>
            WorkspaceTransfer.CopyEntry(Stream.Null, Stream.Null, 0, [], default));
    }

    [TestMethod]
    public async Task FailedRetryIndexImportPreservesUnrelatedMetadataAndCanBeRetried()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var workspace = new Workspace(root.FullName, false);
            using var index = new WorkspaceCatalog(workspace);
            var preset = WorkspaceIds.New();
            var first = new WorkspaceCatalog.RetryPoint(preset, WorkspaceIds.New(), "chat", "", "first");
            var second = first with { Owner = WorkspaceIds.New(), Block = "second" };
            var owners = new HashSet<string> { first.Owner, second.Owner };
            var other = WorkspaceIds.New();
            using var entered = new ManualResetEventSlim();
            Task? update = null;
            bool Fail()
            {
                update = Task.Run(() =>
                {
                    entered.Set();
                    // The unrelated index entry describes an actual committed
                    // preset and room, whose title can be verified on refresh.
                    PresetLibrary.Write(root.FullName, other, new() { ["name"] = "Other" });
                    var directory = Directory.CreateDirectory(Path.Combine(root.FullName, "conversations", other));
                    RoomLibrary.Write(Path.Combine(directory.FullName, other + ".json"), new()
                    {
                        ["id"] = other, ["name"] = "Changed", ["title_source"] = "manual", ["mode"] = "character",
                        ["blocks"] = new JsonArray(), ["messages"] = new JsonArray()
                    });
                    index.Preset(other, "Other");
                    index.Chat(other, other, "Changed", "1");
                });
                Assert.IsTrue(entered.Wait(TimeSpan.FromSeconds(5)));
                throw new IOException("Interrupted import");
            }
            Assert.ThrowsExactly<IOException>(() => index.ImportRetries([[first, second]], owners, Fail, default));
            await update!.WaitAsync(TestContext.CancellationToken);
            Assert.AreEqual("Other", index.Page("", 0, 1).Single().GetString("name"));
            Assert.AreEqual("Changed", index.Page(other, 0, 1).Single().GetString("name"));
            Assert.IsEmpty(index.Variants(first));
            Assert.ThrowsExactly<OperationCanceledException>(() =>
                index.ImportRetries([[first, second]], owners, () => true, new CancellationToken(true)));
            Assert.IsEmpty(index.ExportRetries(preset));
            Assert.IsTrue(index.ImportRetries([[first, second]], owners, () => true, default));
            CollectionAssert.AreEqual(new[] { first.Owner, second.Owner }, index.Variants(first));
        }
        finally { root.Delete(true); }
    }

    [TestMethod]
    public async Task MalformedSaveMetadataCannotPublishRoomsOrInjectNavigation()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var ct = TestContext.CancellationToken;
            var target = new Workspace(Path.Combine(root.FullName, "target"), false);
            await using var plugins = Runtime(target);
            using var index = new WorkspaceCatalog(target);
            var transfer = new WorkspaceTransfer(target, plugins, catalog: index);
            var preset = WorkspaceIds.New();
            var a = WorkspaceIds.New();
            var b = WorkspaceIds.New();
            var scene = WorkspaceIds.New();
            var local = new WorkspaceCatalog.RetryPoint(preset, a, "chat", "", "input");
            foreach (var mutation in new[]
            {
                "non-array-group", "non-array-point", "deep-retries", "wrong-agent", "unknown-role",
                "missing-block", "missing-scene", "regular-system", "empty-block", "oversized-retries",
                "short-item", "short-group", "null-owner", "bad-owner", "bad-block", "bad-scene", "mixed-role",
                "mixed-scene", "env-scene", "duplicate-owner", "duplicate-point", "non-array", "damaged",
                "retry-in-room", "retry-in-preset", "duplicate-file", "linked-item", "dot-path", "bad-room",
                "foreign-preset", "no-version", "wrong-kind", "duplicate-block", "duplicate-header-key",
                "orphan-session", "bad-version", "wrong-preset", "bad-header", "oversized-header", "foreign-room"
            })
            {
                var path = Path.Combine(root.FullName, mutation + ".zip");
                var kind = mutation switch { "retry-in-room" or "foreign-room" => "room", "retry-in-preset" => "preset", _ => "save" };
                using (var zip = ZipFile.Open(path, ZipArchiveMode.Create))
                {
                    void Put(string name, string json, bool link = false)
                    {
                        var entry = zip.CreateEntry(name);
                        if (link) entry.ExternalAttributes = unchecked((int)0xa0000000);
                        using var writer = new StreamWriter(entry.Open());
                        writer.Write(json);
                    }
                    var header = new JsonObject { ["version"] = mutation == "bad-version" ? 3 : 2, ["kind"] = kind,
                        ["preset"] = preset, ["room"] = a }.ToJsonString();
                    Put("archive.json", mutation switch
                    {
                        "bad-header" => "[]",
                        "oversized-header" => header.PadRight(4097),
                        "duplicate-header-key" => "{\"version\":1," + header[1..],
                        _ => header
                    });
                    Put($"presets/{preset}.json", new JsonObject { ["id"] = mutation == "wrong-preset" ? b : preset }.ToJsonString());
                    foreach (var room in new[] { a, b })
                    {
                        if (kind == "preset" || mutation == "retry-in-room" && room == b) continue;
                        var blocks = new JsonArray(new JsonObject { ["id"] = "input", ["kind"] = "user", ["version"] = "one" });
                        if (mutation == "duplicate-block") blocks.Insert(0, new JsonObject { ["id"] = "input", ["kind"] = "assistant" });
                        if (mutation == "no-version") blocks[0]!.AsObject().Remove("version");
                        if (mutation == "wrong-kind") blocks[0]!["kind"] = "assistant";
                        if (mutation == "wrong-agent") blocks[0]!["agent"] = "env";
                        if (mutation == "regular-system")
                        {
                            blocks[0]!["kind"] = "system";
                            blocks[0]!["role"] = "system";
                        }
                        var document = new JsonObject { ["id"] = mutation == "bad-room" ? scene : room,
                            ["preset"] = mutation == "foreign-preset" ? scene : preset, ["blocks"] = blocks };
                        Put($"conversations/{preset}/{room}.json", document.ToJsonString());
                    }
                    var first = new JsonArray(a, "chat", "", "input");
                    var second = new JsonArray(b, "chat", "", "input");
                    var group = new JsonArray(first, second);
                    var retries = new JsonArray(group);
                    switch (mutation)
                    {
                        case "non-array-group": retries[0] = new JsonObject(); break;
                        case "non-array-point": group[1] = null; break;
                        case "unknown-role": first[1] = "preset"; second[1] = "preset"; break;
                        case "missing-block": first[3] = "missing"; break;
                        case "empty-block": first[3] = ""; break;
                        case "missing-scene": first[2] = scene; second[2] = scene; break;
                        case "short-item": second.RemoveAt(3); break;
                        case "short-group": group.RemoveAt(1); break;
                        case "null-owner": first[0] = null; break;
                        case "bad-owner": first[0] = "invalid"; break;
                        case "bad-block": first[3] = "../input"; break;
                        case "bad-scene": first[2] = "invalid"; break;
                        case "mixed-role": second[1] = "env"; break;
                        case "mixed-scene": second[2] = scene; break;
                        case "env-scene": first[1] = "env"; first[2] = scene; break;
                        case "duplicate-owner": second[0] = a; break;
                        case "duplicate-point": retries.AddNode(group.DeepClone()); break;
                        case "duplicate-file": Put("retry-branches.json", "[]"); break;
                        case "dot-path": Put("../escaped", ""); break;
                        case "orphan-session": Put($"conversations/{preset}/{scene}/migration/python-v1.json", "{}"); break;
                    }
                    if (mutation != "foreign-room") Put("retry-branches.json",
                        mutation switch
                        {
                            "non-array" => "{}", "damaged" => "[", "deep-retries" => "[[[[[]]]]]",
                            "oversized-retries" => "[]".PadRight(16 * 1024 * 1024 + 1),
                            _ => retries.ToJsonString()
                        }, mutation == "linked-item");
                }
                await Assert.ThrowsExactlyAsync<InvalidDataException>(() => transfer.Import(kind, path, ct), mutation);
                Assert.IsEmpty(index.Variants(local), mutation);
                Assert.IsEmpty(target.Presets(), mutation);
                Assert.IsFalse(RoomLibrary.Exists(Path.Combine(target.Root, "conversations", preset, a + ".json")), mutation);
            }
        }
        finally { root.Delete(true); }
    }

    [TestMethod]
    public async Task SavePreservesEditablePluginProjectsWithoutSigningKeys()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var ct = TestContext.CancellationToken;
            var source = new Workspace(Path.Combine(root.FullName, "source"));
            var preset = source.InitialPreset().Id;
            var selected = PluginProjects.Create(source.Root, preset, "Selected project");
            var unopened = PluginProjects.Create(source.Root, preset, "Unopened project");
            var project = PluginProjects.ProjectDirectory(source.Root, preset, selected);
            const string draft = "export const fixture = 'saved draft';";
            var draftFiles = new[] { "index.ts", "asset.plugin", "asset.blocks", "asset.sqlite", "world.library",
                "knowledge.library", "chats.library", "searchCache.library", "a/b/c/d/e/f/g/h/i/notes.txt" };
            foreach (var file in draftFiles)
            {
                var path = Path.Combine(project, "source", file);
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllText(path, draft);
            }
            File.WriteAllText(Path.Combine(project, "signer.json"), """{"key":"fixture private signing material"}""");
            var fingerprint = new string('a', 64);
            File.WriteAllText(Path.Combine(project, "deployment.json"), new JsonObject { ["signer"] = fingerprint }.ToJsonString());
            using (var db = new MemoryDb(SessionFiles.PresetDatabase(SessionFiles.PresetDirectory(source.Root, preset))))
                PluginProjects.Select(source.Root, preset, db, selected);

            var save = Path.Combine(root.FullName, "save.zip");
            await using var runtime = Runtime(source);
            await new WorkspaceTransfer(source, runtime).Export("save", preset, "", "", save, ct);
            using (var zip = ZipFile.OpenRead(save))
                Assert.IsFalse(zip.Entries.Any(entry => entry.Name == "signer.json"));

            var target = new Workspace(Path.Combine(root.FullName, "target"), false);
            await using var plugins = Runtime(target);
            var transfer = new WorkspaceTransfer(target, plugins);
            await transfer.Import("save", save, ct);
            await transfer.Import("save", save, ct);
            CollectionAssert.AreEquivalent(new[] { selected, unopened },
                PluginProjects.List(target.Root, preset).Select(item => item.Id).ToArray());
            using var restoredDb = MemoryDb.ReadOnly(SessionFiles.PresetDatabase(SessionFiles.PresetDirectory(target.Root, preset)));
            Assert.AreEqual(selected, PluginProjects.Selected(target.Root, preset, restoredDb));
            var restored = PluginProjects.ProjectDirectory(target.Root, preset, selected);
            foreach (var file in draftFiles)
                Assert.AreEqual(draft, File.ReadAllText(Path.Combine(restored, "source", file)), file);
            Assert.IsFalse(File.Exists(Path.Combine(restored, "signer.json")));
            Assert.AreEqual(fingerprint, PluginProjects.Read(target.Root, preset, selected)?.Signer);
        }
        finally { root.Delete(true); }
    }

    [TestMethod]
    public async Task OlderSaveRecoversDatabaseBackedPluginDraftWithoutRegisteringOrdinaryWorkers()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var ct = TestContext.CancellationToken;
            var source = new Workspace(Path.Combine(root.FullName, "source"));
            var preset = source.InitialPreset().Id;
            var id = "123456abcdef";
            var directory = SessionFiles.PresetDirectory(source.Root, preset);
            Directory.CreateDirectory(directory);
            var worker = WorkspaceIds.New();
            var workerDirectory = Path.Combine(SessionFiles.PluginDirectory(source.Root, preset), worker);
            Directory.CreateDirectory(workerDirectory);
            File.WriteAllText(Path.Combine(workerDirectory, "worker.json"),
                new JsonObject { ["id"] = worker, ["name"] = "Ordinary worker", ["role"] = "temporary" }.ToJsonString());
            var damagedPreset = WorkspaceIds.New();
            foreach (var file in new[] { "worker.json", "deployment.json", "source/manifest.json" })
            {
                var corrupt = Path.Combine(SessionFiles.PluginDirectory(source.Root, damagedPreset), WorkspaceIds.New(), file);
                Directory.CreateDirectory(Path.GetDirectoryName(corrupt)!);
                File.WriteAllText(corrupt, "[]");
            }
            var attachments = Path.Combine(source.Root, "attachments");
            await using var runtime = Runtime(source);
            var package = PluginDevelopmentProject.DraftPackageName(id);
            var manifest = LibraryDb.Document("manifest", new JsonObject
            {
                ["id"] = "draft-" + id, ["presetId"] = preset, ["packageName"] = package, ["name"] = "Edited legacy project"
            });
            string manifestFile;
            using (var db = new MemoryDb(SessionFiles.PresetDatabase(directory)))
            {
                var storage = new AgentAssetStorage(runtime, db, attachments).ForDraft();
                var receipt = await storage.Create(new() { ["name"] = PluginPackage.ManifestFile },
                    new("application/vnd.sqlite3", manifest.Length, token => PluginRuntime.ReadBytes(manifest, token)), ct,
                    asset => ("_context/plugin-project-assets/" + id, new JsonObject
                    {
                        ["initialized"] = true, ["files"] = new JsonObject { [PluginPackage.ManifestFile] = asset }
                    }.ToJsonString()));
                manifestFile = AgentAssetStorage.DraftFileId(db, receipt.GetString("url"))!;
                db.WriteInternal((PluginProjects.SelectedKey, id));
                db.WriteInternal(("_context/plugin-project-assets/000000000000", "[]"));
            }
            PluginProjects.EnsureAllLegacyRegistered(source.Root);
            Assert.AreEqual(id, PluginProjects.List(source.Root, preset).Single().Id);
            Assert.IsNull(PluginProjects.Read(source.Root, preset, worker));
            var archive = Path.Combine(root.FullName, "older-save.zip");
            await new WorkspaceTransfer(source, runtime).Export("save", preset, "", "", archive, ct);
            using (var zip = ZipFile.Open(archive, ZipArchiveMode.Update))
                foreach (var entry in zip.Entries.Where(entry => entry.FullName.Contains("/plugin_projects/", StringComparison.Ordinal)).ToArray())
                    entry.Delete();

            var target = new Workspace(Path.Combine(root.FullName, "target"), false);
            await using var plugins = Runtime(target);
            await new WorkspaceTransfer(target, plugins).Import("save", archive, ct);
            Assert.AreEqual(package, PluginProjects.List(target.Root, preset).Single().PackageName);
            Assert.AreEqual(id, PluginProjects.List(target.Root, preset).Single().Id);
            CollectionAssert.AreEqual(manifest, File.ReadAllBytes(Path.Combine(target.Root, "attachments", manifestFile)));
        }
        finally { root.Delete(true); }
    }

    [TestMethod]
    public async Task PresetReplayForkPersistsPendingInputBeforeThePresetIsPublished()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var workspace = new Workspace(root.FullName);
            var preset = workspace.InitialPreset().Id;
            workspace.Select(preset, null);
            var fork = WorkspaceIds.New();
            var version = Path.Combine(root.FullName, "version");
            Directory.CreateDirectory(version);
            using (var db = new MemoryDb(Path.Combine(root.FullName, "source.sqlite")))
                ConversationStorage.Capture(db, Path.Combine(version, "preset.sqlite"));
            var config = new JsonObject { ["id"] = fork, ["name"] = "Replay", ["parent_preset"] = preset };
            var attachment = WorkspaceIds.New();
            Write(workspace, $"attachments/{attachment}", "Fixture attachment");
            var retry = new JsonObject { ["text"] = "Repeat this input", ["attachments"] = new JsonArray(new JsonObject
            {
                ["id"] = attachment, ["name"] = "fixture.txt", ["mime"] = "text/plain"
            }) };
            await WorkspaceTransfer.PublishPresetFork(workspace, version, config, new(), null,
                TestContext.CancellationToken, retry: retry);
            var session = SessionFiles.PresetDirectory(workspace.Root, fork);
            Assert.IsFalse(File.Exists(Path.Combine(session, "draft.json")));
            using var restored = MemoryDb.ReadOnly(SessionFiles.PresetDatabase(session));
            var pending = JsonValues.ParseObject(restored.Get(InteractiveRun.Pending)!);
            Assert.AreEqual(retry.GetString("text"), pending.GetString("text"));
            Assert.IsTrue(pending.GetBoolean("prepare_retry_attachments"));
            Assert.IsTrue(pending.GetBoolean("retry_branch"));
            var archive = Path.Combine(root.FullName, "retry.zip");
            await using var runtime = Runtime(workspace);
            await new WorkspaceTransfer(workspace, runtime).Export("save", fork, "", "", archive, TestContext.CancellationToken);
            using var zip = ZipFile.OpenRead(archive);
            Assert.IsNotNull(zip.GetEntry($"attachments/{attachment}"));
        }
        finally { root.Delete(true); }
    }

    [TestMethod]
    public async Task SaveRestoresRetryLineageEvenWhenReplayDidNotRecordAUserMessage()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var ct = TestContext.CancellationToken;
            var source = new Workspace(Path.Combine(root.FullName, "source"));
            var preset = source.InitialPreset().Id;
            var parent = WorkspaceIds.New();
            var child = WorkspaceIds.New();
            var save = Path.Combine(root.FullName, "save.zip");
            Write(source, $"conversations/{preset}/{parent}.json", new JsonObject { ["id"] = parent }.ToJsonString());
            Write(source, $"conversations/{preset}/{child}.json", new JsonObject { ["id"] = child, ["parent_chat"] = parent }.ToJsonString());
            await using var runtime = Runtime(source);
            using var index = new WorkspaceCatalog(source);
            index.RegisterRetryBranch(preset, parent, child);
            await new WorkspaceTransfer(source, runtime, catalog: index).Export("save", preset, "", "", save, ct);

            var target = new Workspace(Path.Combine(root.FullName, "target"), false);
            await using var plugins = Runtime(target);
            using var local = new WorkspaceCatalog(target);
            var importer = new WorkspaceTransfer(target, plugins, catalog: local);
            await importer.Import("save", save, ct);
            Assert.HasCount(1, local.SidebarPage(preset, 0, 20, ""));
            Assert.AreEqual(new WorkspaceCatalog.RetryLineage(parent, child), local.ExportRetryLineage(preset).Single());
            Assert.IsEmpty(local.ExportRetries(preset));

            using (var zip = ZipFile.Open(save, ZipArchiveMode.Update))
            {
                zip.GetEntry("retry-branches.json")!.Delete();
                using var writer = new StreamWriter(zip.CreateEntry("retry-branches.json").Open());
                writer.Write(new JsonObject
                {
                    ["groups"] = new JsonArray(), ["lineage"] = new JsonArray(new JsonArray(child, parent))
                }.ToJsonString());
            }
            var rejected = new Workspace(Path.Combine(root.FullName, "rejected"), false);
            await using var rejectedPlugins = Runtime(rejected);
            using var rejectedCatalog = new WorkspaceCatalog(rejected);
            await Assert.ThrowsExactlyAsync<InvalidDataException>(() =>
                new WorkspaceTransfer(rejected, rejectedPlugins, catalog: rejectedCatalog).Import("save", save, ct));
            Assert.IsEmpty(rejectedCatalog.ExportRetryLineage(preset));
        }
        finally { root.Delete(true); }
    }

    [TestMethod]
    public async Task SaveRestoresOrderedRetryBranchesOnlyForNewlyPublishedRooms()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var ct = TestContext.CancellationToken;
            var source = new Workspace(Path.Combine(root.FullName, "source"));
            var preset = source.InitialPreset().Id;
            var scene = WorkspaceIds.New();
            var rooms = new[] { WorkspaceIds.New(), WorkspaceIds.New(), WorkspaceIds.New() };
            var save = Path.Combine(root.FullName, "save.zip");
            var single = Path.Combine(root.FullName, "room.zip");
            await using var runtime = Runtime(source);
            using var index = new WorkspaceCatalog(source);
            foreach (var room in rooms)
            {
                Write(source, $"conversations/{preset}/{room}.json", $$$"""
                    {"id":"{{{room}}}","blocks":[{"id":"input","version":"one","agent":"env","kind":"user"}],
                     "ensemble":{"chats":[{"id":"{{{scene}}}","blocks":[{"id":"turn","version":"two","role":"system"}]}]}}
                    """);
            }
            var env = new WorkspaceCatalog.RetryPoint(preset, rooms[0], "env", "", "input");
            var chat = new WorkspaceCatalog.RetryPoint(preset, rooms[1], "chat", scene, "turn");
            index.LinkRetry(env, rooms[2], "input");
            index.LinkRetry(env, rooms[1], "input");
            index.LinkRetry(chat, rooms[2], "turn");
            var transfer = new WorkspaceTransfer(source, runtime, catalog: index);
            await transfer.Export("save", preset, "", "", save, ct);
            await transfer.Export("room", preset, rooms[0], "", single, ct);
            using (var archive = ZipFile.OpenRead(single)) Assert.IsNull(archive.GetEntry("retry-branches.json"));

            foreach (var preexisting in new[] { false, true })
            {
                var target = new Workspace(Path.Combine(root.FullName, preexisting ? "existing" : "new"), false);
                await using var plugins = Runtime(target);
                using var local = new WorkspaceCatalog(target);
                var importer = new WorkspaceTransfer(target, plugins, catalog: preexisting ? local : null);
                if (preexisting) await importer.Import("room", single, ct);
                Assert.AreEqual(0, local.Variants(chat).Length);
                await importer.Import("save", save, ct);
                await importer.Import("save", save, ct);
                var expected = preexisting ? new[] { rooms[2], rooms[1] } : new[] { rooms[0], rooms[2], rooms[1] };
                CollectionAssert.AreEqual(expected, local.Variants(env with { Owner = rooms[2] }));
                CollectionAssert.AreEqual(new[] { rooms[1], rooms[2] }, local.Variants(chat));
                if (preexisting) Assert.AreEqual(0, local.Variants(env).Length);
                using var reopened = new WorkspaceCatalog(target);
                CollectionAssert.AreEqual(expected, reopened.Variants(env with { Owner = rooms[1] }));
            }

            // Stale links must not prevent exporting surviving rooms. Never
            // advertise a singleton as a navigable family.
            var reduced = Path.Combine(root.FullName, "reduced.zip");
            Write(source, $"conversations/{preset}/{rooms[2]}.json", "{}");
            await transfer.Export("save", preset, "", "", reduced, ct);
            using (var zip = ZipFile.OpenRead(reduced))
            using (var stream = zip.GetEntry("retry-branches.json")!.Open())
            {
                var group = JsonNode.Parse(stream)!.AsArray().Single()!.AsArray();
                CollectionAssert.AreEqual(new[] { rooms[0], rooms[1] }, group.Select(item => item![0]!.ToString()).ToArray());
            }
            Write(source, $"conversations/{preset}/{rooms[1]}.json", "{}");
            var isolated = Path.Combine(root.FullName, "isolated.zip");
            await transfer.Export("save", preset, "", "", isolated, ct);
            using (var zip = ZipFile.OpenRead(isolated)) Assert.IsNull(zip.GetEntry("retry-branches.json"));

            foreach (var field in new[] { 0, 1, 2, 3 })
            {
                var tampered = Path.Combine(root.FullName, $"bad-{field}.zip");
                File.Copy(save, tampered);
                using (var zip = ZipFile.Open(tampered, ZipArchiveMode.Update))
                {
                    var entry = zip.GetEntry("retry-branches.json")!;
                    JsonNode rows;
                    using (var stream = entry.Open()) rows = JsonNode.Parse(stream)!;
                    rows[0]![0]![field] = field == 1 ? "preset" : WorkspaceIds.New();
                    entry.Delete();
                    using var writer = new StreamWriter(zip.CreateEntry("retry-branches.json").Open());
                    writer.Write(rows.ToJsonString());
                }
                var target = new Workspace(Path.Combine(root.FullName, $"target-{field}"), false);
                await using var plugins = Runtime(target);
                await Assert.ThrowsExactlyAsync<InvalidDataException>(() =>
                    new WorkspaceTransfer(target, plugins).Import("save", tampered, ct));
                Assert.IsFalse(RoomLibrary.Exists(Path.Combine(target.Root, "conversations", preset, rooms[0] + ".json")));
            }
        }
        finally { root.Delete(true); }
    }

    [TestMethod]
    public async Task ExportKeepsVerifiedLegacyPluginOwnershipWithoutBundlingOtherProjects()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var source = new Workspace(Path.Combine(root.FullName, "source"));
            var preset = source.InitialPreset().Id;
            await using var runtime = Runtime(source);
            var package = runtime.Install(Pack(root.FullName, preset, legacy: true), inspect: false);
            var transfer = new WorkspaceTransfer(source, runtime);
            async Task<bool> IncludesPlugin(string name)
            {
                var archive = Path.Combine(root.FullName, name + ".zip");
                await transfer.Export("preset", preset, "", "", archive, TestContext.CancellationToken);
                using var zip = ZipFile.OpenRead(archive);
                using var stream = zip.GetEntry("presets/" + preset + ".json")!.Open();
                var record = JsonNode.Parse(stream)!;
                var included = zip.GetEntry("plugins/" + package.Id + ".plugin") != null;
                Assert.AreEqual(included, record.GetObject(PluginRuntime.LegacyOwners).GetString(package.Id) == package.Signer);
                return included;
            }
            var deployment = Path.Combine(SessionFiles.PluginDirectory(source.Root, preset), "fixture", "deployment.json");
            AtomicFile.Write(deployment, """{"signer":"different"}""");
            Assert.IsFalse(await IncludesPlugin("unrelated"));
            AtomicFile.Write(deployment, new JsonObject { ["signer"] = package.Signer }.ToJsonString());
            Assert.IsTrue(await IncludesPlugin("matched"));

            var imported = new Workspace(Path.Combine(root.FullName, "imported"), false);
            var ct = TestContext.CancellationToken;
            await using (var target = Runtime(imported))
                await new WorkspaceTransfer(imported, target).Import("preset", Path.Combine(root.FullName, "matched.zip"), ct);
            await using var reopened = Runtime(new Workspace(imported.Root, false));
            var roundtrip = Path.Combine(root.FullName, "roundtrip.zip");
            await new WorkspaceTransfer(imported, reopened).Export("preset", preset, "", "", roundtrip, ct);
            using var result = ZipFile.OpenRead(roundtrip);
            Assert.IsNotNull(result.GetEntry("plugins/" + package.Id + ".plugin"));
            reopened.RequireScope(package.Id, preset);
            Assert.ThrowsExactly<UnauthorizedAccessException>(() => reopened.RequireScope(package.Id, WorkspaceIds.New()));
        }
        finally { root.Delete(true); }
    }

    [TestMethod]
    public async Task SignedLegacyArchiveImportsDormantAndRetainsCheckpointAndPluginIdentity()
    {
        var root = Directory.CreateTempSubdirectory("minirp-legacy-transfer-");
        try
        {
            var ct = TestContext.CancellationToken;
            var source = new Workspace(Path.Combine(root.FullName, "source"));
            source.Select(source.InitialPreset().Id, null);
            source.Save();
            var preset = source.PresetId;
            var save = Path.Combine(root.FullName, "save.zip");
            await using (var runtime = Runtime(source))
                await new WorkspaceTransfer(source, runtime).Export("save", preset, "", "", save, ct);
            const string plugin = "draft-legacy.plugin";
            using var key = RSA.Create(2048);
            var request = new CertificateRequest("CN=Portable legacy fixture", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            using var signer = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
            using var otherKey = RSA.Create(2048);
            using var otherSigner = new CertificateRequest("CN=Other fixture", otherKey, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1)
                .CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));

            string Archive(string name, string owner, X509Certificate2 certificate, bool damaged = false)
            {
                var package = Path.Combine(root.FullName, name + ".plugin");
                using (var zip = ZipFile.Open(package, ZipArchiveMode.Create))
                {
                    using (var entry = new StreamWriter(zip.CreateEntry("manifest.json").Open()))
                        entry.Write(JsonValues.Serialize(new JsonObject { ["id"] = "draft-legacy", ["packageName"] = "local.minirp.plegacy",
                            ["name"] = "Legacy fixture", ["presetId"] = owner, ["apiVersion"] = 2, ["entry"] = "index.js" }));
                    using var script = new StreamWriter(zip.CreateEntry("index.js").Open());
                    script.Write("throw new Error('Legacy code must stay disabled.');");
                }
                byte[] payload;
                using (var zip = ZipFile.OpenRead(package)) payload = PluginSignature.Payload(zip).Bytes;
                using (var zip = ZipFile.Open(package, ZipArchiveMode.Update))
                {
                    using (var signature = zip.CreateEntry(PluginSignature.EntryName).Open())
                        signature.Write(PluginSignature.Sign(payload, certificate));
                    if (damaged)
                    {
                        zip.GetEntry("index.js")!.Delete();
                        using var script = new StreamWriter(zip.CreateEntry("index.js").Open());
                        script.Write("altered");
                    }
                }
                var archive = Path.Combine(root.FullName, name + ".zip");
                File.Copy(save, archive);
                using (var zip = ZipFile.Open(archive, ZipArchiveMode.Update))
                    zip.CreateEntryFromFile(package, "plugins/" + plugin);
                return archive;
            }

            var invalidScope = Archive("wrong-owner", WorkspaceIds.New(), signer);
            var invalidSignature = Archive("wrong-signature", preset, signer, true);
            var target = new Workspace(Path.Combine(root.FullName, "target"), false);
            await using var imported = Runtime(target);
            var transfer = new WorkspaceTransfer(target, imported);
            await Assert.ThrowsExactlyAsync<InvalidDataException>(() => transfer.Import("save", invalidScope, ct));
            await Assert.ThrowsAsync<CryptographicException>(() => transfer.Import("save", invalidSignature, ct));
            Assert.IsEmpty(target.Presets());
            var valid = Archive("valid", preset, signer);
            await transfer.Import("save", valid, ct);
            Assert.IsTrue(imported.HasLegacyPlugins);
            Assert.IsTrue(imported.PresetDependenciesNeedUpgrade(preset, new()));
            Assert.IsFalse(imported.PresetDependenciesNeedUpgrade(WorkspaceIds.New(), new()));
            var dormant = imported.List().Single(entry => entry.GetString("id") == "draft-legacy");
            Assert.IsTrue(dormant.GetBoolean("compatibilityDisabled"));
            Assert.IsFalse(dormant.GetBoolean("enabled"));
            var installed = Path.Combine(target.Root, "plugins", plugin);
            var original = File.ReadAllBytes(Path.Combine(root.FullName, "valid.plugin"));
            CollectionAssert.AreEqual(original, File.ReadAllBytes(installed));
            await transfer.Import("save", valid, ct);
            await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => transfer.Import("save", Archive("collision", preset, otherSigner), ct));
            CollectionAssert.AreEqual(original, File.ReadAllBytes(installed));
            var roundtrip = Path.Combine(root.FullName, "roundtrip.zip");
            await transfer.Export("save", preset, "", "", roundtrip, ct);
            using (var zip = ZipFile.OpenRead(roundtrip))
            using (var entry = zip.GetEntry("plugins/" + plugin)!.Open())
            using (var bytes = new MemoryStream())
            {
                entry.CopyTo(bytes);
                CollectionAssert.AreEqual(original, bytes.ToArray());
            }
            using var package = File.OpenRead(installed);
            var identity = PluginPackage.ReadArchivedIdentity(package, null)!;
            using var settings = MemoryDb.ReadOnly(Path.Combine(target.Root, "plugins", "data", identity.StorageKey, "settings.sqlite"));
            var scope = PluginScope.Parse(JsonValues.ParseObject(settings.Get("host/scope")!));
            Assert.IsTrue(scope.Allows(preset));
            Assert.IsFalse(scope.Allows(WorkspaceIds.New()));
        }
        finally { root.Delete(recursive: true); }
    }

    [TestMethod]
    public async Task OriginalLegacyContainerArchiveRetainsEveryCheckpointChunkWithDisabledPlugin()
    {
        var archive = Environment.GetEnvironmentVariable("MINIRP_LEGACY_CONTAINER_ARCHIVE");
        if (string.IsNullOrWhiteSpace(archive)) Assert.Inconclusive("Set MINIRP_LEGACY_CONTAINER_ARCHIVE to the original synthetic x86 workspace save.");
        var root = Directory.CreateTempSubdirectory("minirp-original-legacy-transfer-");
        try
        {
            using var zip = ZipFile.OpenRead(archive!);
            using var header = new StreamReader(zip.GetEntry("archive.json")!.Open());
            var preset = JsonValues.ParseObject(header.ReadToEnd()).GetString("preset");
            var target = new Workspace(Path.Combine(root.FullName, "target"), false);
            await using var runtime = Runtime(target);
            var transfer = new WorkspaceTransfer(target, runtime);
            await transfer.Import("save", archive!, TestContext.CancellationToken);
            Assert.IsTrue(runtime.HasLegacyPlugins);
            Assert.IsTrue(runtime.PresetDependenciesNeedUpgrade(preset, new()));
            Assert.HasCount(1, runtime.List());
            var preserved = zip.Entries.Where(entry => entry.FullName.StartsWith("containers/", StringComparison.Ordinal) ||
                entry.FullName.StartsWith("plugins/", StringComparison.Ordinal)).ToArray();
            Assert.IsTrue(preserved.Any(entry => entry.FullName.EndsWith(".plugin", StringComparison.Ordinal)));
            Assert.IsTrue(preserved.Any(entry => entry.FullName.StartsWith("containers/", StringComparison.Ordinal)));
            foreach (var entry in preserved)
            {
                using var input = entry.Open();
                using var expected = new MemoryStream();
                await input.CopyToAsync(expected, TestContext.CancellationToken);
                CollectionAssert.AreEqual(expected.ToArray(), File.ReadAllBytes(Path.Combine(target.Root, entry.FullName)));
            }
            var roundtrip = Path.Combine(root.FullName, "roundtrip.zip");
            await transfer.Export("save", preset, "", "", roundtrip, TestContext.CancellationToken);
            using var restored = ZipFile.OpenRead(roundtrip);
            foreach (var entry in preserved)
            {
                using var original = entry.Open();
                using var current = restored.GetEntry(entry.FullName)!.Open();
                CollectionAssert.AreEqual(SHA256.HashData(original), SHA256.HashData(current));
            }
        }
        finally { root.Delete(recursive: true); }
    }

    [TestMethod]
    public async Task BundledPluginConflictsNeverCommitOrReplaceTheInstalledSigner()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var ct = TestContext.CancellationToken;
            var target = new Workspace(Path.Combine(root.FullName, "target"), false);
            await using var runtime = Runtime(target);
            var preset = WorkspaceIds.New();
            var overflow = Path.Combine(root.FullName, "overflow.zip");
            using (var bundle = ZipFile.Open(overflow, ZipArchiveMode.Create))
            {
                for (var i = 0; i <= PluginRuntime.MaxInstalledPlugins; i++)
                    bundle.CreateEntry($"plugins/fixture-{i}.plugin");
                using var header = new StreamWriter(bundle.CreateEntry("archive.json").Open());
                header.Write(new JsonObject { ["version"] = 2, ["kind"] = "preset", ["preset"] = preset }.ToJsonString());
            }
            var failure = await Assert.ThrowsExactlyAsync<InvalidDataException>(() =>
                new WorkspaceTransfer(target, runtime).Import("preset", overflow, ct));
            StringAssert.Contains(failure.Message, "too many plugin packages");
            Assert.IsEmpty(target.Presets());
            var original = Pack(root.FullName, preset);
            var owned = Path.Combine(root.FullName, "owned.plugin");
            File.Copy(original, owned);
            void Import(string owner, params string[] packages) =>
                runtime.ImportPresetPlugins(owner, new(), root.FullName, packages,
                    _ => Assert.Fail("An invalid bundle reached publication."), ct);
            Assert.ThrowsExactly<InvalidDataException>(() => Import(preset, original));
            Assert.ThrowsExactly<InvalidDataException>(() => Import(WorkspaceIds.New(), owned));
            Assert.ThrowsExactly<InvalidDataException>(() => Import(preset, owned, owned));
            var legacy = Path.Combine(root.FullName, "draft-fixture.plugin");
            File.Copy(Pack(Path.Combine(root.FullName, "legacy"), preset, legacy: true), legacy);
            Assert.ThrowsExactly<InvalidDataException>(() => Import(preset, legacy));
            var package = runtime.Install(owned, inspect: false);
            var replacement = Path.Combine(root.FullName, "replacement");
            var conflicting = Path.Combine(replacement, "owned.plugin");
            File.Copy(Pack(replacement, preset), conflicting);
            Assert.ThrowsExactly<InvalidOperationException>(() => Import(preset, conflicting));
            CollectionAssert.AreEqual(File.ReadAllBytes(owned), File.ReadAllBytes(runtime.ExportablePlugin(package.Id)));
        }
        finally { root.Delete(true); }
    }

    [TestMethod]
    public async Task ArchiveValidationRejectsInvalidReferencesBeforePublishing()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var ct = TestContext.CancellationToken;
            var target = new Workspace(Path.Combine(root.FullName, "target"), false);
            await using var runtime = Runtime(target);
            var importer = new WorkspaceTransfer(target, runtime);
            var preset = WorkspaceIds.New();
            var room = WorkspaceIds.New();
            var hash = new string('a', 64);
            var path = Path.Combine(root.FullName, "archive.zip");
            foreach (var mutation in new[] { "empty", "missing-preset", "missing-room", "foreign-path", "room-plugin", "room-overlay", "oversized-block", "malformed-snapshot",
                         "unowned-avatar", "missing-file", "missing-research", "oversized-world", "room-collision" })
            {
                var kind = mutation == "unowned-avatar" ? "preset" : "room";
                using (var archive = ZipFile.Open(path, ZipArchiveMode.Create))
                {
                    void Add(string name, JsonObject value)
                    {
                        using var writer = new StreamWriter(archive.CreateEntry(name).Open());
                        writer.Write(value.ToJsonString());
                    }
                    if (mutation != "empty")
                    {
                        Add("archive.json", new() { ["version"] = 2, ["kind"] = kind,
                            ["room"] = room, ["preset"] = preset });
                    }
                    if (mutation is not ("empty" or "missing-preset")) Add($"presets/{preset}.json", new() { ["id"] = preset });
                    var document = new JsonObject { ["id"] = room, ["preset"] = preset };
                    switch (mutation)
                    {
                        case "foreign-path": Add("unrelated/data.json", new()); break;
                        case "room-plugin": Add("plugins/other.plugin", new()); break;
                        case "room-overlay": Add($"plugins/{PluginRuntime.WritableAssetArea}/signed/{preset}/other", new()); break;
                        case "malformed-snapshot":
                        {
                            const string version = "broken";
                            var world = Path.Combine(root.FullName, "versions", version, "world.json");
                            Directory.CreateDirectory(Path.GetDirectoryName(world)!);
                            using var data = new MemoryStream("{invalid"u8.ToArray());
                            VersionBlocks.Save(world, data, ct);
                            var manifestFile = world + VersionBlocks.Extension;
                            archive.CreateEntryFromFile(manifestFile, $"versions/{version}/world.json");
                            var block = VersionBlocks.Read(manifestFile).Hashes.Single();
                            archive.CreateEntryFromFile(VersionBlocks.Blob(root.FullName, block), VersionBlocks.Area + "/" + block);
                            document["blocks"] = new JsonArray(new JsonObject { ["version"] = version });
                            break;
                        }
                        case "oversized-block":
                            using (var stream = archive.CreateEntry(VersionBlocks.Area + "/" + hash).Open())
                                stream.Write(new byte[VersionBlocks.Size + 1025]);
                            break;
                        case "unowned-avatar": Add("attachments/" + WorkspaceIds.New(), new()); break;
                        case "missing-file":
                            document["attachments"] = Attachments(AgentAssetStorage.FilePrefix + WorkspaceIds.New());
                            break;
                        case "missing-research":
                            document["world"] = new JsonObject { ["research_assets"] = new JsonObject
                            {
                                ["minirp://assets/minirp.base/research-" + new string('b', 32)] = new JsonObject { ["hash"] = hash }
                            } };
                            break;
                        case "oversized-world":
                            const int length = 256 * 1024 * 1024 + 1;
                            var blocks = Enumerable.Repeat(hash, length / VersionBlocks.Size + 1).ToArray();
                            var checksum = AgentContainer.Hash(System.Text.Encoding.ASCII.GetBytes("268435457:" + string.Concat(blocks)));
                            var layout = new JsonObject { ["version"] = 1, ["length"] = length,
                                ["blocks"] = new JsonArray(blocks.Select(item => (JsonNode?)JsonValue.Create(item)).ToArray()),
                                ["checksum"] = checksum };
                            Add("versions/000000000001/world.json", layout);
                            var source = new Workspace(Path.Combine(root.FullName, "large"));
                            source.Select(source.InitialPreset().Id, null);
                            source.Chat.GetArray("blocks").AddNode(new JsonObject { ["version"] = "000000000001" });
                            source.Save();
                            Write(source, "versions/000000000001/world.json.blocks", layout.ToJsonString());
                            await using (var plugins = Runtime(source))
                                await Assert.ThrowsExactlyAsync<InvalidDataException>(() =>
                                    new WorkspaceTransfer(source, plugins).Export("room", source.PresetId, source.ChatId, "",
                                        Path.Combine(root.FullName, "oversized.zip"), ct));
                            break;
                        case "room-collision":
                            Write(target, $"conversations/{WorkspaceIds.New()}/{room}.json", "{}");
                            break;
                    }
                    if (kind == "room" && mutation is not ("empty" or "missing-room")) Add($"conversations/{preset}/{room}.json", document);
                }
                if (mutation == "room-collision")
                    await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => importer.Import(kind, path, ct));
                else
                {
                    var error = await Assert.ThrowsExactlyAsync<InvalidDataException>(() => importer.Import(kind, path, ct), mutation);
                    if (mutation == "malformed-snapshot") Assert.IsInstanceOfType<System.Text.Json.JsonException>(error.InnerException);
                }
                Assert.IsEmpty(target.Presets());
                Assert.IsFalse(Directory.Exists(Path.Combine(target.Root, VersionBlocks.Area)));
                File.Delete(path);
            }
        }
        finally { root.Delete(true); }
    }

    [TestMethod]
    public async Task LegacyPresetExportsKeepTheUpgradeGateUntilVerificationSucceeds()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var ct = TestContext.CancellationToken;
            var id = WorkspaceIds.New();
            var source = new Workspace(Path.Combine(root.FullName, "legacy"), false);
            var config = new JsonObject { ["id"] = id, ["name"] = "Upgrade fixture",
                ["setup_status"] = "complete", ["chat_mode"] = "character" };
            Write(source, $"presets/{id}.json", config.ToJsonString());
            source.UsePreset(id);
            Assert.IsTrue(source.UpgradeRequired);
            await using var plugins = Runtime(source);
            var exporter = new WorkspaceTransfer(source, plugins);
            foreach (var verified in new[] { false, true })
            {
                if (verified) await source.VerifyUpgrade(plugins, ct);
                else await Assert.ThrowsAsync<OperationCanceledException>(() =>
                    source.VerifyUpgrade(plugins, new CancellationToken(true)));
                Assert.AreEqual(!verified, source.UpgradeRequired);
                var name = verified ? "verified" : "interrupted";
                var file = Path.Combine(root.FullName, name + ".zip");
                await exporter.Export("preset", id, "", "", file, ct);
                using (var zip = ZipFile.OpenRead(file))
                using (var header = zip.GetEntry("archive.json")!.Open())
                {
                    Assert.AreEqual(verified ? 1 : 0, JsonNode.Parse(header).GetInt32("preset_format", -1));
                    Assert.IsFalse(zip.Entries.Any(entry => entry.Name == "verified-library-v1"));
                }
                var target = new Workspace(Path.Combine(root.FullName, name), false);
                await using var runtime = Runtime(target);
                var transfer = new WorkspaceTransfer(target, runtime);
                await transfer.Import("preset", file, ct);
                await transfer.Import("preset", file, ct);
                var reopened = new Workspace(target.Root, false);
                reopened.UsePreset(id);
                Assert.AreEqual(!verified, reopened.UpgradeRequired);
            }
        }
        finally { root.Delete(true); }
    }

    [TestMethod]
    public async Task ExportRejectsAmbiguousAttachmentNamesWithoutReplacingTheDestination()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var ct = TestContext.CancellationToken;
            var source = new Workspace(Path.Combine(root.FullName, "source"));
            source.Select(source.InitialPreset().Id, null);
            await using var plugins = Runtime(source);
            var file = Path.Combine(root.FullName, "existing.zip");
            File.WriteAllText(file, "previous");
            var attachments = Attachments("Fixture");
            attachments.AddNode(new JsonObject { ["id"] = "fixture" });
            source.Chat["attachments"] = attachments;
            source.Save();
            Write(source, "attachments/Fixture", "media");
            Write(source, "attachments/fixture", "media");
            var transfer = new WorkspaceTransfer(source, plugins);
            var error = await Assert.ThrowsExactlyAsync<InvalidDataException>(() =>
                transfer.Export("room", source.PresetId, source.ChatId, "", file, ct));
            StringAssert.Contains(error.Message, "duplicate paths");
            Assert.AreEqual("previous", File.ReadAllText(file));
            Assert.IsEmpty(Directory.EnumerateFiles(root.FullName, "*.tmp"));
            Assert.IsEmpty(Directory.EnumerateDirectories(Path.Combine(source.Root, "trash"), "archive-*"));
            Assert.ThrowsExactly<InvalidDataException>(() =>
                WorkspaceTransfer.EnsureUnlinked(Path.Combine(root.FullName, "outside"), source.Root));
        }
        finally { root.Delete(true); }
    }

    [TestMethod]
    public async Task MixedCompressedHistoryReusesBlocksAndRejectsMalformedLiveRecords()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var ct = TestContext.CancellationToken;
            var source = new Workspace(Path.Combine(root.FullName, "source"));
            source.Select(source.InitialPreset().Id, null);
            await using var plugins = Runtime(source);
            var exporter = new WorkspaceTransfer(source, plugins);
            var preset = source.PresetId;
            var room = source.ChatId;
            var archive = Path.Combine(root.FullName, "legacy.zip");
            Task Export() => exporter.Export("save", preset, "", "", archive, ct);
            var record = Path.Combine(source.Root, "conversations", preset, room + ".json");
            // Exercise the malformed pre-Library format before the first modern save.
            AtomicFile.Write(record, JsonValues.Serialize(source.Chat));
            var original = File.ReadAllBytes(record);
            File.WriteAllText(record, "[]");
            await Assert.ThrowsExactlyAsync<InvalidDataException>(Export);
            using (var huge = File.OpenWrite(record)) huge.SetLength((256L << 20) + 1);
            await Assert.ThrowsExactlyAsync<InvalidDataException>(Export);
            Assert.IsFalse(File.Exists(archive));
            File.WriteAllBytes(record, original);
            Assert.IsFalse(WorkspaceTransfer.SameFile("", record, ct));
            var missing = Path.Combine(source.Root, "versions", "orphan", "env.sqlite");
            Directory.CreateDirectory(Path.GetDirectoryName(missing)!);
            using (var empty = new LibraryDb(missing, true))
            {
                empty.Begin([], "versionchange", 1);
                empty.CreateStore("empty", new());
                empty.Commit();
            }
            source.Chat.GetArray("blocks").AddNode(new JsonObject { ["version"] = "orphan", ["kind"] = "user", ["id"] = "early" });
            Assert.IsFalse(WorkspaceTransfer.SameFile(archive, record, ct));
            Write(source, $"conversations/{preset}/scratch.json", "[]");
            Assert.IsFalse(WorkspaceTransfer.SameFile(record, Path.Combine(Path.GetDirectoryName(record)!, "scratch.json"), ct));
            foreach (var version in new[] { "oldone", "oldtwo" })
            {
                source.Chat.GetArray("blocks").AddNode(new JsonObject { ["id"] = version, ["kind"] = "user", ["version"] = version });
                var directory = Directory.CreateDirectory(Path.Combine(source.Root, "versions", version));
                using var stream = File.Create(Path.Combine(directory.FullName, "world.json.gz"));
                using var gzip = new GZipStream(stream, CompressionLevel.Fastest);
                gzip.Write("""{"phase":"shared"}"""u8);
                Write(source, $"versions/{version}/copilot.json", """{"mode":"detailed"}""");
            }
            source.Save();
            await Export();
            using (var zip = ZipFile.OpenRead(archive))
            {
                Assert.IsFalse(zip.Entries.Any(item => item.Name is "scratch.json" or "world.json.gz"));
                Assert.IsNotNull(zip.GetEntry("versions/orphan/env.sqlite"));
                foreach (var filename in new[] { "world.json", "copilot.json" })
                {
                    string Manifest(string version)
                    {
                        using var reader = new StreamReader(zip.GetEntry($"versions/{version}/{filename}")!.Open());
                        return reader.ReadToEnd();
                    }
                    Assert.AreEqual(Manifest("oldone"), Manifest("oldtwo"));
                }
            }
            var target = new Workspace(Path.Combine(root.FullName, "target"), false);
            await using var runtime = Runtime(target);
            await new WorkspaceTransfer(target, runtime).Import("save", archive, ct);
            foreach (var version in new[] { "oldone", "oldtwo" })
            {
                var directory = Path.Combine(target.Root, "versions", version);
                Assert.AreEqual("shared", ConversationVersions.Read(Path.Combine(directory, "world.json")).GetString("phase"));
                Assert.AreEqual("detailed", ConversationVersions.Read(Path.Combine(directory, "copilot.json")).GetString("mode"));
            }
        }
        finally { root.Delete(true); }
    }

    [TestMethod]
    public async Task LegacyArchiveCannotShadowAnExistingRevisionInEitherDirection()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var ct = TestContext.CancellationToken;
            var source = new Workspace(Path.Combine(root.FullName, "source"));
            source.Select(source.InitialPreset().Id, null);
            const string revision = "012345abcdef";
            const string relative = "versions/" + revision + "/world.json";
            const string original = """{"phase":"original"}""";
            const string conflict = """{"phase":"conflict"}""";
            source.Chat.GetArray("blocks").AddNode(new JsonObject { ["id"] = "a", ["version"] = revision });
            source.Save();
            Write(source, relative, original);
            await using var runtime = Runtime(source);
            var current = Path.Combine(root.FullName, "room.zip");
            var required = AgentAssetStorage.FilePrefix + WorkspaceIds.New();
            source.Chat["attachments"] = Attachments(required);
            source.Save();
            var exporter = new WorkspaceTransfer(source, runtime);
            await Assert.ThrowsExactlyAsync<InvalidDataException>(() =>
                exporter.Export("room", source.PresetId, source.ChatId, "", current, ct));
            Assert.IsFalse(File.Exists(current));
            Write(source, "attachments/" + required, "fixture");
            await new WorkspaceTransfer(source, runtime).Export("room", source.PresetId, source.ChatId, "", current, ct);

            string Legacy(string name, string payload)
            {
                var file = Path.Combine(root.FullName, name + ".zip");
                File.Copy(current, file);
                using var archive = ZipFile.Open(file, ZipArchiveMode.Update);
                foreach (var entry in archive.Entries.Where(entry => entry.FullName.StartsWith("version-blocks/", StringComparison.Ordinal)).ToArray())
                    entry.Delete();
                archive.GetEntry("archive.json")!.Delete();
                archive.GetEntry(relative)!.Delete();
                using (var writer = new StreamWriter(archive.CreateEntry("archive.json").Open()))
                    writer.Write(new JsonObject { ["version"] = 1, ["kind"] = "room",
                        ["preset"] = source.PresetId, ["room"] = source.ChatId }.ToJsonString());
                using (var writer = new StreamWriter(archive.CreateEntry(relative).Open())) writer.Write(payload);
                return file;
            }
            var old = Legacy("old", original);
            var bad = Legacy("bad", conflict);
            var target = new Workspace(Path.Combine(root.FullName, "target"), false);
            await using var plugins = Runtime(target);
            var transfer = new WorkspaceTransfer(target, plugins);
            await transfer.Import("room", old, ct);
            var path = Path.Combine(target.Root, relative);
            Assert.IsTrue(File.Exists(path + VersionBlocks.Extension));
            Assert.IsFalse(File.Exists(path));
            await transfer.Import("room", current, ct);
            await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => transfer.Import("room", bad, ct));
            Assert.AreEqual("original", ConversationVersions.Read(path).GetString("phase"));

            var legacy = new Workspace(Path.Combine(root.FullName, "legacy"), false);
            Write(legacy, $"conversations/{WorkspaceIds.New()}/{WorkspaceIds.New()}.json", "{}");
            Write(legacy, relative, conflict);
            await using var local = Runtime(legacy);
            var restore = new WorkspaceTransfer(legacy, local);
            await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => restore.Import("room", current, ct));
            await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => restore.Import("room", old, ct));
            Assert.IsEmpty(legacy.Presets());
            Write(legacy, relative, original);
            await restore.Import("room", current, ct);
            Assert.AreEqual("original", ConversationVersions.Read(Path.Combine(legacy.Root, relative)).GetString("phase"));
        }
        finally { root.Delete(true); }
    }

    [TestMethod]
    [DataRow("room")]
    [DataRow("save")]
    public async Task ScopedPluginDatabasesAndLiveJournalsRoundTripWithoutSiblingLeakage(string kind)
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var ct = TestContext.CancellationToken;
            var source = new Workspace(Path.Combine(root.FullName, "source"));
            source.Select(source.InitialPreset().Id, null);
            var room = source.ChatId;
            var preset = source.PresetId;
            var sibling = WorkspaceIds.New();
            var scene = WorkspaceIds.New();
            source.Chat["ensemble"] = new JsonObject
            {
                ["private_chats"] = new JsonArray(new JsonObject { ["id"] = scene })
            };
            source.Save();
            AtomicFile.Write(Path.Combine(source.ChatRoot, RunTraceJournal.FileName), "");
            var editor = SessionFiles.PresetDirectory(source.Root, preset);
            AtomicFile.Write(Path.Combine(editor, "blocks.json"), "[]");
            AtomicFile.Write(Path.Combine(editor, RunTraceJournal.FileName), "");
            var overlay = $"plugins/{PluginRuntime.WritableAssetArea}/fixture/{preset}/overlay-1_a";
            Write(source, overlay, "fixture");
            Write(source, $"plugins/data/fixture/room/invalid.name.sqlite", "unsupported");
            var files = new Dictionary<string, bool>
            {
                ["room/" + room] = true, ["chat/" + room] = true, ["chat/" + room + "/" + scene] = true,
                ["chat/" + room + "/" + sibling] = false, ["room/" + sibling] = false,
                ["preset/" + preset] = kind == "save", ["session/preset-" + preset] = kind == "save",
                ["session/chat-" + room] = true, ["session/fetch-" + room + "-job"] = true,
                ["session/chat-" + sibling] = false, ["unknown/" + room] = false
            };
            string State(string area, string key) => $"plugins/{area}/fixture/{key}.sqlite";
            foreach (var area in new[] { "data", "structured" })
            foreach (var key in files.Keys)
            {
                using var db = new MemoryDb(Path.Combine(source.Root, State(area, key)));
                db.Write("value", key);
            }
            await using var plugins = Runtime(source);
            var archive = Path.Combine(root.FullName, "archive.zip");
            await new WorkspaceTransfer(source, plugins).Export(kind, preset, room, "", archive, ct);
            var target = new Workspace(Path.Combine(root.FullName, "target"), false);
            await using var runtime = Runtime(target);
            var importer = new WorkspaceTransfer(target, runtime);
            using (var zip = ZipFile.OpenRead(archive))
                Assert.IsFalse(zip.Entries.Any(item => item.Name == "invalid.name.sqlite"));
            if (kind == "room")
            {
                foreach (var key in files.Where(item => !item.Value).Select(item => item.Key))
                {
                    var injected = Path.Combine(root.FullName, "injected.zip");
                    File.Copy(archive, injected, overwrite: true);
                    var name = State("data", key);
                    using (var zip = ZipFile.Open(injected, ZipArchiveMode.Update))
                        zip.CreateEntryFromFile(Path.Combine(source.Root, name), name);
                    await Assert.ThrowsExactlyAsync<InvalidDataException>(() => importer.Import(kind, injected, ct));
                    Assert.IsEmpty(target.Presets());
                }
            }
            await importer.Import(kind, archive, ct);
            Assert.AreEqual(kind == "save", File.Exists(Path.Combine(target.Root, overlay)));
            foreach (var area in new[] { "data", "structured" })
            foreach (var (key, expected) in files)
            {
                var path = Path.Combine(target.Root, State(area, key));
                Assert.AreEqual(expected, File.Exists(path), key);
                if (!expected) continue;
                using var db = MemoryDb.ReadOnly(path);
                Assert.AreEqual(key, db.Get("value"));
            }
        }
        finally { root.Delete(true); }
    }

    [TestMethod]
    [DataRow("chat")]
    [DataRow("env")]
    [DataRow("search")]
    [DataRow("copilot")]
    public async Task RoomArchiveRestoresOnlyReferencedWorkspaceDeltas(string role)
    {
        var ct = TestContext.CancellationToken;
        var root = Directory.CreateTempSubdirectory("minirp-room-transfer-");
        try
        {
            var source = new Workspace(Path.Combine(root.FullName, "source"));
            source.Select(source.InitialPreset().Id, null);
            var preset = source.PresetId;
            var disk = Path.Combine(root.FullName, "workspace.raw");
            var image = new string('b', 64);
            await AgentContainer.Restore(source.Root, preset, disk, null, ct);
            using (var file = File.OpenWrite(disk)) file.WriteByte(71);
            await AgentContainer.Checkpoint(source.Root, preset, disk, image, ct);
            var rollbackBlock = new byte[4 * 1024 * 1024];
            rollbackBlock[0] = 71;
            var rollbackHash = AgentContainer.Hash(rollbackBlock);
            await using (var compressed = new GZipStream(File.Create(AgentContainer.Blob(source.Root, preset, rollbackHash)), CompressionLevel.Fastest))
                await compressed.WriteAsync(rollbackBlock, ct);
            var legacy = new JsonObject { ["version"] = 2, ["image"] = new string('a', 64),
                ["bytes"] = 512L * 1024 * 1024, ["chunks"] = new JsonObject { ["0"] = rollbackHash } };
            using (var file = File.OpenWrite(disk)) file.WriteByte(87);
            var snapshot = await AgentContainer.Checkpoint(source.Root, preset, disk, image, ct, legacy);
            using (var db = new MemoryDb(SessionFiles.Conversation(source.ChatRoot, role)))
                db.Write(AgentContainer.StateKey, JsonValues.Serialize(snapshot), internalWrite: true);
            source.Save();
            await using var runtime = Runtime(source);
            var archive = Path.Combine(root.FullName, "single.minirp-room");
            await new WorkspaceTransfer(source, runtime).Export("room", preset, source.ChatId, "", archive, ct);
            using (var zip = ZipFile.OpenRead(archive))
            {
                var entries = zip.Entries.Where(e => e.FullName.StartsWith(AgentContainer.Storage + "/")).Select(e => e.Name).ToArray();
                CollectionAssert.AreEquivalent(AgentContainer.References(snapshot).ToArray(), entries);
                Assert.AreEqual(2, entries.Length);
                Assert.IsFalse(zip.Entries.Any(e => e.Name.EndsWith(".raw") || e.Name.EndsWith(".squashfs")));
                Assert.IsLessThan(1024L * 1024, new FileInfo(archive).Length);
            }

            var target = new Workspace(Path.Combine(root.FullName, "target"), seedDefaultPreset: false);
            await using var plugins = Runtime(target);
            var damaged = Path.Combine(root.FullName, "missing-chunk.zip");
            File.Copy(archive, damaged);
            using (var zip = ZipFile.Open(damaged, ZipArchiveMode.Update))
                zip.Entries.Single(entry => entry.FullName.StartsWith(AgentContainer.Storage + "/") && entry.Name == rollbackHash).Delete();
            var importer = new WorkspaceTransfer(target, plugins);
            await Assert.ThrowsExactlyAsync<InvalidDataException>(() => importer.Import("room", damaged, ct));
            Assert.IsEmpty(target.Presets());
            await importer.Import("room", archive, ct);
            var restoredDb = SessionFiles.Conversation(Path.Combine(target.Root, "conversations", preset, source.ChatId), role);
            Assert.IsTrue(File.Exists(restoredDb));
            await importer.Import("room", archive, ct);
            File.WriteAllBytes(restoredDb + "-wal", [1]);
            await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => importer.Import("room", archive, ct));
            CollectionAssert.AreEqual(new byte[] { 1 }, File.ReadAllBytes(restoredDb + "-wal"));
            File.Delete(restoredDb + "-wal");
            target.Select(preset, source.ChatId);
            using var restored = MemoryDb.ReadOnly(SessionFiles.Conversation(target.ChatRoot, role));
            var state = JsonValues.ParseObject(restored.Get(AgentContainer.StateKey)!);
            await AgentContainer.Restore(target.Root, preset, disk, state, ct);
            using (var recovered = File.OpenRead(disk)) Assert.AreEqual(87, recovered.ReadByte());
            var rollback = AgentContainer.LegacyRollback(state);
            Assert.IsTrue(JsonNode.DeepEquals(legacy, rollback));
            await AgentContainer.Restore(target.Root, preset, disk, rollback, ct);
            using (var recovered = File.OpenRead(disk)) Assert.AreEqual(71, recovered.ReadByte());
        }
        finally { root.Delete(true); }
    }

    [TestMethod]
    public async Task SaveRestoresBothRevisionsOfMigratedResearchAssets()
    {
        var ct = TestContext.CancellationToken;
        var root = Directory.CreateTempSubdirectory("minirp-research-transfer-");
        try
        {
            const string url = "https://fixture.invalid/page";
            var source = new Workspace(Path.Combine(root.FullName, "source"));
            source.Select(source.InitialPreset().Id, null);
            source.State.GetObject("pages")[url] = new JsonObject { ["url"] = url, ["title"] = "Page", ["content"] = "Initial body" };
            source.State.GetObject("search_cache")["query"] = new JsonArray(new JsonObject
            {
                ["url"] = url, ["title"] = "Result", ["snippet"] = "Useful result"
            });
            var migrated = SearchCache.ForRoom(source);
            migrated.EnsureMigrated();
            var page = AssetUrlValue.Read(migrated.GetPage(url)!["assetUrl"]);
            var result = AssetUrlValue.Read(migrated.GetQuery("query")!.Single()!["assetUrl"]);
            Assert.IsTrue(ResearchAssets.IsUrl(page));
            Assert.IsTrue(ResearchAssets.IsUrl(result));
            Assert.AreEqual("Initial body", migrated.TryGetAsset(page)!.Content);
            var version = ConversationVersions.Capture(source, new Dictionary<string, AgentSession>());
            source.Chat.GetArray("blocks").AddNode(new JsonObject { ["kind"] = "reply_end", ["id"] = "checkpoint", ["version"] = version });
            var assets = new ResearchAssets(source, source.State);
            Assert.IsFalse(assets.Open(page).Writable);
            await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(() =>
                assets.Edit("ripgrep", page, new() { ["edits"] = new JsonArray(new JsonObject { ["start"] = 0, ["end"] = 1,
                    ["expect"] = new JsonObject { ["base64"] = "SQ==" }, ["replace"] = new JsonObject { ["base64"] = "Rg==" } }) }, ct));
            var updated = SearchCache.Encode(new JsonObject
            {
                ["url"] = url, ["title"] = "Page", ["content"] = "Fnitial body"
            }, SearchCache.NewAssetUrl(), page: true);
            migrated.WriteRetained([updated], new Dictionary<string, JsonObject>(StringComparer.Ordinal)
            {
                [url] = SearchCache.PublicRecord(updated)
            }, new Dictionary<string, JsonArray>(StringComparer.Ordinal));
            source.Save();
            var oldHash = migrated.TryGetAsset(page)!.Hash;
            var currentHash = updated.Hash;
            Assert.AreEqual("Initial body", migrated.TryGetAsset(page)!.Content);
            Assert.AreEqual("Fnitial body", migrated.TryGetAsset(updated.Url)!.Content);
            Assert.IsTrue(File.Exists(SearchCache.RoomLocation(source.Root, source.PresetId, source.ChatId)));
            Assert.IsFalse(File.Exists(ResearchAssets.PathFor(source.Root, source.PresetId, currentHash)));

            await using var sourcePlugins = Runtime(source);
            var archive = Path.Combine(root.FullName, "portable.zip");
            await new WorkspaceTransfer(source, sourcePlugins).Export("save", source.PresetId, "", "", archive, ct);
            using (var zip = ZipFile.OpenRead(archive))
            {
                Assert.IsNotNull(zip.GetEntry($"{ResearchAssets.Area}/{source.PresetId}/{currentHash}"));
                Assert.IsNotNull(zip.GetEntry($"{ResearchAssets.Area}/{source.PresetId}/{oldHash}"));
            }
            var target = new Workspace(Path.Combine(root.FullName, "target"), seedDefaultPreset: false);
            await using var targetPlugins = Runtime(target);
            await new WorkspaceTransfer(target, targetPlugins).Import("save", archive, ct);
            Assert.IsTrue(File.Exists(SearchCache.RoomLocation(target.Root, source.PresetId, source.ChatId)));
            target.Select(source.PresetId, source.ChatId);
            var current = new ResearchAssets(target, target.State);
            var currentCache = SearchCache.ForRoom(target);
            Assert.AreEqual(updated.Url, AssetUrlValue.Read(currentCache.GetPage(url)!["assetUrl"]));
            Assert.AreEqual("Fnitial body", current.DocumentAt(updated.Url).GetString("content"));
            Assert.AreEqual("Initial body", current.DocumentAt(page).GetString("content"));
            Assert.AreEqual("Useful result", current.DocumentAt(result).GetString("snippet"));
            var fork = ConversationVersions.Fork(target, "checkpoint", [], afterReply: true, seedDraft: false);
            target.Select(source.PresetId, fork.Id);
            Assert.AreEqual(page, AssetUrlValue.Read(SearchCache.ForRoom(target).GetPage(url)!["assetUrl"]));
            Assert.AreEqual("Initial body", new ResearchAssets(target, target.State).DocumentAt(page).GetString("content"));
        }
        finally { root.Delete(recursive: true); }
    }

    [TestMethod]
    public async Task EnsembleEnvCheckpointRestoresSceneMembershipAndIndependentActorMemory()
    {
        var ct = TestContext.CancellationToken;
        var root = Directory.CreateTempSubdirectory("minirp-ensemble-branch-");
        try
        {
            var source = new Workspace(Path.Combine(root.FullName, "source"));
            source.Select(source.InitialPreset().Id, null);
            var scene = WorkspaceIds.New();
            source.Chat["mode"] = "ensemble";
            source.Chat["ensemble"] = new JsonObject
            {
                ["agents"] = new JsonArray(new JsonObject { ["id"] = "guide", ["name"] = "Guide" }),
                ["chats"] = new JsonArray(new JsonObject { ["id"] = scene, ["name"] = "Original scene",
                    ["members"] = new JsonObject { ["guide"] = 0 }, ["blocks"] = new JsonArray() })
            };
            source.Chat["_copilot"] = new JsonObject { ["role"] = "original player" };
            var actor = SessionFiles.Ensemble(source.ChatRoot, "guide", "chat");
            using var memory = new MemoryDb(actor);
            memory.Write("memory", "original");
            var version = ConversationVersions.Capture(source, new Dictionary<string, AgentSession>());
            source.Chat.GetArray("blocks").AddNode(new JsonObject
            {
                ["id"] = "world-checkpoint", ["agent"] = "env", ["kind"] = "user", ["content"] = "Rename the scene", ["version"] = version
            });
            source.Chat.GetObject("ensemble").GetArray("chats")[0]!["name"] = "Updated scene";
            memory.Write("memory", "updated", 1);
            source.Save();

            await using var sourcePlugins = Runtime(source);
            var archive = Path.Combine(root.FullName, "save.zip");
            await new WorkspaceTransfer(source, sourcePlugins).Export("save", source.PresetId, "", "", archive, ct);
            var target = new Workspace(Path.Combine(root.FullName, "target"), seedDefaultPreset: false);
            await using var targetPlugins = Runtime(target);
            await new WorkspaceTransfer(target, targetPlugins).Import("save", archive, ct);
            target.Select(source.PresetId, source.ChatId);
            var fork = ConversationVersions.Fork(target, "world-checkpoint", [], afterReply: false, seedDraft: true, agent: "env");
            target.Select(source.PresetId, fork.Id);
            Assert.AreEqual("ensemble", target.Mode);
            Assert.AreEqual("original player", target.Chat.GetObject("_copilot").GetString("role"));
            Assert.AreEqual("Original scene", target.Chat.GetObject("ensemble").GetArray("chats").Single().GetString("name"));
            Assert.AreEqual("env", target.Chat.GetObject("draft").GetString("agent"));
            using var restored = new MemoryDb(SessionFiles.Ensemble(target.ChatRoot, "guide", "chat"));
            Assert.AreEqual("original", restored.Get("memory"));
            Assert.AreEqual("updated", memory.Get("memory"));
        }
        finally { root.Delete(recursive: true); }
    }

    [TestMethod]
    public async Task ImportsMergeIntoLiveKnowledgeAndConflictsRollBackTheWholeArchive()
    {
        var ct = TestContext.CancellationToken;
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var source = new Workspace(Path.Combine(root.FullName, "source"), seedDefaultPreset: false);
            var target = new Workspace(Path.Combine(root.FullName, "target"), seedDefaultPreset: false);
            await using var sourcePlugins = Runtime(source);
            await using var targetPlugins = Runtime(target);
            var export = new WorkspaceTransfer(source, sourcePlugins);
            var import = new WorkspaceTransfer(target, targetPlugins);
            var preset = WorkspaceIds.New();
            var room = WorkspaceIds.New();
            var config = new JsonObject { ["id"] = preset, ["name"] = "Fixture" };
            foreach (var workspace in new[] { source, target }) PresetLibrary.Write(workspace.Root, preset, config);
            var remote = new PresetKnowledge(source.Root, preset);
            var local = new PresetKnowledge(target.Root, preset);
            var item = new JsonObject { ["title"] = "Signal", ["category"] = "Rules", ["body"] = "Blue" };
            var id = WorkspaceIds.New();
            LibraryProjectionFixture.EditKnowledge(local, db => db.Put("entries", id, item));
            LibraryProjectionFixture.EditKnowledge(local, db => db.Delete("entries", id));
            LibraryProjectionFixture.EditKnowledge(remote, db => db.Put("entries", id, item));
            var path = Path.Combine(root.FullName, "fixture.minirp-preset");
            await export.Export("preset", preset, "", "", path, ct);
            Assert.IsTrue((await import.ImportWithResult("preset", path, ct)).Changed);
            Assert.IsFalse((await import.ImportWithResult("preset", path, ct)).Changed);
            Assert.AreEqual("Blue", local.Records(ct).Single().Record.GetString("body"));
            LibraryProjectionFixture.EditKnowledge(local, db =>
            {
                var record = db.Get("entries", id)!.AsObject();
                record["body"] = "Red";
                db.Put("entries", id, record);
            });
            LibraryProjectionFixture.EditKnowledge(remote, db => db.Put("entries", WorkspaceIds.New(), item));
            var relative = $"conversations/{preset}/{room}.json";
            Write(source, relative, new JsonObject { ["id"] = room, ["name"] = "Test" }.ToJsonString());
            var save = Path.Combine(root.FullName, "fixture.minirp-save");
            await export.Export("save", preset, "", "", save, ct);
            await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => import.Import("save", save, ct));
            Assert.IsFalse(RoomLibrary.Exists(Path.Combine(target.Root, relative)));
            Assert.AreEqual("Red", local.Entries(ct).Single().Body);
        }
        finally { root.Delete(true); }
    }

    [TestMethod]
    public async Task PresetAndSaveRestoreSignedPluginsAndConversationState()
    {
        var ct = TestContext.CancellationToken;
        var root = Path.Combine(Path.GetTempPath(), "minirp-transfer-" + WorkspaceIds.New());
        var source = new Workspace(Path.Combine(root, "source"), seedDefaultPreset: false);
        var target = new Workspace(Path.Combine(root, "target"), seedDefaultPreset: false);
        try
        {
            await using var sourcePlugins = Runtime(source);
            await using var targetPlugins = Runtime(target);
            var transfer = new WorkspaceTransfer(source, sourcePlugins);
            var restore = new WorkspaceTransfer(target, targetPlugins);
            var preset = WorkspaceIds.New();
            var room = WorkspaceIds.New();
            var ensemble = WorkspaceIds.New();
            var child = WorkspaceIds.New();
            var version = JsonValues.NewId();
            var attachment = JsonValues.NewId();
            var hiddenAttachment = JsonValues.NewId();
            var owned = JsonValues.NewId();
            var linked = JsonValues.NewId();
            Write(source, $"attachments/{owned}", "branch-owned asset");
            Write(source, $"attachments/{linked}", "branch-linked asset");
            var config = $"presets/{preset}.json";
            Write(source, config, new JsonObject { ["id"] = preset, ["name"] = "Portable fixture" }.ToJsonString());
            var knowledgeId = WorkspaceIds.New();
            LibraryProjectionFixture.EditKnowledge(new PresetKnowledge(source.Root, preset), db => db.Put("entries", knowledgeId,
                new JsonObject { ["category"] = "Rules", ["title"] = "Harbor rules", ["body"] = "At low tide, follow the painted stakes." }));
            Write(source, $"conversations/{preset}/{room}.json", new JsonObject
            {
                ["id"] = room, ["name"] = "Regular room",
                ["blocks"] = new JsonArray(new JsonObject { ["version"] = version, ["attachments"] = Attachments(attachment) })
            }.ToJsonString());
            Write(source, $"conversations/{preset}/{ensemble}.json", new JsonObject
            {
                ["id"] = ensemble, ["name"] = "Ensemble",
                ["ensemble"] = new JsonObject { ["chats"] = new JsonArray(new JsonObject { ["id"] = child }) }
            }.ToJsonString());
            Write(source, $"versions/{version}/world.json", """{"phase":"remembered"}""");
            Write(source, $"attachments/{attachment}", "attachment bytes");
            Write(source, $"attachments/{hiddenAttachment}", "archived attachment");
            Write(source, $"preset_sessions/{preset}/blocks.json", """[{"content":"shared design"}]""");
            Write(source, $"preset_sessions/{preset}/plugin_agents/local/signer.pfx", "private signer");
            Write(source, "provider.json", "provider secret");
            var original = Pack(root, preset);
            var package = sourcePlugins.Install(original, inspect: false);
            var roomDb = $"conversations/{preset}/{room}/agents/chat.sqlite";
            var branchDb = $"versions/{version}/chat.sqlite";
            var ensembleDb = $"conversations/{preset}/{ensemble}/ensemble/actor/chat.sqlite";
            var scopedDb = $"plugins/data/{package.StorageKey}/chat/{ensemble}/{child}.sqlite";
            var presetDb = $"preset_sessions/{preset}/agent.sqlite";
            using var active = new MemoryDb(Path.Combine(source.Root, roomDb));
            active.Write("fixture", "active WAL");
            active.Write("_archive/history/one", new JsonObject
            {
                ["attachments"] = Attachments(hiddenAttachment)
            }.ToJsonString(), internalWrite: true);
            foreach (var file in new[] { branchDb, ensembleDb, scopedDb, presetDb })
            {
                using var db = new MemoryDb(Path.Combine(source.Root, file));
                db.Write("fixture", file);
                if (file != branchDb) continue;
                db.Write("_context/owned-asset/fixture", new JsonObject { ["id"] = owned }.ToJsonString(), internalWrite: true);
                db.Write("_archive/history/damaged", "{", internalWrite: true);
                db.Write("_archive/public/history/linked", new JsonObject
                {
                    ["asset_links"] = new JsonObject
                    {
                        ["minirp://assets/fixture/link"] = new JsonObject { ["attachment"] = new JsonObject { ["id"] = linked } }
                    }
                }.ToJsonString(), internalWrite: true);
            }
            var exportedPlugin = Path.Combine(root, "owned.plugin");
            await transfer.Export("plugin", "", "", package.Id, exportedPlugin, ct);
            CollectionAssert.AreEqual(File.ReadAllBytes(original), File.ReadAllBytes(exportedPlugin));
            var builtInArchive = Path.Combine(root, "base.plugin");
            await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => transfer.Export("plugin", "", "", "base", builtInArchive, ct));
            Assert.IsFalse(File.Exists(builtInArchive));

            var roomArchive = Path.Combine(root, "single.minirp-room");
            await transfer.Export("room", preset, room, "", roomArchive, ct);
            using (var archive = ZipFile.OpenRead(roomArchive))
            {
                Assert.IsNotNull(archive.GetEntry(roomDb));
                Assert.IsNotNull(archive.GetEntry(branchDb));
                Assert.IsNotNull(archive.GetEntry($"attachments/{hiddenAttachment}"));
                Assert.IsNotNull(archive.GetEntry($"attachments/{owned}"));
                Assert.IsNotNull(archive.GetEntry($"attachments/{linked}"));
                Assert.IsNull(archive.GetEntry(ensembleDb));
                Assert.IsNull(archive.GetEntry(presetDb));
            }
            var ensembleArchive = Path.Combine(root, "ensemble.minirp-room");
            await transfer.Export("room", preset, ensemble, "", ensembleArchive, ct);
            using (var archive = ZipFile.OpenRead(ensembleArchive))
            {
                Assert.IsNotNull(archive.GetEntry(ensembleDb));
                Assert.IsNotNull(archive.GetEntry(scopedDb));
                Assert.IsNull(archive.GetEntry(roomDb));
            }

            var presetArchive = Path.Combine(root, "preset.minirp-preset");
            await transfer.Export("preset", preset, "", "", presetArchive, ct);
            Assert.AreEqual(preset, await restore.Import("preset", presetArchive, ct));
            Assert.AreEqual(0, target.Chats(preset).Count);
            var knowledge = new PresetKnowledge(target.Root, preset).Records(ct).Single();
            Assert.AreEqual(knowledgeId, knowledge.Id);
            Assert.AreEqual("At low tide, follow the painted stakes.", knowledge.Record.GetString("body"));
            Assert.AreEqual("Rules", knowledge.Record.GetString("category"));
            var restored = targetPlugins.List().Single(item => item.GetString("id") == package.Id)!;
            Assert.AreEqual(preset, restored.GetString("presetId"));
            Assert.AreEqual(package.Signer, restored.GetString("signer"));
            CollectionAssert.AreEqual(File.ReadAllBytes(original),
                File.ReadAllBytes(Path.Combine(target.Root, "plugins", package.Id + ".plugin")));
            targetPlugins.RequireScope(package.Id, preset);
            Assert.ThrowsExactly<UnauthorizedAccessException>(() => targetPlugins.RequireScope(package.Id, WorkspaceIds.New()));

            Assert.AreEqual((preset, room, true), await restore.ImportWithResult("room", roomArchive, ct));
            Assert.AreEqual((preset, room, false), await restore.ImportWithResult("room", roomArchive, ct));
            Assert.AreEqual(1, target.Chats(preset).Count);

            var saveArchive = Path.Combine(root, "save.minirp-save");
            await transfer.Export("save", preset, "", "", saveArchive, ct);
            Assert.AreEqual(preset, await restore.Import("save", saveArchive, ct));
            Assert.AreEqual(2, target.Chats(preset).Count);
            Assert.AreEqual("attachment bytes", File.ReadAllText(Path.Combine(target.Root, "attachments", attachment)));
            Assert.AreEqual("archived attachment", File.ReadAllText(Path.Combine(target.Root, "attachments", hiddenAttachment)));
            Assert.AreEqual("branch-owned asset", File.ReadAllText(Path.Combine(target.Root, "attachments", owned)));
            Assert.AreEqual("branch-linked asset", File.ReadAllText(Path.Combine(target.Root, "attachments", linked)));
            Assert.AreEqual("remembered", ConversationVersions.Read(Path.Combine(target.Root, "versions", version, "world.json")).GetString("phase"));
            using (var db = MemoryDb.ReadOnly(Path.Combine(target.Root, roomDb)))
                Assert.AreEqual("active WAL", db.Get("fixture"));
            var restoredBranch = Path.Combine(root, "restored.sqlite");
            ConversationVersions.Restore(Path.Combine(target.Root, branchDb), restoredBranch);
            using (var db = MemoryDb.ReadOnly(restoredBranch)) Assert.AreEqual(branchDb, db.Get("fixture"));
            foreach (var file in new[] { ensembleDb, scopedDb, presetDb })
            {
                using var db = MemoryDb.ReadOnly(Path.Combine(target.Root, file));
                Assert.AreEqual(file, db.Get("fixture"));
            }
            Assert.IsFalse(Directory.Exists(Path.Combine(target.Root, "preset_sessions", preset, "plugin_agents")));
            Assert.IsFalse(File.Exists(Path.Combine(target.Root, "provider.json")));

            PresetLibrary.Write(target.Root, preset, new() { ["id"] = preset, ["name"] = "Local edit" });
            await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => restore.Import("save", saveArchive, ct));
            target.UsePreset(preset);
            Assert.AreEqual("Local edit", target.Config.GetString("name"));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [TestMethod]
    public async Task InvalidArchiveLeavesTheWorkspaceUntouched()
    {
        var ct = TestContext.CancellationToken;
        var root = Path.Combine(Path.GetTempPath(), "minirp-transfer-" + WorkspaceIds.New());
        var workspace = new Workspace(root, seedDefaultPreset: false);
        try
        {
            await using var plugins = Runtime(workspace);
            var preset = WorkspaceIds.New();
            var archive = Path.Combine(root, "bad.minirp-preset");
            using (var zip = ZipFile.Open(archive, ZipArchiveMode.Create))
            {
                using (var header = new StreamWriter(zip.CreateEntry("archive.json").Open()))
                    header.Write(new JsonObject { ["version"] = 1, ["kind"] = "preset", ["preset"] = preset }.ToJsonString());
                zip.CreateEntry($"presets/{preset}.json");
                zip.CreateEntry("../bad.json");
            }
            var transfer = new WorkspaceTransfer(workspace, plugins);
            var room = WorkspaceIds.New();
            var other = WorkspaceIds.New();
            var hash = new string('a', 64);
            var overlays = "plugins/" + PluginRuntime.WritableAssetArea + "/signed/";
            // Keep the payload valid and mutate only the root. A near-match must never
            // be normalized into an allowed location, even on case-insensitive hosts.
            IEnumerable<string> MutatedRoots()
            {
                var random = new Random(78143);
                foreach (var valid in new[]
                {
                    $"conversations/{preset}/{room}.json", $"preset_sessions/{preset}/agent.sqlite",
                    "versions/valid/world.json", "attachments/valid", $"containers/{preset}/{hash}",
                    $"research-assets/{preset}/{hash}", $"plugins/data/fixture/room/{room}.sqlite"
                })
                {
                    for (var index = 0; index < valid.IndexOf('/'); index++)
                    {
                        var replacement = random.Next(2) == 0 ? 'z' : 'Z';
                        yield return valid[..index] + replacement + valid[(index + 1)..];
                        yield return valid[..index] + valid[(index + 1)..];
                        yield return valid.Insert(index, "-");
                    }
                }
            }
            foreach (var invalid in new[]
            {
                "missing-header", "conversations/file", $"conversations/{other}/{room}.json",
                $"conversations/{preset}/{room}/agents/notabinary", $"conversations/{preset}/{room}/ensemble/actor/no",
                $"preset_sessions/{other}/agent.sqlite", $"preset_sessions/{preset}/unsupported.json",
                $"preset_sessions/{preset}/agent.sqlite/extra", "attachments/a/b", "attachments/invalid.id",
                $"containers/{other}/{hash}", $"containers/{preset}/invalid", "containers/file",
                $"research-assets/{other}/{hash}", $"research-assets/{preset}/invalid", "research-assets/file",
                overlays + other + "/record", overlays + preset + "/Invalid", overlays + preset + "/" + new string('a', 49),
                "plugins/data/fixture/room/file", "attachments/invalid.", "attachments/reserved:name",
                "versions/valid/unsupported.json", "versions/invalid.id/world.json", "versions/valid/session/extra"
            }.Concat(MutatedRoots().Distinct(StringComparer.Ordinal)))
            {
                var bad = Path.Combine(root, "malformed.zip");
                using (var zip = ZipFile.Open(bad, ZipArchiveMode.Create))
                {
                    if (invalid != "missing-header")
                    {
                        using var header = new StreamWriter(zip.CreateEntry("archive.json").Open());
                        header.Write(new JsonObject { ["version"] = 2, ["kind"] = "save", ["preset"] = preset }.ToJsonString());
                    }
                    zip.CreateEntry(invalid);
                }
                var failure = await Assert.ThrowsExactlyAsync<InvalidDataException>(() => transfer.Import("save", bad, ct), invalid);
                StringAssert.Contains(failure.Message, invalid == "missing-header" ? "not a MiniRP archive" : "unsupported path", invalid);
                File.Delete(bad);
            }
            await Assert.ThrowsExactlyAsync<ArgumentException>(() => transfer.Import("unknown", archive, ct));
            await Assert.ThrowsExactlyAsync<ArgumentException>(() => transfer.Export("unknown", preset, "", "", archive + ".other", ct));
            await Assert.ThrowsExactlyAsync<InvalidDataException>(() => transfer.Import("save", archive, ct));
            await Assert.ThrowsExactlyAsync<InvalidDataException>(() => transfer.Import("preset", archive, ct));
            Assert.AreEqual(0, workspace.Presets().Count);
            Assert.IsFalse(Directory.EnumerateFileSystemEntries(Path.Combine(root, "trash")).Any());
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [TestMethod]
    public async Task LargeRoomSharesBlocksAndRejectsDamagedArchivesBeforePublishing()
    {
        var ct = TestContext.CancellationToken;
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var source = new Workspace(Path.Combine(root.FullName, "source"));
            source.Select(source.InitialPreset().Id, null);
            await using var plugins = Runtime(source);
            var random = new Random(1500);
            var bytes = new byte[384 * 1024];
            random.NextBytes(bytes);
            var payload = Convert.ToBase64String(bytes);
            using var journal = new MemoryDb(Path.Combine(root.FullName, "journal.sqlite"));
            void Record(string key, string value) => journal.Write(key, value, internalWrite: true);
            Record(InteractiveRun.Pending, """{"id":"paused"}""");
            Record(AgentRun.Prefix + "active", "parent");
            Record(AgentRun.Calls + "old", new JsonObject { ["status"] = "completed", ["result"] = payload }.ToJsonString());
            for (var i = 0; i < 24; i++)
            {
                source.State["payload"] = payload;
                source.State["revision"] = i;
                var version = ConversationVersions.Capture(source, new Dictionary<string, AgentSession>());
                Record(InteractiveRun.Pending + "/stage/paused", new JsonObject { ["revision"] = i }.ToJsonString());
                Record(AgentRun.Prefix + "runs/" + i, """{"status":"completed"}""");
                ConversationStorage.Capture(journal,
                    Path.Combine(ConversationVersions.VersionRoot(source, version), "chat.sqlite"), paused: true);
                source.Chat.GetArray("blocks").AddNode(new JsonObject { ["kind"] = "user", ["agent"] = "chat",
                    ["content"] = "Message " + i, ["id"] = "point-" + i, ["version"] = version });
            }
            source.Save();
            var progress = new List<int>();
            var export = new WorkspaceTransfer(source, plugins, progress.Add);
            var archive = Path.Combine(root.FullName, "large.minirp-room");
            await export.Export("room", source.PresetId, source.ChatId, "", archive, ct);
            Assert.IsTrue(progress.Count > 10 && progress.SequenceEqual(progress.Order()));
            using (var stage = new WorkspaceTransfer.Staging(source.Root))
            using (var zip = ZipFile.OpenRead(archive))
            {
                var (entries, _) = await WorkspaceTransfer.StageEntries(zip, zip.GetEntry("archive.json")!, stage.Path,
                    "room", source.PresetId, source.ChatId, true, ct);
                var versions = entries.Where(pair => pair.Key.StartsWith("versions/", StringComparison.Ordinal)).ToArray();
                Assert.IsTrue(versions.Length >= 48);
                foreach (var (name, file) in versions)
                {
                    Assert.IsTrue(file.EndsWith(VersionBlocks.Extension, StringComparison.Ordinal));
                    Assert.IsFalse(File.Exists(Path.Combine(stage.Path, name)), "Staged a complete revision " + name);
                }
                var stagedBytes = Directory.EnumerateFiles(stage.Path, "*", SearchOption.AllDirectories).Sum(f => new FileInfo(f).Length);
                var encoded = zip.Entries.Where(e => e.FullName != "archive.json").Sum(e => e.Length);
                Assert.AreEqual(encoded, stagedBytes, "Staging must not create expanded copies of historical files.");
                Assert.IsLessThan((long)payload.Length * 24 / 4, stagedBytes);
                TestContext.WriteLine($"Encoded staging bytes: {stagedBytes}.");
            }
            var length = new FileInfo(archive).Length;
            TestContext.WriteLine($"24 revisions, {payload.Length * 24} payload bytes, {length} archive bytes.");
            Assert.IsLessThan(2L * 1024 * 1024, length);

            var target = new Workspace(Path.Combine(root.FullName, "target"), seedDefaultPreset: false);
            await using var runtime = Runtime(target);
            var transfer = new WorkspaceTransfer(target, runtime);
            foreach (var mutation in new[] { "missing", "extra", "header", "duplicate", "truncated", "hash" })
            {
                var damaged = Path.Combine(root.FullName, mutation + ".zip");
                File.Copy(archive, damaged);
                using (var zip = ZipFile.Open(damaged, ZipArchiveMode.Update))
                {
                    var entry = zip.Entries.First(item => item.FullName.StartsWith(VersionBlocks.Area + "/"));
                    var name = entry.FullName;
                    if (mutation == "extra") zip.CreateEntry(VersionBlocks.Area + "/" + new string('a', 64));
                    else if (mutation == "duplicate") zip.CreateEntry(name);
                    else if (mutation == "hash")
                    {
                        var snapshot = zip.Entries.First(item => item.FullName.StartsWith("versions/"));
                        using var stream = snapshot.Open();
                        stream.SetLength(0);
                        stream.Write("{}"u8);
                    }
                    else
                    {
                        entry.Delete();
                        if (mutation != "missing")
                        {
                            using var output = zip.CreateEntry(name).Open();
                            output.WriteByte(mutation == "header" ? (byte)0 : (byte)3);
                        }
                    }
                }
                try { await transfer.Import("room", damaged, ct); Assert.Fail(mutation); }
                catch (Exception error) when (error is IOException or InvalidDataException) { }
                Assert.IsEmpty(target.Presets());
                Assert.IsFalse(Directory.Exists(Path.Combine(target.Root, VersionBlocks.Area)));
            }
            // A correct incoming block cannot vouch for the existing local
            // copy. Reject before publishing even one reference to bad bytes.
            string shared;
            using (var zip = ZipFile.OpenRead(archive))
                shared = zip.Entries.First(entry => entry.FullName.StartsWith(VersionBlocks.Area + "/", StringComparison.Ordinal)).Name;
            var conflict = VersionBlocks.Blob(target.Root, shared);
            Directory.CreateDirectory(Path.GetDirectoryName(conflict)!);
            File.WriteAllBytes(conflict, [0]);
            await Assert.ThrowsAsync<InvalidDataException>(() => transfer.Import("room", archive, ct));
            Assert.IsEmpty(target.Presets());
            CollectionAssert.AreEqual(new byte[] { 0 }, File.ReadAllBytes(conflict));
            File.Delete(conflict);
            await transfer.Import("room", archive, ct);
            Assert.IsTrue(Directory.Exists(Path.Combine(target.Root, VersionBlocks.Area)));
            foreach (var i in new[] { 23, 0, 11 })
            {
                target.Select(source.PresetId, source.ChatId);
                var branch = ConversationVersions.Fork(target, "point-" + i, ["chat"], false, true);
                target.Select(source.PresetId, branch.Id);
                Assert.AreEqual(i, target.State.GetInt32("revision"));
                Assert.AreEqual(payload, target.State.GetString("payload"));
                using var restored = MemoryDb.ReadOnly(SessionFiles.Conversation(target.ChatRoot, "chat"));
                Assert.IsNull(restored.Get(AgentRun.Prefix + "active"));
                Assert.IsNotNull(restored.Get(InteractiveRun.Pending));
                Assert.AreEqual(i, JsonValues.ParseObject(restored.Get(InteractiveRun.Pending + "/stage/paused")!).GetInt32("revision"));
                Assert.IsNotNull(restored.Get(AgentRun.Prefix + "runs/" + i));
                Assert.IsNull(restored.Get(AgentRun.Prefix + "runs/" + (i + 1)));
                Assert.AreEqual(payload, JsonValues.ParseObject(restored.Get(AgentRun.Calls + "old")!).GetString("result"));
            }
        }
        finally { root.Delete(true); }
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task ImportedPythonRoomKeepsMigrationInputUntilSelection(bool alreadyConverted)
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var ct = TestContext.CancellationToken;
            var source = new Workspace(Path.Combine(root.FullName, "source"));
            var preset = source.InitialPreset().Id;
            var room = WorkspaceIds.New();
            var relative = $"conversations/{preset}/{room}.json";
            var original = new JsonObject { ["id"] = room,
                ["chat"] = JsonValues.ParseObject("""{"history":[{"role":"user","content":"Legacy question"}]}""") };
            if (alreadyConverted) LegacyImporter.ImportChat(original);
            Write(source, relative, original.ToJsonString());
            var archive = Path.Combine(root.FullName, "portable.zip");
            await using var runtime = Runtime(source);
            await new WorkspaceTransfer(source, runtime).Export("room", preset, room, "", archive, ct);
            var target = new Workspace(Path.Combine(root.FullName, "target"), false);
            await using var plugins = Runtime(target);
            await new WorkspaceTransfer(target, plugins).Import("room", archive, ct);
            var json = Path.Combine(target.Root, relative);
            var library = Path.ChangeExtension(json, ".library");
            Assert.AreEqual(alreadyConverted, File.Exists(library));
            target.Select(preset, room);
            Assert.AreEqual("Legacy question", target.Chat.GetArray("messages")[0].GetString("content"));
            Assert.IsTrue(File.Exists(library));
            if (!alreadyConverted)
                Assert.AreEqual(original.ToJsonString(), File.ReadAllText(Path.Combine(target.ChatRoot, "migration", "python-v1.json")));
        }
        finally { root.Delete(true); }
    }

    [TestMethod]
    public async Task PortableRoomImportPrefersTheLibraryAndRejectsStaleRollbackContent()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var ct = TestContext.CancellationToken;
            var source = new Workspace(Path.Combine(root.FullName, "source"));
            var preset = source.InitialPreset().Id;
            var room = WorkspaceIds.New();
            var relative = $"conversations/{preset}/{room}.json";
            var original = new JsonObject { ["id"] = room, ["name"] = "Imported", ["blocks"] = new JsonArray() };
            Write(source, relative, original.ToJsonString());
            var archive = Path.Combine(root.FullName, "portable.zip");
            await using var runtime = Runtime(source);
            await new WorkspaceTransfer(source, runtime).Export("room", preset, room, "", archive, ct);
            var target = new Workspace(Path.Combine(root.FullName, "target"), false);
            await using var plugins = Runtime(target);
            var importer = new WorkspaceTransfer(target, plugins);
            await importer.Import("room", archive, ct);
            var json = Path.Combine(target.Root, relative);
            Assert.IsTrue(RoomFiles.Exists(json));
            Assert.IsFalse(File.Exists(json));
            Assert.IsTrue(JsonNode.DeepEquals(original, RoomLibrary.Read(json)));
            Assert.IsFalse((await importer.ImportWithResult("room", archive, ct)).Changed);
            Write(target, relative, original.ToJsonString());
            Assert.IsFalse((await importer.ImportWithResult("room", archive, ct)).Changed);
            var newer = (JsonObject)original.DeepClone();
            newer["name"] = "Edited";
            RoomLibrary.Write(json, newer);
            Assert.AreEqual("Edited", target.ChatEntries(preset).Single().GetString("name"));
            await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => importer.Import("room", archive, ct));
            var exported = Path.Combine(root.FullName, "exported.zip");
            await importer.Export("room", preset, room, "", exported, ct);
            using var zip = ZipFile.OpenRead(exported);
            Assert.IsNull(zip.GetEntry(Path.ChangeExtension(relative, ".library")));
            using var input = zip.GetEntry(relative)!.Open();
            Assert.IsTrue(JsonNode.DeepEquals(newer, JsonNode.Parse(input)));
        }
        finally { root.Delete(true); }
    }

    private static JsonObject AvatarCommand(Workspace world, string scene = "") => new()
    {
        ["preset"] = world.PresetId, ["chat"] = world.ChatId, ["conversation"] = scene,
        ["avatar"] = new JsonObject
        {
            ["mime"] = "image/png",
            ["base64"] = "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNk+A8AAQUBAScY42YAAAAASUVORK5CYII="
        }
    };

    [TestMethod]
    [DataRow(false, "room")]
    [DataRow(true, "room")]
    [DataRow(true, "save")]
    public async Task ClearedChatAvatarsFollowOnlyTheCapturedRoomAndScene(bool ensemble, string kind)
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var ct = TestContext.CancellationToken;
            var source = new Workspace(root.FullName);
            var preset = ensemble ? ExtensionTestFixtures.WriteEnsemblePreset(source.Root) : source.InitialPreset().Id;
            source.Select(preset, null);
            var hub = ensemble ? new EnsembleConversation(source) : null;
            var room = source.ChatId;
            var request = AvatarCommand(source);
            var changed = await ChatAvatars.Set(source, hub, request, ct);
            var avatar = changed.GetObject("avatar");
            var scene = hub?.List()[0].GetString("id") ?? "";
            var child = ensemble ? (await ChatAvatars.Set(source, hub, AvatarCommand(source, scene), ct)).GetObject("avatar") : null;
            using var catalog = new WorkspaceCatalog(source);
            Assert.IsTrue(JsonNode.DeepEquals(avatar, catalog.Page(preset, 0, 10)[0]?["avatar"]));
            Assert.IsTrue(JsonNode.DeepEquals(avatar, source.ChatEntries(preset).Single()?["avatar"]));
            if (hub is not null)
            {
                Assert.IsTrue(JsonNode.DeepEquals(child, hub.PlayerOverview()[0]?["avatar"]));
                Assert.IsNull(hub.List()[0]?["avatar"]);
                Assert.IsNull(hub.PlayerOverview()[1]?["avatar"]);
            }
            var version = ConversationVersions.Capture(source, new Dictionary<string, AgentSession>());
            source.Chat.GetArray("blocks").AddNode(new JsonObject
            {
                ["kind"] = "user", ["id"] = "first", ["version"] = version, ["content"] = "Hello"
            });
            request["avatar"] = null;
            await ChatAvatars.Set(source, hub, request, ct);
            if (ensemble)
            {
                request["conversation"] = scene;
                await ChatAvatars.Set(source, hub, request, ct);
            }
            var archive = Path.Combine(source.Root, "images.zip");
            await using var runtime = Runtime(source);
            await new WorkspaceTransfer(source, runtime, catalog: catalog).Export(kind, preset, room, "", archive, ct);
            var target = new Workspace(Path.Combine(root.FullName, "target"), false);
            await using var plugins = Runtime(target);
            await new WorkspaceTransfer(target, plugins).Import(kind, archive, ct);
            target.Select(preset, room);
            Assert.IsNull(ChatAvatars.Entry(target.Chat));
            var branch = ConversationVersions.Fork(target, "first", [], false, true);
            target.Select(preset, branch.Id);
            Assert.IsTrue(JsonNode.DeepEquals(avatar, ChatAvatars.Entry(target.Chat)));
            using var history = new WorkspaceCatalog(target);
            var open = AvatarCommand(target);
            var restored = ensemble ? new EnsembleConversation(target) : null;
            open["url"] = MessageAttachments.AssetUrl(avatar);
            Assert.ThrowsExactly<ArgumentException>(() => ChatAvatars.Open(history, target, restored, plugins, open));
            open["url"] = AssetUrlValue.Write(MessageAttachments.AssetUrl(avatar));
            Assert.AreEqual("image/png", ChatAvatars.Open(history, target, restored, plugins, open).GetString("mimeType"));
            if (restored is not null && child is not null)
            {
                Assert.IsTrue(JsonNode.DeepEquals(child, restored.PlayerAvatar(scene)));
                open["conversation"] = scene;
                Assert.ThrowsExactly<UnauthorizedAccessException>(() => ChatAvatars.Open(history, target, restored, plugins, open));
                open["url"] = AssetUrlValue.Write(MessageAttachments.AssetUrl(child));
                Assert.AreEqual("image/png", ChatAvatars.Open(history, target, restored, plugins, open).GetString("mimeType"));
                open["conversation"] = "";
                open["url"] = AssetUrlValue.Write(MessageAttachments.AssetUrl(avatar));
            }
            target.Select(preset, room);
            Assert.AreEqual("image/png", ChatAvatars.Open(history, target, null, plugins, open).GetString("mimeType"));
            open["chat"] = room;
            Assert.ThrowsExactly<UnauthorizedAccessException>(() => ChatAvatars.Open(history, target, null, plugins, open));

            using (var zip = ZipFile.Open(archive, ZipArchiveMode.Update))
                zip.GetEntry("attachments/" + avatar.GetString("id"))!.Delete();
            await Assert.ThrowsExactlyAsync<InvalidDataException>(() => new WorkspaceTransfer(target, plugins).Import(kind, archive, ct));
        }
        finally { root.Delete(true); }
    }

    [TestMethod]
    public async Task ChatAvatarRejectsStaleOrUntrustedTargetsAndMalformedUploadsBeforeWriting()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var world = new Workspace(root.FullName);
            world.Select(ExtensionTestFixtures.WriteEnsemblePreset(world.Root), null);
            var hub = new EnsembleConversation(world);
            var scene = hub.List()[0].GetString("id");
            var ct = TestContext.CancellationToken;
            foreach (var key in new[] { "preset", "chat", "conversation", "_plugin", "_character_origin" })
            {
                var invalid = AvatarCommand(world);
                invalid[key] = WorkspaceIds.New();
                await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(() => ChatAvatars.Set(world, hub, invalid, ct));
            }
            foreach (var data in new[] { "", "!", "dGV4dA==", new string('A', 6 * 1024 * 1024) })
            {
                var invalid = AvatarCommand(world);
                invalid.GetObject("avatar")["base64"] = data;
                await Assert.ThrowsExactlyAsync<ArgumentException>(() => ChatAvatars.Set(world, hub, invalid, ct));
            }
            var missing = AvatarCommand(world);
            missing.Remove("avatar");
            await Assert.ThrowsExactlyAsync<ArgumentException>(() => ChatAvatars.Set(world, hub, missing, ct));
            hub.Chat(scene).GetObject("members").Remove(hub.PlayerId);
            await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(() => ChatAvatars.Set(world, hub, AvatarCommand(world, scene), ct));
            Assert.IsNull(ChatAvatars.Entry(world.Chat));
            var folder = Path.Combine(world.Root, "attachments");
            Assert.IsFalse(Directory.Exists(folder) && Directory.EnumerateFiles(folder).Any());
        }
        finally { root.Delete(true); }
    }

    [TestMethod]
    public async Task AvatarArchiveRejectsForgedReferencesAndBrokenImageDataBeforePublication()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var ct = TestContext.CancellationToken;
            var source = new Workspace(root.FullName);
            var preset = ExtensionTestFixtures.WriteEnsemblePreset(source.Root);
            source.Select(preset, null);
            var hub = new EnsembleConversation(source);
            var scene = hub.List()[0].GetString("id");
            var child = hub.Chat(scene);
            var entry = (await ChatAvatars.Set(source, hub, AvatarCommand(source), ct)).GetObject("avatar");
            child[ChatAvatars.Key] = entry.DeepClone();
            var version = ConversationVersions.Capture(source, new Dictionary<string, AgentSession>());
            source.Chat.GetArray("blocks").AddNode(new JsonObject { ["version"] = version });
            var archive = Path.Combine(source.Root, "images.zip");
            await using var runtime = Runtime(source);
            var transfer = new WorkspaceTransfer(source, runtime);
            Task Export()
            {
                source.Save();
                return transfer.Export("room", preset, source.ChatId, "", archive, ct);
            }
            foreach (var malformed in new JsonNode[] { new JsonArray(), new JsonObject(),
                new JsonObject { ["id"] = entry.GetString("id"), ["mime"] = "image/webp" } })
            {
                child[ChatAvatars.Key] = malformed;
                await Assert.ThrowsExactlyAsync<InvalidDataException>(Export);
            }
            child[ChatAvatars.Key] = entry.DeepClone();
            var directory = ConversationVersions.VersionRoot(source, version);
            foreach (var name in new[] { "avatar.json", "chats.library" })
            {
                var path = Path.Combine(directory, name);
                if (name == "chats.library")
                {
                    var manifest = path + VersionBlocks.Extension;
                    var original = File.ReadAllBytes(manifest);
                    File.WriteAllText(manifest, "null");
                    await Assert.ThrowsExactlyAsync<InvalidDataException>(Export);
                    File.WriteAllBytes(manifest, original);
                    continue;
                }
                var originalJson = JsonValues.Serialize(ConversationVersions.Read(path));
                ConversationStorage.WriteWorld(path, "null");
                await Assert.ThrowsExactlyAsync<InvalidDataException>(Export);
                ConversationStorage.WriteWorld(path, originalJson);
            }
            await Export();
            var target = new Workspace(Path.Combine(root.FullName, "destination"), false);
            await using var plugins = Runtime(target);
            foreach (var length in new[] { 0, 32, PresetAvatars.MaxBytes + 1 })
            {
                using (var zip = ZipFile.Open(archive, ZipArchiveMode.Update))
                {
                    var name = "attachments/" + entry.GetString("id");
                    zip.GetEntry(name)!.Delete();
                    using var output = zip.CreateEntry(name).Open();
                    output.Write(new byte[length]);
                }
                await Assert.ThrowsExactlyAsync<InvalidDataException>(() => new WorkspaceTransfer(target, plugins).Import("room", archive, ct));
                Assert.IsFalse(RoomLibrary.Exists(Path.Combine(target.Root, "conversations", preset, source.ChatId + ".json")));
            }
            File.Delete(archive);
            File.Delete(Path.Combine(source.Root, "attachments", entry.GetString("id")));
            await Assert.ThrowsExactlyAsync<InvalidDataException>(Export);
        }
        finally { root.Delete(true); }
    }

    [TestMethod]
    public async Task NativeLayerFsRoomArchiveRestoresOnlyAuthorizedImmutableHistory()
    {
        if (Environment.GetEnvironmentVariable("MINIRP_NATIVE_CONTAINER_TEST") != "1")
            Assert.Inconclusive("Set MINIRP_NATIVE_CONTAINER_TEST=1 with the verified LayerFS bridge.");
        var root = Directory.CreateTempSubdirectory("minirp-layerfs-archive-");
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(3));
            var ct = timeout.Token;
            var source = new Workspace(Path.Combine(root.FullName, "source"));
            source.Select(source.InitialPreset().Id, null);
            var preset = source.PresetId;
            var room = source.ChatId;
            var bridge = new MiniRP.Desktop.LayerFsHost(source.Root);
            async Task<AgentContainer.LayerReference> Create(string name, AgentContainer.LayerReference? previous = null)
            {
                var project = previous?.Project ?? WorkspaceIds.New();
                var branch = previous?.Branch ?? WorkspaceIds.New();
                if (previous is null)
                {
                    var initial = await bridge.Invoke(preset, new()
                        { ["op"] = "project-init", ["project"] = project, ["branch"] = branch }, ct);
                    previous = AgentContainer.LayerReference.Read(initial);
                }
                var archive = Path.Combine(root.FullName, name + ".tar");
                using (var writer = new System.Formats.Tar.TarWriter(File.Create(archive), leaveOpen: false))
                {
                    var directory = new System.Formats.Tar.PaxTarEntry(System.Formats.Tar.TarEntryType.Directory, ".")
                    {
                        Uid = 1000, Gid = 1000, Mode = (UnixFileMode)493, ModificationTime = DateTimeOffset.UnixEpoch
                    };
                    writer.WriteEntry(directory);
                    var marker = new System.Formats.Tar.PaxTarEntry(System.Formats.Tar.TarEntryType.RegularFile, "marker")
                    {
                        Uid = 1000, Gid = 1000, Mode = (UnixFileMode)420, ModificationTime = DateTimeOffset.UnixEpoch,
                        DataStream = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(name))
                    };
                    writer.WriteEntry(marker);
                }
                var result = await bridge.Invoke(preset, new() { ["op"] = "snapshot-commit", ["project"] = project,
                    ["branch"] = branch, ["expected"] = previous.Revision, ["input"] = archive }, ct);
                return AgentContainer.LayerReference.Read(result);
            }

            await bridge.Invoke(preset, new() { ["op"] = "ensure" }, ct);
            var original = await Create("visible-room");
            var later = await Create("later-state", original);
            var unrelated = await Create("unrelated-room");
            var reference = AgentContainer.LayerCheckpoint(original, new string('1', 64), null);
            reference["workspace"] = room;
            using (var db = new MemoryDb(SessionFiles.Conversation(source.ChatRoot, "chat")))
                db.WriteInternal((AgentContainer.StateKey, JsonValues.Serialize(reference)));
            source.Save();

            MiniRP.Desktop.PlatformHost? sourceHost = null;
            var sourcePort = new HostPort(item => sourceHost!.Handle(item), ct);
            await using var sourceBrowser = new MiniRP.Desktop.BrowserHost(source.Root);
            await using var sourcePlatform = sourceHost = new(sourcePort.Reply, sourcePort.TakeBinary, sourcePort.WriteBinary,
                sourceBrowser, source.Root);
            await using var sourcePlugins = Runtime(source);
            var portable = Path.Combine(root.FullName, "room.zip");
            await new WorkspaceTransfer(source, sourcePlugins, port: sourcePort).Export("room", preset, room, "", portable, ct);

            var target = new Workspace(Path.Combine(root.FullName, "target"), false);
            var targetBridge = new MiniRP.Desktop.LayerFsHost(target.Root);
            MiniRP.Desktop.PlatformHost? targetHost = null;
            string? pendingRestore = null;
            var interrupted = false;
            var targetPort = new HostPort(item =>
            {
                if (!interrupted && item.GetString("kind") == "layerfs_store" && item.GetString("operation") == "restore")
                    pendingRestore = item.GetString("id");
                targetHost!.Handle(item);
            }, ct);
            await using var targetBrowser = new MiniRP.Desktop.BrowserHost(target.Root);
            await using var targetPlatform = targetHost = new(reply =>
            {
                // Simulate loss of the platform acknowledgement after the actual
                // Store merge succeeded, before Core publishes room/session files.
                if (!interrupted && reply.GetString("id") == pendingRestore && reply.GetString("error").Length == 0)
                {
                    interrupted = true;
                    targetPort.Reply(new() { ["id"] = pendingRestore, ["error"] = "Synthetic interrupted archive publication." });
                }
                else targetPort.Reply(reply);
            }, targetPort.TakeBinary, targetPort.WriteBinary,
                targetBrowser, target.Root);
            await using var targetPlugins = Runtime(target);
            var importer = new WorkspaceTransfer(target, targetPlugins, port: targetPort);
            // A Store can already contain independently authorized projects.
            // Retrying this import must not erase or overwrite any of them.
            await targetBridge.Invoke(preset, new() { ["op"] = "ensure" }, ct);
            var existingProject = WorkspaceIds.New();
            var existingBranch = WorkspaceIds.New();
            var existing = AgentContainer.LayerReference.Read(await targetBridge.Invoke(preset, new()
                { ["op"] = "project-init", ["project"] = existingProject, ["branch"] = existingBranch }, ct));
            await Assert.ThrowsAsync<HostPort.PlatformError>(() => importer.Import("room", portable, ct));
            Assert.IsTrue(interrupted);
            Assert.IsFalse(RoomLibrary.Exists(Path.Combine(target.Root, "conversations", preset, room + ".json")));
            var committedBeforePublication = await targetBridge.Invoke(preset, new() { ["op"] = "inspect",
                ["project"] = original.Project, ["branch"] = original.Branch }, ct);
            Assert.AreEqual(original, AgentContainer.LayerReference.Read(committedBeforePublication));
            await importer.Import("room", portable, ct);
            await importer.Import("room", portable, ct);
            var restored = await targetBridge.Invoke(preset, new() { ["op"] = "inspect",
                ["project"] = original.Project, ["branch"] = original.Branch }, ct);
            Assert.AreEqual(original, AgentContainer.LayerReference.Read(restored));
            var retained = await targetBridge.Invoke(preset, new() { ["op"] = "inspect",
                ["project"] = existingProject, ["branch"] = existingBranch }, ct);
            Assert.AreEqual(existing, AgentContainer.LayerReference.Read(retained));
            foreach (var excluded in new[] { later, unrelated })
            {
                var request = excluded.Write();
                request["op"] = "inspect";
                await Assert.ThrowsAsync<IOException>(() => targetBridge.Invoke(preset, request, ct));
            }
            var targetDb = SessionFiles.Conversation(Path.Combine(target.Root, "conversations", preset, room), "chat");
            using var reopened = MemoryDb.ReadOnly(targetDb);
            Assert.IsTrue(JsonNode.DeepEquals(reference, JsonValues.ParseObject(reopened.Get(AgentContainer.StateKey)!)));
        }
        finally { root.Delete(true); }
    }
    private static PluginRuntime Runtime(Workspace workspace)
    {
        var runtime = new PluginRuntime(workspace.Root, new HostPort(_ => { }), _ => { },
            (_, _, _, _, _) => throw new InvalidOperationException("Transfer needs no Harness calls."));
        runtime.Load();
        return runtime;
    }

    private static JsonArray Attachments(string id) => new(new JsonObject { ["id"] = id });

    private static void Write(Workspace workspace, string relative, string content)
    {
        var path = Path.Combine(workspace.Root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
    }

    private static string Pack(string root, string preset, bool legacy = false)
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest("CN=Transfer fixture", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using var signer = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
        var directory = Path.Combine(root, "draft");
        Directory.CreateDirectory(directory);
        var manifest = new JsonObject
        {
            ["id"] = legacy ? "draft-fixture" : "owned",
            ["packageName"] = legacy ? "local.minirp.pfixture" : "test.transfer.owned",
            ["name"] = "Owned", ["apiVersion"] = 2, ["entry"] = "index.js"
        };
        if (!legacy) manifest["presetId"] = preset;
        ExtensionTestFixtures.WriteManifest(directory, manifest.ToJsonString());
        File.WriteAllText(Path.Combine(directory, "index.js"), "globalThis.handlers = {};");
        var archive = Path.Combine(root, "original.plugin");
        PluginArchive.Pack(directory, archive, signer);
        return archive;
    }
}
