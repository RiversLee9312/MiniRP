using System.Text;
using System.Text.Json.Nodes;
using MiniRP.Desktop;
using static MiniRP.Core.Tests.ExtensionTestFixtures;
using static MiniRP.Core.Tests.SkillContractFixtures;

namespace MiniRP.Core.Tests;

[TestClass]
public sealed class PluginGuideAccessTests
{
    private const string Articles = "minirp://assets/test.guides/articles";
    private const string AliasUrl = "minirp://assets/test.guides/alias";
    private const string Manifest = """
        {"id":"guides","name":"Guides","packageName":"test.guides","apiVersion":2,"skillContractVersion":5,"entry":"index.js",
         "assets":[
           {"id":"one","type":"file","path":"one.library","accessibility":"public","mimeType":"application/vnd.sqlite3"},
           {"id":"two","type":"file","path":"two.library","accessibility":"public","mimeType":"application/vnd.sqlite3"},
           {"id":"articles","type":"file","path":"shared.library","accessibility":"public","mimeType":"application/vnd.sqlite3"},
           {"id":"alias","type":"file","path":"shared.library","accessibility":"public","mimeType":"application/vnd.sqlite3"}],
         "skills":[{"type":"asset","href":"minirp://assets/test.guides/one"},{"type":"asset","href":"minirp://assets/test.guides/two"}]}
        """;

    private static void WriteGuides(string folder)
    {
        using var db = new LibraryDb(":memory:", true);
        db.Begin([], "versionchange", 3);
        foreach (var name in new[] { "One", "Two", "Orphan" })
        {
            db.CreateStore(name, new() { ["keyPath"] = "id" });
            db.CreateIndex(name, "byTitle", new() { ["keyPath"] = "title" });
            db.Put(name, null, new JsonObject
            {
                ["id"] = "intro", ["title"] = name, ["summary"] = "Introduction", ["content"] = name + " private text"
            });
            if (name == "Orphan") continue;
            var metadata = Metadata(name, "Read " + name);
            if (name == "One") metadata.GetObject("access")["plugins"] = new JsonArray("same-signer");
            metadata["guide"] = new JsonObject { ["library"] = AssetUrlValue.Write(Articles), ["table"] = name };
            File.WriteAllBytes(Path.Combine(folder, name.ToLowerInvariant() + ".library"), SkillDocumentation.Create(metadata, [], []));
        }
        db.Commit();
        File.WriteAllBytes(Path.Combine(folder, "shared.library"), db.Image());
    }

    [TestMethod]
    public async Task AgentReadsOnlyActivatedGuideTablesAndLosesAccessWhenThePresetIsRevoked()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            using var signer = Certificate();
            await using var runtime = new PluginRuntime(root.FullName, new HostPort(_ => { }), _ => { },
                (_, _, _, _, _) => throw new AssertFailedException());
            runtime.Load();
            var package = runtime.Install(Pack(root.FullName, "guides", signer, Manifest, "globalThis.skills = {};", WriteGuides), false);
            var environment = new JsonObject { ["preset"] = WorkspaceIds.New(), ["agent"] = "chat" };
            var skills = runtime.Skills("chat", environment).Where(s => s.ResourceOwner == package.StorageKey).ToArray();
            Assert.HasCount(2, skills);
            var inactive = ActivatedTurn(skills, []);
            Assert.IsNull(inactive.LibraryReference(Articles));
            Assert.ThrowsExactly<UnauthorizedAccessException>(() => runtime.OpenHostAsset(Articles, environment, null));
            Assert.ThrowsExactly<UnauthorizedAccessException>(() =>
                runtime.OpenAgentAsset(Articles, package.PackageName, package.Signer, environment));
            Assert.ThrowsExactly<UnauthorizedAccessException>(() =>
                runtime.OpenAgentAsset(AliasUrl, package.PackageName, package.Signer, environment, activeSkill: _ => true));
            var first = ActivatedTurn(skills, ["minirp://skills/test.guides/One"]);
            var reference = first.LibraryReference(Articles)!;
            var image = await LibraryDb.ReadBytes(reference, MessageAttachments.MaxAssetBytes, default);
            using var one = LibraryDb.ReadImage(image);
            Assert.AreEqual(3, one.Version);
            Assert.AreEqual("One", one.Schema().GetObject("stores").Single().Key);
            Assert.IsTrue(one.Schema().GetObject("stores").GetObject("One").GetObject("indexes").ContainsKey("byTitle"));
            one.Begin(["One"], "readonly");
            Assert.AreEqual("One private text", one.Get("One", "intro").GetString("content"));
            one.Commit();
            Assert.DoesNotContain("Two private text", Encoding.UTF8.GetString(image));
            Assert.DoesNotContain("Orphan private text", Encoding.UTF8.GetString(image));
            var both = ActivatedTurn(skills, skills.Select(s => s.Name).ToArray());
            using var two = LibraryDb.ReadImage(await LibraryDb.ReadBytes(both.LibraryReference(Articles)!, MessageAttachments.MaxAssetBytes, default));
            CollectionAssert.AreEquivalent(new[] { "One", "Two" }, two.Schema().GetObject("stores").Select(p => p.Key).ToArray());
            runtime.SetScope("guides", PluginScope.Include(WorkspaceIds.New()));
            Assert.ThrowsExactly<UnauthorizedAccessException>(() => reference.Authorize!());
            await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(() =>
                LibraryDb.ReadBytes(reference, MessageAttachments.MaxAssetBytes, default));
        }
        finally { root.Delete(true); }
    }

    [TestMethod]
    public async Task PluginMustHaveSkillAccessEvenWithAPublicGuideUrlOrAnotherAssetForTheSameFile()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            using var signer = Certificate();
            using var foreign = Certificate();
            using var scripts = new PluginScripts();
            HostPort? port = null;
            port = new(item => Assert.IsTrue(Script(port!, scripts, item)));
            await using var runtime = new PluginRuntime(root.FullName, port, _ => { }, (_, _, _, _, _) => throw new AssertFailedException());
            runtime.Load();
            runtime.Install(Pack(root.FullName, "guides", signer, Manifest, "globalThis.skills = {};", WriteGuides), false);
            foreach (var (id, certificate) in new[] { ("peer", signer), ("foreign", foreign) })
            {
                var plugin = runtime.Install(Pack(root.FullName, id, certificate, $$$"""
                    {"name":"Client","id":"{{{id}}}","packageName":"test.{{{id}}}","apiVersion":2,"entry":"index.js",
                     "actions":{"handlers":{"read":"read"}},"assets":[{"id":"out","type":"dynamic","mimeType":"text/plain",
                      "accessibility":"public","handler":"minirp://hooks/test.{{{id}}}/read"}]}
                    """, """
                    globalThis.handlers = { async read(_, api) {
                        const guide = parseURL("minirp://assets/test.guides/articles", "asset");
                        const alias = parseURL("minirp://assets/test.guides/alias", "asset");
                        const allowed = api.environment.reader === "peer";
                        for (const url of allowed ? [alias] : [guide, alias]) {
                            for (const open of [() => api.Library.read(url), () => api.Assets.openRead(url)]) {
                                let refused = false;
                                try { await open(); } catch (error) { refused = error.message.includes("unavailable"); }
                                if (!refused) throw new Error("Guide exposed without Skill authorization");
                            }
                        }
                        if (!allowed) return api.Text.encode("denied");
                        await using db = await api.Library.read(guide);
                        if (Object.keys(db.schema().tables).join() !== "One") throw new Error("Unrelated table exposed");
                        return api.Text.encode(((await Selector.where(Selector.key().eq("intro")).select(db.tables.One).result())[0]).content);
                    }};
                    """), false);
                var result = runtime.OpenAgentAsset($"minirp://assets/test.{id}/out", plugin.PackageName, plugin.Signer,
                    new() { ["preset"] = WorkspaceIds.New(), ["reader"] = id });
                var bytes = await LibraryDb.ReadBytes(result, 1024, default);
                Assert.AreEqual(id == "peer" ? "One private text" : "denied", Encoding.UTF8.GetString(bytes));
            }
        }
        finally { root.Delete(true); }
    }
}
