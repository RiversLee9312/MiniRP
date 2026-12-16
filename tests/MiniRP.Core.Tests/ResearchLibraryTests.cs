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
                () => new("fixture", "Fixture", "openai", "https://fixture.invalid", "", "fixture"));
            using var session = TestAgentSession.Open("search", Path.Combine(root.FullName, "test.sqlite"), model, _ => { });
            var turn = new SearchTurn("search", "query", world, session);
            var authorized = true;
            using var bridge = new AgentLibraryBridge((_, token) => Task.FromResult(turn.OpenResearch(write =>
            {
                if (write && !authorized) throw new UnauthorizedAccessException();
            }, token)));
            Task<JsonNode?> Call(string method, JsonObject? args = null)
            {
                args ??= new();
                args["url"] = ResearchAssets.Library;
                return bridge.Call(method, args, default);
            }
            async Task Start()
            {
                await Call("open");
                await Call("begin", new() { ["mode"] = "readwrite", ["stores"] = new JsonArray("queries", "pages") });
                await Call("put", new() { ["store"] = "queries", ["key"] = "query",
                    ["value"] = new JsonArray(new JsonObject { ["title"] = "Fixture", ["url"] = "https://fixture.invalid" }) });
            }
            await Start();
            const string page = "https://fixture.invalid/page";
            await Call("put", new() { ["store"] = "pages", ["key"] = page, ["value"] = new JsonObject { ["ref"] = "foreign" } });
            await Assert.ThrowsExactlyAsync<ArgumentException>(() => Call("commit"));
            Assert.IsNull(world.State["search_cache"]?["query"]);
            await Start();
            authorized = false;
            await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(() => Call("commit"));
            await Call("close");
            Assert.IsNull(world.State["search_cache"]?["query"]);
            authorized = true;
            await Start();
            await Call("put", new() { ["store"] = "pages", ["key"] = page,
                ["value"] = new JsonObject { ["title"] = "Fixture", ["content"] = new string('x', 8192) } });
            await Call("commit");
            async Task<JsonNode?> ReadPage()
            {
                await Call("begin", new() { ["mode"] = "readonly", ["stores"] = new JsonArray("pages") });
                var preview = await Call("get", new() { ["store"] = "pages", ["key"] = page });
                await Call("commit");
                return preview;
            }
            var saved = await ReadPage();
            Assert.AreEqual(512, saved.GetString("content").Length);
            Assert.IsFalse(string.IsNullOrEmpty(saved.GetString("ref")));
            await Call("begin", new() { ["mode"] = "readwrite", ["stores"] = new JsonArray("queries") });
            await Call("put", new() { ["store"] = "queries", ["key"] = "unrelated", ["value"] = new JsonArray() });
            await Call("commit");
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
            var address = world.State.GetObject("pages").GetString(page);
            Assert.AreEqual(8192, turn.Assets.DocumentAt(address).GetString("content").Length);
            await Call("close");
            var projection = turn.OpenResearch(_ => { }, default);
            Assert.IsEmpty(projection.Image);
            var patch = new JsonObject { ["edits"] = new JsonArray(new JsonObject { ["store"] = "pages", ["key"] = page,
                ["pointer"] = "/title", ["find"] = "Fixture", ["replace"] = "Edited" }), ["dryRun"] = true };
            var invalid = (JsonObject)patch.DeepClone();
            var change = invalid.GetArray("edits")[0]!;
            change["pointer"] = "/url";
            change["find"] = page;
            change["replace"] = "https://example.org/different";
            await Assert.ThrowsExactlyAsync<ArgumentException>(() => projection.Ripgrep(invalid, true, default));
            Assert.AreEqual(address, world.State.GetObject("pages").GetString(page));
            await projection.Ripgrep(patch, true, default);
            Assert.AreEqual(address, world.State.GetObject("pages").GetString(page));
            patch["dryRun"] = false;
            await projection.Ripgrep(patch, true, default);
            var edited = turn.Assets.DocumentAt(world.State.GetObject("pages").GetString(page));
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
