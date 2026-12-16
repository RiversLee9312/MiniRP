using System.Text.Json.Nodes;
using MiniRP.Desktop;

namespace MiniRP.Core.Tests;

[TestClass]
public sealed class CodeModeIdbProbeTests
{
    [TestMethod]
    public async Task RealPresetAgentWritesAndReadsSessionMemory()
    {
        var root = ExtensionTestFixtures.NewRoot();
        await using var engine = new Engine(root);
        using var scripts = new PluginScripts();
        ExtensionTestFixtures.Configure(engine);
        engine.Dispatch(new() { ["op"] = "message", ["agent"] = "preset", ["text"] = "Remember a fixture." });
        var request = await ExtensionTestFixtures.NextModel(engine, scripts);
        ExtensionTestFixtures.ReplyTool(engine, request, CodeMode.Name, new() { ["code"] = """
            const url = await api.Storage.getLibrary("memory");
            const db = await api.Library.openDB(url);
            const write = db.transaction("notes", "readwrite");
            await write.store.put({content:"fixture memory"}, "fixture"); await write.done;
            const read = db.transaction("notes"); const note = await read.store.get("fixture");
            await read.done; await db.close();
            const found = await api.Ripgrep.search({asset:url, pattern:"fixture memory"});
            return note.content + ":" + found.total;
            """ });
        request = await ExtensionTestFixtures.NextModel(engine, scripts);
        var history = JsonValues.ParseObject(request.GetString("body")).GetArray("messages");
        Assert.AreEqual("fixture memory:1", history.Last(item => item.GetString("role") == "tool").GetString("content"));
        ExtensionTestFixtures.Reply(engine, request, "Remembered.");
        await ExtensionTestFixtures.Until(engine, "completed", scripts);
    }

    [TestMethod]
    public async Task RealPresetAgentUsesAuthorizedKnowledgeLibrary()
    {
        var root = ExtensionTestFixtures.NewRoot();
        await using var engine = new Engine(root);
        using var scripts = new PluginScripts();
        ExtensionTestFixtures.Configure(engine);
        engine.Dispatch(new() { ["op"] = "message", ["agent"] = "preset", ["text"] = "Inspect knowledge." });
        var request = await ExtensionTestFixtures.NextModel(engine, scripts);
        ExtensionTestFixtures.ReplyTool(engine, request, CodeMode.Name, new() { ["code"] = """
            const url = await api.Storage.getLibrary("knowledge");
            const db = await api.Library.openDB(url);
            const tx = db.transaction("entries");
            const count = await tx.store.count();
            await tx.done; await db.close();
            return count;
            """ });
        request = await ExtensionTestFixtures.NextModel(engine, scripts);
        var history = JsonValues.ParseObject(request.GetString("body")).GetArray("messages");
        Assert.AreEqual("0", history.Last(item => item.GetString("role") == "tool").GetString("content"));
        ExtensionTestFixtures.ReplyTool(engine, request, CodeMode.Name, new() { ["code"] = """
            const db = await api.Library.openDB(await api.Storage.getLibrary("knowledge"));
            try {
                const tx = db.transaction("entries", "readwrite");
                await tx.store.put({category:"Locations", title:"Harbor handbook",
                    body:"A dated sighting on the harbor pier.\n".repeat(150) + "The fixture bell rings at low tide."},
                    "10aa1111-1111-4111-8111-111111111111");
                await tx.done;
                return true;
            } finally { await db.close(); }
            """ });
        request = await ExtensionTestFixtures.NextModel(engine, scripts);
        history = JsonValues.ParseObject(request.GetString("body")).GetArray("messages");
        Assert.AreEqual("true", history.Last(item => item.GetString("role") == "tool").GetString("content"));
        ExtensionTestFixtures.ReplyTool(engine, request, CodeMode.Name, new() { ["code"] = """
            const url = await api.Storage.getLibrary("knowledge");
            const db = await api.Library.openDB(url);
            try {
                const tx = db.transaction("entries");
                const entry = await tx.store.get("10aa1111-1111-4111-8111-111111111111");
                await tx.done;
                if (entry.category !== "Locations" || !entry.body.includes("The fixture bell rings at low tide.")) throw Error("Missing entry");
            } finally { await db.close(); }
            return (await api.Ripgrep.search({asset:url, pattern:"The fixture bell rings at low tide."})).total;
            """ });
        request = await ExtensionTestFixtures.NextModel(engine, scripts);
        history = JsonValues.ParseObject(request.GetString("body")).GetArray("messages");
        Assert.AreEqual("1", history.Last(item => item.GetString("role") == "tool").GetString("content"));
        ExtensionTestFixtures.Reply(engine, request, "Knowledge checked.");
        await ExtensionTestFixtures.Until(engine, "completed", scripts);
    }

    [TestMethod]
    public async Task RealPresetAgentWritesAndReopensValidatedLibrary()
    {
        var root = ExtensionTestFixtures.NewRoot();
        await using var engine = new Engine(root);
        using var scripts = new PluginScripts();
        ExtensionTestFixtures.Configure(engine);
        engine.Dispatch(new() { ["op"] = "message", ["agent"] = "preset", ["text"] = "Set the subtitle." });
        var request = await ExtensionTestFixtures.NextModel(engine, scripts);
        ExtensionTestFixtures.ReplyTool(engine, request, CodeMode.Name, new() { ["code"] = """
            const container = await api.Storage.getContainer("preset");
            const file = await api.ContainerFS.getFile(container, "preset.library");
            const asset = await api.ContainerFS.open(file, ["read","write"]);
            const db = await api.Library.openDB(asset);
            const tx = db.transaction("preset", "readwrite");
            const doc = await tx.store.get("root");
            doc.subtitle = "A fixture subtitle";
            await tx.store.put(doc, "root");
            await tx.done; await db.close();
            const reopened = await api.Library.openDB(asset);
            const result = await reopened.get("preset", "root");
            await reopened.close();
            await api.ContainerFS.close(asset);
            return result.subtitle;
            """ });
        request = await ExtensionTestFixtures.NextModel(engine, scripts);
        var history = JsonValues.ParseObject(request.GetString("body")).GetArray("messages");
        var result = history.Last(item => item.GetString("role") == "tool").GetString("content");
        Assert.AreEqual("A fixture subtitle", result);
        ExtensionTestFixtures.Reply(engine, request, "Subtitle updated.");
        await ExtensionTestFixtures.Until(engine, "completed", scripts);
    }

    [TestMethod]
    public async Task RealPresetAgentReadsAuthorizedSkillLibraryThroughIdb()
    {
        var root = ExtensionTestFixtures.NewRoot();
        await using var engine = new Engine(root);
        using var scripts = new PluginScripts();
        ExtensionTestFixtures.Configure(engine);
        engine.Dispatch(new() { ["op"] = "message", ["agent"] = "preset", ["text"] = "Inspect the editing guide." });
        var request = await ExtensionTestFixtures.NextModel(engine, scripts);
        ExtensionTestFixtures.ReplyTool(engine, request, CodeMode.Name, new() { ["code"] = """
            const guide = await api.Skills.inspect("preset-editing");
            const db = await api.Library.openDB(guide.documentation);
            const guideDoc = await db.get("documentation", "root");
            await db.close();
            return guideDoc.instructions;
            """ });
        request = await ExtensionTestFixtures.NextModel(engine, scripts);
        var history = JsonValues.ParseObject(request.GetString("body")).GetArray("messages");
        var result = history.Last(item => item.GetString("role") == "tool").GetString("content");
        StringAssert.Contains(result, "api.Storage.getContainer");
        var example = result.Split("```js", StringSplitOptions.None)[1].Split("```", StringSplitOptions.None)[0];
        foreach (var code in new[] { example, """return await editPresetFile("templates/chat.library", "template")""" })
        {
            ExtensionTestFixtures.ReplyTool(engine, request, CodeMode.Name, new() { ["code"] = code });
            request = await ExtensionTestFixtures.NextModel(engine, scripts);
            var messages = JsonValues.ParseObject(request.GetString("body")).GetArray("messages");
            var output = JsonValues.ParseObject(messages.Last(item => item.GetString("role") == "tool").GetString("content"));
            Assert.IsFalse(output.ContainsKey("error"), output.GetString("error"));
            Assert.IsTrue(output.ContainsKey("name"));
        }
        ExtensionTestFixtures.Reply(engine, request, "Guide checked.");
        await ExtensionTestFixtures.Until(engine, "completed", scripts);
    }

    [TestMethod]
    public async Task SingleStoreShortcutsSettleBeforeTheNextOperation()
    {
        using var scripts = new PluginScripts();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        HostPort? port = null;
        port = new(item => Assert.IsTrue(ExtensionTestFixtures.Script(port!, scripts, item, timeout.Token)));
        var image = LibraryDb.Document("notes", new() { ["value"] = "initial" });
        using var bridge = new AgentLibraryBridge((_, _) => Task.FromResult(LibraryProjectionFixture.Open(() => image, next => image = next)));
        var result = await CodeMode.Run(port, """
            const db = await api.Library.openDB("fixture");
            await db.add("notes", "first", "extra");
            let rejected = false;
            try { await db.add("notes", "duplicate", "extra"); }
            catch { rejected = true; }
            if (!rejected || await db.get("notes", "extra") !== "first") throw new Error("Duplicate key changed data");
            await db.delete("notes", "extra");
            if (await db.count("notes") !== 1) throw new Error("Delete did not commit");
            await db.clear("notes");
            await db.put("notes", {value:"last"}, "root");
            const records = await db.getAll("notes");
            const key = await db.getKey("notes", "root");
            await db.close();
            return key + ":" + records[0].value;
            """, new(), (skill, name, args, _, ct) => name == "tick"
                ? Task.FromResult<JsonNode?>(null) : bridge.Call(name, args, ct), timeout.Token);
        Assert.AreEqual("root:last", result!.GetValue<string>());
        Assert.AreEqual("last", LibraryDb.ReadDocument("notes", image).GetString("value"));
    }

    [TestMethod]
    public async Task GuestRunsRealSqliteTransactionAndAutoCommits()
    {
        using var scripts = new PluginScripts();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        HostPort? port = null;
        port = new(item => Assert.IsTrue(ExtensionTestFixtures.Script(port!, scripts, item, timeout.Token)));
        byte[] image = LibraryDb.Document("notes", new() { ["value"] = "before" });
        using var bridge = new AgentLibraryBridge((_, _) => Task.FromResult(LibraryProjectionFixture.Open(() => image, next => image = next)));
        var result = await CodeMode.Run(port, """
            const db = await api.Library.openDB("fixture");
            const tx = db.transaction("notes", "readwrite");
            const previous = await tx.store.get("root");
            await tx.store.put({value:previous.value + " after"}, "root");
            await tx.done;
            await db.close();
            return "done";
            """, new JsonObject(), async (skill, name, args, _, ct) =>
            {
                Assert.AreEqual("Library", skill);
                return name == "tick" ? null : await bridge.Call(name, args, ct);
            }, timeout.Token);
        Assert.AreEqual("done", result!.GetValue<string>());
        Assert.AreEqual("before after", LibraryDb.ReadDocument("notes", image).GetString("value"));
    }

    [TestMethod]
    public async Task GuestFailureDoesNotDiscardCompletedWrite()
    {
        using var scripts = new PluginScripts();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        HostPort? port = null;
        port = new(item => Assert.IsTrue(ExtensionTestFixtures.Script(port!, scripts, item, timeout.Token)));
        byte[] image = LibraryDb.Document("notes", new() { ["value"] = "before" });
        using var bridge = new AgentLibraryBridge((_, _) => Task.FromResult(LibraryProjectionFixture.Open(() => image, next => image = next)));
        await Assert.ThrowsAsync<Exception>(() => CodeMode.Run(port, """
            const db = await api.Library.openDB("fixture");
            const tx = db.transaction("notes", "readwrite");
            await tx.store.put({value:"after"}, "root");
            throw new Error("Fixture failure");
            """, new JsonObject(), async (_, name, args, _, ct) =>
                name == "tick" ? null : await bridge.Call(name, args, ct), timeout.Token, settleLibraries: bridge.Complete));
        Assert.AreEqual("after", LibraryDb.ReadDocument("notes", image).GetString("value"));
    }

    [TestMethod]
    public async Task CancellationBetweenWriteAndGuestReceiptAbortsOnlyTheOpenTransaction()
    {
        using var scripts = new PluginScripts();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        HostPort? port = null;
        port = new(item => Assert.IsTrue(ExtensionTestFixtures.Script(port!, scripts, item, timeout.Token)));
        var image = LibraryDb.Document("notes", new() { ["value"] = "original" });
        var writes = 0;
        using (var bridge = new AgentLibraryBridge((_, _) => Task.FromResult(LibraryProjectionFixture.Open(() => image, next => image = next))))
        {
            await Assert.ThrowsAsync<OperationCanceledException>(() => CodeMode.Run(port, """
                const db = await api.Library.openDB("fixture");
                const first = db.transaction("notes", "readwrite");
                await first.store.put({value:"committed"}, "root");
                await first.done;
                const second = db.transaction("notes", "readwrite");
                await second.store.put({value:"unacknowledged"}, "root");
                await second.done;
                """, new JsonObject(), async (_, name, args, _, ct) =>
                {
                    if (name == "tick") return null;
                    var result = await bridge.Call(name, args, ct);
                    if (name == "put" && ++writes == 2) timeout.Cancel();
                    return result;
                }, timeout.Token, settleLibraries: bridge.Complete));
        }
        Assert.AreEqual(2, writes);
        Assert.AreEqual("committed", LibraryDb.ReadDocument("notes", image).GetString("value"));
    }

    [TestMethod]
    public async Task GuestAbortBeforeFailureDoesNotCommit()
    {
        using var scripts = new PluginScripts();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        HostPort? port = null;
        port = new(item => Assert.IsTrue(ExtensionTestFixtures.Script(port!, scripts, item, timeout.Token)));
        byte[] image = LibraryDb.Document("notes", new() { ["value"] = "before" });
        using var bridge = new AgentLibraryBridge((_, _) => Task.FromResult(LibraryProjectionFixture.Open(() => image, next => image = next)));
        await Assert.ThrowsAsync<Exception>(() => CodeMode.Run(port, """
            const db = await api.Library.openDB("fixture");
            const tx = db.transaction("notes", "readwrite");
            await tx.store.put({value:"after"}, "root");
            tx.abort();
            throw new Error("Fixture failure");
            """, new JsonObject(), async (_, name, args, _, ct) =>
                name == "tick" ? null : await bridge.Call(name, args, ct), timeout.Token, settleLibraries: bridge.Complete));
        Assert.AreEqual("before", LibraryDb.ReadDocument("notes", image).GetString("value"));
    }

    [TestMethod]
    public async Task AsyncIteratorsSurviveHostCalls()
    {
        using var scripts = new PluginScripts();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        HostPort? port = null;
        port = new(item => Assert.IsTrue(ExtensionTestFixtures.Script(port!, scripts, item, timeout.Token)));
        var methods = new JsonObject { ["fixture"] = new JsonObject { ["tools"] = new JsonArray(new JsonObject { ["name"] = "next" }) } };
        var result = await CodeMode.Run(port, """
            async function* iterate() { yield await (await api.Skills.open('fixture')).next({n:1}); yield await (await api.Skills.open('fixture')).next({n:2}); }
            const seen = []; for await (const n of iterate()) seen.push(n); return seen;
            """, methods, (_, _, args, _, _) => Task.FromResult<JsonNode?>(args["n"]?.DeepClone()), timeout.Token);
        Assert.AreEqual("[1,2]", result!.ToJsonString());
    }
}
