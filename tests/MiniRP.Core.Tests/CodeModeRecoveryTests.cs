using System.Text.Json.Nodes;
using MiniRP.Desktop;
using static MiniRP.Core.Tests.ExtensionTestFixtures;

namespace MiniRP.Core.Tests;

[TestClass]
public sealed class CodeModeRecoveryTests
{
    private sealed class Session(Engine engine, PluginScripts scripts)
    {
        private JsonObject request = new();
        public async Task Start(string? text)
        {
            engine.Dispatch(text is null
                ? new() { ["op"] = "resume_run", ["agent"] = "preset", ["preset"] = engine.Workspace.PresetId }
                : new() { ["op"] = "message", ["agent"] = "preset", ["text"] = text });
            request = await NextModel(engine, scripts);
            var tools = JsonValues.ParseObject(request.GetString("body")).GetArray("tools");
            Assert.IsTrue(tools.Any(tool => tool.GetObject("function").GetString("name") == CodeMode.Reset));
        }

        public Task<string> Exec(string code) => Call(CodeMode.Name, new() { ["code"] = code });

        public async Task<string> Call(string name, JsonObject arguments)
        {
            ReplyTool(engine, request, name, arguments);
            request = await NextModel(engine, scripts);
            var history = JsonValues.ParseObject(request.GetString("body")).GetArray("messages");
            return history.Last(item => item.GetString("role") == "tool").GetString("content");
        }

        public async Task<string> Finish()
        {
            Reply(engine, request, "Done.");
            var reply = "";
            await Until(engine, "completed", scripts, item =>
            {
                if (item.GetString("kind") == "reply_end") reply = item.GetString("id");
            });
            return reply;
        }
    }

    [TestMethod]
    [DataRow("healthy")]
    [DataRow("malformed")]
    [DataRow("incompatible")]
    [DataRow("invalid-data")]
    public async Task NativeResetBypassesBrokenSessionAndPreservesCommittedLibraryAndFork(string damage)
    {
        var root = Directory.CreateTempSubdirectory("minirp-recovery-");
        try
        {
            using var scripts = new PluginScripts();
            await using var engine = new Engine(root.FullName);
            Configure(engine);
            var session = new Session(engine, scripts);
            await session.Start("Store an observation.");
            Assert.AreEqual("42", await session.Exec("""
                const marker = 41;
                const increment = () => marker + 1;
                const db = await api.Library.openDB(await api.Storage.getLibrary("memory"));
                try {
                    const tx = db.transaction("notes", "readwrite");
                    await tx.store.put({ content: "Persisted observation" }, "fixture");
                    await tx.done;
                } finally { await db.close(); }
                return increment();
                """));
            Assert.AreEqual("Beacon", await session.Call(CodeMode.Name,
                PresetScript.Edit("doc.subtitle = 'Beacon';", result: "doc.subtitle")));
            Assert.AreEqual("42", await session.Exec("return increment();"));
            using var database = new MemoryDb(SessionFiles.PresetDatabase(SessionFiles.PresetDirectory(root.FullName, engine.Workspace.PresetId)));
            var snapshot = database.Get(CodeMode.SessionKey);
            Assert.IsNotNull(snapshot);
            var fork = Path.Combine(root.FullName, "fork.sqlite");
            database.SnapshotSession(fork);
            if (damage != "healthy")
            {
                var state = JsonValues.ParseObject(snapshot);
                if (damage == "incompatible") state["environmentVersion"] = 999;
                else state["data"] = "AQID";
                var broken = damage == "malformed" ? "{" : state.ToJsonString();
                database.WriteInternal((CodeMode.SessionKey, broken));
                var diagnostic = await session.Exec("return 'must not run';");
                StringAssert.Contains(diagnostic, "diagnostic");
                if (damage == "incompatible")
                {
                    StringAssert.Contains(diagnostic, "invalid_snapshot");
                    StringAssert.Contains(diagnostic, "Do not replay completed actions");
                }
                Assert.AreEqual(broken, database.Get(CodeMode.SessionKey));
            }
            for (var attempt = 0; attempt < 2; attempt++)
            {
                Assert.AreEqual("""{"reset":true}""", await session.Call(CodeMode.Reset, new()));
                Assert.IsNull(database.Get(CodeMode.SessionKey));
            }
            Assert.AreEqual("undefined:undefined:Persisted observation", await session.Exec("""
                const db = await api.Library.openDB(await api.Storage.getLibrary("memory"));
                try {
                    const tx = db.transaction("notes");
                    const row = await tx.store.get("fixture");
                    await tx.done;
                    return typeof marker + ":" + typeof increment + ":" + row.content;
                } finally { await db.close(); }
                """));
            Assert.IsNotNull(database.Get(CodeMode.SessionKey));
            using var other = new MemoryDb(fork);
            Assert.AreEqual(snapshot, other.Get(CodeMode.SessionKey));
            await session.Finish();
            engine.Dispatch(new() { ["op"] = "open_preset", ["preset"] = engine.Workspace.PresetId });
            var reopened = await Until(engine, "preset_opened", scripts);
            Assert.AreEqual("Beacon", reopened.GetObject("config").GetString("subtitle"));
        }
        finally { root.Delete(true); }
    }

    [TestMethod]
    public async Task RestoredSkillMethodLosesAccessOnScopeRevocationWithoutLosingOtherBindings()
    {
        var root = Directory.CreateTempSubdirectory("minirp-scope-");
        try
        {
            using var signer = Certificate();
            using var scripts = new PluginScripts();
            var path = PackService(root.FullName, "observer", signer, "read(): Promise<string>", "read", """
                {"id":"observer","packageName":"test.observer","name":"Observer","apiVersion":2,"entry":"index.js",
                 "actions":{"handlers":{"read":"read"}},
                 "skills":[{"name":"observe","description":"Read a fixture value.","access":{"agents":["preset"]}}]}
                """, """globalThis.handlers = {async read() { return "authorized"; }};""");
            const string skill = "minirp://skills/test.observer/observe";
            string preset;
            await using (var engine = new Engine(root.FullName))
            {
                Configure(engine);
                engine.Dispatch(new() { ["op"] = "plugin_install", ["path"] = path });
                await Until(engine, "plugin", scripts);
                var session = new Session(engine, scripts);
                await session.Start("Remember the observer.");
                preset = engine.Workspace.PresetId;
                await session.Call(AgentSkill.Turn.Activate, new() { ["names"] = new JsonArray(skill) });
                Assert.AreEqual("authorized", await session.Exec("""
                    const observer = (await api.Skills.open("minirp://skills/test.observer/observe")).read;
                    const unaffected = () => 42;
                    return await observer();
                    """));
                await session.Finish();
                engine.Dispatch(new() { ["op"] = "plugin_scope", ["id"] = "observer",
                    ["scope"] = new JsonObject { ["mode"] = "exclude", ["presets"] = new JsonArray(preset) } });
                await Until(engine, "plugins", scripts);
            }
            await using var reopened = new Engine(root.FullName);
            Configure(reopened);
            reopened.Dispatch(new() { ["op"] = "open_preset", ["preset"] = preset });
            await Until(reopened, "preset_opened", scripts);
            var resumed = new Session(reopened, scripts);
            await resumed.Start("Check current permissions.");
            Assert.AreEqual("42:denied", await resumed.Exec("""
                if ((await api.Skills.listActive()).some(s => s.name === "minirp://skills/test.observer/observe")) return "visible";
                if (typeof observer !== "function") return "lost";
                try { return await observer(); } catch { return unaffected() + ":denied"; }
                """));
            await resumed.Finish();
        }
        finally { root.Delete(true); }
    }

    [TestMethod]
    public async Task StoppedSessionRestoresClosuresAcrossRestartAndResetsOnlyTheSelectedReplyBranch()
    {
        var root = Directory.CreateTempSubdirectory("minirp-code-resume-");
        try
        {
            string original;
            using (var scripts = new PluginScripts())
            await using (var before = new Engine(root.FullName))
            {
                Configure(before);
                original = before.Workspace.PresetId;
                before.Dispatch(new() { ["op"] = "open_preset", ["preset"] = original });
                await Until(before, "preset_opened", scripts);
                var session = new Session(before, scripts);
                await session.Start("Remember a running count.");
                Assert.AreEqual("41", await session.Exec("let count = 40; const nextCount = () => ++count; return nextCount();"));
                before.Dispatch(new() { ["op"] = "cancel", ["agent"] = "preset" });
                await Until(before, "cancelled", scripts);
            }

            using var resumedScripts = new PluginScripts();
            await using var after = new Engine(root.FullName);
            Configure(after);
            after.Dispatch(new() { ["op"] = "open_preset", ["preset"] = original });
            await Until(after, "preset_opened", resumedScripts);
            var resumed = new Session(after, resumedScripts);
            await resumed.Start(null);
            Assert.AreEqual("42", await resumed.Exec("return nextCount();"));
            var reply = await resumed.Finish();
            Assert.IsFalse(string.IsNullOrEmpty(reply));

            await resumed.Start("Advance the original.");
            Assert.AreEqual("43", await resumed.Exec("return nextCount();"));
            await resumed.Finish();
            after.Dispatch(new() { ["op"] = "branch", ["agent"] = "preset", ["preset"] = original,
                ["block"] = reply, ["mode"] = "reply" });
            var branch = (await Until(after, "preset_opened", resumedScripts)).GetString("preset");
            Assert.AreNotEqual(original, branch);
            await resumed.Start("Verify the fork.");
            Assert.AreEqual("43", await resumed.Exec("return nextCount();"));
            Assert.AreEqual("""{"reset":true}""", await resumed.Call(CodeMode.Reset, new()));
            Assert.AreEqual("undefined", await resumed.Exec("return typeof nextCount;"));
            await resumed.Finish();

            after.Dispatch(new() { ["op"] = "home", ["preset"] = original });
            await Until(after, "home", resumedScripts);
            after.Dispatch(new() { ["op"] = "open_preset", ["preset"] = original });
            await Until(after, "preset_opened", resumedScripts);
            await resumed.Start("Check the original.");
            Assert.AreEqual("44", await resumed.Exec("return nextCount();"));
            await resumed.Finish();
        }
        finally { root.Delete(true); }
    }

    [TestMethod]
    public async Task InvalidNativeResetArgumentsDoNotClearTheSession()
    {
        var root = Directory.CreateTempSubdirectory("minirp-invalid-reset-");
        try
        {
            using var scripts = new PluginScripts();
            await using var engine = new Engine(root.FullName);
            Configure(engine);
            engine.Dispatch(new() { ["op"] = "message", ["agent"] = "preset", ["text"] = "Preserve this value." });
            ReplyTool(engine, await NextModel(engine, scripts), CodeMode.Name, new() { ["code"] = "const keep = 17; return keep;" });
            var request = await NextModel(engine, scripts);
            using var db = new MemoryDb(SessionFiles.PresetDatabase(SessionFiles.PresetDirectory(root.FullName, engine.Workspace.PresetId)));
            var snapshot = db.Get(CodeMode.SessionKey);
            Assert.IsNotNull(snapshot);
            foreach (var raw in new[] { "{", "null", "[]", """{"scope":"all"}""", """{"bad":1,"bad":2}""" })
            {
                var call = CodeCall(CodeMode.Reset, new());
                call.GetObject("function")["arguments"] = raw;
                var frame = new JsonObject { ["choices"] = new JsonArray(new JsonObject
                    { ["delta"] = new JsonObject { ["tool_calls"] = new JsonArray(call) } }) };
                engine.Dispatch(new() { ["op"] = "io_reply", ["id"] = request.GetString("id"), ["done"] = true,
                    ["data"] = "data: " + JsonValues.Serialize(frame) + "\n\n" });
                request = await NextModel(engine, scripts);
                Assert.AreEqual(snapshot, db.Get(CodeMode.SessionKey));
                var messages = JsonValues.ParseObject(request.GetString("body")).GetArray("messages");
                StringAssert.Contains(messages.Last(item => item.GetString("role") == "tool").GetString("content"), "invalid_arguments");
            }
            ReplyTool(engine, request, CodeMode.Name, new() { ["code"] = "return keep;" });
            request = await NextModel(engine, scripts);
            Assert.AreEqual("17", JsonValues.ParseObject(request.GetString("body")).GetArray("messages")
                .Last(item => item.GetString("role") == "tool").GetString("content"));
            Reply(engine, request, "Done.");
            await Until(engine, "completed", scripts);
        }
        finally { root.Delete(true); }
    }

    [TestMethod]
    public async Task FailedResetDoesNotDiscardTheRecoverableSnapshot()
    {
        var root = Directory.CreateTempSubdirectory("minirp-reset-fault-");
        try
        {
            using var scripts = new PluginScripts();
            await using var engine = new Engine(root.FullName);
            Configure(engine);
            engine.Dispatch(new() { ["op"] = "message", ["agent"] = "preset", ["text"] = "Keep a local value." });
            ReplyTool(engine, await NextModel(engine, scripts), CodeMode.Name, new() { ["code"] = "const keep = 17; return keep;" });
            var request = await NextModel(engine, scripts);
            using var db = new MemoryDb(SessionFiles.PresetDatabase(SessionFiles.PresetDirectory(root.FullName, engine.Workspace.PresetId)));
            var before = db.Get(CodeMode.SessionKey);
            Assert.IsNotNull(before);
            // Fail only this DELETE, allowing the execution journal to record the failure.
            db.Execute($"""
                CREATE TRIGGER fail_reset BEFORE DELETE ON entries WHEN OLD.key = '{CodeMode.SessionKey}'
                BEGIN SELECT RAISE(ABORT, 'fixture reset failure'); END
                """);
            ReplyTool(engine, request, CodeMode.Reset, new());
            var error = await Until(engine, "error", scripts);
            StringAssert.Contains(error.GetString("message"), "fixture reset failure");
            Assert.AreEqual(before, db.Get(CodeMode.SessionKey));
            db.Execute("DROP TRIGGER fail_reset");
        }
        finally { root.Delete(true); }
    }
}
