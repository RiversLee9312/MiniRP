using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace MiniRP.Core.Tests;

[TestClass]
public sealed class LibrarySourceTests
{
    [TestMethod]
    public void PublishedSkillReferencesNeverDeclareTextualUrlFields()
    {
        var assembly = typeof(PluginRuntime).Assembly;
        var guides = assembly.GetManifestResourceNames()
            .Where(name => name.StartsWith("MiniRP.BasePlugin.skills.", StringComparison.Ordinal) &&
                name.EndsWith(".library", StringComparison.Ordinal)).ToArray();
        Assert.IsNotEmpty(guides);
        foreach (var name in guides)
        {
            using var stream = assembly.GetManifestResourceStream(name)!;
            using var bytes = new MemoryStream();
            stream.CopyTo(bytes);
            if (name == "MiniRP.BasePlugin.skills.knowledge.library")
            {
                using var db = LibraryDb.ReadImage(bytes.ToArray());
                foreach (var (table, _) in db.Schema().GetObject("stores"))
                    SkillLibraries.Knowledge(bytes.ToArray(), table);
                continue;
            }
            var doc = SkillDocumentation.Read(bytes.ToArray());
            Assert.AreEqual("minirp://assets/minirp.base/knowledge",
                AssetUrlValue.Read(doc.Metadata.GetObject("guide")["library"]));
            foreach (var action in doc.Actions)
                CheckMethod(action, name + "/" + action.GetString("name"));
            foreach (var hook in doc.Hooks)
                Check(hook.GetString("name"), hook.GetString("type"), name);
            foreach (var type in doc.ExportedTypes)
            {
                var context = name + "/" + type.GetString("name");
                if (type.GetString("kind") == "alias") Check("", type.GetString("type"), context);
                foreach (var (field, value) in type.GetObject("fields"))
                    Check(field, value.GetString("type"), context);
                foreach (var (method, overloads) in type.GetObject("methods"))
                    foreach (var overload in overloads!.AsArray().OfType<JsonObject>()) CheckMethod(overload, context + "/" + method);
            }
        }

        static void CheckMethod(JsonObject method, string context)
        {
            foreach (var argument in method.GetArray("arguments"))
                Check(argument.GetString("name"), argument.GetString("type"), context);
            Check("", method.GetObject("result").GetString("type"), context);
        }

        static void Check(string field, string type, string context)
        {
            Assert.IsNotEmpty(type, context);
            Assert.IsFalse(Regex.IsMatch(field + ": " + type,
                """\b\w*urls?["']?\s*\??\s*:\s*(?:ReadonlyArray\s*<|Array\s*<)?\s*string\b""",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1)), context + "/" + field);
        }
    }

    [TestMethod]
    public void EmbeddedAndPluginLibrariesMatchTheirTextSources()
    {
        var root = TestWorkspace.Root;
        var scratch = Directory.CreateTempSubdirectory();
        try
        {
            static void SameRecords(string expected, string actual, string name)
            {
                var left = File.ReadAllLines(expected);
                var right = File.ReadAllLines(actual);
                Assert.AreEqual(left.Length, right.Length, name);
                for (var index = 0; index < left.Length; index++)
                    Assert.IsTrue(JsonNode.DeepEquals(JsonNode.Parse(left[index]), JsonNode.Parse(right[index])), $"{name}: record {index + 1}");
            }
            foreach (var area in new[] { "src/MiniRP.Core/BasePlugin", "examples", "tests/fixtures" })
            {
                var tree = Path.Combine(root, area);
                var sources = Directory.GetFiles(tree, "*.jsonl", SearchOption.AllDirectories);
                Assert.IsNotEmpty(sources);
                foreach (var source in sources)
                {
                    var relative = Path.ChangeExtension(Path.GetRelativePath(root, source), "library");
                    var output = Path.Combine(root, "artifacts", "libraries", relative);
                    var rebuilt = Path.Combine(scratch.FullName, relative);
                    LibrarySource.Compile(source, rebuilt);
                    var expected = File.ReadAllBytes(output);
                    // The managed test host and NativeAOT use different Unicode normalization
                    // for the derived full-text index. Compare records across hosts and exact
                    // bytes across two independent builds on the same host.
                    var repeated = rebuilt + ".library";
                    LibrarySource.Compile(source, repeated);
                    CollectionAssert.AreEqual(File.ReadAllBytes(rebuilt), File.ReadAllBytes(repeated), relative);
                    var canonical = rebuilt + ".canonical.jsonl";
                    LibrarySource.Export(rebuilt, canonical);
                    if (area.StartsWith("src/", StringComparison.Ordinal))
                    {
                        var name = "MiniRP.BasePlugin." + Path.ChangeExtension(Path.GetRelativePath(tree, source), "library")
                            .Replace(Path.DirectorySeparatorChar, '.');
                        using var resource = typeof(PluginRuntime).Assembly.GetManifestResourceStream(name);
                        Assert.IsNotNull(resource, name);
                        using var embedded = new MemoryStream();
                        resource.CopyTo(embedded);
                        var embeddedPath = rebuilt + ".embedded.library";
                        File.WriteAllBytes(embeddedPath, embedded.ToArray());
                        var embeddedText = embeddedPath + ".jsonl";
                        LibrarySource.Export(embeddedPath, embeddedText);
                        SameRecords(canonical, embeddedText, relative);
                    }
                    var text = Path.ChangeExtension(rebuilt, "jsonl");
                    LibrarySource.Export(output, text);
                    SameRecords(canonical, text, relative);
                }
            }
        }
        finally { scratch.Delete(true); }
    }

    [TestMethod]
    public void ExportPreservesSchemaCompoundKeysAndIndexesAcrossCursorPages()
    {
        var scratch = Directory.CreateTempSubdirectory();
        try
        {
            string FileIn(string name) => Path.Combine(scratch.FullName, name);
            var source = FileIn("items.jsonl");
            var original = FileIn("original.library");
            var output = FileIn("compiled.library");
            JsonObject schema;
            using (var db = new LibraryDb(original, writable: true))
            {
                db.Begin([], "versionchange", 7);
                db.CreateStore("notes", new());
                db.CreateIndex("notes", "title", new() { ["keyPath"] = "title", ["unique"] = true });
                db.CreateStore("users", new() { ["keyPath"] = "id" });
                db.Put("users", null, new JsonObject { ["id"] = 9, ["profile"] = new string('猫', 1200) });
                for (int i = 0; i <= 1000; i++)
                    db.Put("notes", new JsonArray("page", i), new JsonObject { ["title"] = $"note-{i}" });
                db.Commit();
                schema = db.Schema();
            }
            LibrarySource.Export(original, source);
            LibrarySource.Compile(source, output);
            using var copy = new LibraryDb(output, writable: false);
            Assert.AreEqual(7, copy.Version);
            Assert.IsTrue(JsonNode.DeepEquals(schema, copy.Schema()));
            copy.Begin(["users", "notes"], "readonly");
            Assert.AreEqual(new string('猫', 1200), copy.Get("users", 9).GetString("profile"));
            var result = copy.Scan("notes", new() { ["index"] = "title", ["only"] = "note-1000" }).Single();
            Assert.IsTrue(JsonNode.DeepEquals(new JsonArray("page", 1000), result!["primaryKey"]));
            Assert.AreEqual(1001L, copy.Scan("notes", new(), count: true)[0]!.GetValue<long>());
            copy.Commit();
        }
        finally { scratch.Delete(true); }
    }

    [TestMethod]
    public void VerificationAcceptsCanonicalRoundTripsAndRejectsStaleBuilds()
    {
        var scratch = Directory.CreateTempSubdirectory();
        try
        {
            var source = Path.Combine(scratch.FullName, "items.jsonl");
            var output = Path.Combine(scratch.FullName, "items.library");
            File.WriteAllLines(source,
            [
                """{"format":"minirp.library/1","version":1}""",
                """{"store":"zeta","options":{},"indexes":{}}""",
                new JsonObject { ["key"] = "long", ["value"] = new string('x', 1200) }.ToJsonString(),
                """{"store":"alpha","options":{},"indexes":{}}""",
                """{"key":"short","value":"current"}"""
            ]);
            LibrarySource.Compile(source, output);
            LibrarySource.Verify(source, output);

            File.WriteAllText(source, File.ReadAllText(source).Replace("current", "changed", StringComparison.Ordinal));
            var error = Assert.ThrowsExactly<InvalidDataException>(() => LibrarySource.Verify(source, output));
            StringAssert.Contains(error.Message, "Library rebuild failed");
        }
        finally { scratch.Delete(recursive: true); }
    }

    [TestMethod]
    public void InvalidSourceCannotReplacePublishedLibraryOrReadOutsideItsTextDirectory()
    {
        var scratch = Directory.CreateTempSubdirectory();
        try
        {
            var source = Path.Combine(scratch.FullName, "items.jsonl");
            var output = Path.Combine(scratch.FullName, "items.library");
            const string header = """
                {"format":"minirp.library/1","version":1}
                {"store":"notes","options":{},"indexes":{}}
                {"key":"root","value":{}}
                """;
            File.WriteAllText(source, header);
            LibrarySource.Compile(source, output);
            var original = File.ReadAllBytes(output);
            File.WriteAllText(Path.Combine(scratch.FullName, "1.md"), "unrelated");
            foreach (var extra in new[]
            {
                """{"path":["instructions"],"markdown":"../1.md"}""",
                """{"path":["missing","id"],"value":42}""",
                """{"key":"root","value":null}""",
                """{"path":["x"],"value":true,"value":false}""",
                """{"path":["x"],"value":{"""
            })
            {
                File.WriteAllText(source, header + "\n" + extra);
                Assert.ThrowsExactly<InvalidDataException>(() => LibrarySource.Compile(source, output));
                CollectionAssert.AreEqual(original, File.ReadAllBytes(output));
            }
            Assert.ThrowsExactly<IOException>(() => LibrarySource.Export(output, source));
        }
        finally { scratch.Delete(true); }
    }
}
