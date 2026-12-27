using System.Text.Json.Nodes;

namespace MiniRP.Core.Tests;

[TestClass]
public sealed class SearchCacheTests
{
    [TestMethod]
    public void LegacySearchCacheMigratesRepeatedlyAndPreservesBackupAndContent()
    {
        var root = Directory.CreateTempSubdirectory("minirp-search-cache-migration-");
        try
        {
            var world = new Workspace(root.FullName);
            var preset = world.InitialPreset().Id;
            world.Select(preset, null);
            var room = world.ChatId;
            const string page = "https://fixture.invalid/legacy";
            var text = new string('y', 4096) + "🌊潮汐";
            world.State.GetObject("pages")[page] = new JsonObject
            {
                ["url"] = page, ["title"] = "Legacy page", ["content"] = text
            };
            world.State.GetObject("search_cache")["legacy query"] = new JsonArray(new JsonObject
            {
                ["title"] = "Legacy result", ["url"] = page, ["snippet"] = "Excerpt"
            });
            var legacy = new JsonObject
            {
                ["pages"] = world.State.GetObject("pages").DeepClone(),
                ["search_cache"] = world.State.GetObject("search_cache").DeepClone()
            };
            var cache = SearchCache.ForRoom(world);
            cache.EnsureMigrated();
            Assert.IsTrue(File.Exists(cache.FilePath));
            Assert.IsFalse(world.State.ContainsKey("pages"));
            Assert.IsFalse(world.State.ContainsKey("search_cache"));
            Assert.IsFalse(world.State.ContainsKey(ResearchAssets.Index));
            var backup = Path.Combine(world.ChatRoot, "migration", "searchCache-v1.json");
            Assert.IsTrue(JsonNode.DeepEquals(legacy, JsonNode.Parse(File.ReadAllText(backup))));
            var pageRecord = cache.GetPage(page)!;
            Assert.AreEqual(text, pageRecord.GetString("content"));
            Assert.AreEqual("Legacy page", pageRecord.GetString("title"));
            Assert.IsTrue(ResearchAssets.IsUrl(AssetUrlValue.Read(pageRecord["assetUrl"])));
            var query = cache.GetQuery("legacy query")!;
            Assert.HasCount(1, query);
            Assert.AreEqual("Legacy result", query[0]!.GetString("title"));
            Assert.AreEqual(page, WebUrl.Read(query[0]!["url"])?.Href);
            var bytes = File.ReadAllBytes(cache.FilePath);
            cache.EnsureMigrated();
            CollectionAssert.AreEqual(bytes, File.ReadAllBytes(cache.FilePath));

            world.Save(touch: false);
            var reopened = new Workspace(root.FullName, seedDefaultPreset: false);
            reopened.Select(preset, room);
            Assert.IsFalse(reopened.State.ContainsKey("pages"));
            Assert.IsFalse(reopened.State.ContainsKey("search_cache"));
            var reopenedCache = SearchCache.ForRoom(reopened);
            reopenedCache.EnsureMigrated();
            CollectionAssert.AreEqual(bytes, File.ReadAllBytes(reopenedCache.FilePath));
            Assert.AreEqual(text, reopenedCache.GetPage(page)!.GetString("content"));
            Assert.IsTrue(File.Exists(backup));
        }
        finally { root.Delete(recursive: true); }
    }

    [TestMethod]
    public async Task LegacyReferencedAssetKeepsOldAddressAndContent()
    {
        var root = Directory.CreateTempSubdirectory("minirp-search-cache-asset-");
        try
        {
            var world = new Workspace(root.FullName);
            world.Select(world.InitialPreset().Id, null);
            const string page = "https://fixture.invalid/old-asset";
            const string text = "# Old page\n\nOriginal body\n";
            var old = new ResearchAssets(world, world.State);
            var url = old.Retain(new JsonObject { ["title"] = "Old page", ["url"] = page, ["content"] = text }, page: true);
            world.State.GetObject("pages")[page] = AssetUrlValue.Write(url);
            var legacy = new JsonObject
            {
                ["pages"] = world.State.GetObject("pages").DeepClone(),
                ["search_cache"] = world.State.GetObject("search_cache").DeepClone(),
                ["research_assets"] = world.State.GetObject(ResearchAssets.Index).DeepClone()
            };
            var cache = SearchCache.ForRoom(world);
            cache.EnsureMigrated();
            var backup = Path.Combine(world.ChatRoot, "migration", "searchCache-v1.json");
            Assert.IsTrue(JsonNode.DeepEquals(legacy, JsonNode.Parse(File.ReadAllText(backup))));
            Assert.IsNotNull(cache.TryGetAsset(url));
            Assert.AreEqual(text, cache.GetPage(page)!.GetString("content"));
            var backupBytes = File.ReadAllBytes(backup);
            var reopened = new ResearchAssets(world, world.State);
            Assert.AreEqual(text, reopened.DocumentAt(url).GetString("content"));
            Assert.IsFalse(reopened.Open(url).Writable);
            Assert.ThrowsExactly<UnauthorizedAccessException>(() =>
                reopened.WriteEntry(url, new() { ["body"] = "# Changed" }, default));
            Assert.ThrowsExactly<UnauthorizedAccessException>(() =>
                reopened.Edit("ripgrep", url, new() { ["edits"] = new JsonArray(new JsonObject
                {
                    ["start"] = 0, ["end"] = 1,
                    ["expect"] = new JsonObject { ["base64"] = "SQ==" },
                    ["replace"] = new JsonObject { ["base64"] = "Rg==" }
                }) }, default).GetAwaiter().GetResult());
            Assert.AreEqual(text, cache.TryGetAsset(url)!.Content);
            Assert.AreEqual(text, reopened.DocumentAt(url).GetString("content"));
            CollectionAssert.AreEqual(backupBytes, File.ReadAllBytes(backup));
            using var content = new StreamReader(new AssetStream(reopened.Open(url), default));
            Assert.AreEqual(text, await content.ReadToEndAsync());
        }
        finally { root.Delete(recursive: true); }
    }

    [TestMethod]
    public void LegacyPageUsesIndexedAddressAndMalformedHitsStayInTheBackup()
    {
        var root = Directory.CreateTempSubdirectory("minirp-cache-address-");
        try
        {
            var world = new Workspace(root.FullName);
            world.Select(world.InitialPreset().Id, null);
            const string address = "https://fixture.invalid/legacy-page";
            var old = new ResearchAssets(world, world.State);
            var page = old.Retain(new() { ["title"] = "Old page", ["content"] = "Saved text" }, page: true);
            var hit = old.Retain(new() { ["title"] = "Old search hit without a URL" }, page: false);
            world.State.GetObject("pages")[address] = AssetUrlValue.Write(page);
            world.State.GetObject("search_cache")["lookup"] = new JsonArray(AssetUrlValue.Write(hit),
                new JsonObject { ["title"] = "Valid hit", ["url"] = address });
            var cache = SearchCache.ForRoom(world);
            using (var cancelled = new CancellationTokenSource())
            {
                cancelled.Cancel();
                Assert.ThrowsExactly<OperationCanceledException>(() => cache.EnsureMigrated(cancelled.Token));
                Assert.IsFalse(cache.Exists);
            }
            world.Save(touch: false);
            var reopened = new Workspace(root.FullName, false);
            reopened.Select(world.PresetId, world.ChatId);
            cache = SearchCache.ForRoom(reopened);
            cache.EnsureMigrated();
            cache.EnsureMigrated();
            var record = cache.GetPage(address)!;
            Assert.AreEqual(address, WebUrl.Read(record["url"])!.Href);
            Assert.AreEqual(page, AssetUrlValue.Read(record["assetUrl"]));
            Assert.AreEqual("Saved text", record.GetString("content"));
            Assert.AreEqual(address, SearchCache.DocumentObject(cache.TryGetAsset(page)!).GetString("url"));
            Assert.HasCount(1, cache.GetQuery("lookup")!);
            Assert.IsNotNull(cache.TryGetAsset(hit));
            var backup = JsonValues.ParseObject(File.ReadAllText(Path.Combine(reopened.ChatRoot, "migration", "searchCache-v1.json")));
            Assert.AreEqual(hit, AssetUrlValue.Read(backup["search_cache"]!["lookup"]![0]));
        }
        finally { root.Delete(recursive: true); }
    }

    [TestMethod]
    public void DamagedLegacyCacheFailsClosedWithoutLosingOldStateOrOtherPresets()
    {
        var root = Directory.CreateTempSubdirectory("minirp-search-cache-corrupt-");
        try
        {
            var world = new Workspace(root.FullName);
            var preset = world.InitialPreset().Id;
            world.Select(preset, null);
            const string page = "https://fixture.invalid/corrupt";
            world.State.GetObject("pages")[page] = "minirp://assets/minirp.base/research-" + new string('0', 32);
            var before = (JsonObject)world.State.DeepClone();
            Assert.ThrowsExactly<InvalidDataException>(() => SearchCache.ForRoom(world).EnsureMigrated());
            Assert.IsTrue(JsonNode.DeepEquals(before, world.State));
            Assert.IsFalse(File.Exists(SearchCache.ForRoom(world).FilePath));
            Assert.IsFalse(File.Exists(Path.Combine(world.ChatRoot, "migration", "searchCache-v1.json")));

            world.Select(preset, null);
            var otherRoom = world.ChatId;
            world.State.GetObject("pages")["https://fixture.invalid/ok"] = new JsonObject
            {
                ["url"] = "https://fixture.invalid/ok", ["title"] = "OK", ["content"] = "Usable"
            };
            var usable = SearchCache.ForRoom(world);
            usable.EnsureMigrated();
            Assert.AreEqual("Usable", usable.GetPage("https://fixture.invalid/ok")!.GetString("content"));
            Assert.IsTrue(File.Exists(SearchCache.RoomLocation(root.FullName, preset, otherRoom)));
        }
        finally { root.Delete(recursive: true); }
    }

    [TestMethod]
    public void CorruptManagedCacheKeepsLegacyBackupAndResumesAfterCleanup()
    {
        var root = Directory.CreateTempSubdirectory("minirp-search-cache-recover-");
        try
        {
            var world = new Workspace(root.FullName);
            world.Select(world.InitialPreset().Id, null);
            const string page = "https://fixture.invalid/recover";
            world.State.GetObject("pages")[page] = new JsonObject
            {
                ["url"] = page, ["title"] = "Recovered", ["content"] = "Kept"
            };
            var cache = SearchCache.ForRoom(world);
            var originalLegacy = new JsonObject
            {
                ["pages"] = world.State.GetObject("pages").DeepClone(),
                ["search_cache"] = world.State.GetObject("search_cache").DeepClone()
            };
            cache.EnsureMigrated();
            Assert.IsNotNull(cache.GetPage(page));
            Assert.IsTrue(File.Exists(Path.Combine(world.ChatRoot, "migration", "searchCache-v1.json")));

            // A crash after rename but before state cleanup leaves old keys.
            world.State["pages"] = new JsonObject
            {
                ["https://fixture.invalid/other"] = new JsonObject { ["content"] = "stale" }
            };
            var bytes = File.ReadAllBytes(cache.FilePath);
            cache.EnsureMigrated();
            Assert.IsFalse(world.State.ContainsKey("pages"));
            CollectionAssert.AreEqual(bytes, File.ReadAllBytes(cache.FilePath));

            // A damaged live cache must not delete the old state or backup.
            File.WriteAllText(cache.FilePath, "not a sqlite library");
            world.State["pages"] = originalLegacy["pages"]?.DeepClone();
            var damaged = false;
            try { cache.EnsureMigrated(); }
            catch (Exception error) when (error is InvalidDataException or IOException) { damaged = true; }
            Assert.IsTrue(damaged);
            Assert.IsTrue(world.State.ContainsKey("pages"));
            Assert.AreEqual("not a sqlite library", File.ReadAllText(cache.FilePath));
            Assert.IsTrue(File.Exists(Path.Combine(world.ChatRoot, "migration", "searchCache-v1.json")));
        }
        finally { root.Delete(recursive: true); }
    }

    [TestMethod]
    public async Task DraftIsEditableOnlyUntilRetainedAndReopenedOrForwardedAssetsStayImmutable()
    {
        var root = Directory.CreateTempSubdirectory("minirp-search-cache-drafts-");
        try
        {
            var world = new Workspace(root.FullName);
            var preset = world.InitialPreset().Id;
            world.Select(preset, null);
            var room = world.ChatId;
            const string page = "https://fixture.invalid/draft";
            var model = new ModelClient(new HostPort(_ => { }),
                () => new("fixture", "Fixture", "openai", ProviderEndpoint.Parse("https://fixture.invalid")!, "", "fixture"));
            using var session = TestAgentSession.Open("chat", Path.Combine(root.FullName, "session.sqlite"), model, _ => { });
            var turn = new SearchTurn("search", "query", world, session);
            var draft = turn.Assets.Draft(new JsonObject
            {
                ["title"] = "Draft", ["url"] = page, ["content"] = "Original draft"
            }, page: true);
            await using var plugins = Runtime(world);
            var config = new JsonObject
            {
                ["preset"] = preset, ["room"] = room, ["chat"] = room, ["agent"] = "chat"
            };
            var registry = new AgentAssets(plugins, session.Db, Path.Combine(root.FullName, "attachments"),
                () => config, () => world, role: "chat");
            registry.Research = new(turn, new PageSource(new HostPort(_ => { }), null, () => new()));
            registry.GrantResearch(draft);
            Assert.IsTrue(turn.Assets.IsDraft(draft));
            Assert.IsTrue(registry.Open(draft, new()).Writable);
            using (var edit = new MemoryStream(ResearchLibrary.Utf8.GetBytes("Edited draft")))
                await registry.PrepareWrite(draft)(edit, default);
            Assert.AreEqual("Edited draft", turn.Assets.DocumentAt(draft).GetString("content"));

            turn.RetainCache(new() { ["page"] = true, ["key"] = page, ["urls"] = new JsonArray(AssetUrlValue.Write(draft)) });
            var resultDraft = turn.Assets.Draft(new JsonObject
            {
                ["title"] = "Result", ["url"] = page, ["snippet"] = "Result snippet"
            }, page: false);
            registry.GrantResearch(resultDraft);
            Assert.IsTrue(registry.Open(resultDraft, new()).Writable);
            turn.RetainCache(new() { ["key"] = "query", ["urls"] = new JsonArray(AssetUrlValue.Write(resultDraft)) });
            var cache = SearchCache.ForRoom(world);
            var retained = cache.TryGetAsset(draft)!;
            var hash = retained.Hash;
            var resultHash = cache.TryGetAsset(resultDraft)!.Hash;
            var pageJson = cache.GetPage(page)!.ToJsonString();
            var queryJson = cache.GetQuery("query")!.ToJsonString();
            Assert.IsFalse(turn.Assets.IsDraft(draft));
            Assert.IsFalse(turn.Assets.Open(draft).Writable);
            Assert.IsFalse(registry.Open(draft, new()).Writable);
            Assert.ThrowsExactly<UnauthorizedAccessException>(() =>
                turn.Assets.WriteEntry(draft, new() { ["body"] = "Tampered" }, default));
            await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(() =>
                turn.Assets.Edit("ripgrep", draft, new() { ["edits"] = new JsonArray(new JsonObject
                {
                    ["start"] = 0, ["end"] = 1,
                    ["expect"] = new JsonObject { ["base64"] = "RQ==" },
                    ["replace"] = new JsonObject { ["base64"] = "WA==" }
                }) }, default));
            using (var import = new MemoryStream(ResearchLibrary.Utf8.GetBytes("Tampered")))
                await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(() => turn.Assets.Import(draft, import, default));
            Assert.ThrowsExactly<UnauthorizedAccessException>(() => registry.PrepareWrite(draft));
            await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(() => registry.Edit("ripgrep", draft, new(), default));
            await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(() => registry.Ripgrep(new()
            {
                ["asset"] = AssetUrlValue.Write(draft),
                ["edits"] = new JsonArray(new JsonObject { ["find"] = "Edited", ["replace"] = "Tampered" })
            }, true, default));
            Assert.AreEqual("Edited draft", cache.TryGetAsset(draft)!.Content);
            Assert.AreEqual(hash, cache.TryGetAsset(draft)!.Hash);
            Assert.AreEqual(resultHash, cache.TryGetAsset(resultDraft)!.Hash);
            Assert.AreEqual(pageJson, cache.GetPage(page)!.ToJsonString());
            Assert.AreEqual(queryJson, cache.GetQuery("query")!.ToJsonString());

            turn.Commit(world);
            world.Save(touch: false);
            var reopened = new Workspace(root.FullName, seedDefaultPreset: false);
            reopened.Select(preset, room);
            var reopenedAssets = new ResearchAssets(reopened, reopened.State);
            Assert.AreEqual("Edited draft", reopenedAssets.DocumentAt(draft).GetString("content"));
            Assert.IsFalse(reopenedAssets.Open(draft).Writable);
            Assert.IsFalse(reopenedAssets.IsDraft(draft));
            Assert.ThrowsExactly<UnauthorizedAccessException>(() =>
                reopenedAssets.WriteEntry(draft, new() { ["body"] = "Tampered" }, default));
            Assert.ThrowsExactly<UnauthorizedAccessException>(() =>
                reopenedAssets.Edit("ripgrep", draft, new(), default).GetAwaiter().GetResult());

            using var otherDb = new MemoryDb(":memory:");
            var forwarded = new AgentAssets(plugins, otherDb, Path.Combine(root.FullName, "attachments"),
                () => config, () => reopened, role: "chat");
            forwarded.GrantResearch(draft);
            Assert.IsFalse(forwarded.Open(draft, new()).Writable);
            Assert.ThrowsExactly<UnauthorizedAccessException>(() => forwarded.PrepareWrite(draft));
            await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(() => forwarded.Edit("ripgrep", draft, new(), default));
            using (var reader = new StreamReader(new AssetStream(forwarded.Open(draft, new()), default)))
                Assert.AreEqual("Edited draft", await reader.ReadToEndAsync());

            var newer = turn.Assets.Draft(new JsonObject
            {
                ["title"] = "Newer", ["url"] = page, ["content"] = "New body"
            }, page: true);
            registry.GrantResearch(newer);
            Assert.IsTrue(registry.Open(newer, new()).Writable);
            turn.RetainCache(new() { ["page"] = true, ["key"] = page, ["urls"] = new JsonArray(AssetUrlValue.Write(newer)) });
            Assert.AreEqual("Edited draft", cache.TryGetAsset(draft)!.Content);
            Assert.AreEqual(hash, cache.TryGetAsset(draft)!.Hash);
            Assert.AreEqual(resultHash, cache.TryGetAsset(resultDraft)!.Hash);
            Assert.AreEqual("New body", cache.GetPage(page)!.GetString("content"));
            Assert.AreEqual(newer, AssetUrlValue.Read(cache.GetPage(page)!["assetUrl"]));
            Assert.AreEqual(queryJson, cache.GetQuery("query")!.ToJsonString());
        }
        finally { root.Delete(recursive: true); }
    }

    [TestMethod]
    public void PresetDraftIsExecutionLocalAndRetainedPresetAssetsStayImmutable()
    {
        var root = Directory.CreateTempSubdirectory("minirp-search-cache-preset-draft-");
        try
        {
            var world = new Workspace(root.FullName);
            world.UsePreset(world.InitialPreset().Id);
            using var database = new MemoryDb(Path.Combine(root.FullName, "preset-assets.sqlite"));
            var research = new PresetResearch(world, database);
            var cache = research.EnsureSearchCache();
            var model = new ModelClient(new HostPort(_ => { }),
                () => new("fixture", "Fixture", "openai", ProviderEndpoint.Parse("https://fixture.invalid")!, "", "fixture"));
            using var session = TestAgentSession.Open("preset", Path.Combine(root.FullName, "preset.sqlite"), model, _ => { });
            var turn = new SearchTurn("direct", "", world, session, shared: research);
            const string url = "https://fixture.invalid/shared-draft";
            var draft = turn.Assets.Draft(new JsonObject
            {
                ["title"] = "Shared draft", ["url"] = url, ["snippet"] = "Original snippet"
            }, page: false);
            Assert.IsTrue(turn.Assets.IsDraft(draft));
            Assert.IsNull(cache.TryGetAsset(draft));
            var edited = new JsonObject { ["title"] = "Edited", ["url"] = url, ["snippet"] = "Edited snippet" }.ToJsonString();
            turn.Assets.WriteEntry(draft, new() { ["body"] = edited }, default);
            Assert.IsTrue(turn.Assets.IsDraft(draft));
            Assert.IsNull(cache.TryGetAsset(draft));
            turn.RetainCache(new() { ["key"] = "fixture query", ["urls"] = new JsonArray(AssetUrlValue.Write(draft)) });
            var retained = cache.TryGetAsset(draft)!;
            var hash = retained.Hash;
            StringAssert.Contains(retained.Content, "Edited snippet");
            Assert.IsFalse(turn.Assets.IsDraft(draft));
            var other = research.Assets();
            Assert.IsFalse(other.IsDraft(draft));
            Assert.IsFalse(other.Open(draft).Writable);
            Assert.ThrowsExactly<UnauthorizedAccessException>(() =>
                other.WriteEntry(draft, new() { ["body"] = edited }, default));
            using var otherSession = TestAgentSession.Open("preset", Path.Combine(root.FullName, "other.sqlite"), model, _ => { });
            var otherTurn = new SearchTurn("direct", "", world, otherSession, shared: research);
            Assert.IsFalse(otherTurn.Assets.IsDraft(draft));
            Assert.ThrowsExactly<UnauthorizedAccessException>(() =>
                otherTurn.Assets.WriteEntry(draft, new() { ["body"] = edited }, default));
            Assert.AreEqual("Edited snippet", JsonValues.ParseObject(cache.TryGetAsset(draft)!.Content).GetString("snippet"));
            Assert.AreEqual(hash, cache.TryGetAsset(draft)!.Hash);
            StringAssert.Contains(cache.GetQuery("fixture query")![0]!.ToJsonString(), "Edited snippet");
            using var reopenedDatabase = new MemoryDb(database.Path);
            var reopened = new PresetResearch(world, reopenedDatabase);
            Assert.AreEqual(hash, reopened.EnsureSearchCache().TryGetAsset(draft)!.Hash);
            var reopenedAssets = reopened.Assets();
            Assert.IsFalse(reopenedAssets.IsDraft(draft));
            Assert.IsFalse(reopenedAssets.Open(draft).Writable);
            Assert.ThrowsExactly<UnauthorizedAccessException>(() =>
                reopenedAssets.WriteEntry(draft, new() { ["body"] = edited }, default));
            Assert.ThrowsExactly<UnauthorizedAccessException>(() =>
                reopenedAssets.Edit("ripgrep", draft, new() { ["edits"] = new JsonArray() }, default).GetAwaiter().GetResult());
            var existing = reopenedAssets.PrepareCacheRetention(reopenedAssets.DocumentAt(draft), page: false);
            Assert.IsNull(existing.Asset);
            Assert.AreEqual(draft, existing.Url);
            Assert.AreEqual(draft, AssetUrlValue.Read(existing.Record["assetUrl"]));
            Assert.AreEqual(hash, reopened.EnsureSearchCache().TryGetAsset(draft)!.Hash);
        }
        finally { root.Delete(recursive: true); }
    }

    [TestMethod]
    public void SearchCacheRestoresItsVersionSnapshotOnBranchFork()
    {
        var root = Directory.CreateTempSubdirectory("minirp-search-cache-branch-");
        try
        {
            var world = new Workspace(root.FullName);
            var preset = world.InitialPreset().Id;
            world.Select(preset, null);
            var cache = SearchCache.ForRoom(world);
            cache.EnsureMigrated();
            var original = new SearchCache.CacheAsset(SearchCache.NewAssetUrl(),
                ResearchAssets.Hash(ResearchLibrary.Utf8.GetBytes("Before fork")), true,
                new JsonObject { ["title"] = "Before", ["url"] = WebUrl.Parse("https://fixture.invalid/before")!.ToJson() },
                "Before fork");
            cache.WriteRetained([original], new Dictionary<string, JsonObject>(StringComparer.Ordinal)
            {
                ["https://fixture.invalid/before"] = SearchCache.PublicRecord(original)
            }, new Dictionary<string, JsonArray>(StringComparer.Ordinal));
            world.Save(touch: false);
            var version = ConversationVersions.Capture(world, new Dictionary<string, AgentSession>());
            world.Chat.GetArray("blocks").AddNode(new JsonObject
            {
                ["kind"] = "reply_end", ["id"] = "checkpoint", ["version"] = version
            });
            world.Save(touch: false);
            var later = new SearchCache.CacheAsset(SearchCache.NewAssetUrl(),
                ResearchAssets.Hash(ResearchLibrary.Utf8.GetBytes("After fork")), true,
                new JsonObject { ["title"] = "After", ["url"] = WebUrl.Parse("https://fixture.invalid/after")!.ToJson() },
                "After fork");
            cache.WriteRetained([later], new Dictionary<string, JsonObject>(StringComparer.Ordinal)
            {
                ["https://fixture.invalid/after"] = SearchCache.PublicRecord(later)
            }, new Dictionary<string, JsonArray>(StringComparer.Ordinal));
            Assert.IsNotNull(cache.GetPage("https://fixture.invalid/before"));
            Assert.IsNotNull(cache.GetPage("https://fixture.invalid/after"));
            var branch = ConversationVersions.Fork(world, "checkpoint", [], afterReply: true, seedDraft: false);
            Assert.IsNotNull(cache.GetPage("https://fixture.invalid/after"));
            world.Select(preset, branch.Id);
            var forkCache = SearchCache.ForRoom(world);
            Assert.IsTrue(File.Exists(forkCache.FilePath));
            Assert.AreEqual("Before fork", forkCache.GetPage("https://fixture.invalid/before")!.GetString("content"));
            Assert.IsNull(forkCache.GetPage("https://fixture.invalid/after"));
            var forkAssets = new ResearchAssets(world, world.State);
            Assert.AreEqual("Before fork", forkAssets.DocumentAt(original.Url).GetString("content"));
            Assert.IsFalse(forkAssets.Open(original.Url).Writable);
            Assert.ThrowsExactly<UnauthorizedAccessException>(() =>
                forkAssets.WriteEntry(original.Url, new() { ["body"] = "Tampered" }, default));
            Assert.AreEqual("Before fork", forkCache.TryGetAsset(original.Url)!.Content);
            Assert.AreEqual(original.Hash, forkCache.TryGetAsset(original.Url)!.Hash);
        }
        finally { root.Delete(recursive: true); }
    }

    [TestMethod]
    public void PresetSearchCacheMigratesSharedStateAndPublishesObservedCommits()
    {
        var root = Directory.CreateTempSubdirectory("minirp-search-cache-preset-");
        try
        {
            var world = new Workspace(root.FullName);
            world.UsePreset(world.InitialPreset().Id);
            using var database = new MemoryDb(Path.Combine(root.FullName, "preset-assets.sqlite"));
            const string page = "https://fixture.invalid/shared";
            var state = new JsonObject
            {
                ["pages"] = new JsonObject
                {
                    [page] = new JsonObject { ["url"] = page, ["title"] = "Shared page", ["content"] = "Shared body" }
                },
                ["search_cache"] = new JsonObject
                {
                    ["shared query"] = new JsonArray(new JsonObject { ["title"] = "Shared result", ["url"] = page, ["snippet"] = "S" })
                }
            };
            database.WriteInternal((PresetResearch.StateKey, state.ToJsonString()));
            var research = new PresetResearch(world, database);
            var cache = research.EnsureSearchCache();
            Assert.AreEqual(SearchCache.PresetLocation(root.FullName, world.PresetId), cache.FilePath);
            Assert.IsTrue(File.Exists(cache.FilePath));
            Assert.AreEqual("Shared body", cache.GetPage(page)!.GetString("content"));
            Assert.HasCount(1, cache.GetQuery("shared query")!);
            Assert.IsFalse(JsonValues.ParseObject(database.Get(PresetResearch.StateKey)!).ContainsKey("pages"));
            var backup = Path.Combine(SessionFiles.PresetDirectory(root.FullName, world.PresetId),
                "migration", "searchCache-v1.json");
            Assert.IsTrue(File.Exists(backup));
            var before = research.ReadObservation().Latest;
            var asset = new SearchCache.CacheAsset(SearchCache.NewAssetUrl(),
                ResearchAssets.Hash(ResearchLibrary.Utf8.GetBytes("Shared new body")), true,
                new JsonObject { ["title"] = "New", ["url"] = WebUrl.Parse("https://fixture.invalid/new")!.ToJson() },
                "Shared new body");
            cache.WriteRetained([asset], new Dictionary<string, JsonObject>(StringComparer.Ordinal)
            {
                ["https://fixture.invalid/new"] = SearchCache.PublicRecord(asset)
            }, new Dictionary<string, JsonArray>(StringComparer.Ordinal));
            Assert.AreEqual(before + 1, research.ReadObservation().Latest);
        }
        finally { root.Delete(recursive: true); }
    }

    [TestMethod]
    public void SearchCacheCommitIsAtomicAndPublishesOneRevision()
    {
        var root = Directory.CreateTempSubdirectory("minirp-search-cache-atomic-");
        try
        {
            var world = new Workspace(root.FullName);
            world.Select(world.InitialPreset().Id, null);
            var cache = SearchCache.ForRoom(world);
            cache.EnsureMigrated();
            var flow = LibraryChanges.Watch(SearchCache.Library,
                RoomLibrary.Observation(world.ChatRoot, RoomLibraryView.Research), () => { });
            using var reader = flow.Topic.Open("shared", () => { }, flow.Authorize);
            const string pageUrl = "https://fixture.invalid/atomic";
            var body = "Atomic body";
            var asset = new SearchCache.CacheAsset(SearchCache.NewAssetUrl(),
                ResearchAssets.Hash(ResearchLibrary.Utf8.GetBytes(body)), true,
                new JsonObject { ["title"] = "Atomic", ["url"] = WebUrl.Parse(pageUrl)!.ToJson() }, body);
            Assert.ThrowsExactly<ArgumentException>(() => cache.WriteRetained([asset],
                new Dictionary<string, JsonObject>(StringComparer.Ordinal) { [pageUrl] = new JsonObject() },
                new Dictionary<string, JsonArray>(StringComparer.Ordinal)));
            Assert.IsNull(cache.TryGetAsset(asset.Url));
            Assert.IsFalse(reader.Read(out _));
            cache.WriteRetained([asset],
                new Dictionary<string, JsonObject>(StringComparer.Ordinal) { [pageUrl] = SearchCache.PublicRecord(asset) },
                new Dictionary<string, JsonArray>(StringComparer.Ordinal));
            Assert.IsTrue(reader.Read(out var update));
            Assert.IsNotNull(update);
            Assert.IsTrue(WorkspaceIds.IsValid(update!.Revision!));
            Assert.IsFalse(reader.Read(out _));
            var restored = cache.GetPage(pageUrl)!;
            Assert.AreEqual(body, restored.GetString("content"));
            Assert.AreEqual(asset.Url, AssetUrlValue.Read(restored["assetUrl"]));
        }
        finally { root.Delete(recursive: true); }
    }

    [TestMethod]
    public async Task ManagedSearchCacheRoundTripsThroughSaveArchive()
    {
        var root = Directory.CreateTempSubdirectory("minirp-search-cache-archive-");
        try
        {
            var source = new Workspace(Path.Combine(root.FullName, "source"));
            var preset = source.InitialPreset().Id;
            source.Select(preset, null);
            var room = source.ChatId;
            const string page = "https://fixture.invalid/archive";
            const string text = "# Archived\n\nComplete body.";
            source.State.GetObject("pages")[page] = new JsonObject
            {
                ["url"] = page, ["title"] = "Archived", ["content"] = text
            };
            source.State.GetObject("search_cache")["archived query"] = new JsonArray(new JsonObject
            {
                ["title"] = "Archived result", ["url"] = page, ["snippet"] = "Complete result"
            });
            var cache = SearchCache.ForRoom(source);
            cache.EnsureMigrated();
            source.Save(touch: false);
            await using var sourcePlugins = Runtime(source);
            var archive = Path.Combine(root.FullName, "save.zip");
            await new WorkspaceTransfer(source, sourcePlugins).Export("save", preset, "", "", archive, default);
            using (var zip = System.IO.Compression.ZipFile.OpenRead(archive))
            {
                Assert.IsNotNull(zip.GetEntry($"conversations/{preset}/{room}/{SearchCache.FileName}"));
                var pageRecord = cache.GetPage(page)!;
                var hash = cache.TryGetAsset(AssetUrlValue.Read(pageRecord["assetUrl"]))!.Hash;
                Assert.IsNotNull(zip.GetEntry($"research-assets/{preset}/{hash}"));
            }
            var target = new Workspace(Path.Combine(root.FullName, "target"), seedDefaultPreset: false);
            await using var targetPlugins = Runtime(target);
            await new WorkspaceTransfer(target, targetPlugins).Import("save", archive, default);
            target.Select(preset, room);
            var restored = SearchCache.ForRoom(target);
            Assert.IsTrue(File.Exists(restored.FilePath));
            var restoredPage = restored.GetPage(page)!;
            Assert.AreEqual(text, restoredPage.GetString("content"));
            Assert.AreEqual("Archived result", restored.GetQuery("archived query")![0]!.GetString("title"));
            var asset = AssetUrlValue.Read(restoredPage["assetUrl"]);
            Assert.AreEqual(text, new ResearchAssets(target, target.State).DocumentAt(asset).GetString("content"));
        }
        finally { root.Delete(recursive: true); }
    }

    private static PluginRuntime Runtime(Workspace workspace)
    {
        var runtime = new PluginRuntime(workspace.Root, new HostPort(_ => { }), _ => { },
            (_, _, _, _, _) => throw new InvalidOperationException("Transfer needs no Harness calls."));
        runtime.Load();
        return runtime;
    }

    [TestMethod]
    public async Task ManagedSearchCacheHidesAssetsStoreAndRejectsRawWrites()
    {
        var root = Directory.CreateTempSubdirectory("minirp-search-cache-policy-");
        try
        {
            var world = new Workspace(root.FullName);
            world.Select(world.InitialPreset().Id, null);
            const string page = "https://fixture.invalid/policy";
            const string text = "Public cached page body.";
            var assets = new ResearchAssets(world, world.State);
            var url = assets.Retain(new JsonObject { ["title"] = "Policy page", ["url"] = page, ["content"] = text }, true);
            world.State.GetObject("pages")[page] = AssetUrlValue.Write(url);
            var cache = SearchCache.ForRoom(world);
            cache.EnsureMigrated();
            var hiddenUrl = SearchCache.NewAssetUrl();
            cache.WriteAsset(new SearchCache.CacheAsset(hiddenUrl,
                ResearchAssets.Hash(ResearchLibrary.Utf8.GetBytes("hidden body")),
                false, new JsonObject { ["title"] = "Hidden", ["url"] = page, ["snippet"] = "" }, "hidden body"),
                publish: false);

            await using var plugins = new PluginRuntime(root.FullName, new HostPort(_ => { }), _ => { },
                (_, _, _, _, _) => throw new NotSupportedException());
            using var sessionDb = new MemoryDb(":memory:");
            var config = new JsonObject
            {
                ["preset"] = world.PresetId, ["room"] = world.ChatId, ["chat"] = world.ChatId, ["agent"] = "chat"
            };
            var registry = new AgentAssets(plugins, sessionDb, Path.Combine(root.FullName, "attachments"),
                () => config, () => world, role: "chat");
            var resource = await registry.LibraryResource(SearchCache.Library, default);
            using (var direct = resource.Open())
            {
                Assert.ThrowsExactly<UnauthorizedAccessException>(() => direct.Begin(["assets"], "readonly"));
                Assert.ThrowsExactly<UnauthorizedAccessException>(() => direct.Begin(["pages"], "readwrite"));
                Assert.ThrowsExactly<UnauthorizedAccessException>(() => direct.Image());
                direct.Begin(["pages"], "readonly");
                Assert.AreEqual(text, direct.Get("pages", WebUrl.Parse(page)!.ToJson())!.GetString("content"));
                Assert.ThrowsExactly<UnauthorizedAccessException>(() => direct.Get("assets", url));
                Assert.ThrowsExactly<UnauthorizedAccessException>(() => direct.Scan("assets", new()));
                direct.Commit();
            }
            using var bridge = new AgentLibraryBridge((_, _) => Task.FromResult(resource));
            var scoped = new LibraryProjectionFixture.Invocation(bridge, SearchCache.Library);
            await scoped.Start("readonly", "pages");
            var record = await scoped.Call("get", new() { ["store"] = "pages", ["key"] = WebUrl.Parse(page)!.ToJson() });
            Assert.AreEqual(text, record!.GetString("content"));
            var visible = await scoped.Call("scan", new() { ["store"] = "pages", ["options"] = new JsonObject() });
            Assert.HasCount(1, visible!.AsArray());
            await scoped.Finish();

            var found = await bridge.Ripgrep(SearchCache.Library, new JsonObject { ["pattern"] = "Public cached page body." }, false, default);
            Assert.AreEqual(1, found.GetInt32("total"));
            var hidden = await bridge.Ripgrep(SearchCache.Library, new JsonObject { ["pattern"] = "hidden body" }, false, default);
            Assert.AreEqual(0, hidden.GetInt32("total"));
            await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(() =>
                bridge.Ripgrep(SearchCache.Library, new JsonObject { ["pattern"] = "body" }, true, default));
            Assert.ThrowsExactly<UnauthorizedAccessException>(() => registry.PrepareWrite(SearchCache.LegacyLibrary));
            var summary = ResearchLibrary.Utf8.GetString(
                await LibraryDb.ReadBytes(registry.Open(SearchCache.Library, new()), MessageAttachments.MaxAssetBytes, default));
            StringAssert.Contains(summary, "Policy page");
            Assert.IsFalse(summary.Contains("hidden body", StringComparison.Ordinal));
            Assert.ThrowsExactly<UnauthorizedAccessException>(() => registry.Open(hiddenUrl, new()));
        }
        finally { root.Delete(recursive: true); }
    }
}
