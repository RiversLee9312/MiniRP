using System.IO.Compression;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json.Nodes;

namespace MiniRP.Core.Tests;

[TestClass]
public sealed partial class WorkspaceTransferTests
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
