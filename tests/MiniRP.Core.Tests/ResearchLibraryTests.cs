using System.Text.Json.Nodes;

namespace MiniRP.Core.Tests;

[TestClass]
public sealed class ResearchLibraryTests
{
    [TestMethod]
    public async Task FirstByteStreamVerifiesAndMigratesLegacyPayload()
    {
        var root = Directory.CreateTempSubdirectory("minirp-research-library-");
        try
        {
            var workspace = new Workspace(root.FullName);
            workspace.UsePreset(workspace.InitialPreset().Id);
            var state = new JsonObject();
            var text = new string('a', 16 * 1024 - 1) + "🌊\r\n潮汐研究";
            var original = ResearchLibrary.Utf8.GetBytes(text);
            var hash = ResearchAssets.Hash(original);
            var url = "minirp://assets/minirp.base/research-" + Guid.NewGuid().ToString("N");
            var legacy = ResearchAssets.PathFor(root.FullName, workspace.PresetId, hash);
            Directory.CreateDirectory(Path.GetDirectoryName(legacy)!);
            File.WriteAllText(legacy, "corrupt backup");
            state[ResearchAssets.Index] = new JsonObject
            {
                [url] = new JsonObject { ["hash"] = hash, ["page"] = true,
                    ["metadata"] = new JsonObject { ["title"] = "Tides", ["url"] = "https://fixture.invalid/tides" } }
            };
            var assets = new ResearchAssets(workspace, state);
            var dbPath = ResearchLibrary.Location(root.FullName, workspace.PresetId);
            Assert.IsFalse(File.Exists(dbPath));
            await Assert.ThrowsExactlyAsync<InvalidDataException>(() =>
                LibraryDb.ReadBytes(assets.Open(url), MessageAttachments.MaxAssetBytes, default));
            Assert.AreEqual("corrupt backup", File.ReadAllText(legacy));
            using (var db = new LibraryDb(dbPath, writable: false))
            {
                db.Begin(["payloads"], "readonly");
                Assert.IsNull(db.Get("payloads", hash));
                db.Commit();
            }
            File.WriteAllBytes(legacy, original);
            var assetBytes = await LibraryDb.ReadBytes(assets.Open(url), MessageAttachments.MaxAssetBytes, default);
            CollectionAssert.AreEqual(original, assetBytes);
            CollectionAssert.AreEqual(original, File.ReadAllBytes(legacy));

            using (var db = new LibraryDb(dbPath, writable: false))
            {
                db.Begin(["text"], "readonly");
                Assert.AreEqual(1, db.Scan("text", new() { ["query"] = "潮汐研究" }).Count);
                db.Commit();
            }
            File.WriteAllText(legacy, "changed rollback file");
            Assert.AreEqual(text, new ResearchAssets(workspace, state).DocumentAt(url).GetString("content"));
        }
        finally { root.Delete(recursive: true); }
    }
}
