using System.Text.Json.Nodes;
using MiniRP.Core;
using MiniRP.Desktop;
using static MiniRP.Core.Tests.ExtensionTestFixtures;

namespace MiniRP.Core.Tests;

[TestClass]
public sealed class AgentDataLibraryTests
{
    private static JsonObject Edit(string store, AgentLibraryBridge.Resource resource, Action<JsonObject>? edit = null)
    {
        Assert.IsEmpty(resource.Image);
        using var db = resource.Open();
        db.Begin([store], "readonly");
        var document = db.Get(store, "root")!.AsObject();
        db.Commit();
        edit?.Invoke(document);
        return document;
    }

    private static async Task Apply(string store, AgentLibraryBridge.Resource resource, JsonObject document, bool dryRun)
    {
        using var db = resource.Open();
        db.Begin([store], "readwrite");
        db.Put(store, "root", document);
        db.Commit();
        await resource.PublishProjection!(db, dryRun, default);
    }

    [TestMethod]
    public async Task WorldLibraryPersistsValidChangesAndRejectsStaleAndProtectedFields()
    {
        var root = NewRoot(); var world = new Workspace(root); world.Select(world.InitialPreset().Id, null);
        var skill = new WorldStateSkill(world, null).Create();
        var first = (await skill.DataLibrary!("world", new(), default))!;
        var stale = (await skill.DataLibrary!("world", new(), default))!;
        var updated = Edit("world", first, doc => doc["phase"] = "Changed phase");
        await Apply("world", first, updated, true);
        Assert.AreNotEqual("Changed phase", world.State.GetString("phase"));
        await Apply("world", first, updated, false);
        Assert.AreEqual("Changed phase", world.State.GetString("phase"));
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => Apply("world", stale, Edit("world", stale, doc => doc["phase"] = "Stale"), false));
        var fresh = (await skill.DataLibrary!("world", new(), default))!;
        await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(() => Apply("world", fresh, Edit("world", fresh, doc => doc["date_mode"] = "malicious"), false));
    }

    [TestMethod]
    public async Task FactsProjectionNormalizesInPlaceAndRejectsAStaleWriter()
    {
        var world = new Workspace(NewRoot());
        world.Select(world.InitialPreset().Id, null);
        var skill = new WorldStateSkill(world, null);
        var current = skill.FactsLibrary(new(), default);
        var stale = skill.FactsLibrary(new(), default);
        var id = WorkspaceIds.New();
        using var db = current.Open();
        using var other = stale.Open();
        static void Put(LibraryDb db, string key, string body)
        {
            db.Begin(["facts"], "readwrite");
            db.Put("facts", key, new JsonObject { ["title"] = "  Fixture  ", ["body"] = body });
            db.Commit();
        }
        Put(db, id, "  First  ");
        await current.PublishProjection!(db, false, default);
        db.Begin(["facts"], "readonly");
        var record = db.Get("facts", id);
        db.Commit();
        Assert.AreEqual("First", record.GetString("body"));
        Assert.AreEqual("Fixture", record.GetString("title"));
        Assert.AreEqual("World facts", record.GetString("category"));
        Put(db, id, "Second");
        await current.PublishProjection!(db, false, default);
        Put(other, id, "Stale");
        await Assert.ThrowsExactlyAsync<IOException>(() => stale.PublishProjection!(other, false, default));
        Assert.AreEqual("Second", new RoomFacts(world.State).Entries().Single(entry => entry.Url.EndsWith(id)).Body);
    }

    [TestMethod]
    public async Task EnvAgentEditsWorldThroughCodeModeLibrary()
    {
        var root = NewRoot();
        await using var engine = new Engine(root);
        using var scripts = new PluginScripts();
        Configure(engine);
        engine.Dispatch(new() { ["op"] = "select_chat", ["preset"] = engine.Workspace.PresetId });
        await Until(engine, "loaded", scripts);
        engine.Dispatch(new() { ["op"] = "message", ["agent"] = "env", ["text"] = "Update the current phase." });
        var request = await NextModel(engine, scripts);
        ReplyTool(engine, request, "exec", new() { ["code"] = """
            const url = await api.Storage.getLibrary("world");
            const db = await api.Library.openDB(url);
            const tx = db.transaction("world", "readwrite");
            const world = await tx.store.get("root"); world.phase = "Library phase";
            await tx.store.put(world, "root"); await tx.done; await db.close();
            const hits = await api.Ripgrep.search({asset:url, pattern:"Library phase", stores:["world"]});
            if (hits.total !== 1) throw new Error("World Library search failed.");
            const edit = {store:"world", key:"root", pointer:"/phase", find:"Library phase", replace:"Committed phase"};
            const dry = await api.Ripgrep.replace({asset:url, edits:[edit], dryRun:true});
            if (dry.changes !== 1) throw new Error("Dry run failed.");
            if ((await api.Ripgrep.search({asset:url,pattern:"Library phase"})).total !== 1)
                throw new Error("Dry run changed the world.");
            let rejected = false;
            try { await api.Ripgrep.replace({asset:url, dryRun:true, edits:[{store:"world",key:"root",pointer:"/date_mode",find:world.date_mode,replace:"invalid"}]}); }
            catch { rejected = true; }
            if (!rejected) throw new Error("Protected dry run was accepted.");
            await api.Ripgrep.replace({asset:url, edits:[edit]});
            const chatUrl = await api.Storage.getLibrary("chats");
            const chatDb = await api.Library.openDB(chatUrl); const chatTx = chatDb.transaction("chats");
            const chats = await chatTx.store.get("root"); await chatTx.done; await chatDb.close();
            let readOnly = false;
            try { await api.Ripgrep.replace({asset:chatUrl,dryRun:true,edits:[{store:"chats",key:"root",pointer:"/chats/0/name",find:chats.chats[0].name,replace:"unauthorized"}]}); }
            catch { readOnly = true; }
            if (!readOnly) throw new Error("Read-only chats accepted a replacement.");
            return {saved:true};
            """ });
        var next = await NextModel(engine, scripts);
        StringAssert.Contains(next.GetString("body"), "saved");
        Reply(engine, next, "Phase updated.");
        await Until(engine, "completed", scripts);
        Assert.AreEqual("Committed phase", engine.Workspace.State.GetString("phase"));
    }

    [TestMethod]
    public async Task EnvAgentRipgrepDryRunValidatesChatMembershipWithoutChangingIt()
    {
        var root = NewRoot(); var preset = WriteEnsemblePreset(root);
        await using var engine = new Engine(root, seedDefaultPreset: false);
        using var scripts = new PluginScripts(); Configure(engine);
        engine.Dispatch(new() { ["op"] = "select_chat", ["preset"] = preset });
        var loaded = await Until(engine, "loaded", scripts);
        var lab = loaded.GetArray("ensemble_chats").Single(item => item.GetString("name") == "Lab").GetString("id");
        engine.Dispatch(new() { ["op"] = "message", ["agent"] = "env", ["text"] = "Change the lab membership." });
        var request = await NextModel(engine, scripts, includeBackground: item => HasSkill(item, "world-state"));
        ReplyTool(engine, request, "exec", new() { ["code"] = $$$"""
            const url = await api.Storage.getLibrary("chats");
            const db = await api.Library.openDB(url); const tx = db.transaction("chats");
            const root = await tx.store.get("root"); await tx.done; await db.close();
            const index = root.directory.chats.findIndex(c => c.id === {{{JsonValues.Serialize(JsonValue.Create(lab))}}});
            const member = root.directory.chats[index].members.indexOf("bryn");
            const edit = {store:"chats",key:"root",pointer:`/directory/chats/${index}/members/${member}`,find:"bryn",replace:"ada"};
            if ((await api.Ripgrep.replace({asset:url, edits:[edit], dryRun:true})).changes !== 1) throw new Error("Dry run failed.");
            let rejected = false;
            try { await api.Ripgrep.replace({asset:url,dryRun:true,edits:[{...edit,replace:"unknown"}]}); } catch { rejected = true; }
            if (!rejected) throw new Error("Invalid membership accepted.");
            await api.Ripgrep.replace({asset:url, edits:[edit]}); return {saved:true};
            """ });
        var next = await NextModel(engine, scripts, includeBackground: item => HasSkill(item, "world-state"));
        StringAssert.Contains(next.GetString("body"), "saved"); Reply(engine, next, "Membership updated.");
        await Until(engine, "completed", scripts);
        var members = engine.Workspace.Chat.GetObject("ensemble").GetArray("chats")
            .Single(item => item.GetString("id") == lab)!.GetObject("members");
        Assert.IsTrue(members.ContainsKey("ada")); Assert.IsFalse(members.ContainsKey("bryn"));
    }

    [TestMethod]
    public async Task HistoryHandlesStayOnTheirOriginalChatAndNeverReadHistoryDuringAuthorization()
    {
        var original = WorkspaceIds.New();
        var scene = original;
        var other = WorkspaceIds.New();
        var historyReads = 0;
        var visibleFrom = 3;
        var scope = new JsonObject { ["history"] = true };
        JsonNode Project(ChatProjection view, JsonObject args, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (view == ChatProjection.Chats)
                return new JsonArray(new JsonObject { ["id"] = original }, new JsonObject { ["id"] = other });
            Assert.AreEqual(ChatProjection.History, view);
            historyReads++;
            return new JsonObject { ["chat"] = args.GetString("chat") };
        }

        var handle = (await ChatDataLibrary.Open("chats", scope, false, new object(), Project, default,
            includeParticipation: false, historyStart: id => id == original ? visibleFrom : 3, defaultChat: () => scene))!;
        Assert.IsFalse(scope.ContainsKey("chat"));
        scene = other;
        for (var i = 0; i < 100; i++) handle.Authorize!(false);
        Assert.AreEqual(1, historyReads);
        Assert.ThrowsExactly<UnauthorizedAccessException>(() => handle.Authorize!(true));
        Assert.AreEqual(original, Edit("chats", handle).GetObject("history").GetString("chat"));
        visibleFrom++;
        Assert.ThrowsExactly<UnauthorizedAccessException>(() => handle.Authorize!(false));
        Assert.ThrowsExactly<UnauthorizedAccessException>(() => handle.Open());
        Assert.AreEqual(1, historyReads);
    }

    [TestMethod]
    public async Task ChatLibraryHonorsMembershipAndCommitsOneValidatedManagementEdit()
    {
        var root = NewRoot(); var preset = WriteEnsemblePreset(root);
        var world = new Workspace(root, seedDefaultPreset: false); world.Select(preset, null);
        var room = new EnsembleConversation(world);
        var bridge = room.List().Single(chat => chat.GetString("name") == "Bridge").GetString("id");
        var lab = room.List().Single(chat => chat.GetString("name") == "Lab").GetString("id");
        var member = room.CharacterSkill("ada", bridge, (_, _) => { }, (_, _, _) => new());
        var accessible = await member.DataLibrary!("chats", new() { ["chat"] = bridge, ["limit"] = 2 }, default);
        Assert.IsNotNull(accessible);
        await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(() => member.DataLibrary!("chats", new() { ["chat"] = lab }, default));
        var management = room.WorldSkill((_, _) => { }, _ => { });
        var resource = (await management.DataLibrary!("chats", new(), default))!;
        var changed = Edit("chats", resource, doc =>
        {
            var chats = doc.GetObject("directory").GetArray("chats");
            chats.AddNode(new JsonObject { ["name"] = "New scene", ["group"] = "default", ["members"] = new JsonArray("ada") });
        });
        await Apply("chats", resource, changed, true);
        Assert.IsFalse(room.List().Any(item => item.GetString("name") == "New scene"));
        var invalid = Edit("chats", resource, doc => doc.GetObject("directory").GetArray("chats")
            .AddNode(new JsonObject { ["name"] = "Invalid", ["group"] = "default", ["members"] = new JsonArray("missing") }));
        await Assert.ThrowsExactlyAsync<ArgumentException>(() => Apply("chats", resource, invalid, true));
        foreach (var duplicate in new[] { false, true })
        {
            var malformed = Edit("chats", resource, doc =>
            {
                var rows = doc.GetObject("directory").GetArray("chats");
                rows.AddNode(duplicate ? rows[0]!.DeepClone() : JsonValue.Create(5)!);
                rows.AddNode(new JsonObject { ["name"] = "Rejected", ["group"] = "default", ["members"] = new JsonArray("ada") });
            });
            await Assert.ThrowsExactlyAsync<ArgumentException>(() => Apply("chats", resource, malformed, false));
        }
        await Apply("chats", resource, changed, false);
        Assert.IsTrue(room.List().Any(item => item.GetString("name") == "New scene"));
        var editable = (await management.DataLibrary!("chats", new(), default))!;
        var rootDoc = Edit("chats", editable);
        var rows = rootDoc.GetObject("directory").GetArray("chats");
        var index = rows.Select((item, number) => (item, number)).Single(pair => pair.item.GetString("name") == "New scene").number;
        var memberIndex = rows[index]!.GetArray("members").Select((item, number) => (item, number))
            .Single(pair => JsonValues.GetText(pair.item) == "ada").number;
        var request = new JsonObject { ["edits"] = new JsonArray(new JsonObject { ["store"] = "chats", ["key"] = "root",
            ["pointer"] = $"/directory/chats/{index}/members/{memberIndex}", ["find"] = "ada", ["replace"] = "bryn" }) };
        request["dryRun"] = true;
        var patch = await editable.Ripgrep(request, true, default);
        Assert.AreEqual(1, patch.GetInt32("changes"));
        var sceneId = room.List().Single(item => item.GetString("name") == "New scene").GetString("id");
        Assert.IsTrue(room.IsMember(sceneId, "ada"));
        request["dryRun"] = false;
        await editable.Ripgrep(request, true, default);
        Assert.IsTrue(room.IsMember(sceneId, "bryn"));
        var membership = (await management.DataLibrary!("chats", new(), default))!;
        var revoke = Edit("chats", membership, doc =>
        {
            var entry = doc.GetObject("directory").GetArray("chats").Single(item => item.GetString("id") == bridge)!;
            entry["members"] = new JsonArray("bryn");
        });
        await Apply("chats", membership, revoke, false);
        Assert.ThrowsExactly<UnauthorizedAccessException>(() => accessible!.Authorize!(false));
        room.Post(bridge, "bryn", "assistant", "While absent");
        var restore = (await management.DataLibrary!("chats", new(), default))!;
        var rejoin = Edit("chats", restore, doc =>
            doc.GetObject("directory").GetArray("chats").Single(item => item.GetString("id") == bridge)!["members"] = new JsonArray("ada", "bryn"));
        await Apply("chats", restore, rejoin, false);
        Assert.IsTrue(room.IsMember(bridge, "ada"));
        Assert.ThrowsExactly<UnauthorizedAccessException>(() => accessible!.Authorize!(false));
        var fresh = (await member.DataLibrary!("chats", new() { ["chat"] = bridge }, default))!;
        fresh.Authorize!(false);
        Assert.DoesNotContain("While absent", Edit("chats", fresh).ToJsonString());
    }
}
