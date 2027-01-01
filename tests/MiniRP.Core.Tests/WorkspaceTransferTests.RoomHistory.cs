using System.IO.Compression;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json.Nodes;

namespace MiniRP.Core.Tests;

public sealed partial class WorkspaceTransferTests
{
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
}
