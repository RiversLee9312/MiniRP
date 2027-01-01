using System.Text.Json.Nodes;
using MiniRP.Desktop;

namespace MiniRP.Core.Tests;

public sealed partial class CodeModeTests
{
    [TestMethod]
    public async Task ActiveSkillDirectoryAndAllAccessPathsShareTheRegisteredClient()
    {
        using var scripts = new PluginScripts();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        HostPort? port = null;
        port = new(item => Assert.IsTrue(ExtensionTestFixtures.Script(port!, scripts, item, timeout.Token)));
        var fixture = new AgentSkill("Fixture", "Test Skill", new(Tools.Define("step", "Run a step")),
            (_, _, _) => Task.FromResult<JsonNode?>(JsonValue.Create("fixture")), Required: true);
        var library = new AgentSkill("Library", "Read session data", new(),
            (_, _, _) => throw new AssertFailedException(), Required: true) { IsLibrary = true };
        var turn = new AgentSkill.Turn([fixture, library]);
        var value = await CodeMode.Run(port, """
            const found = [];
            for (const skill of await api.Skills.listActive()) {
                const info = await api.Skills.inspect(skill.url);
                const opened = await api.Skills.open(skill.url);
                if (opened !== api[skill.name] || opened !== await api.Skills.open(skill.name)) throw new Error("Different client: " + skill.name);
                if ("service" in info || "Actions" in api) throw new Error("Unexpected legacy service: " + skill.name);
                const contract = [...Object.keys(info.actions), ...Object.keys(info.hooks), ...Object.keys(info.properties ?? {})].sort();
                if (contract.join() !== Object.keys(opened).sort().join()) throw new Error("Different members: " + skill.name);
                found.push(skill.name);
            }
            const match = await api.Ripgrep.search({string:"hello",pattern:"ell"});
            return [found, match.total, await api.Fixture.step({})];
            """, turn.CodeSkills(), (skill, name, input, _, ct) => turn.Invoke(name, input, ct, skill), timeout.Token, active: turn);
        Assert.AreEqual(1, value!.AsArray()[1]!.GetValue<int>());
        Assert.AreEqual("fixture", JsonValues.GetText(value.AsArray()[2]));
        CollectionAssert.Contains(value.AsArray()[0]!.AsArray().Select(item => JsonValues.GetText(item)).ToArray(), "Ripgrep");
    }

    [TestMethod]
    public async Task DiscoveryListsOnlyAuthorizedSkillsAndRebindsSavedSessions()
    {
        using var scripts = new PluginScripts();
        using var db = new MemoryDb(":memory:");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        HostPort? port = null;
        port = new(item => Assert.IsTrue(ExtensionTestFixtures.Script(port!, scripts, item, timeout.Token)));
        var visible = true;
        const string id = "minirp://skills/dev.fixture/Example";
        var guide = new AgentSkill(id, "Example", new JsonArray(), (_, _, _) => throw new AssertFailedException())
            { ResourceOwner = "fixture.signer", Symbol = "Example", PublicUrl = id, Visible = () => visible };
        var turn = new AgentSkill.Turn([guide]);
        async Task<string> Eval(string code) => (await CodeMode.Run(port, code, turn.CodeSkills(),
            (_, _, _, _, _) => throw new AssertFailedException(), timeout.Token, turn, db))!.ToJsonString();
        Assert.AreEqual("[false,false,false,true]", await Eval("""
            let invalid = false;
            try { await api.Skills.inspect(); } catch { invalid = true; }
            if (!invalid) throw new Error("Expected an explicit name");
            if (!(await api.Skills.listActive()).some(s => s.name === "Skills" && s.documentation && s.callable))
                throw new Error("Missing management documentation");
            const self = await api.Skills.inspect("Skills");
            if (Object.keys(self.actions).sort().join(",") !== "inspect,list,listActive,open")
                throw new Error("The Skills contract must reflect only its public API");
            const stub = await api.Skills.open(self.url);
            if (stub !== api.Skills || stub.activate !== undefined || stub.activateSkill !== undefined)
                throw new Error("The open Skills stub must not expose model-only activation");
            let wrongType = false;
            try { await api.Skills.inspect(self.documentation); }
            catch (error) { wrongType = error.toolResult.code === "invalid_arguments"; }
            if (!wrongType) throw new Error("Inspect accepted a documentation Asset URL");
            const target = "minirp://skills/dev.fixture/Example";
            const lookup = async () => (await api.Skills.list()).find(s => s.url.href === target);
            const active = async () => (await api.Skills.listActive()).some(s => s.url.href === target);
            const entry = await lookup();
            let denied = false;
            try { await api.Skills.inspect(entry.url); } catch { denied = true; }
            return [entry.active, !!entry.service, await active(), denied];
            """));
        await turn.Invoke("activateSkill", new() { ["names"] = new JsonArray(SkillUrl.Write(id)) }, default);
        Assert.AreEqual("[false,false]", await Eval("return [(await lookup()).active, await active()];"));
        turn = new AgentSkill.Turn([guide], turn.SavedActivations);
        Assert.AreEqual("[true,true,true]", await Eval("""
            return [(await lookup()).active, await active(), (await api.Skills.listActive()).every(s => s.active)];
            """));
        visible = false;
        Assert.AreEqual("[false,false]", await Eval("return [!!(await lookup()), await active()];"));
        Assert.IsFalse(turn.Prompt.Contains(id, StringComparison.Ordinal));
        await Assert.ThrowsExactlyAsync<ToolFailure>(() => turn.Invoke("activateSkill", new() { ["names"] = new JsonArray(SkillUrl.Write(id)) }, default));
        visible = true;
        turn = new AgentSkill.Turn([guide], allowActivation: false);
        Assert.AreEqual("[false,false]", await Eval("return [!!(await lookup()), await active()];"));
    }

    [TestMethod]
    public async Task DefaultSkillDescriptionsLinkToRealGuidesWithoutInliningExamples()
    {
        Assert.IsFalse(new AgentSkill.Turn([]).CodeSkills().ContainsKey(AgentLibrary.Name));
        var librarySkill = new AgentSkill(AgentLibrary.Name, "Read authorized Libraries.", [],
            (_, _, _) => throw new InvalidOperationException(), Required: true) { IsLibrary = true };
        var turn = new AgentSkill.Turn([librarySkill]);
        var prompt = turn.Prompt;
        StringAssert.Contains(prompt, "No globalThis");
        Assert.IsFalse(prompt.Contains("```js", StringComparison.Ordinal));
        var code = turn.CodeSkills().GetObject(CodeMode.Skill).GetString("description");
        foreach (var term in new[] { "Use the session memory Library proactively", "api.Storage.getLibraryAssetURL(\"memory\", {})",
                     "search the notes store", "Update existing notes", "api.Ripgrep.search", "api.Ripgrep.replace",
                     "Choose one source (string, blob, asset or path)", "SQLite", "polling",
                     "For a read-only deliverable or a request to leave records unchanged, skip memory writes and leave source records unchanged." })
            StringAssert.Contains(code, term);
        var storage = turn.CodeSkills().GetObject(AgentLibrary.Name).GetString("description");
        foreach (var term in new[] { "AssetURL", "await using", "api.Library.read", "api.Library.modify", "finish()", "await edit.cancel()", "scope.schema()" })
            StringAssert.Contains(storage, term);
        StringAssert.Contains(storage, "authorized knowledge entries, history messages or attachments");
        StringAssert.Contains(storage, "api.Storage.listLibraries() for the available kind, scope and modes");
        StringAssert.Contains(storage, "api.Storage.getLibraryAssetURL(kind, scope)");
        Assert.IsFalse(turn.CodeSkills().ContainsKey("library"));
        var contract = turn.InspectSkill(librarySkill.SkillUrl);
        var expected = new[] { "read", "modify", "init", "upgrade", "watch" };
        CollectionAssert.AreEquivalent(expected, contract.GetObject("actions").Select(item => item.Key).ToArray());
        Assert.ThrowsExactly<UnauthorizedAccessException>(() => turn.InspectSkill("library"));
        using var scripts = new PluginScripts();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        HostPort? port = null;
        port = new(item => Assert.IsTrue(ExtensionTestFixtures.Script(port!, scripts, item, timeout.Token)));
        var actions = await CodeMode.Run(port, """
            const library = await api.Skills.open({type:'skill',href:'minirp://skills/minirp.base/Library'});
            if (library !== api.Library || library.read !== api.Library.read || library.modify !== api.Library.modify ||
                library.watch !== api.Library.watch || library.init !== api.Library.init || library.upgrade !== api.Library.upgrade)
                throw new Error("The Library stub did not bind the standard actions.");
            return Object.keys(library);
            """, turn.CodeSkills(), (_, _, _, _, _) => throw new AssertFailedException(), timeout.Token, active: turn);
        CollectionAssert.AreEquivalent(expected, actions!.AsArray().Select(item => JsonValues.GetText(item)).ToArray());
        var bulletin = turn.CodeSkills().GetObject("Skills").GetString("description");
        foreach (var term in new[] { "activateSkill", "api.Skills.list()", "api.Skills.inspect(url)", "api.Skills.open(url)", "documentation Library" })
            StringAssert.Contains(bulletin, term);
        Assert.IsFalse(turn.ModelDefinitions().ToJsonString().Contains("api.Library.openDB", StringComparison.Ordinal));
        var reference = turn.CodeSkills().GetObject(AgentLibrary.Name).GetObject("documentation").GetString("href");
        using var library = LibraryDb.ReadImage(await LibraryDb.ReadBytes(turn.LibraryReference(reference)!, MessageAttachments.MaxAssetBytes, default));
        library.BeginSkillReference();
        foreach (var method in expected)
        {
            var doc = library.Get("actions", method);
            Assert.IsFalse(string.IsNullOrWhiteSpace(doc.GetString("desc")));
            Assert.IsNotEmpty(doc.GetObject("example").GetString("codemode"));
            Assert.IsNotEmpty(doc.GetObject("result").GetString("type"));
        }
        Assert.IsNull(library.Get("actions", "embed"), "Documentation must match the current authorized Stub.");
        Assert.IsFalse(library.Get("exportedTypes", "minirp.api.Library.Library").GetObject("methods").ContainsKey("embed"));
        Assert.IsNotNull(library.Get("exportedTypes", "minirp.api.Library.LibraryRead"));
        var overview = await ReadOverview(turn, library.Get("metadata", "root"));
        StringAssert.Contains(overview, "api.Storage.listLibraries()");
        library.Commit();
        foreach (var id in new[] { "CodeMode", "Skills" })
        {
            var item = turn.CodeSkills().GetObject(id);
            var url = item.GetObject("documentation").GetString("href");
            Assert.StartsWith("minirp://assets/", url);
            StringAssert.Contains(prompt, url);
            StringAssert.Contains(prompt, item.GetString("description"));
            var bytes = await LibraryDb.ReadBytes(turn.LibraryReference(url)!, MessageAttachments.MaxAssetBytes, default);
            using var db = LibraryDb.ReadImage(bytes);
            db.BeginSkillReference();
            var instructions = await ReadOverview(turn, db.Get("metadata", "root"));
            Assert.IsFalse(string.IsNullOrWhiteSpace(instructions));
            if (id == CodeMode.Skill)
                foreach (var section in new[] { "Execution environment", "Find a Skill and read its API", "Handle failures" })
                {
                    StringAssert.Contains(prompt, section);
                    StringAssert.Contains(instructions, "## " + section);
                }
            db.Commit();
        }
        var restricted = new AgentSkill.Turn([], allowActivation: false);
        Assert.IsTrue(restricted.CodeSkills().ContainsKey("Skills"));
        Assert.IsTrue(restricted.Prompt.Contains("\n- Skills:", StringComparison.Ordinal));
    }

    [TestMethod]
    public async Task ActivationReturnsReadableReferencesWithoutInliningGuidesOrTools()
    {
        var skill = new AgentSkill("Guide", "Guide summary", new JsonArray(),
            (_, _, _) => throw new AssertFailedException(), Instructions: "Detailed example", Important: "Notice");
        var turn = new AgentSkill.Turn([skill], [skill.Name]);
        var response = await turn.Invoke("activateSkill", new() { ["names"] = new JsonArray(
            SkillUrl.Write(skill.SkillUrl), ExtensionTestFixtures.FixtureSkillUrl(CodeMode.Skill)) }, default);
        var items = response.GetArray("skills");
        Assert.HasCount(2, items);
        Assert.AreEqual("Guide summary", items[0].GetString("description"));
        Assert.AreEqual("Notice", items[0].GetString("important"));
        foreach (var item in items.OfType<JsonObject>())
        {
            Assert.IsTrue(item.All(pair => pair.Key is "name" or "url" or "displayName" or "description" or "documentation" or "important"));
            var url = item.GetObject("documentation").GetString("href");
            Assert.StartsWith("minirp://assets/", url);
            var bytes = await LibraryDb.ReadBytes(turn.LibraryReference(url)!, MessageAttachments.MaxAssetBytes, default);
            using var db = LibraryDb.ReadImage(bytes);
            db.BeginSkillReference();
            var doc = db.Get("metadata", "root");
            Assert.AreEqual(item.GetString("name"), doc.GetString("name"));
            Assert.IsNotEmpty(await ReadOverview(turn, doc));
            db.Commit();
        }
    }

    private static async Task<string> ReadOverview(AgentSkill.Turn turn, JsonNode? metadata)
    {
        Assert.IsNotEmpty(metadata.GetString("title"));
        Assert.IsNotEmpty(metadata.GetString("summary"));
        Assert.IsNotEmpty(metadata.GetObject("access"));
        Assert.IsFalse(metadata!.AsObject().ContainsKey("instructions"));
        var guide = metadata.GetObject("guide");
        var url = AssetUrlValue.Read(guide["library"]);
        var table = guide.GetString("table");
        var bytes = await LibraryDb.ReadBytes(turn.LibraryReference(url)!, MessageAttachments.MaxAssetBytes, default);
        using var knowledge = LibraryDb.ReadImage(bytes);
        knowledge.Begin([table], "readonly");
        var entry = knowledge.Get(table, "overview");
        Assert.AreEqual("overview", entry.GetString("id"));
        Assert.IsNotEmpty(entry.GetString("title"));
        Assert.IsNotEmpty(entry.GetString("summary"));
        if (metadata.GetString("name") == AgentLibrary.Name)
        {
            Assert.AreEqual("knowledge", table);
            Assert.AreEqual(1, knowledge.Schema().GetObject("stores").Count);
            foreach (var id in new[] { "queries", "changes", "schema", "references", "access" })
            {
                var article = knowledge.Get(table, id);
                Assert.AreEqual(id, article.GetString("id"));
                Assert.IsNotEmpty(article.GetString("content"));
            }
            var schema = knowledge.Get(table, "schema").GetString("content");
            StringAssert.Contains(schema, "always unique");
            StringAssert.Contains(schema, "Declare optional and unique on every field");
            StringAssert.Contains(schema, "mutableSchema()");
            StringAssert.Contains(schema, "await edit.cancel()");
        }
        knowledge.Commit();
        Assert.ThrowsExactly<UnauthorizedAccessException>(() => knowledge.Begin([table], "readwrite"));
        if (metadata.GetString("name") is not ("Skills" or CodeMode.Skill))
            Assert.ThrowsExactly<UnauthorizedAccessException>(() => new AgentSkill.Turn([], allowActivation: false)
                .LibraryReference(url), "Only active Skills may expose a guide.");
        return entry.GetString("content");
    }

    [TestMethod]
    public async Task InspectCanReadAnActivatedSkillWithOnlyInstructions()
    {
        var skill = new AgentSkill("Guide", "Fixture instructions.", new JsonArray(),
            (_, _, _) => throw new AssertFailedException("An instruction skill has no business tools."),
            Instructions: "Read this guide before completing the fixture.");
        var turn = new AgentSkill.Turn([skill], [CodeMode.Skill, skill.Name]);
        using var scripts = new PluginScripts();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        HostPort? port = null;
        port = new(item => Assert.IsTrue(ExtensionTestFixtures.Script(port!, scripts, item, timeout.Token)));
        var result = await CodeMode.Run(port, """return await api.Skills.inspect("Guide");""", turn.CodeSkills(),
            (_, _, _, _, _) => throw new AssertFailedException("Inspect is local to V8."), timeout.Token);
        Assert.IsFalse(result!.AsObject().ContainsKey("instructions"));
        Assert.IsFalse(result.AsObject().ContainsKey("methods"));
        Assert.IsFalse(turn.Prompt.Contains("Read this guide before completing the fixture.", StringComparison.Ordinal));
        var reference = turn.LibraryReference(result.GetObject("documentation").GetString("href"))!;
        var bytes = await LibraryDb.ReadBytes(reference, MessageAttachments.MaxAssetBytes, timeout.Token);
        using var guide = LibraryDb.ReadImage(bytes);
        guide.BeginSkillReference();
        Assert.AreEqual("Read this guide before completing the fixture.", await ReadOverview(turn, guide.Get("metadata", "root")));
        guide.Commit();
        Assert.ThrowsExactly<UnauthorizedAccessException>(() => guide.Begin(["metadata"], "readwrite"));
    }

    [TestMethod]
    public async Task BuiltInCodeModeLibraryIsSearchableReadableAndReadOnly()
    {
        var root = ExtensionTestFixtures.NewRoot();
        await using var engine = new Engine(root);
        using var scripts = new PluginScripts();
        ExtensionTestFixtures.Configure(engine);
        engine.Dispatch(new() { ["op"] = "message", ["agent"] = "preset", ["text"] = "Read the Code Mode guide." });
        var request = await ExtensionTestFixtures.NextModel(engine, scripts);
        ExtensionTestFixtures.ReplyTool(engine, request, "activateSkill", new() { ["names"] = new JsonArray(AgentLibrary.Name, "Assets") });
        request = await ExtensionTestFixtures.NextModel(engine, scripts);
        ExtensionTestFixtures.ReplyTool(engine, request, CodeMode.Name, new()
        {
            ["code"] = """
                const asset = (await api.Skills.inspect("CodeMode")).documentation;
                await using view = await api.Library.read(asset);
                const [{guide:location}] = await Selector.where(Selector.key().eq("root")).select(view.tables.metadata).result();
                await view.finish();
                const guide = await api.Ripgrep.search({asset:location.library, stores:[location.table], pattern: "Combine calls"});
                let writeDenied = false;
                try { await api.Library.modify(asset); }
                catch (error) { writeDenied = /read.only|readable|write|permission/i.test(String(error)); }
                return {guide, writeDenied};
                """
        });
        request = await ExtensionTestFixtures.NextModel(engine, scripts);
        var history = JsonValues.ParseObject(request.GetString("body")).GetArray("messages");
        var result = JsonValues.ParseObject(history.Last(item => item.GetString("role") == "tool").GetString("content"));
        Assert.IsTrue(result.GetBoolean("writeDenied"));
        StringAssert.Contains(JsonValues.Serialize(result["guide"]), "Combine calls");
        ExtensionTestFixtures.Reply(engine, request, "Guide checked.");
        await ExtensionTestFixtures.Until(engine, "completed", scripts);
    }
}
