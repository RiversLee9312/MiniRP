using System.Text.Json.Nodes;

namespace MiniRP.Core.Tests;

[TestClass]
public sealed class ResearchLibraryTests
{
    [TestMethod]
    public async Task ResearchCommitIsAtomicAcrossStoresAndIndependentOfFinalReply()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var world = new Workspace(root.FullName);
            world.Select(world.InitialPreset().Id, null);
            var model = new ModelClient(new HostPort(_ => throw new AssertFailedException()),
                () => new("fixture", "Fixture", "openai", ProviderEndpoint.Parse("https://fixture.invalid")!, "", "fixture"));
            using var session = TestAgentSession.Open("search", Path.Combine(root.FullName, "test.sqlite"), model, _ => { });
            var turn = new SearchTurn("search", "query", world, session);
            var authorized = true;
            using var bridge = new AgentLibraryBridge((_, token) => Task.FromResult(turn.OpenResearch(write =>
            {
                if (write && !authorized) throw new UnauthorizedAccessException();
            }, token)));
            var scoped = new LibraryProjectionFixture.Invocation(bridge, ResearchAssets.Library);
            var Call = scoped.Call;
            async Task Start()
            {
                await scoped.Start("readwrite", "queries", "pages");
                await Call("put", new() { ["store"] = "queries", ["key"] = "query",
                    ["value"] = new JsonArray(new JsonObject { ["title"] = "Fixture", ["url"] = WebUrl.Parse("https://fixture.invalid")!.ToJson() }) });
            }
            await Start();
            const string page = "https://fixture.invalid/page";
            await Call("put", new() { ["store"] = "pages", ["key"] = WebUrl.Parse(page)!.ToJson(), ["value"] = new JsonObject { ["ref"] = "foreign" } });
            await Assert.ThrowsExactlyAsync<ArgumentException>(scoped.Finish);
            Assert.IsNull(world.State["search_cache"]?["query"]);
            await Start();
            authorized = false;
            await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(scoped.Finish);
            Assert.IsNull(world.State["search_cache"]?["query"]);
            authorized = true;
            await Start();
            await Call("put", new() { ["store"] = "pages", ["key"] = WebUrl.Parse(page)!.ToJson(),
                ["value"] = new JsonObject { ["title"] = "Fixture", ["content"] = new string('x', 8192) } });
            await scoped.Finish();
            async Task<JsonNode?> ReadPage()
            {
                await scoped.Start("readonly", "pages");
                var preview = await Call("get", new() { ["store"] = "pages", ["key"] = WebUrl.Parse(page)!.ToJson() });
                await scoped.Finish();
                return preview;
            }
            await scoped.Start("readonly", "pages");
            await Assert.ThrowsExactlyAsync<ArgumentException>(() => Call("get",
                new() { ["store"] = "pages", ["key"] = page }));
            var saved = await ReadPage();
            Assert.AreEqual(512, saved.GetString("content").Length);
            Assert.IsFalse(string.IsNullOrEmpty(saved.GetString("ref")));
            await scoped.Start("readwrite", "queries");
            await Call("put", new() { ["store"] = "queries", ["key"] = "unrelated", ["value"] = new JsonArray() });
            await scoped.Finish();
            Assert.IsTrue(JsonNode.DeepEquals(saved, await ReadPage()));
            Assert.ThrowsExactly<UnauthorizedAccessException>(() => SearchWorkflowSkill.Bind(turn, "chat", required: true));
            var actions = new AgentSkill.Turn([SearchWorkflowSkill.Bind(turn, "search", required: true)]);
            Assert.IsFalse(actions.Offers("fail_request"));
            foreach (var action in SearchWorkflowSkill.ActionNames)
            {
                var behavior = actions.Behavior(action, "SearchWorkflow");
                Assert.IsTrue(behavior.SessionState && behavior.Terminal);
            }
            var workflow = new SearchWorkflowSkill.Stub(actions);
            await Assert.ThrowsAsync<OperationCanceledException>(() => workflow.SubmitSearchResults(new([]), new(true)));
            Assert.IsNull(turn.Answer);
            var failure = await workflow.FailRequest(new("stopped"), default);
            Assert.AreEqual("stopped", failure.Error);
            Assert.IsTrue(turn.Failed);
            Assert.AreEqual(1, world.State.GetObject("search_cache").GetArray("query").Count);
            var address = AssetUrlValue.Read(world.State.GetObject("pages")[page]);
            Assert.AreEqual(8192, turn.Assets.DocumentAt(address).GetString("content").Length);
            var projection = turn.OpenResearch(_ => { }, default);
            Assert.IsEmpty(projection.Image);
            var patch = new JsonObject { ["edits"] = new JsonArray(new JsonObject { ["store"] = "pages", ["key"] = WebUrl.Parse(page)!.ToJson(),
                ["pointer"] = "/title", ["find"] = "Fixture", ["replace"] = "Edited" }), ["dryRun"] = true };
            var invalid = (JsonObject)patch.DeepClone();
            var change = invalid.GetArray("edits")[0]!;
            change["pointer"] = "/url";
            change["find"] = page;
            change["replace"] = "https://example.org/different";
            await Assert.ThrowsExactlyAsync<ArgumentException>(() => projection.Ripgrep(invalid, true, default));
            Assert.AreEqual(address, AssetUrlValue.Read(world.State.GetObject("pages")[page]));
            await projection.Ripgrep(patch, true, default);
            Assert.AreEqual(address, AssetUrlValue.Read(world.State.GetObject("pages")[page]));
            patch["dryRun"] = false;
            await projection.Ripgrep(patch, true, default);
            var edited = turn.Assets.DocumentAt(AssetUrlValue.Read(world.State.GetObject("pages")[page]));
            Assert.AreEqual("Edited", edited.GetString("title"));
            Assert.AreEqual(8192, edited.GetString("content").Length);
            await Start();
            var concurrent = (JsonObject)world.State.DeepClone();
            concurrent["search_cache"]!["query"] = new JsonArray();
            world.Commit(concurrent);
            await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => Call("commit"));
            Assert.AreEqual(0, world.State.GetObject("search_cache").GetArray("query").Count);
        }
        finally { root.Delete(true); }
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
    public async Task SearchResultPayloadsStoreTypedUrlsAndKeepLegacyBytesWhenAnEditIsRejected()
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
            assets.WriteEntry(legacy, new() { ["body"] = edit.ToJsonString() }, default);
            CollectionAssert.AreEqual(bytes, File.ReadAllBytes(backup));

            var fresh = assets.Retain(raw, page: false);
            var reopened = new ResearchAssets(workspace, state);
            foreach (var address in new[] { legacy, fresh })
            {
                var payload = await LibraryDb.ReadBytes(reopened.Open(address), 4096, default);
                var saved = JsonValues.ParseObject(ResearchLibrary.Utf8.GetString(payload));
                Assert.AreEqual(source, WebUrl.Read(saved["url"])?.Href);
                Assert.AreEqual(resolved, WebUrl.Read(saved["resolved_url"])?.Href);
                Assert.AreEqual(source, reopened.DocumentAt(address).GetString("url"));
            }
            Assert.AreEqual("Edited", reopened.DocumentAt(legacy).GetString("title"));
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
