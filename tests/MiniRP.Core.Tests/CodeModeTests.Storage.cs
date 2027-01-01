using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using MiniRP.Desktop;

namespace MiniRP.Core.Tests;

public sealed partial class CodeModeTests
{
    [TestMethod]
    [DataRow("\n")]
    [DataRow("\r\n")]
    public async Task ChatAgentCanCopyAttachmentDocumentationAndWholeLineSearchFromItsFirstRequest(string newline)
    {
        var root = Directory.CreateTempSubdirectory("minirp-copy-resources-");
        try
        {
            using var scripts = new PluginScripts();
            await using var engine = new Engine(root.FullName);
            ExtensionTestFixtures.Configure(engine);
            engine.Dispatch(new() { ["op"] = "select_chat", ["preset"] = engine.Workspace.PresetId });
            await ExtensionTestFixtures.Until(engine, "loaded", scripts);
            var id = WorkspaceIds.New();
            var attachments = root.CreateSubdirectory("attachments");
            const string hit = "证据 | TERM | 批次已核对";
            File.WriteAllText(Path.Combine(attachments.FullName, id), string.Join(newline, "Previous line", hit, "Following line"));
            engine.Dispatch(new()
            {
                ["op"] = "message", ["text"] = "Find the line with the marker.",
                ["attachments"] = new JsonArray(new JsonObject { ["id"] = id, ["name"] = "fixture.md", ["mime"] = "text/markdown" })
            });

            var request = await ExtensionTestFixtures.NextModel(engine, scripts);
            var messages = JsonValues.ParseObject(request.GetString("body")).GetArray("messages");
            var user = messages.Last(item => item.GetString("role") == "user").GetString("content");
            var asset = Regex.Match(user, @"\{[^{}\n]*minirp://assets/minirp\.attachments/[^{}\n]*\}").Value;
            Assert.AreEqual(MessageAttachments.AssetPrefix + id, AssetUrlValue.Read(JsonNode.Parse(asset)));
            var prompt = string.Join("\n", messages.Where(item => item.GetString("role") == "system").Select(item => item.GetString("content")));
            var ripgrep = prompt.Split('\n').Single(line => line.StartsWith("- Ripgrep:", StringComparison.Ordinal));
            var doc = Regex.Match(ripgrep, @"\{[^{}\n]*minirp://assets/minirp\.skills/[^{}\n]*\}").Value;
            Assert.AreEqual("minirp://assets/minirp.skills/" + AgentSkill.ReferenceId("Ripgrep"), AssetUrlValue.Read(JsonNode.Parse(doc)));
            var search = Regex.Match(prompt, @"api\.Ripgrep\.search\(\{asset:url,regex:true,[^}]+\}\)").Value;
            Assert.IsNotEmpty(search);
            ExtensionTestFixtures.ReplyTool(engine, request, CodeMode.Name, new() { ["code"] = $$"""
                const url = {{asset}};
                const documentation = {{doc}};
                const literal = await api.Ripgrep.search({asset:url,pattern:"TERM",before:1,after:1});
                const fullLine = await {{search}};
                const guide = await api.Ripgrep.search({asset:documentation,pattern:"Ripgrep",stores:["metadata"],limit:1});
                return {literal:literal.matches[0], fullLine:fullLine.matches[0], documented:guide.total > 0};
                """ });
            request = await ExtensionTestFixtures.NextModel(engine, scripts);
            var reply = JsonValues.ParseObject(request.GetString("body")).GetArray("messages")
                .Last(item => item.GetString("role") == "tool").GetString("content");
            var result = JsonValues.ParseObject(reply);
            Assert.IsTrue(result.GetBoolean("documented"), reply);
            var literal = result.GetObject("literal");
            Assert.AreEqual("TERM", literal.GetString("match"));
            Assert.AreEqual("Previous line", literal.GetArray("before")[0]!.GetValue<string>().TrimEnd('\r'));
            Assert.AreEqual("Following line", literal.GetArray("after")[0]!.GetValue<string>());
            var fullLine = result.GetObject("fullLine");
            Assert.AreEqual(hit, fullLine.GetString("match"));
            Assert.AreEqual(2, fullLine.GetInt32("line"));
            Assert.AreEqual(1, fullLine.GetInt32("column"));
            ExtensionTestFixtures.Reply(engine, request, "Found the line.");
            await ExtensionTestFixtures.Until(engine, "completed", scripts);
        }
        finally { root.Delete(recursive: true); }
    }

    [TestMethod]
    public async Task RipgrepSearchesAndPreflightsMixedSessionDirectory()
    {
        var root = ExtensionTestFixtures.NewRoot();
        await using var engine = new Engine(root);
        using var scripts = new PluginScripts(); ExtensionTestFixtures.Configure(engine);
        engine.Dispatch(new() { ["op"] = "message", ["text"] = "Inspect a mixed directory." });
        ExtensionTestFixtures.ReplyTool(engine, await ExtensionTestFixtures.NextModel(engine, scripts), "activateSkill", new() { ["names"] = new JsonArray("Assets") });
        ExtensionTestFixtures.ReplyTool(engine, await ExtensionTestFixtures.NextModel(engine, scripts), CodeMode.Name, new() { ["code"] = """
            const container = await api.Storage.getContainerAssetURL("session", {});
            const dir = await api.ContainerFS.getDirectory(container, "");
            const textFile = await api.ContainerFS.getFile(container, "notes.txt", {create:true});
            const textUrl = await api.ContainerFS.open(textFile, ["read","write"]);
            await api.Assets.write(textUrl, new Blob(["needle text"])); await api.ContainerFS.close(textUrl);
            const libraryFile = await api.ContainerFS.getFile(container, "notes.library", {create:true});
            const libraryUrl = await api.ContainerFS.open(libraryFile, ["read","write"]);
            const allow = {status:"allowed"};
            await using db = await api.Library.init(libraryUrl, {
                version:1, access:{read:allow, modify:allow, upgrade:allow, watch:allow},
                tables:{entries:{access:{read:allow, insert:allow, update:allow, remove:allow,
                    removeAll:allow, rows:Selector.all()}, fields:{}, indexes:{}}}
            });
            await Transform.insert({body:"needle library"}, "key").apply(db.tables.entries);
            await db.finish(); await api.ContainerFS.close(libraryUrl);
            const found = await api.Ripgrep.search({path:dir, pattern:"needle"});
            if (found.total !== 2 || !found.matches.some(x => x.path.href === textFile.href) ||
                !found.matches.some(x => x.path.href === libraryFile.href && x.store === "entries" && x.pointer === "/body"))
                throw new Error("Mixed directory search failed: " + JSON.stringify(found));
            const included = await api.Ripgrep.search({path:dir,pattern:"needle",include:["*.txt"]});
            const excluded = await api.Ripgrep.search({path:dir,pattern:"needle",exclude:["*.library"]});
            const page = await api.Ripgrep.search({path:dir,pattern:"needle",limit:1});
            if (included.total !== 1 || excluded.total !== 1 || page.matches.length !== 1 || page.nextOffset !== 1)
                throw new Error("Directory filters or pagination failed.");
            const textEdit = {path:textFile, find:"needle", replace:"changed"};
            const dbEdit = {path:libraryFile, store:"entries", key:"key", pointer:"/body", find:"needle", replace:"changed"};
            let rejected = false;
            try { await api.Ripgrep.replace({path:dir, edits:[textEdit, {...dbEdit, find:"absent"}]}); } catch { rejected = true; }
            if (!rejected || (await api.Ripgrep.search({path:dir,pattern:"needle"})).total !== 2)
                throw new Error("Directory preflight did not preserve both files.");
            const dry = await api.Ripgrep.replace({path:dir, edits:[textEdit, dbEdit], dryRun:true});
            if (dry.changes !== 2 || (await api.Ripgrep.search({path:dir,pattern:"needle"})).total !== 2)
                throw new Error("Directory dry run changed data.");
            const done = await api.Ripgrep.replace({path:dir, edits:[textEdit, dbEdit]});
            if (done.changes !== 2 || (await api.Ripgrep.search({path:dir,pattern:"changed"})).total !== 2)
                throw new Error("Directory commit failed.");
            return {ok:true};
            """ });
        var next = await ExtensionTestFixtures.NextModel(engine, scripts);
        var content = JsonValues.ParseObject(next.GetString("body")).GetArray("messages")
            .Last(item => item.GetString("role") == "tool").GetString("content");
        Assert.IsTrue(JsonValues.ParseObject(content).GetBoolean("ok"), content);
        ExtensionTestFixtures.Reply(engine, next, "Checked.");
        await ExtensionTestFixtures.Until(engine, "completed", scripts);
    }

    [TestMethod]
    public async Task RipgrepSearchesPresetPathThroughExec()
    {
        var root = ExtensionTestFixtures.NewRoot();
        await using var engine = new Engine(root);
        using var scripts = new PluginScripts();
        ExtensionTestFixtures.Configure(engine);
        engine.Dispatch(new() { ["op"] = "message", ["agent"] = "preset", ["text"] = "Inspect the preset catalog." });
        var request = await ExtensionTestFixtures.NextModel(engine, scripts);
        ExtensionTestFixtures.ReplyTool(engine, request, CodeMode.Name, new()
        {
            ["code"] = """
                const container = await api.Storage.getContainerAssetURL("preset", {});
                const path = await api.ContainerFS.getFile(container, "catalog.library");
                const root = await api.ContainerFS.getDirectory(container, "");
                const search = () => api.Ripgrep.search({path, pattern: "minirp://", limit: 1});
                const concurrent = await Promise.all(Array.from({length: 32}, search));
                const single = concurrent[0];
                if (concurrent.some(hit => hit.total !== single.total)) throw new Error("Inconsistent concurrent search");
                concurrent[1].matches.length = 0;
                if (single.matches.length === 0) throw new Error("Shared mutable search result");
                const files = await api.Ripgrep.search({path: root, pattern: "minirp://", mode: "files", limit: 1});
                return {single, files};
                """
        });
        request = await ExtensionTestFixtures.NextModel(engine, scripts);
        var history = JsonValues.ParseObject(request.GetString("body")).GetArray("messages");
        var result = JsonValues.ParseObject(history.Last(item => item.GetString("role") == "tool").GetString("content"));
        Assert.IsFalse(result.ContainsKey("diagnostic"), result.ToJsonString());
        var single = result.GetObject("single");
        Assert.IsGreaterThan(0, single.GetInt32("total"));
        Assert.IsTrue(single.GetArray("matches").OfType<JsonObject>().All(item =>
            SkillUrlValue.Read(item["path"], "path").StartsWith("minirp://files/", StringComparison.Ordinal)));
        var files = result.GetObject("files");
        Assert.IsGreaterThan(0, files.GetInt32("fileCount"));
        Assert.AreEqual(1, files.GetArray("files").Count);
        ExtensionTestFixtures.Reply(engine, request, "Catalog checked.");
        await ExtensionTestFixtures.Until(engine, "completed", scripts);
    }

    [TestMethod]
    public async Task RipgrepIsAvailableInCodeModeWithoutAnActivatedSkill()
    {
        using var scripts = new PluginScripts();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        HostPort? port = null;
        port = new(item => Assert.IsTrue(ExtensionTestFixtures.Script(port!, scripts, item, timeout.Token)));
        var result = await CodeMode.Run(port, """
            const text = (await api.Ripgrep.replace({string:"a😀b", edits:[{start: 1, end: 3, expect: "😀", replace: "x"}]})).value;
            const bytes = (await api.Ripgrep.replace({blob:new Uint8Array([1, 2]), edits:[{start: 1, end: 2, replace: new Uint8Array([7])}]})).value;
            return {text, bytes: Array.from(bytes)};
            """, new JsonObject(), (_, _, _, _, _) => throw new AssertFailedException("Patch is local."), timeout.Token);
        Assert.AreEqual("axb", result.GetString("text"));
        Assert.AreEqual(7, result.GetArray("bytes")[1]!.GetValue<int>());
    }

    [TestMethod]
    public async Task ModelCanRecoverFromUsingValueInsteadOfContentWithoutCreatingANote()
    {
        var root = ExtensionTestFixtures.NewRoot();
        await using var engine = new Engine(root);
        using var scripts = new PluginScripts();
        ExtensionTestFixtures.Configure(engine);
        engine.Dispatch(new() { ["op"] = "message", ["agent"] = "preset", ["text"] = "Save the fixture note." });
        var request = await ExtensionTestFixtures.NextModel(engine, scripts);
        ExtensionTestFixtures.ReplyTool(engine, request, CodeMode.Name, new()
        {
            ["code"] = """
                const url = await api.Storage.getLibraryAssetURL("memory", {});
                let invalid = false;
                try {
                    await using invalidEdit = await api.Library.modify(url);
                    await Transform.insert({value: "x".repeat(623)}, "fixture-note").apply(invalidEdit.tables.notes);
                    await invalidEdit.finish();
                }
                catch (error) { invalid = String(error).includes("content"); }
                await using memory = await api.Library.modify(url);
                const before = (await Selector.where(Selector.key().eq("fixture-note")).select(memory.tables.notes).result()).length;
                await Transform.insert({content:"Verified note"}, "fixture-note").apply(memory.tables.notes);
                await memory.finish();
                await using check = await api.Library.read(url);
                return {invalid, before, saved:(await Selector.where(Selector.key().eq("fixture-note")).select(check.tables.notes).result())[0]};
                """
        });
        request = await ExtensionTestFixtures.NextModel(engine, scripts);
        var result = JsonValues.ParseObject(JsonValues.ParseObject(request.GetString("body")).GetArray("messages")
            .Last(item => item.GetString("role") == "tool").GetString("content"));
        Assert.IsTrue(result.GetBoolean("invalid"), result.ToJsonString());
        Assert.AreEqual(0, result.GetInt32("before"));
        Assert.AreEqual("Verified note", result.GetObject("saved").GetString("content"));
        ExtensionTestFixtures.Reply(engine, request, "Saved.");
        await ExtensionTestFixtures.Until(engine, "completed", scripts);
    }
}
