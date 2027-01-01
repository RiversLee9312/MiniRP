using System.IO.Compression;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json.Nodes;

namespace MiniRP.Core.Tests;

public sealed partial class WorkspaceTransferTests
{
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
}
