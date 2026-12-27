using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using MiniRP.Desktop;

namespace MiniRP.Core.Tests;

[TestClass]
public sealed class CodeModeTests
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
                const guide = await api.Ripgrep.search({asset:documentation,pattern:"Ripgrep",stores:["documentation"],limit:1});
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
    public async Task ActiveSkillDirectoryAndAllAccessPathsShareTheRegisteredClient()
    {
        using var scripts = new PluginScripts();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        HostPort? port = null;
        port = new(item => Assert.IsTrue(ExtensionTestFixtures.Script(port!, scripts, item, timeout.Token)));
        var service = new AgentSkill("Fixture", "Test service", new(Tools.Define("step", "Run a step")),
            (_, _, _) => Task.FromResult<JsonNode?>(JsonValue.Create("fixture")), Required: true)
            { ActionUrl = "minirp://actions/test.fixture/service" };
        var library = new AgentSkill("Library", "Read session data", new(),
            (_, _, _) => throw new AssertFailedException(), Required: true) { IsLibrary = true };
        var turn = new AgentSkill.Turn([service, library]);
        var value = await CodeMode.Run(port, """
            const found = [];
            for (const skill of await api.Skills.listActive()) {
                const info = await api.Skills.inspect(skill.url);
                const opened = await api.Skills.open(skill.url);
                if (opened !== api[skill.name] || opened !== await api.Skills.open(skill.name)) throw new Error("Different client: " + skill.name);
                if (info.service && opened !== api.Actions.stub(info.service)) throw new Error("Different service: " + skill.name);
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
    public async Task IndependentPromiseCanResumeAndReleaseAnotherWaitInOneExec()
    {
        using var scripts = new PluginScripts();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        HostPort? port = null;
        port = new(item => Assert.IsTrue(ExtensionTestFixtures.Script(port!, scripts, item, timeout.Token)));
        var finish = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = new List<string>();
        var skill = new AgentSkill("Fixture", "Test", new JsonArray(Tools.Define("step", "Run a step")),
            (_, _, _) => Task.FromResult<JsonNode?>(null));
        var turn = new AgentSkill.Turn([skill], ["Fixture"]);
        var value = await CodeMode.Run(port, """
            const worker = await api.Skills.open("Fixture");
            const report = worker.step({op: "wait"});
            const ticket = await worker.step({op: "start"});
            await worker.step({op: ticket});
            return await report;
            """, turn.CodeSkills(), async (_, _, input, _, ct) =>
        {
            var op = input.GetString("op");
            calls.Add(op);
            if (op == "start") return JsonValue.Create("finish");
            if (op == "finish") finish.SetResult();
            if (op == "wait") await finish.Task.WaitAsync(ct);
            return JsonValue.Create("done");
        }, timeout.Token);
        Assert.AreEqual("done", value!.GetValue<string>());
        CollectionAssert.AreEqual(new[] { "wait", "start", "finish" }, calls);
    }

    [TestMethod]
    public async Task ReplacingSignerCannotRetargetSavedClosuresOrActivation()
    {
        using var scripts = new PluginScripts();
        using var db = new MemoryDb(":memory:");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        HostPort? port = null;
        port = new(item => Assert.IsTrue(ExtensionTestFixtures.Script(port!, scripts, item, timeout.Token)));
        const string url = "minirp://skills/dev.fixture/Example";
        AgentSkill Skill(string owner) => new(url, "Test", new JsonArray(Tools.Define("echo", "Echo")),
            (_, _, _) => Task.FromResult<JsonNode?>(null))
            { ResourceOwner = owner, Symbol = "Example", PublicUrl = url, ActionUrl = "minirp://actions/dev.fixture/example" };
        var original = Skill("dev.fixture.a");
        var replacement = Skill("dev.fixture.b");
        var first = new AgentSkill.Turn([original], [original.BindingId]);
        var saved = first.SavedActivations.ToArray();
        Assert.IsTrue(new AgentSkill.Turn([original], saved).ActiveNames.Contains(url));
        var next = new AgentSkill.Turn([replacement], saved);
        Assert.IsFalse(next.ActiveNames.Contains(url));
        await next.Invoke("activateSkill", new() { ["names"] = new JsonArray(SkillUrl.Write(url)) }, default);
        next = new AgentSkill.Turn([replacement], next.SavedActivations);
        var calls = 0;
        Task<JsonNode?> Eval(AgentSkill.Turn turn, string code) => CodeMode.Run(port, code, turn.CodeSkills(),
            (_, _, _, _, _) => Task.FromResult<JsonNode?>(JsonValue.Create(++calls)), timeout.Token, database: db);
        await Eval(first, """
            const retained = (await api.Skills.open({type:'skill',href:'minirp://skills/dev.fixture/Example'})).echo;
            const local = 42;
            return await retained({});
            """);
        var result = await Eval(next, """
            let denied = false;
            try { await retained({}); } catch { denied = true; }
            const current = await api.Skills.open({type:'skill',href:'minirp://skills/dev.fixture/Example'});
            return [denied, local, await current.echo({})];
            """);
        Assert.AreEqual("[true,42,2]", result!.ToJsonString());
        Assert.AreEqual(2, calls);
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
            const container = await api.Storage.getContainer("session");
            const dir = await api.ContainerFS.getDirectory(container, "");
            const textFile = await api.ContainerFS.getFile(container, "notes.txt", {create:true});
            const textUrl = await api.ContainerFS.open(textFile, ["read","write"]);
            await api.Assets.write(textUrl, new Blob(["needle text"])); await api.ContainerFS.close(textUrl);
            const libraryFile = await api.ContainerFS.getFile(container, "notes.library", {create:true});
            const libraryUrl = await api.ContainerFS.open(libraryFile, ["read","write"]);
            await using db = await api.Library.transform(libraryUrl);
            const schema = await db.upgrade(1); await schema.createStore("entries");
            await db.put("entries", {body:"needle library"}, "key");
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
                const container = await api.Storage.getContainer("preset");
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
    public async Task RestoredClosuresReadOnlyTheCurrentExecutionAndDirectCaller()
    {
        using var scripts = new PluginScripts();
        using var db = new MemoryDb(":memory:");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        HostPort? port = null;
        port = new(item => Assert.IsTrue(ExtensionTestFixtures.Script(port!, scripts, item, timeout.Token)));
        var first = HarnessExecution.Agent("fixture", "chat") with { Upstream = HarnessExecution.Host() };
        var second = HarnessExecution.Agent("fixture", "chat") with { Upstream = HarnessExecution.Agent("peer", "env") };
        var executions = new HashSet<string>(StringComparer.Ordinal);
        foreach (var current in new[] { first, first, second })
        {
            using var scope = current.Enter();
            var code = (executions.Count == 0 ? "const identity = () => api.Harness;" : "") + """
                var info = identity();
                return [info.selfUUID, info.execution, info.callerUUID, info.callerExecution,
                    (await info.getCaller()).kind, (await info.getExecution()).uuid];
                """;
            var result = await CodeMode.Run(port, code, new(), (_, _, _, _, _) => throw new AssertFailedException(),
                timeout.Token, database: db);
            var values = result!.AsArray().Select(item => JsonValues.GetText(item)).ToArray();
            Assert.IsTrue(WorkspaceIds.IsValid(values[1]));
            Assert.AreNotEqual(current.Id, values[1]);
            Assert.IsTrue(executions.Add(values[1]));
            CollectionAssert.AreEqual(new[] { current.Subject, current.Subject, current.Id, current.Kind, current.Subject },
                new[] { values[0], values[2], values[3], values[4], values[5] });
            Assert.AreSame(current, HarnessExecution.Current);
        }
        Assert.AreEqual(first.Subject, second.Subject);
        Assert.AreNotEqual(first.Id, second.Id);
        Assert.IsNull(HarnessExecution.Current);
    }

    [TestMethod]
    public async Task SessionClosuresSurviveReopenAndDivergeAfterSnapshot()
    {
        using var scripts = new PluginScripts();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        HostPort? port = null;
        port = new(item => Assert.IsTrue(ExtensionTestFixtures.Script(port!, scripts, item, timeout.Token)));
        Task<JsonNode?> Eval(MemoryDb db, string code) => CodeMode.Run(port, code, new(),
            (_, _, _, _, _) => throw new AssertFailedException(), timeout.Token, database: db);
        var root = Directory.CreateTempSubdirectory("minirp-code-mode-");
        try
        {
            var path = Path.Combine(root.FullName, "session.sqlite");
            var fork = Path.Combine(root.FullName, "fork.sqlite");
            using (var db = new MemoryDb(path))
            {
                await Eval(db, "let n = 1; const add = x => n += x; return add(2);");
                db.SnapshotSession(fork);
            }
            using var parent = new MemoryDb(path);
            using var child = new MemoryDb(fork);
            Assert.AreEqual("7", (await Eval(parent, "return add(4);"))!.ToJsonString());
            Assert.AreEqual("5", (await Eval(child, "return add(2);"))!.ToJsonString());
            Assert.AreEqual("8", (await Eval(parent, "return add(1);"))!.ToJsonString());
        }
        finally { root.Delete(true); }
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
    public async Task CancellingExecSettlesItsForegroundChildBeforeTheNextModelRequest()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        using var scripts = new PluginScripts();
        AgentSession? session = null;
        HostPort? port = null;
        var requests = 0;
        var childStatus = "";
        port = new(item =>
        {
            if (ExtensionTestFixtures.Script(port!, scripts, item, timeout.Token) || item.GetString("kind") != "http_request") return;
            JsonObject delta;
            if (requests++ == 0)
            {
                delta = Tool("exec", new() { ["code"] = """
                    const tasks = await api.Outbox.listTasks();
                    const self = tasks.find(task => task.kind === "exec" && task.status === "running");
                    if (!self) throw new Error("missing running exec task");
                    return await Promise.all([
                      (await api.Skills.open('Fixture')).waitForever({}),
                      self.controller.cancel()
                    ]);
                    """ });
            }
            else
            {
                childStatus = session!.Db.Query("SELECT content FROM entries WHERE key GLOB ?", AgentRun.Calls + "*")
                    .Select(row => JsonValues.ParseObject(row["content"]))
                    .Single(row => row.GetString("name") == "waitForever").GetString("status");
                delta = new() { ["content"] = "Cancellation checked." };
            }
            var response = new JsonObject { ["choices"] = new JsonArray(new JsonObject { ["delta"] = delta }) };
            port!.Reply(new() { ["id"] = item.GetString("id"), ["done"] = true,
                ["data"] = "data: " + JsonValues.Serialize(response) + "\n\n" });
        });
        var provider = new Provider("fixture", "Fixture", "openai", ProviderEndpoint.Parse("http://fixture.invalid")!, "", "fixture");
        using (session = TestAgentSession.Open("chat", ":memory:", new ModelClient(port, () => provider), _ => { }, () =>
        [
            new AgentSkill("Fixture", "Cancellation fixture.", new(Tools.Define("waitForever", "Wait for cancellation.")),
                async (_, _, ct) => { await Task.Delay(Timeout.InfiniteTimeSpan, ct); return null; }, Required: true)
        ]))
        {
            var reply = await session.Run("Exercise cancellation.", "Cancel the program.", timeout.Token);
            Assert.AreEqual("Cancellation checked.", reply.GetString("content"));
            Assert.AreEqual(2, requests);
            Assert.AreEqual("cancelled", childStatus);
        }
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
                const url = await api.Storage.getLibrary("memory");
                let invalid = false;
                try {
                    await using invalidEdit = await api.Library.transform(url);
                    await invalidEdit.put("notes", {value: "x".repeat(623)}, "fixture-note");
                    await invalidEdit.finish();
                }
                catch (error) { invalid = String(error).includes("content"); }
                await using memory = await api.Library.transform(url);
                const before = await memory.count("notes", "fixture-note");
                await memory.put("notes", {content:"Verified note"}, "fixture-note");
                await memory.finish();
                await using check = await api.Library.read(url);
                return {invalid, before, saved:await check.get("notes", "fixture-note")};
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
            { ResourceOwner = "fixture.signer", Symbol = "Example", PublicUrl = id, Visible = () => visible, ActionUrl = "minirp://actions/dev.fixture/example" };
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
        foreach (var term in new[] { "Use the session memory Library proactively", "api.Storage.getLibrary(\"memory\")",
                     "search the notes store", "Update existing notes", "api.Ripgrep.search", "api.Ripgrep.replace",
                     "Choose one source (string, blob, asset or path)", "SQLite", "polling",
                     "For a read-only deliverable or a request to leave records unchanged, skip memory writes and leave source records unchanged." })
            StringAssert.Contains(code, term);
        var storage = turn.CodeSkills().GetObject(AgentLibrary.Name).GetString("description");
        foreach (var term in new[] { "AssetURL", "await using", "api.Library.read", "api.Library.transform", "finish()", "rolls back the transaction" })
            StringAssert.Contains(storage, term);
        StringAssert.Contains(storage, "api.Storage.getLibrary(\"knowledge\") (entries: title and body)");
        StringAssert.Contains(storage, "api.Storage.getLibrary(\"history\") (this session's messages: content)");
        StringAssert.Contains(storage, "Use api.Storage.listLibraries() for unfamiliar Libraries or scopes.");
        Assert.IsFalse(turn.CodeSkills().ContainsKey("library"));
        var contract = turn.InspectSkill(librarySkill.SkillUrl);
        CollectionAssert.AreEquivalent(new[] { "read", "transform", "watch" }, contract.GetObject("actions").Select(item => item.Key).ToArray());
        Assert.ThrowsExactly<UnauthorizedAccessException>(() => turn.InspectSkill("library"));
        using var scripts = new PluginScripts();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        HostPort? port = null;
        port = new(item => Assert.IsTrue(ExtensionTestFixtures.Script(port!, scripts, item, timeout.Token)));
        var actions = await CodeMode.Run(port, """
            const library = await api.Skills.open({type:'skill',href:'minirp://skills/minirp.base/Library'});
            if (library !== api.Library || library.read !== api.Library.read || library.transform !== api.Library.transform || library.watch !== api.Library.watch)
                throw new Error("The Library stub did not bind the standard actions.");
            return Object.keys(library);
            """, turn.CodeSkills(), (_, _, _, _, _) => throw new AssertFailedException(), timeout.Token, active: turn);
        CollectionAssert.AreEquivalent(new[] { "read", "transform", "watch" }, actions!.AsArray().Select(item => JsonValues.GetText(item)).ToArray());
        var bulletin = turn.CodeSkills().GetObject("Skills").GetString("description");
        foreach (var term in new[] { "activateSkill", "api.Skills.list()", "api.Skills.inspect(url)", "api.Skills.open(url)", "documentation Library" })
            StringAssert.Contains(bulletin, term);
        Assert.IsFalse(turn.ModelDefinitions().ToJsonString().Contains("api.Library.openDB", StringComparison.Ordinal));
        var reference = turn.CodeSkills().GetObject(AgentLibrary.Name).GetObject("documentation").GetString("href");
        using var library = LibraryDb.ReadImage(await LibraryDb.ReadBytes(turn.LibraryReference(reference)!, MessageAttachments.MaxAssetBytes, default));
        library.BeginSkillReferenceV3();
        foreach (var method in new[] { "read", "transform", "watch" })
            Assert.IsFalse(string.IsNullOrWhiteSpace(library.Get("actions", method).GetString("usage")));
        Assert.IsNull(library.Get("actions", "embed"), "Documentation must match the current authorized Stub.");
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
            db.BeginSkillReferenceV3();
            var instructions = db.Get("documentation", "root").GetString("instructions");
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
            db.Begin(["documentation"], "readonly");
            var doc = db.Get("documentation", "root");
            Assert.AreEqual(item.GetString("name"), doc.GetString("name"));
            Assert.IsFalse(string.IsNullOrEmpty(doc.GetString("instructions")));
            db.Commit();
        }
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
        guide.Begin(["documentation"], "readonly");
        Assert.AreEqual("Read this guide before completing the fixture.", guide.Get("documentation", "root").GetString("instructions"));
        guide.Commit();
        Assert.ThrowsExactly<UnauthorizedAccessException>(() => guide.Begin(["documentation"], "readwrite"));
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
                await view.finish();
                const guide = await api.Ripgrep.search({asset, pattern: "Combine calls"});
                let writeDenied = false;
                try { await api.Library.transform(asset); }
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

    [TestMethod]
    public async Task PsychoScriptRetainsTheCorrectUncaughtDiagnosticAndHidesTheHost()
    {
        using var scripts = new PluginScripts();
        HostPort? port = null;
        port = new(item =>
        {
            if (item.GetString("action") == "load")
            {
                Assert.IsFalse(string.IsNullOrEmpty(item.GetString("web_crypto_provider")));
                Assert.DoesNotContain("guestMarker", item.GetString("source"));
                Assert.DoesNotContain("guestMarker", item.GetString("bootstrap"));
            }
            Assert.IsTrue(ExtensionTestFixtures.Script(port!, scripts, item));
        });
        var skills = JsonValues.ParseObject("""{"probe":{"methods":[{"name":"fail"}]}}""");
        var result = await CodeMode.Run(port, """
            const guestMarker: string = crypto.randomUUID();
            if (guestMarker.length !== 36 || typeof __minirp !== "undefined") throw new Error("Invalid guest environment");
            try { await (await api.Skills.open('probe')).fail({ step: 1 }); } catch (issue) {
                if (issue.toolResult.diagnostic.step !== 1) throw issue;
            }
            return await (await api.Skills.open('probe')).fail({ step: 2 });
            """, skills, (_, _, args, _, _) => throw new CodeMode.CallFailure(new JsonObject
            {
                ["error"] = "Rejected by host", ["diagnostic"] = args.DeepClone()
            }), CancellationToken.None);
        Assert.AreEqual(2, result.GetObject("diagnostic").GetInt32("step"));

        var stored = await CodeMode.Run(port, """
            const record = await (await api.Skills.open('probe')).fail({});
            return record.diagnostic.step + 1;
            """, skills, (_, _, _, _, _) => Task.FromResult<JsonNode?>(new JsonObject
            {
                ["error"] = "User data", ["diagnostic"] = new JsonObject { ["step"] = 2 }
            }), CancellationToken.None);
        Assert.AreEqual("3", stored?.ToJsonString());

        var command = await CodeMode.Run(port, "return await (await api.Skills.open('probe')).fail({});", skills,
            (_, _, _, _, _) => Task.FromResult<JsonNode?>(new JsonObject
            {
                ["exit_code"] = 1,
                ["diagnostic"] = new JsonObject { ["tool"] = "ffprobe", ["code"] = "command_failed" }
            }), CancellationToken.None);
        Assert.AreEqual(1, command.GetInt32("exit_code"));
        Assert.AreEqual("command_failed", command.GetObject("diagnostic").GetString("code"));
    }

    [TestMethod]
    public async Task RunawayAndExpiredCodeIsolatesAreClosedAndTheNextProgramCanRun()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        using var scripts = new PluginScripts();
        var opened = new List<string>();
        var closed = new List<string>();
        HostPort? port = null;
        port = new(item =>
        {
            if (item.GetString("kind") == "plugin_script" && item.GetString("action") == "load")
                opened.Add(item.GetString("isolate"));
            if (item.GetString("kind") == "plugin_isolate_close") closed.Add(item.GetString("isolate"));
            Assert.IsTrue(ExtensionTestFixtures.Script(port!, scripts, item, timeout.Token));
        });
        Task<JsonNode?> Run(string source) => CodeMode.Run(port, source, new(), (_, _, _, _, _) =>
            throw new AssertFailedException("The program invoked an unexpected tool."), timeout.Token);
        var interrupted = await Assert.ThrowsExactlyAsync<HostPort.PlatformError>(() => Run("while (true) {}"));
        Assert.IsTrue(interrupted.TimedOut);
        var next = await Run("interface Item { value: number } const item: Item = { value: 42 }; return item.value;");
        Assert.IsNotNull(next);
        Assert.AreEqual(42, next.GetValue<int>());
        Assert.HasCount(2, opened.Distinct().ToArray());
        CollectionAssert.AreEqual(opened, closed);
    }

    [TestMethod]
    [DataRow("openai")]
    [DataRow("responses")]
    [DataRow("anthropic")]
    [DataRow("gemini")]
    [DataRow("ollama")]
    public void ProviderWireExposesActivationAndExecOnTheFirstRequest(string protocol)
    {
        var provider = new Provider("fixture", "Fixture", protocol, ProviderEndpoint.Parse("http://fixture.invalid")!, "", "fixture");
        var client = new ModelClient(new HostPort(_ => { }), () => provider);
        var unused = new AgentSkill("Optional", "Optional fixture.", new(Tools.Define("hiddenTool", "Optional fixture.")),
            (_, _, _) => throw new AssertFailedException("The fixture was executed."));
        var offered = new AgentSkill("Fixture", "Required fixture.", new(Tools.Define("directTool", "Required fixture.")),
            (_, _, _) => throw new AssertFailedException("The fixture was executed."), Required: true);
        JsonObject Body(params string[] active) =>
            JsonValues.ParseObject(client.Request(provider, new(), new([unused, offered], active)).GetString("body"));
        string[] Names(JsonObject body)
        {
            var tools = body.GetArray("tools");
            if (protocol == "gemini") tools = tools.Single().GetArray("functionDeclarations");
            return tools.Select(tool => tool.GetString("name", tool.GetObject("function").GetString("name"))).ToArray();
        }
        var body = Body();
        CollectionAssert.AreEqual(new[] { "activateSkill", "exec", "reset" }, Names(body));
        JsonObject ExecParameters(JsonObject requestBody)
        {
            var tools = requestBody.GetArray("tools");
            if (protocol == "gemini") tools = tools.Single().GetArray("functionDeclarations");
            var exec = tools.OfType<JsonObject>().Single(tool =>
                tool.GetString("name", tool.GetObject("function").GetString("name")) == CodeMode.Name);
            return protocol switch
            {
                "responses" or "gemini" => exec.GetObject("parameters"),
                "anthropic" => exec.GetObject("input_schema"),
                _ => exec.GetObject("function").GetObject("parameters")
            };
        }
        var timeout = ExecParameters(body).GetObject("properties").GetObject("timeoutSeconds");
        Assert.AreEqual("number", timeout.GetString("type"));
        Assert.AreEqual(CodeMode.MinTimeoutSeconds, timeout["minimum"]!.GetValue<double>());
        Assert.AreEqual(CodeMode.MaxTimeoutSeconds, timeout["maximum"]!.GetValue<double>());
        Assert.IsFalse(timeout.ContainsKey("exclusiveMinimum"));
        Assert.IsFalse(JsonValues.Serialize(body).Contains("hiddenTool", StringComparison.Ordinal));
        CollectionAssert.AreEqual(new[] { "activateSkill", "exec", "reset" }, Names(Body("optional")));
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task ExecRunsBeforeActivationAndNativeActivationDeliversInstructions(bool runVm)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        using var scripts = new PluginScripts();
        var calls = new System.Collections.Concurrent.ConcurrentQueue<string>();
        var events = new List<JsonObject>();
        var workloads = 0;
        var lifecycle = new List<(string Action, string Isolate, string Run, string Context, long Epoch, bool Marked, bool Reuse)>();
        var eligibility = new List<bool>();
        var stagedResults = new Dictionary<string, MemoryStream>(StringComparer.Ordinal);
        HostPort? port = null;
        port = new(item =>
        {
            var kind = item.GetString("kind");
            if (kind == "plugin_isolate_close")
            {
                scripts.Close(item.GetString("isolate"));
                lifecycle.Add(("close", item.GetString("isolate"), "", "", 0, false, false));
                return;
            }
            if (kind == "plugin_script")
            {
                var action = item.GetString("action");
                ScriptProtocolFixtures.InlinePayload(port!, item);
                if (action != "chunk")
                    lifecycle.Add((action, item.GetString("isolate"), item.GetString("run"),
                        item.GetString("run_vm_context"), item["run_vm_epoch"]?.GetValue<long>() ?? 0,
                        item.GetBoolean("run_vm"), action == "start" && JsonValues.ParseObject(item.GetString("payload")).GetBoolean("reuse")));
                var isolate = item.GetString("isolate");
                var result = scripts.Step(item, timeout.Token, port.TakeBinary, (id, bytes) =>
                {
                    if (action == "chunk")
                    {
                        if (!stagedResults.TryGetValue(isolate, out var buffer))
                            stagedResults[isolate] = buffer = new MemoryStream();
                        buffer.Write(bytes, 0, bytes.Length);
                    }
                    port.WriteBinary(id, bytes);
                });
                if (action == "chunk" && result.GetBoolean("chunkDone"))
                {
                    var completed = JsonValues.ParseObject(Encoding.UTF8.GetString(stagedResults[isolate].ToArray()));
                    stagedResults[isolate].SetLength(0);
                    if (completed.GetBoolean("done")) eligibility.Add(completed.GetBoolean("hot_eligible"));
                }
                else if (action != "chunk" && result.GetBoolean("done")) eligibility.Add(result.GetBoolean("hot_eligible"));
                port.Reply(new() { ["id"] = item.GetString("id"), ["result"] = result });
                return;
            }
            if (kind != "http_request") return;
            var body = JsonValues.ParseObject(item.GetString("body"));
            var names = body.GetArray("tools").Select(tool => tool.GetObject("function").GetString("name")).ToArray();
            var messages = body.GetArray("messages");
            var last = messages.LastOrDefault(message => message.GetString("role") == "tool").GetString("content");
            CollectionAssert.AreEqual(new[] { "activateSkill", "exec", "reset" }, names);
            StringAssert.Contains(messages[0].GetString("content"), CodeMode.PromptMarker);
            StringAssert.Contains(messages[0].GetString("content"), CodeMode.GuideUrl);
            JsonObject delta;
            switch (workloads++)
            {
                case 0:
                    StringAssert.Contains(messages[0].GetString("content"), "Use the session memory Library proactively");
                    Assert.IsFalse(ExtensionTestFixtures.OffersInBody(body, "same"));
                    delta = Tool("exec", new() { ["code"] = "return (await api.Skills.listActive()).map(s => s.name);" });
                    break;
                case 1:
                    var active = ((JsonArray)JsonNode.Parse(last)!).Select(x => JsonValues.GetText(x)).ToArray();
                    CollectionAssert.Contains(active, CodeMode.Skill);
                    CollectionAssert.DoesNotContain(active, "Alpha");
                    CollectionAssert.DoesNotContain(active, "Beta");
                    delta = Tool("activateSkill", new() { ["names"] = new JsonArray(
                        ExtensionTestFixtures.FixtureSkillUrl("Alpha"), ExtensionTestFixtures.FixtureSkillUrl("Beta")) });
                    break;
                case 2:
                    var activated = JsonValues.ParseObject(last).GetArray("skills");
                    CollectionAssert.AreEqual(new[] { "Alpha", "Beta" }, activated.Select(skill => skill.GetString("name")).ToArray());
                    foreach (var skill in activated.OfType<JsonObject>())
                    {
                        Assert.IsFalse(skill.ContainsKey("methods") || skill.ContainsKey("instructions") || skill.ContainsKey("tools"));
                        Assert.StartsWith("minirp://assets/", skill.GetObject("documentation").GetString("href"));
                    }
                    Assert.IsFalse(last.Contains("Return your qualified value.", StringComparison.Ordinal));
                    delta = Tool("same", new());
                    break;
                case 3:
                    Assert.IsEmpty(calls);
                    StringAssert.Contains(last, "tool_unavailable");
                    delta = Tool("exec", new() { ["code"] = """
                        const info = await api.Skills.inspect("Alpha");
                        const guide = await api.Skills.inspect("CodeMode");
                        await using db = await api.Library.read(info.documentation);
                        const method = await db.get("actions", "same");
                        const a = (await api.Skills.open('Alpha')).same({input: "a"});
                        const b = (await api.Skills.open('Beta')).same({input: "b"});
                        const values = await Promise.all([a, b]);
                        return { values, guide: guide.tools[0].name, promises: a instanceof Promise && b instanceof Promise,
                          typed: !info.methods && method.signature.includes("Promise<") && method.parameters.required[0] === "input" && method.description === "Return your qualified value.",
                          ambient: [typeof process, typeof require, typeof fetch, typeof activateSkill, typeof skills,
                                    typeof globalThis, typeof Proxy, typeof __minirp, typeof __minirpRuntime] };
                        """ });
                    break;
                default:
                    var result = JsonValues.ParseObject(last);
                    Assert.IsTrue(ExtensionTestFixtures.OffersInBody(body, "same"));
                    Assert.IsTrue(result.GetBoolean("promises"));
                    Assert.IsTrue(result.GetBoolean("typed"));
                    Assert.AreEqual("exec", result.GetString("guide"));
                    Assert.AreEqual("Alpha:a", JsonValues.GetText(result.GetArray("values")[0]));
                    Assert.AreEqual("Beta:b", JsonValues.GetText(result.GetArray("values")[1]));
                    Assert.IsTrue(result.GetArray("ambient").All(x => JsonValues.GetText(x) == "undefined"));
                    delta = new() { ["content"] = "Complete." };
                    break;
            }
            var response = new JsonObject { ["choices"] = new JsonArray(new JsonObject { ["delta"] = delta }) };
            port!.Reply(new()
            {
                ["id"] = item.GetString("id"),
                ["done"] = true,
                ["data"] = "data: " + JsonValues.Serialize(response) + "\n\n"
            });
        }) { SupportsRunVm = runVm };
        AgentSkill Skill(string name) => new(name, "Fixture tool.",
            new(Tools.Define("same", "Return your qualified value.", new()
            {
                ["input"] = Tools.String()
            }, "input")),
            (_, args, _) =>
            {
                calls.Enqueue(name);
                return Task.FromResult<JsonNode?>(JsonValue.Create(name + ":" + args.GetString("input")));
            }, Instructions: $"Use the {name} fixture for its value.");
        var provider = new Provider("fixture", "Fixture", "openai", ProviderEndpoint.Parse("http://fixture.invalid")!, "", "fixture");
        using var session = TestAgentSession.Open("temporary", ":memory:", new ModelClient(port, () => provider), events.Add,
            () => [Skill("Alpha"), Skill("Beta")]);
        var reply = await session.Run("Exercise tools.", "Call both fixtures.", timeout.Token);
        Assert.AreEqual("Complete.", reply.GetString("content"));
        Assert.AreEqual(5, workloads);
        var loads = lifecycle.Where(item => item.Action == "load").ToArray();
        var starts = lifecycle.Where(item => item.Action == "start").ToArray();
        var actions = lifecycle.Where(item => item.Action != "resume").Select(item => item.Action).ToArray();
        Assert.HasCount(2, loads);
        Assert.HasCount(2, starts);
        Assert.HasCount(2, eligibility);
        Assert.AreNotEqual(starts[0].Run, starts[1].Run);
        CollectionAssert.AreEqual(loads.Select(item => item.Run).ToArray(), starts.Select(item => item.Run).ToArray());
        if (runVm)
        {
            // The first snapshot is eligible, but activating new Skills changes the
            // authorized catalog. Its Context must be retired before the next exec.
            Assert.IsTrue(eligibility[0]);
            Assert.IsTrue(lifecycle.Where(item => item.Action != "close").All(item => item.Marked));
            Assert.AreEqual(1, lifecycle.Select(item => item.Isolate).Distinct().Count());
            Assert.AreNotEqual(loads[0].Context, loads[1].Context);
            Assert.IsTrue(WorkspaceIds.IsValid(loads[0].Context) && WorkspaceIds.IsValid(loads[1].Context));
            CollectionAssert.AreEqual(new long[] { 1, 2 }, loads.Select(item => item.Epoch).ToArray());
            CollectionAssert.AreEqual(loads.Select(item => item.Context).ToArray(), starts.Select(item => item.Context).ToArray());
            Assert.IsTrue(starts.All(item => !item.Reuse));
            CollectionAssert.AreEqual(new[]
            {
                "load", "start", "commit", "reset_context", "load", "start",
                eligibility[1] ? "commit" : "reset_context", "close"
            }, actions);
            var reset = lifecycle.First(item => item.Action == "reset_context");
            Assert.AreEqual(loads[0].Context, reset.Context);
            Assert.AreEqual(loads[0].Epoch, reset.Epoch);
        }
        else
        {
            Assert.IsFalse(lifecycle.Any(item => item.Marked || item.Reuse));
            Assert.AreNotEqual(loads[0].Isolate, loads[1].Isolate);
            CollectionAssert.AreEqual(loads.Select(item => item.Isolate).ToArray(), starts.Select(item => item.Isolate).ToArray());
            CollectionAssert.AreEqual(loads.Select(item => item.Isolate).ToArray(),
                lifecycle.Where(item => item.Action == "close").Select(item => item.Isolate).ToArray());
            CollectionAssert.AreEqual(new[] { "load", "start", "close", "load", "start", "close" }, actions);
        }
        CollectionAssert.AreEquivalent(new[] { "Alpha", "Beta" }, calls.ToArray());
        var traces = events.Where(item => item.GetString("kind") == "tool_end" && item.GetString("name") == "same");
        CollectionAssert.AreEquivalent(new[] { "Alpha", "Beta" }, traces.Select(x => x.GetObject(ToolTrace.Source).GetString("skill")).ToArray());
    }

    private static JsonObject Tool(string name, JsonObject arguments) => new()
    {
        ["tool_calls"] = new JsonArray(new JsonObject
        {
            ["id"] = WorkspaceIds.New(),
            ["type"] = "function",
            ["function"] = new JsonObject { ["name"] = name, ["arguments"] = JsonValues.Serialize(arguments) }
        })
    };
}
