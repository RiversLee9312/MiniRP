using System.Text.Json.Nodes;
using MiniRP.Core;

namespace MiniRP.Core.Tests;

[TestClass]
public sealed class AgentRipgrepTests
{
    [TestMethod]
    public async Task OwnedLibrariesUseLogicalVersionsAndNeverEditCorruptFilesAsText()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            await using var runtime = new PluginRuntime(root.FullName, new HostPort(_ => { }), _ => { }, (_, _, _, _, _) => throw new InvalidOperationException());
            using var db = new MemoryDb(Path.Combine(root.FullName, "session.sqlite"));
            var folder = Path.Combine(root.FullName, "attachments");
            var assets = new AgentAssets(runtime, db, folder, () => new());
            var bytes = LibraryDb.Document("notes", new() { ["value"] = "alpha" });
            var created = await assets.Files.Create(new() { ["name"] = "fixture.library" },
                new("application/vnd.sqlite3", bytes.Length, token => PluginRuntime.ReadBytes(bytes, token)), default);
            var url = created.GetString("url");
            var query = new JsonObject { ["asset"] = url, ["pattern"] = "alpha" };
            var found = (await assets.Ripgrep(query, false, default)).GetArray("matches").Single()!;
            Assert.AreEqual("/value", found.GetString("pointer"));
            var edit = new JsonObject { ["store"] = "notes", ["key"] = "root", ["pointer"] = "/value",
                ["version"] = found.GetString("version"), ["find"] = "alpha", ["replace"] = "beta" };
            var change = new JsonObject { ["asset"] = url, ["edits"] = new JsonArray(edit), ["dryRun"] = true };
            var initial = assets.Files.Library(url);
            Assert.AreEqual(1, (await assets.Ripgrep(change, true, default)).GetInt32("changes"));
            Assert.AreEqual(initial.File!.Path, assets.Files.Library(url).File!.Path);
            Assert.HasCount(1, Directory.GetFiles(folder, AgentAssetStorage.FilePrefix + "*"));
            change["dryRun"] = false;
            await assets.Ripgrep(change, true, default);
            await Assert.ThrowsExactlyAsync<IOException>(() => initial.Ripgrep(change, true, default));
            await Assert.ThrowsExactlyAsync<IOException>(() => assets.Ripgrep(change, true, default));
            query["pattern"] = "beta";
            Assert.AreEqual(1, (await assets.Ripgrep(query, false, default)).GetInt32("total"));
            Assert.HasCount(2, Directory.GetFiles(folder, AgentAssetStorage.FilePrefix + "*"));
            var bad = await assets.Files.CreateFile(new() { ["name"] = "bad.LIBRARY", ["text"] = "do not edit" }, default);
            var broken = bad.GetString("url");
            var original = assets.Files.Library(broken).File!.Path;
            var request = new JsonObject { ["asset"] = broken, ["pattern"] = "edit",
                ["edits"] = new JsonArray(new JsonObject { ["find"] = "edit", ["replace"] = "touch" }) };
            foreach (var replace in new[] { true, false })
                await Assert.ThrowsAsync<Exception>(() => assets.Ripgrep(request, replace, default));
            Assert.AreEqual(original, assets.Files.Library(broken).File!.Path);
            Assert.AreEqual("do not edit", await File.ReadAllTextAsync(original));
        }
        finally { root.Delete(recursive: true); }
    }

    [TestMethod]
    public async Task AgentAssetSearchAndEditsRespectGrantsAndVersions()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            await using var runtime = new PluginRuntime(root.FullName, new HostPort(_ => { }), _ => { }, (_, _, _, _, _) => throw new InvalidOperationException());
            using var db = new MemoryDb(Path.Combine(root.FullName, "session.sqlite"));
            using var otherDb = new MemoryDb(Path.Combine(root.FullName, "other.sqlite"));
            var directory = Path.Combine(root.FullName, "attachments");
            var assets = new AgentAssets(runtime, db, directory, () => new());
            var other = new AgentAssets(runtime, otherDb, directory, () => new());
            var created = await assets.Files.CreateFile(new() { ["name"] = "fixture.txt", ["text"] = "alpha beta" }, default);
            var url = created.GetString("url");
            var search = await assets.Ripgrep(new() { ["asset"] = url, ["pattern"] = "beta" }, false, default);
            var match = search.GetArray("matches")[0]!.AsObject();
            Assert.AreEqual(6, match.GetInt32("start"));
            var version = match.GetString("version");
            var edits = JsonNode.Parse("""[{"start":6,"end":10,"expect":"beta","replace":"new"}]""")!.AsArray();
            var request = new JsonObject { ["asset"] = url, ["version"] = version, ["edits"] = edits, ["dryRun"] = true };
            Assert.AreEqual(1, (await assets.Ripgrep(request, true, default)).GetInt32("changes"));
            Assert.AreEqual(1, (await assets.Ripgrep(new() { ["asset"] = url, ["pattern"] = "beta" }, false, default)).GetInt32("total"));
            request["dryRun"] = false;
            Assert.AreEqual(1, (await assets.Ripgrep(request, true, default)).GetInt32("changes"));
            Assert.AreEqual(1, (await assets.Ripgrep(new() { ["asset"] = url, ["pattern"] = "new" }, false, default)).GetInt32("total"));
            await Assert.ThrowsExactlyAsync<IOException>(() => assets.Ripgrep(request, true, default));
            await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(() => other.Ripgrep(new() { ["asset"] = url, ["pattern"] = "new" }, false, default));
        }
        finally { root.Delete(recursive: true); }
    }
}
