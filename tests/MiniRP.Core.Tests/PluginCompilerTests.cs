using System.Text.Json.Nodes;
using System.IO.Compression;
using MiniRP.Core;
using MiniRP.Desktop;
using static MiniRP.Core.Tests.ExtensionTestFixtures;

namespace MiniRP.Core.Tests;

[TestClass]
public sealed class PluginCompilerTests
{
    private sealed class Sources : IDisposable
    {
        private readonly DirectoryInfo directory = Directory.CreateTempSubdirectory("minirp-compiler-");
        internal string Path => directory.FullName;
        public void Dispose() => directory.Delete(recursive: true);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task SdkAndDraftSignIdenticalJavaScriptAndInvokeIt(bool module)
    {
        using var root = new Sources();
        var dir = Directory.CreateDirectory(Path.Combine(root.Path, "plugin")).FullName;
        var entry = module ? "index.mts" : "index.ts";
        var manifest = $$$$"""
            {"id":"typed","packageName":"example.typed","name":"Typed","apiVersion":2,"entry":"{{{{entry}}}}",
             "actions":{"handlers":{"echo":"echo"}}}
            """;
        var source = """
            interface Request { value: string }
            globalThis.handlers = { async echo(event: Request) { return format(event.value) } }
            """;
        const string helper = "function format(value: string): string { return value.trim() + '!' }";
        if (module) File.WriteAllText(Path.Combine(dir, "format.ts"), "export " + helper);
        File.WriteAllText(Path.Combine(dir, entry), (module ? "import { format } from './format.js';" : helper) + "\n" + source);
        ExtensionTestFixtures.WriteManifest(dir, manifest);
        File.WriteAllText(Path.Combine(dir, "types.d.ts"), "declare const unused: unknown;");
        File.WriteAllText(Path.Combine(dir, "tsconfig.json"), "{}");
        using var cert = Certificate();
        var sdk = Path.Combine(root.Path, "sdk.plugin");
        var draft = Path.Combine(root.Path, "draft.plugin");
        PluginArchive.Pack(dir, sdk, cert);
        using var scripts = new PluginScripts();
        HostPort? port = null;
        port = new(item => Assert.IsTrue(Script(port!, scripts, item)));
        await using var runtime = new PluginRuntime(root.Path, port, _ => { }, (_, _, _, _, _) => throw new AssertFailedException());
        await runtime.PackDevelopment(dir, draft, Path.Combine(root.Path, "signer.json"), default);
        foreach (var file in new[] { sdk, draft })
        {
            Assert.AreEqual("example.typed", PluginArchive.Verify(file).PackageName);
            using var archive = ZipFile.OpenRead(file);
            Assert.IsFalse(archive.Entries.Any(e => e.FullName.EndsWith("ts") || e.Name == "tsconfig.json"));
            Assert.IsNull(archive.GetEntry("manifest.json"));
            Assert.IsNotNull(archive.GetEntry("manifest.library"));
            var output = module ? "index.mjs" : "index.js";
            using var reader = new StreamReader(archive.GetEntry(output)!.Open());
            var js = await reader.ReadToEndAsync();
            Assert.DoesNotContain("interface Request", js);
            using var other = ZipFile.OpenRead(sdk);
            using var reference = new StreamReader(other.GetEntry(output)!.Open());
            Assert.AreEqual(await reference.ReadToEndAsync(), js);
            var result = await runtime.Debug(file, Path.Combine(root.Path, "preview"), WorkspaceIds.New(),
                "minirp://hooks/example.typed/echo", new() { ["value"] = " 你好 " }, default);
            Assert.AreEqual("你好!", result!.GetValue<string>());
        }
        Assert.IsTrue(JsonNode.DeepEquals(JsonNode.Parse(manifest),
            LibraryDb.ReadDocument("manifest", File.ReadAllBytes(Path.Combine(dir, PluginPackage.ManifestFile)))));
    }

    [TestMethod]
    public void RejectedPluginSourcesPreserveTheLastPublishedPackage()
    {
        using var root = new Sources();
        using var cert = Certificate();
        var dir = Directory.CreateDirectory(Path.Combine(root.Path, "draft")).FullName;
        var output = Path.Combine(root.Path, "published.plugin");
        File.WriteAllText(output, "previous");
        Assert.ThrowsExactly<ArgumentException>(() => PluginArchive.Pack(dir, Path.Combine(dir, "self.plugin"), cert));
        var alias = Path.Combine(root.Path, "DRAFT");
        if (Directory.Exists(alias))
            Assert.ThrowsExactly<ArgumentException>(() => PluginArchive.Pack(dir, Path.Combine(alias, "self.plugin"), cert));
        Assert.ThrowsExactly<ArgumentException>(() => PluginArchive.Pack(dir, output + ".zip", cert));
        File.WriteAllText(Path.Combine(dir, "manifest.json"), "{}");
        void Publish() => PluginArchive.Pack(dir, output, cert);
        StringAssert.Contains(Assert.ThrowsExactly<InvalidDataException>(Publish).Message, "manifest.library");
        for (var i = 0; i < 255; i++) File.WriteAllText(Path.Combine(dir, $"part-{i}.txt"), "");
        StringAssert.Contains(Assert.ThrowsExactly<InvalidDataException>(Publish).Message, "entry limit");
        Assert.AreEqual("previous", File.ReadAllText(output));
        Assert.IsFalse(File.Exists(Path.Combine(dir, "self.plugin")));
    }

    [TestMethod]
    public void InvalidSourceAndCollidingOutputsCannotBeSigned()
    {
        using var root = new Sources();
        var dir = Directory.CreateDirectory(Path.Combine(root.Path, "plugin")).FullName;
        ExtensionTestFixtures.WriteManifest(dir, """
            {"id":"typed","packageName":"example.typed","name":"Typed","apiVersion":2,"entry":"index.ts"}
            """);
        File.WriteAllText(Path.Combine(dir, "index.ts"), "const invalid: number = ;");
        using var cert = Certificate();
        var output = Path.Combine(root.Path, "invalid.plugin");
        void PackInvalid() => PluginArchive.Pack(dir, output, cert);
        StringAssert.Contains(Assert.ThrowsExactly<InvalidDataException>(PackInvalid).Message, "index.ts");
        File.WriteAllText(Path.Combine(dir, "index.js"), "");
        StringAssert.Contains(Assert.ThrowsExactly<InvalidDataException>(PackInvalid).Message, "conflicting");
        Assert.IsFalse(File.Exists(output));
    }
}
