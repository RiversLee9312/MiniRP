using System.IO.Compression;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json.Nodes;

namespace MiniRP.Core.Tests;

public sealed partial class WorkspaceTransferTests
{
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
}
