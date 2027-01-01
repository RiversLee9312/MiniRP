using System.Text.Json.Nodes;

namespace MiniRP.Core.Tests;

[TestClass]
public sealed class LibraryDbTests
{
    [TestMethod]
    public void TypedUrlKeysRoundTripAlongsideTextAndCompositeKeys()
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            var path = Path.Combine(folder.FullName, "keys.library");
            const string href = "https://fixture.invalid/page";
            var url = SkillUrlValue.Write(href, "web");
            var alternativeOrder = new JsonObject { ["href"] = href, ["type"] = "web" };
            var composite = new JsonArray("section", url.DeepClone());
            using (var db = new LibraryDb(path, true))
            {
                db.Begin([], "versionchange", 1);
                db.CreateStore("items", new());
                db.CreateIndex("items", "source", new() { ["keyPath"] = "source" });
                db.Commit();
                db.Begin(["items"], "readwrite");
                db.Put("items", href, "text");
                db.Put("items", url, new JsonObject { ["source"] = url.DeepClone() });
                db.Put("items", composite, "composite");
                Assert.ThrowsExactly<ArgumentException>(() => db.Get("items",
                    new JsonObject { ["type"] = "asset", ["href"] = href }));
                db.Commit();
            }
            using var reopened = new LibraryDb(path, false);
            reopened.Begin(["items"], "readonly");
            Assert.AreEqual("text", reopened.Get("items", href)!.GetValue<string>());
            Assert.AreEqual("composite", reopened.Get("items", composite)!.GetValue<string>());
            Assert.IsTrue(JsonNode.DeepEquals(url, reopened.Get("items", alternativeOrder)!["source"]));
            var rows = reopened.Scan("items", new() { ["index"] = "source", ["only"] = alternativeOrder });
            Assert.HasCount(1, rows);
            Assert.IsTrue(JsonNode.DeepEquals(url, rows[0]!["key"]));
            Assert.IsTrue(JsonNode.DeepEquals(url, rows[0]!["primaryKey"]));
            Assert.HasCount(1, reopened.Scan("items", new() { ["lower"] = url.DeepClone(), ["upper"] = url.DeepClone() }));
            reopened.Commit();
        }
        finally { folder.Delete(true); }
    }

    [TestMethod]
    public void DesktopSettingsRestrictLegacyAndReplacementFilesOnUnix()
    {
        if (OperatingSystem.IsWindows()) return;
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            const UnixFileMode owner = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            var file = Path.Combine(folder.FullName, ".minirp-desktop.json");
            File.WriteAllText(file, """{"preferences":{"theme":"dark"}}""");
            File.SetUnixFileMode(file, owner | UnixFileMode.GroupRead | UnixFileMode.OtherRead);
            var settings = new MiniRP.Desktop.EnvironmentSettings(folder.FullName);
            settings.Load();
            Assert.AreEqual(owner, File.GetUnixFileMode(file));
            Assert.AreEqual("dark", settings.Desktop().GetObject("preferences").GetString("theme"));
            settings.SaveDesktop(settings.Desktop());
            Assert.AreEqual(owner, File.GetUnixFileMode(file));
            settings.SavePreferences(new() { ["theme"] = "light" });
            Assert.AreEqual(owner, File.GetUnixFileMode(file));
            settings.Load();
            Assert.AreEqual("light", settings.Desktop().GetObject("preferences").GetString("theme"));
            Assert.AreEqual(owner, File.GetUnixFileMode(file));
        }
        finally { folder.Delete(true); }
    }

    [TestMethod]
    [DataRow("roles")]
    [DataRow("tiers")]
    public void DesktopEmbeddingNeverInheritsAChatOrUtilityModel(string mode)
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            var settings = new MiniRP.Desktop.EnvironmentSettings(folder.FullName);
            var input = JsonValues.ParseObject("""
                {"providers":[{"id":"fixture","url":{"type":"web","href":"https://fixture.invalid/v1"},"protocol":"openai"}],
                 "agents":{"chat":{"provider":"fixture","model":"chat"},
                     "tier:utility":{"provider":"fixture","model":"utility"}}}
                """);
            input["model_assignment_mode"] = mode;
            settings.SaveDesktop(input);
            Assert.IsFalse(settings.Configure().GetObject("agents").ContainsKey("embedding"));
            input["agents"]!["embedding"] = new JsonObject { ["provider"] = "fixture", ["model"] = "vector" };
            settings.SaveDesktop(input);
            var command = settings.Configure();
            Assert.AreEqual("vector", command.GetObject("agents").GetObject("embedding").GetString("model"));
            Assert.AreEqual("chat", command.GetObject("provider").GetString("model"));
        }
        finally { folder.Delete(true); }
    }

    [TestMethod]
    public async Task EmbeddingIsOptInAndOnlySendsTheRequestedText()
    {
        HostPort? port = null;
        var requests = 0;
        var provider = Provider.From(new() { ["model"] = "fixture-vector", ["url"] = WebUrl.Parse("https://fixture.invalid/v1")!.ToJson() });
        var response = """{"data":[{"embedding":[0.2,-0.4]}]}""";
        var status = 200;
        port = new(request =>
        {
            if (request.GetString("kind") != "http_request") return;
            requests++;
            Assert.AreEqual("https://fixture.invalid/v1/embeddings", SkillUrlValue.Read(request["url"], "web"));
            var body = JsonValues.ParseObject(request.GetString("body"));
            Assert.AreEqual(3, body.Count);
            Assert.AreEqual("fixture-vector", body.GetString("model"));
            Assert.AreEqual("sample", body.GetString("input"));
            Assert.AreEqual("float", body.GetString("encoding_format"));
            port!.Reply(new() { ["id"] = request.GetString("id"), ["data"] = response, ["done"] = true, ["status"] = status });
        });
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => ModelClient.Embed(port, null, "sample", default));
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() =>
            ModelClient.Embed(port, provider with { Protocol = "anthropic" }, "sample", default));
        await Assert.ThrowsExactlyAsync<ArgumentException>(() => ModelClient.Embed(port, provider, " ", default));
        await Assert.ThrowsAsync<OperationCanceledException>(() => ModelClient.Embed(port, provider, "sample", new(true)));
        Assert.AreEqual(0, requests);
        var vector = await ModelClient.Embed(port, provider, "sample", default);
        Assert.AreEqual("[0.2,-0.4]", new JsonObject { ["vector"] = vector }["vector"]!.ToJsonString());
        foreach (var bad in new[] { "[]", "[0,0]", "[null]", "[1e1000]", "[true]", "[1, \"2\"]" })
        {
            response = "{\"data\":[{\"embedding\":" + bad + "}]}";
            await Assert.ThrowsExactlyAsync<InvalidDataException>(() => ModelClient.Embed(port, provider, "sample", default));
        }
        status = 403;
        response = "private diagnostic";
        var error = await Assert.ThrowsExactlyAsync<IOException>(() => ModelClient.Embed(port, provider, "sample", default));
        Assert.IsFalse(error.Message.Contains(response));
    }

    [TestMethod]
    public async Task TransactionEditsTheManifestAsOneAssetAndNeverSavesPartialChanges()
    {
        var bytes = LibraryDb.Document("manifest", new() { ["entry"] = "index.ts" });
        var writes = 0;
        using var bridge = new AgentLibraryBridge((url, _) => Task.FromResult(LibraryProjectionFixture.Open(
            () => bytes, url == "readonly" ? null : next => { bytes = next; writes++; })));
        var read = new LibraryProjectionFixture.Invocation(bridge, "readonly");
        var edit = new LibraryProjectionFixture.Invocation(bridge, "writable");
        JsonObject Put(string entry) => new() { ["store"] = "manifest", ["key"] = "root", ["value"] = new JsonObject { ["entry"] = entry } };
        await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(() => read.Open("readwrite"));
        await edit.Start("readwrite", "manifest");
        await edit.Call("put", Put("module.mts"));
        await Assert.ThrowsAsync<Exception>(() => edit.Call("add", Put("oops.ts")));
        await edit.Call("close");
        Assert.AreEqual(0, writes);
        Assert.AreEqual("index.ts", LibraryDb.ReadDocument("manifest", bytes).GetString("entry"));
        await edit.Start("readwrite", "manifest");
        await edit.Call("put", Put("module.mts"));
        var reply = await edit.ReadOne("manifest", "root");
        await edit.Finish();
        Assert.AreEqual(1, writes);
        Assert.AreEqual("module.mts", reply.GetString("entry"));
        Assert.AreEqual("module.mts", LibraryDb.ReadDocument("manifest", bytes).GetString("entry"));
    }

    [TestMethod]
    public void VectorSelectionRanksLegacyTextAndBinaryIndexRowsTogether()
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            var path = Path.Combine(folder.FullName, "vectors.library");
            const int dimensions = 257;
            var vector = new float[dimensions];
            vector[0] = 1;
            JsonArray Values() => new(vector.Select(f => (JsonNode?)JsonValue.Create(f)).ToArray());
            using (var db = new LibraryDb(path, true))
            {
                db.Begin([], "versionchange", 1);
                db.CreateStore("items", new());
                db.CreateIndex("items", "label", new() { ["keyPath"] = "label" });
                db.Put("items", "first", new JsonObject { ["v"] = Values(), ["label"] = "legacy" });
                db.Commit();
                db.Begin([], "versionchange", 2);
                db.CreateIndex("items", "similar", new() { ["keyPath"] = "v", ["dimensions"] = dimensions });
                db.Abort();
                db.Begin([], "versionchange", 2);
                db.CreateIndex("items", "similar", new() { ["keyPath"] = "v", ["dimensions"] = dimensions });
                vector[0] = 0;
                vector[^1] = 1;
                db.Put("items", "second", new JsonObject { ["v"] = Values() });
                db.Commit();
            }
            using (var sql = MemoryDb.OpenScratch(path))
            {
                Assert.AreEqual("0", sql.Query("SELECT wr FROM pragma_table_list WHERE name='terms'").Single()["wr"]);
                var row = sql.Query("SELECT key,typeof(original) AS kind,length(original) AS size FROM terms WHERE name='similar' ORDER BY key").First();
                Assert.AreEqual("blob", row["kind"]);
                Assert.AreEqual((dimensions * sizeof(float)).ToString(), row["size"]);
                var legacy = new float[dimensions];
                legacy[0] = 1;
                sql.Execute("UPDATE terms SET original=? WHERE name='similar' AND key=?",
                    Convert.ToBase64String(System.Runtime.InteropServices.MemoryMarshal.AsBytes(legacy.AsSpan())), row["key"]);
            }
            using var reopened = new LibraryDb(path, false);
            reopened.Begin(["items"], "readonly");
            Assert.HasCount(1, reopened.Scan("items", new() { ["index"] = "label", ["only"] = "legacy" }));
            var ranking = LibraryProjectionFixture.VectorRanking("items", "v", Values(), 2);
            var matches = reopened.ReadSelection(ranking, default);
            Assert.HasCount(2, matches);
            Assert.AreEqual("second", matches[0].GetString("key"));
            Assert.AreEqual("first", matches[1].GetString("key"));
            Assert.AreEqual(1d, matches[0]!["score"]!.GetValue<double>());
            Assert.AreEqual(0d, matches[1]!["score"]!.GetValue<double>());
            Assert.ThrowsExactly<OperationCanceledException>(() => reopened.ReadSelection(ranking, new(true)));
            vector[0] = 1;
            vector[^1] = 0;
            var legacyTop = reopened.ReadSelection(LibraryProjectionFixture.VectorRanking("items", "v", Values()), default);
            Assert.AreEqual("first", legacyTop.Single().GetString("key"));
            reopened.Commit();
        }
        finally { folder.Delete(true); }
    }

    [TestMethod]
    public void SingleFileReopensWithIndexedRecordsAndRollsBackFailedUpgrade()
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            var path = Path.Combine(folder.FullName, "test.library");
            using (var db = new LibraryDb(path, true))
            {
                db.Begin([], "versionchange", 1);
                db.CreateStore("notes", new() { ["autoIncrement"] = true, ["keyPath"] = "id" });
                db.CreateIndex("notes", "title", new() { ["keyPath"] = "title", ["unique"] = true });
                db.CreateIndex("notes", "embedding", new() { ["keyPath"] = "vector", ["dimensions"] = 2 });
                db.Put("notes", null, JsonValues.ParseObject("""{"title":"東京物語","vector":[1,0]}"""));
                db.Put("notes", null, JsonValues.ParseObject("""{"title":"東京の夜","vector":[0,1]}"""));
                db.Commit();
                db.Begin([], "versionchange", 2);
                db.DeleteStore("notes");
                db.Abort();
                Assert.AreEqual(1, db.Version);
                db.Begin(["notes"], "readwrite");
                Assert.ThrowsExactly<InvalidOperationException>(() => db.Put("notes",  null,
                    JsonValues.ParseObject("""{"id":1,"title":"東京の夜"}""")));
                db.Abort();
            }
            Assert.HasCount(1, Directory.GetFiles(folder.FullName));
            using var reopened = new LibraryDb(path, false);
            Assert.ThrowsExactly<UnauthorizedAccessException>(() => reopened.Begin(["notes"], "readwrite"));
            reopened.Begin(["notes"], "readonly");
            Assert.HasCount(2, reopened.Scan("notes", new() { ["query"] = "東京" }));
            Assert.AreEqual("東京物語", reopened.Scan("notes", new() { ["query"] = "東京物" })[0]!["value"].GetString("title"));
            Assert.AreEqual(2, reopened.Scan("notes", new() { ["index"] = "title", ["only"] = "東京の夜" })[0]!["primaryKey"]!.GetValue<int>());
            var ranked = reopened.ReadSelection(LibraryProjectionFixture.VectorRanking("notes", "vector", new JsonArray(0, 1)), default);
            Assert.AreEqual(2, ranked.Single().GetInt32("key"));
            Assert.ThrowsExactly<UnauthorizedAccessException>(() => reopened.Clear("notes"));
            reopened.Commit();
        }
        finally { folder.Delete(true); }
    }

    [TestMethod]
    [DataRow(433)]
    [DataRow(1069)]
    [DataRow(1889)]
    [DataRow(9341)]
    public void SeededTransactionsAgreeWithCommittedDataAndSchemaAfterReopen(int seed)
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            var path = Path.Combine(folder.FullName, "observed.library");
            var version = 1;
            var value = 0;
            var schemaStores = new HashSet<string> { "notes", "hidden" };
            using (var initial = new LibraryDb(path, true))
            {
                initial.Begin([], "versionchange", version);
                foreach (var name in schemaStores) initial.CreateStore(name, new());
                initial.Put("notes", "root", value);
                initial.Commit();
            }

            var random = new Random(seed);
            for (var step = 1; step <= 48; step++)
            {
                using var db = new LibraryDb(path, true);
                Assert.AreEqual(version, db.Version);
                CollectionAssert.AreEquivalent(schemaStores.ToArray(),
                    db.Schema().GetObject("stores").Select(item => item.Key).ToArray());
                Assert.IsFalse(db.IsWriting);
                Assert.ThrowsExactly<InvalidOperationException>(() => db.Commit());
                Assert.ThrowsExactly<UnauthorizedAccessException>(() => db.Get("notes", "root"));
                Assert.ThrowsExactly<ArgumentException>(() => db.Begin(["missing"], "readwrite"));
                Assert.ThrowsExactly<ArgumentException>(() => db.Begin([], "versionchange", version));
                Assert.IsFalse(db.IsWriting);

                var mode = random.Next(4);
                var schemaVersion = version + random.Next(1, 4);
                var projectedStores = schemaStores.ToHashSet();
                var projectedValue = value;
                var newStore = $"new-{step}";
                if (mode == 3) db.Begin([], "versionchange", schemaVersion);
                else db.Begin(["notes"], mode == 0 ? "readonly" : "readwrite", int.MaxValue);
                Assert.AreEqual(mode != 0, db.IsWriting);
                Assert.AreEqual(value, db.Get("notes", "root")!.GetValue<int>());
                Assert.ThrowsExactly<InvalidOperationException>(() => db.Begin(["notes"], "readonly"));
                if (mode != 3)
                {
                    Assert.ThrowsExactly<UnauthorizedAccessException>(() => db.Get("hidden", "root"));
                    Assert.ThrowsExactly<UnauthorizedAccessException>(() => db.CreateStore(newStore, new()));
                }
                if (mode == 0)
                {
                    Assert.ThrowsExactly<UnauthorizedAccessException>(() => db.Put("notes", "root", step));
                    Assert.ThrowsExactly<UnauthorizedAccessException>(() => db.Upgrade(schemaVersion));
                }
                else
                {
                    projectedValue = step;
                    db.Put("notes", "root", projectedValue);
                }
                if (mode is 2 or 3)
                {
                    if (mode == 2) db.Upgrade(schemaVersion);
                    db.CreateStore(newStore, new());
                    projectedStores.Add(newStore);
                    Assert.IsNull(db.Get("hidden", "root"));
                    Assert.ThrowsExactly<ArgumentException>(() => db.Upgrade(schemaVersion));
                }
                else schemaVersion = version;
                Assert.AreEqual(schemaVersion, db.Schema().GetInt32("version"));
                Assert.AreEqual(projectedValue, db.Get("notes", "root")!.GetValue<int>());
                if (random.Next(2) == 0)
                {
                    db.Commit();
                    value = projectedValue;
                    version = schemaVersion;
                    schemaStores = projectedStores;
                }
                else db.Abort();
                db.Abort();
                Assert.IsFalse(db.IsWriting);
                Assert.AreEqual(version, db.Schema().GetInt32("version"));
            }
            using var reopened = new LibraryDb(path, false);
            Assert.AreEqual(version, reopened.Version);
            reopened.Begin(["notes"], "readonly");
            Assert.AreEqual(value, reopened.Get("notes", "root")!.GetValue<int>());
        }
        finally { folder.Delete(true); }
    }

    [TestMethod]
    public void SerializedLibraryIsPortableAndCannotBeReplacedWithPlainJson()
    {
        var document = new JsonObject { ["title"] = "图书馆 🌐" };
        var bytes = LibraryDb.Document("manifest", document);
        Assert.IsTrue(JsonNode.DeepEquals(document, LibraryDb.ReadDocument("manifest", bytes)));
        Assert.ThrowsExactly<InvalidDataException>(() => LibraryDb.ReadDocument("manifest", "{}"u8.ToArray()));
    }
}
