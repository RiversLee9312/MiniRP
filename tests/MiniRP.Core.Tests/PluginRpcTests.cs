using System.Text.Json.Nodes;
using MiniRP.Desktop;
using static MiniRP.Core.Tests.ExtensionTestFixtures;
using static MiniRP.Core.Tests.SkillContractFixtures;

namespace MiniRP.Core.Tests;

[TestClass]
public sealed partial class PluginRpcTests
{
    [TestMethod]
    public void ManifestRequiresAnUnambiguousClosedObjectForEveryVariant()
    {
        static JsonObject Record(string field, string tag) => new()
        {
            ["type"] = "object", ["additionalProperties"] = false,
            ["properties"] = new JsonObject { [field] = new JsonObject { ["type"] = "string", ["const"] = tag } },
            ["required"] = new JsonArray(field)
        };
        static void Check(JsonObject branch) => PluginRpc.Schema(new JsonObject
        {
            ["type"] = "object", ["oneOf"] = new JsonArray(Record("kind", "ok"), branch)
        }, 0);

        Check(Record("kind", "error"));
        Check(Record("other", "ok"));
        Assert.ThrowsExactly<InvalidDataException>(() => Check(Record("kind", "ok")));
        Assert.ThrowsExactly<InvalidDataException>(() => Check(Record("$minirpBinary", "blob")));
        foreach (var invalid in new JsonObject[]
        {
            new() { ["required"] = new JsonArray() },
            new() { ["required"] = new JsonArray("kind", "kind") },
            new() { ["required"] = new JsonArray("missing") },
            new() { ["additionalProperties"] = true },
            new() { ["unexpected"] = true }
        })
        {
            var branch = Record("kind", "error");
            foreach (var (key, value) in invalid) branch[key] = value?.DeepClone();
            Assert.ThrowsExactly<InvalidDataException>(() => Check(branch));
        }
    }

    [TestMethod]
    public void LegacyToolDeclarationsCannotExposeHandlersToAgents()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            using var signer = Certificate();
            var error = Assert.ThrowsExactly<InvalidDataException>(() => Pack(root.FullName, "legacy", signer, """
                {"id":"legacy","name":"Legacy","packageName":"test.legacy","apiVersion":2,"entry":"index.js",
                 "actions":{"handlers":{"read":"read"}},
                 "skills":[{"name":"Reports","description":"Read reports.","agents":["chat"],
                   "tools":[{"name":"read","description":"Read.","parameters":{"type":"object"},
                   "handler":"minirp://hooks/test.legacy/read"}]}]}
                """, "globalThis.handlers = {read(){}};"));
            StringAssert.Contains(error.Message, "PresetAgent");
        }
        finally { root.Delete(true); }
    }

    [TestMethod]
    public async Task SignedCallersUseTheSameGeneratedContractAsActivatedAgents()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            using var signer = Certificate();
            using var other = Certificate();
            var source = root.CreateSubdirectory("reports").FullName;
            var manifest = JsonValues.ParseObject("""
                {"name":"Report","packageName":"test.report","id":"report","apiVersion":2,"entry":"index.ts",
                "assets":[{"type":"file","id":"docs","accessibility":"public","mimeType":"application/vnd.sqlite3","path":"docs.library"}],
                "skills":[{"type":"asset","href":"minirp://assets/test.report/docs"}]}
                """);
            var metadata = Metadata("Reports", "Generate reports.");
            metadata.Remove("access");
            var pluginOnly = ActionRow("pluginOnly", "Read in plugin code.", "string");
            pluginOnly["availableIn"] = new JsonArray("plugin");
            var codeOnly = ActionRow("codeOnly", "Read in Code Mode.", "string");
            codeOnly["availableIn"] = new JsonArray("codemode");
            var privateHook = HookRow("agentReady", "Notify the Agent.", "number");
            privateHook["availableIn"] = new JsonArray("codemode");
            var pluginHook = HookRow("pluginReady", "Notify the plugin.", "number");
            pluginHook["availableIn"] = new JsonArray("plugin");
            void WriteDocs() => File.WriteAllBytes(Path.Combine(source, "docs.library"), AuthorSkill(metadata,
                [
                    ActionRow("echo", "Echo a line with its caller.", "string", ("line", "string")),
                    ActionRow("wrong", "Reject the wrong fixture.", "boolean"),
                    ActionRow("report", "Report a value.", "Report", ("source", "Source")),
                    ActionRow("inspect", "Inspect a report result.", "Report", ("report", "Report")),
                    pluginOnly, codeOnly
                ], [HookRow("ready", "Updated.", "number"), privateHook, pluginHook],
                [
                    Alias("test.report.Reports.Source", "{string:string}|{blob:Blob}|{asset:AssetURL}|{path:PathURL}"),
                    Alias("test.report.Reports.Report", """{kind:"text", value:string}|{kind:"data", value:Blob}""")
                ]));
            WriteDocs();
            File.WriteAllText(Path.Combine(source, "index.ts"), """
                interface Request { line: string }
                type Source = {string:string}|{blob:Blob}|{asset:AssetURL}|{path:PathURL}
                type Report = {kind:"text", value:string}|{kind:"data", value:Blob}
                globalThis.skills = {Reports: {
                    async pluginOnly() { return "plugin" },
                    async codeOnly() { return "codemode" },
                    async echo(input: Request, api) {
                        const caller = await api.Harness.getCaller();
                        if (arguments.length !== 2 || caller.uuid !== api.Harness.callerUUID ||
                            caller.execution !== api.Harness.callerExecution || caller.uuid === caller.execution ||
                            (await api.Harness.getExecution()).uuid !== api.Harness.selfUUID)
                            throw new Error("Invalid caller identity");
                        if (input.line === "identity") {
                            await Promise.resolve();
                            return JSON.stringify([api.Harness.selfUUID, api.Harness.execution,
                                api.Harness.callerUUID, api.Harness.callerExecution]);
                        }
                        if (caller.kind === "agent") {
                            if (api.library || api.assets || api.skills || api.harness || api.Library.open)
                                throw new Error("Legacy API escaped into the Skill projection");
                            const skill = await api.Skills.inspect({type:'skill',href:'minirp://skills/minirp.api/Ripgrep'});
                            const search = await api.Skills.open(skill.url);
                            const result = await search.search({asset:api.Assets.url("docs"),
                                pattern:"Reports", stores:["metadata"], pointers:["/name"]});
                            if (result.total !== 1 || result.matches[0].pointer !== "/name")
                                throw new Error("Missing authorized Library result");
                            let denied = false;
                            try { await api.Harness.getExecution("00000000-0000-4000-8000-000000000000"); }
                            catch { denied = true; }
                            if (!denied) throw new Error("Leaked unrelated execution");
                        }
                        return caller.name + ":" + input.line;
                    },
                    async report({source: input}: {source: Source}) {
                        if ("blob" in input) return {kind:"data", value:input.blob.slice(0, input.blob.size, input.blob.type)};
                        return {kind:"text",value:input.string ?? input.asset?.href ?? input.path?.href};
                    },
                    async inspect({report: input}: {report: Report}) {
                        return input.value === "invalid" ? {kind:"data", value:"not a blob"} : input;
                    },
                    async wrong() { return "false"; }
                }};
                """);
            var archive = Path.Combine(root.FullName, "reports.plugin");
            WriteManifest(source, manifest.ToJsonString());
            Assert.ThrowsExactly<InvalidDataException>(() => PluginArchive.Pack(source, archive, signer));
            manifest["actions"] = new JsonObject { ["contracts"] = new JsonObject { ["Reports"] = new JsonObject
                { ["access"] = new JsonObject { ["plugins"] = new JsonArray("*") } } } };
            WriteManifest(source, manifest.ToJsonString());
            Assert.ThrowsExactly<InvalidDataException>(() => PluginArchive.Pack(source, archive, signer));
            manifest.Remove("actions");
            manifest.GetArray("skills").Add(manifest.GetArray("skills")[0]!.DeepClone());
            metadata["access"] = JsonValues.ParseObject("""
                {"agents":["chat"],"plugins":["same-signer"]}
                """);
            WriteDocs();
            WriteManifest(source, manifest.ToJsonString());
            Assert.ThrowsExactly<InvalidDataException>(() => PluginArchive.Pack(source, archive, signer));
            manifest.GetArray("skills").RemoveAt(1);
            WriteManifest(source, manifest.ToJsonString());
            PluginArchive.Pack(source, archive, signer);
            using var scripts = new PluginScripts();
            HostPort? port = null;
            port = new(item => Assert.IsTrue(Script(port!, scripts, item)));
            await using var runtime = new PluginRuntime(root.FullName, port, _ => { }, (_, _, _, _, _) => throw new AssertFailedException());
            runtime.Load();
            var installedReports = runtime.Install(archive, false);
            var agentReady = PluginActions.Parse("minirp://hooks/test.report/agent-ready");
            var pluginReady = PluginActions.Parse("minirp://hooks/test.report/plugin-ready");
            Assert.IsNull(FlowOrigin.For(installedReports, agentReady, "plugin"));
            Assert.IsNotNull(FlowOrigin.For(installedReports, agentReady));
            Assert.IsNotNull(FlowOrigin.For(installedReports, pluginReady, "plugin"));
            Assert.IsNull(FlowOrigin.For(installedReports, pluginReady));
            var preset = WorkspaceIds.New();
            AgentSkill.Turn Turn(bool active) => ExtensionTestFixtures.ActivatedTurn(runtime.Skills("chat", new() { ["preset"] = preset, ["agent"] = "chat" }),
                active ? ["minirp://skills/test.report/Reports"] : []);
            var args = new JsonObject { ["line"] = "世界" };
            await Assert.ThrowsExactlyAsync<ToolFailure>(() => Turn(false).Invoke("echo", args, default, "minirp://skills/test.report/Reports"));
            var turn = Turn(true);
            var reference = turn.LibraryReference("minirp://assets/test.report/docs")!;
            var bytes = await LibraryDb.ReadBytes(reference, MessageAttachments.MaxAssetBytes, default);
            using var guide = LibraryDb.ReadImage(bytes);
            guide.BeginSkillReference();
            var method = guide.Get("actions", "echo");
            Assert.IsNull(guide.Get("actions", "pluginOnly"));
            Assert.IsNotNull(guide.Get("actions", "codeOnly"));
            Assert.IsNotNull(guide.Get("hooks", "agentReady"));
            Assert.IsNull(guide.Get("hooks", "pluginReady"));
            guide.Commit();
            Assert.AreEqual("Echo a line with its caller.", method.GetString("desc"));
            Assert.AreEqual("string", method.GetObject("result").GetString("type"));
            Assert.IsFalse(method.GetObject("example").ContainsKey("plugin"));
            await Assert.ThrowsExactlyAsync<ToolFailure>(() => turn.Invoke("pluginOnly", new(), default, "minirp://skills/test.report/Reports"));
            Assert.IsFalse(turn.Prompt.Contains("Echo a line with its caller.", StringComparison.Ordinal));
            Assert.AreEqual("chat:世界", (await turn.Invoke("echo", args, default, "minirp://skills/test.report/Reports"))!.GetValue<string>());
            await Assert.ThrowsExactlyAsync<ToolFailure>(() => turn.Invoke("wrong", new(), default, "minirp://skills/test.report/Reports"));
            await Assert.ThrowsExactlyAsync<ToolFailure>(() => turn.Invoke("echo", new(), default, "minirp://skills/test.report/Reports"));
            foreach (var invalid in new[] { "{}", """{"blob":"not bytes"}""", """{"string":"x","asset":"minirp://assets/test.report/docs"}""",
                """{"asset":"ordinary string"}""", """{"path":"minirp://assets/test.report/docs"}""",
                """{"string":"x","extra":true}""", """{"blob":{"$minirpBinary":"blob","base64":"?","type":"text/plain"}}""" })
                await Assert.ThrowsExactlyAsync<ToolFailure>(() => turn.Invoke("report", new() { ["source"] = JsonValues.ParseObject(invalid) }, default, "minirp://skills/test.report/Reports"));
            foreach (var invalid in new[] { """{"kind":"missing","value":"x"}""", """{"kind":"text","value":9}""",
                """{"kind":"data","value":"x"}""", """{"kind":"text","value":"invalid"}""" })
                await Assert.ThrowsExactlyAsync<ToolFailure>(() => turn.Invoke("inspect", new() { ["report"] = JsonValues.ParseObject(invalid) }, default, "minirp://skills/test.report/Reports"));
            var binary = await CodeMode.Run(port, """
                const skill = await api.Skills.inspect({type:'skill',href:'minirp://skills/test.report/Reports'});
                const reports = await api.Skills.open(skill.url);
                if (reports !== await api.Skills.open("Reports") || reports.pluginOnly || skill.actions.pluginOnly ||
                    reports.pluginReady || !reports.agentReady || await reports.codeOnly() !== "codemode" || api.Actions || skill.service)
                    throw new Error("Incorrect Code Mode projection");
                const source = new Blob([new Uint8Array([0,128,255])], { type: "application/octet-stream" });
                const output = await reports.inspect({report: await reports.report({source:{blob:source}})});
                return (await output.value.bytes()).toBase64();
                """, turn.CodeSkills(), (skill, method, input, _, token) =>
                    turn.Invoke(method, input, token, skill), default, turn);
            Assert.AreEqual("AID/", binary!.GetValue<string>());

            foreach (var (id, cert) in new[] { ("allowed", signer), ("denied", other) })
            {
                var client = Pack(root.FullName, id, cert, $$$$"""
                    {"name":"Caller","packageName":"test.{{{{id}}}}","id":"{{{{id}}}}","apiVersion":2,"entry":"index.js",
                     "actions":{"handlers":{"call":"call"}},
                     "assets":[{"type":"dynamic","id":"out","handler":"minirp://hooks/test.{{{{id}}}}/call",
                       "mimeType":"text/plain","accessibility":"public"}]}
                    """, """
                    globalThis.handlers = { async call(_, api) {
                        const url = parseURL("minirp://skills/test.report/Reports", "skill");
                        const guideUrl = parseURL("minirp://assets/test.report/docs", "asset");
                        const allowed = api.environment.caller === "allowed";
                        if (allowed) {
                            await using guide = await api.Library.read(guideUrl);
                            const [root] = await Selector.where(Selector.key().eq("root")).select(guide.tables.metadata).result();
                            if (root.summary !== "Generate reports." || (await Selector.where(Selector.key().eq("codeOnly")).select(guide.tables.actions).result())[0] ||
                                (await Selector.where(Selector.key().eq("agentReady")).select(guide.tables.hooks).result())[0] || !((await Selector.where(Selector.key().eq("pluginReady")).select(guide.tables.hooks).result())[0]) ||
                                !((await Selector.where(Selector.key().eq("pluginOnly")).select(guide.tables.actions).result())[0]))
                                throw new Error("Incorrect plugin Skill documentation");
                            await guide.finish();
                            let refused = false;
                            try { await using edit = await api.Library.modify(guideUrl); }
                            catch { refused = true; }
                            if (!refused) throw new Error("Writable signed guide");
                        } else {
                            for (const open of [() => api.Library.read(guideUrl), () => api.Assets.open(guideUrl)]) {
                                let refused = false;
                                try { await open(); } catch (error) { refused = error.message.includes("unavailable"); }
                                if (!refused) throw new Error("Unauthorized access to the signed guide");
                            }
                        }
                        const visible = (await api.Skills.list()).find(s => s.url.href === url.href);
                        if (Boolean(visible) !== allowed) throw new Error("Discovery policy mismatch.");
                        try {
                            const dynamic = await api.Skills.open(url);
                            const generated = await api.Skills.open("Reports");
                            if (api.Actions || visible.service || dynamic !== generated || dynamic !== api[visible.name] ||
                                dynamic.codeOnly || dynamic.agentReady || !dynamic.pluginReady || await generated.pluginOnly() !== "plugin")
                                throw new Error("Dynamic Skill paths returned different clients");
                            for (const skill of await api.Skills.listActive()) {
                                if (!skill.url.href.startsWith("minirp://skills/minirp.api/")) continue;
                                const contract = await api.Skills.inspect(skill.url);
                                const native = await api.Skills.open(skill.url);
                                if (native !== api[skill.name] || native !== await api.Skills.open(skill.name) || contract.service)
                                    throw new Error("Different host client: " + skill.name);
                                const members = [...Object.keys(contract.actions), ...Object.keys(contract.hooks), ...Object.keys(contract.properties ?? {})].sort();
                                if (members.join() !== Object.keys(native).sort().join()) throw new Error("Different host members: " + skill.name);
                            }
                            const data = await generated.report({source:{blob:new Blob(["é"], {type:"text/plain"})}});
                            if (data.kind !== "data" || data.value.type !== "text/plain" || await data.value.text() !== "é")
                                throw new Error("Binary variant did not round-trip");
                            const text = await dynamic.inspect({report:await generated.report({source:{string:"ordinary"}})});
                            if (text.kind !== "text" || text.value !== "ordinary") throw new Error("Wrong text variant");
                            for (const input of [{}, {string:"a",path:"minirp://files/x"}]) {
                                let rejected = false;
                                try { await generated.report({source:input}); } catch { rejected = true; }
                                if (!rejected) throw new Error("Ambiguous variant accepted");
                            }
                            if (typeof dynamic.ready.current !== "function" ||
                                typeof generated.ready.next !== "function") throw new Error("Missing Hook");
                            const pair = await Promise.all([dynamic.echo({line:"identity"}), generated.echo({line:"identity"})]);
                            const [a,b] = pair.map(JSON.parse);
                            if (a[0] !== b[0] || a[1] === b[1] || a[0] === api.Harness.selfUUID ||
                                [a,b].some(row => row[2] !== api.Harness.selfUUID || row[3] !== api.Harness.execution ||
                                    row.some(id => !/^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/.test(id))))
                                throw new Error("Invocation context crossed a concurrent call");
                            return api.Text.encode(JSON.stringify([await dynamic.echo({line:"a"}), await generated.echo({line:"b"})]));
                        } catch (e) { return api.Text.encode(e.message); }
                    }};
                    """);
                var plugin = runtime.Install(client, false);
                var asset = runtime.OpenAgentAsset($"minirp://assets/test.{id}/out", plugin.PackageName, plugin.Signer,
                    new() { ["preset"] = preset, ["caller"] = id });
                await using var stream = new AssetStream(asset, default);
                using var reader = new StreamReader(stream);
                var result = await reader.ReadToEndAsync();
                if (id == "allowed") Assert.AreEqual("[\"test.allowed:a\",\"test.allowed:b\"]", result);
                else StringAssert.Contains(result, "unavailable");
            }
            runtime.SetScope("report", PluginScope.Include(WorkspaceIds.New()));
            await Assert.ThrowsExactlyAsync<ToolFailure>(() => turn.Invoke("echo", args, default, "minirp://skills/test.report/Reports"));
            Assert.ThrowsExactly<UnauthorizedAccessException>(() => reference.Authorize!());
        }
        finally { root.Delete(true); }
    }
}
