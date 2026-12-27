using System.Text.Json.Nodes;

namespace MiniRP.Core.Tests;

[TestClass]
public sealed class ResearchLibraryTests
{
    [TestMethod]
    public async Task SearchCacheHostWritesFullRecordsAndKeepsTheLibraryReadOnly()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var world = new Workspace(root.FullName);
            world.Select(world.InitialPreset().Id, null);
            var model = new ModelClient(new HostPort(_ => throw new AssertFailedException()),
                () => new("fixture", "Fixture", "openai", ProviderEndpoint.Parse("https://fixture.invalid")!, "", "fixture"));
            using var session = TestAgentSession.Open("chat", Path.Combine(root.FullName, "test.sqlite"), model, _ => { });
            var turn = new SearchTurn("search", "query", world, session);
            const string page = "https://fixture.invalid/page";
            var text = new string('x', 8192);
            var pageUrl = turn.Assets.Draft(new JsonObject
            {
                ["title"] = "Fixture", ["url"] = page, ["content"] = text
            }, page: true);
            var resultUrl = turn.Assets.Draft(new JsonObject
            {
                ["title"] = "Result", ["url"] = page, ["snippet"] = "Snippet"
            }, page: false);
            turn.RetainCache(new() { ["page"] = true, ["key"] = page, ["urls"] = new JsonArray(AssetUrlValue.Write(pageUrl)) });
            turn.RetainCache(new() { ["key"] = "query", ["urls"] = new JsonArray(AssetUrlValue.Write(resultUrl)) });
            var cache = turn.SearchCache;
            var record = cache.GetPage(page)!;
            Assert.AreEqual(text, record.GetString("content"));
            Assert.AreEqual("Fixture", record.GetString("title"));
            Assert.AreEqual(page, WebUrl.Read(record["url"])?.Href);
            Assert.AreEqual(pageUrl, AssetUrlValue.Read(record["assetUrl"]));
            var query = cache.GetQuery("query")!;
            Assert.HasCount(1, query);
            Assert.AreEqual("Result", query[0]!.GetString("title"));
            Assert.AreEqual(resultUrl, AssetUrlValue.Read(query[0]!["assetUrl"]));
            Assert.IsNotNull(cache.TryGetAsset(pageUrl));
            Assert.AreEqual("Fixture", turn.Assets.DocumentAt(pageUrl).GetString("title"));

            Assert.IsFalse(world.State.ContainsKey("search_cache"));
            Assert.IsFalse(world.State.ContainsKey("pages"));
            Assert.IsFalse(world.State.ContainsKey(ResearchAssets.Index));

            await using var plugins = new PluginRuntime(root.FullName, new HostPort(_ => { }), _ => { }, (_, _, _, _, _) => throw new NotSupportedException());
            var config = new JsonObject
            {
                ["preset"] = world.PresetId, ["room"] = world.ChatId, ["chat"] = world.ChatId, ["agent"] = "chat"
            };
            var assets = new AgentAssets(plugins, session.Db, Path.Combine(root.FullName, "attachments"),
                () => config, () => world, role: "chat");
            var url = await assets.LibraryResource(SearchCache.Library, default);
            Assert.AreEqual(SearchCache.Policy, url.Policy);
            Assert.AreEqual("chat", url.Role);
            Assert.IsNull(url.Validate);
            Assert.IsNull(url.PublishProjection);
            Assert.IsFalse(url.DirectWrite);
            using var agent = url.Open();
            Assert.ThrowsExactly<UnauthorizedAccessException>(() => agent.Begin(["pages"], "readwrite"));
            Assert.ThrowsExactly<UnauthorizedAccessException>(() => agent.Begin(["assets"], "readonly"));
            Assert.ThrowsExactly<UnauthorizedAccessException>(() => agent.Begin([], "versionchange", 2));
            Assert.ThrowsExactly<UnauthorizedAccessException>(() => agent.Image());
            agent.Begin(["pages", "queries"], "readonly");
            Assert.AreEqual(text, agent.Get("pages", WebUrl.Parse(page)!.ToJson())!.GetString("content"));
            Assert.AreEqual(1, agent.Get("queries", "query")!.AsArray().Count);
            agent.Commit();
            Assert.ThrowsExactly<UnauthorizedAccessException>(() => assets.PrepareWrite(SearchCache.Library));
            await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(() => assets.Edit("ripgrep", SearchCache.Library, new(), default));
            await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(() => assets.Ripgrep(new() { ["asset"] = AssetUrlValue.Write(SearchCache.Library),
                ["edits"] = new JsonArray() }, true, default));
        }
        finally { root.Delete(recursive: true); }
    }
    [TestMethod]
    public void PresetResearchMigratesLegacyReferencesInPlaceOnceWithoutChangingTheirTargets()
    {
        var root = Directory.CreateTempSubdirectory("minirp-preset-research-addresses-");
        try
        {
            var workspace = new Workspace(root.FullName);
            workspace.UsePreset(workspace.InitialPreset().Id);
            var path = Path.Combine(root.FullName, "research.sqlite");
            using var db = new MemoryDb(path);
            const string page = "https://fixture.invalid/travel";
            const string asset = "minirp://assets/minirp.base/research-c1459404b6be406699f163bf6f914c09";
            var legacy = new JsonObject
            {
                ["pages"] = new JsonObject { [page] = asset },
                ["search_cache"] = new JsonObject { ["travel"] = new JsonArray(asset, AssetUrlValue.Write(asset)) }
            };
            db.WriteInternal((PresetResearch.StateKey, legacy.ToJsonString()));
            var preset = new PresetResearch(workspace, db);
            var after = preset.Read();
            Assert.AreEqual(asset, AssetUrlValue.Read(after.GetObject("pages")[page]));
            CollectionAssert.AreEqual(new[] { asset, asset }, after.GetObject("search_cache").GetArray("travel").Select(AssetUrlValue.Read).ToArray());
            Assert.AreEqual(after.ToJsonString(), db.Get(PresetResearch.StateKey));
            Assert.AreEqual("2", db.Query("SELECT revision FROM entries WHERE key=?", PresetResearch.StateKey).Single()["revision"]);
            using var reopened = new MemoryDb(path);
            Assert.IsTrue(JsonNode.DeepEquals(after, new PresetResearch(workspace, reopened).Read()));
            Assert.AreEqual("2", reopened.Query("SELECT revision FROM entries WHERE key=?", PresetResearch.StateKey).Single()["revision"]);
        }
        finally { root.Delete(recursive: true); }
    }

    [TestMethod]
    public async Task SearchResultPayloadsStoreTypedUrlsAndRetainedAssetsStayImmutable()
    {
        var root = Directory.CreateTempSubdirectory("minirp-research-typed-payload-");
        try
        {
            var workspace = new Workspace(root.FullName);
            workspace.UsePreset(workspace.InitialPreset().Id);
            const string source = "https://fixture.invalid/ice";
            const string resolved = "https://fixture.invalid/ice/final";
            var raw = new JsonObject { ["title"] = "Tidal ice", ["url"] = source, ["resolved_url"] = resolved };
            var bytes = ResearchLibrary.Utf8.GetBytes(raw.ToJsonString());
            var hash = ResearchAssets.Hash(bytes);
            const string legacy = "minirp://assets/minirp.base/research-735d2fb54b5a457c82f34c8fa857c54c";
            var backup = ResearchAssets.PathFor(root.FullName, workspace.PresetId, hash);
            Directory.CreateDirectory(Path.GetDirectoryName(backup)!);
            File.WriteAllBytes(backup, bytes);
            var state = new JsonObject { [ResearchAssets.Index] = new JsonObject
            {
                [legacy] = new JsonObject { ["hash"] = hash, ["page"] = false, ["metadata"] = raw.DeepClone() }
            } };
            var assets = new ResearchAssets(workspace, state);
            Assert.AreEqual(source, assets.DocumentAt(legacy).GetString("url"));
            var edit = new JsonObject { ["title"] = "Edited", ["url"] = WebUrl.Parse(source)!.ToJson(),
                ["resolved_url"] = WebUrl.Parse(resolved)!.ToJson() };
            var rejected = edit.DeepClone().AsObject();
            rejected["url"] = WebUrl.Parse("https://fixture.invalid/different")!.ToJson();
            Assert.ThrowsExactly<ArgumentException>(() => assets.WriteEntry(legacy, new() { ["body"] = rejected.ToJsonString() }, default));
            Assert.AreEqual(hash, state.GetObject(ResearchAssets.Index).GetObject(legacy).GetString("hash"));
            Assert.ThrowsExactly<UnauthorizedAccessException>(() => assets.WriteEntry(legacy, new() { ["body"] = edit.ToJsonString() }, default));
            Assert.AreEqual(hash, state.GetObject(ResearchAssets.Index).GetObject(legacy).GetString("hash"));
            Assert.IsFalse(assets.Open(legacy).Writable);
            CollectionAssert.AreEqual(bytes, File.ReadAllBytes(backup));

            var fresh = assets.Retain(raw, page: false);
            var reopened = new ResearchAssets(workspace, state);
            foreach (var address in new[] { legacy, fresh })
            {
                var payload = await LibraryDb.ReadBytes(reopened.Open(address), 4096, default);
                var saved = JsonValues.ParseObject(ResearchLibrary.Utf8.GetString(payload));
                Assert.AreEqual(source, WebUrl.Read(saved["url"])?.Href ?? saved.GetString("url"));
                Assert.AreEqual(resolved, WebUrl.Read(saved["resolved_url"])?.Href ?? saved.GetString("resolved_url"));
                Assert.AreEqual(source, reopened.DocumentAt(address).GetString("url"));
            }
            Assert.AreEqual("Tidal ice", reopened.DocumentAt(legacy).GetString("title"));
        }
        finally { root.Delete(recursive: true); }
    }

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
