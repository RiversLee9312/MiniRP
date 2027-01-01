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

    private static Task Apply(string store, AgentLibraryBridge.Resource resource, JsonObject document, bool dryRun)
    {
        using var db = resource.Open();
        db.Begin([store], "readwrite");
        db.Put(store, "root", document);
        if (dryRun) db.Abort();
        else db.Commit();
        return Task.CompletedTask;
    }

    [TestMethod]
    public async Task WorldLibraryPersistsValidChangesAndRejectsProtectedFields()
    {
        var root = NewRoot(); var world = new Workspace(root); world.Select(world.InitialPreset().Id, null);
        var skill = new WorldStateSkill(world, null).Create();
        using var bridge = new AgentLibraryBridge(async (_, token) =>
            await skill.DataLibrary!("world", new(), token) ?? throw new UnauthorizedAccessException());
        const string url = "minirp://assets/fixture/world";
        var edit = new LibraryProjectionFixture.Invocation(bridge, url);
        await edit.Start("readwrite", "world");
        var document = (await edit.ReadOne("world", "root"))!.AsObject();
        document["phase"] = "Changed phase";
        await edit.Call("put", new() { ["store"] = "world", ["key"] = "root", ["value"] = document.DeepClone() });
        await edit.Finish();
        Assert.AreEqual("Changed phase", world.State.GetString("phase"));
        Assert.IsTrue(File.Exists(WorldLibrary.Location(world.ChatRoot)));

        var protectedEdit = new LibraryProjectionFixture.Invocation(bridge, url);
        await protectedEdit.Start("readwrite", "world");
        var fresh = (await protectedEdit.ReadOne("world", "root"))!.AsObject();
        fresh["date_mode"] = "malicious";
        await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(() =>
            protectedEdit.Call("put", new() { ["store"] = "world", ["key"] = "root", ["value"] = fresh.DeepClone() }));
        await protectedEdit.Call("abort", new() { ["close"] = true });
        Assert.AreEqual("Changed phase", world.State.GetString("phase"));
    }

    [TestMethod]
    public void FactsLibraryNormalizesRecordsAndReadsTheLatestCommittedVersion()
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
            db.Begin([RoomFacts.Store], "readwrite");
            db.Put(RoomFacts.Store, key, new JsonObject { ["title"] = "  Fixture  ", ["body"] = body });
            db.Commit();
        }
        Put(db, id, "  First  ");
        db.Begin([RoomFacts.Store], "readonly");
        var record = db.Get(RoomFacts.Store, id);
        db.Commit();
        Assert.AreEqual("First", record.GetString("body"));
        Assert.AreEqual("Fixture", record.GetString("title"));
        Assert.AreEqual("World facts", record.GetString("category"));
        Put(db, id, "Second");
        other.Begin([RoomFacts.Store], "readonly");
        Assert.AreEqual("Second", other.Get(RoomFacts.Store, id).GetString("body"));
        other.Commit();
        Assert.AreEqual("Second", new RoomFacts(world).Entries().Single(entry => entry.Url.EndsWith(id)).Body);
        Assert.IsFalse(world.State.ContainsKey("canon"));
    }

    [TestMethod]
    public void LegacyFactsMigrationRetainsDuplicateBodiesAndStableIds()
    {
        var world = new Workspace(NewRoot());
        world.Select(world.InitialPreset().Id, null);
        var id = WorkspaceIds.New();
        world.State["canon"] = new JsonArray("Repeated", "Repeated",
            new JsonObject { ["id"] = id, ["title"] = "Existing", ["body"] = "Repeated" });
        var legacy = world.State["canon"]!.DeepClone();
        var facts = new RoomFacts(world);
        facts.EnsureMigrated();
        var records = RoomFacts.Records(facts.LibraryPath, default).ToArray();
        Assert.HasCount(3, records);
        Assert.HasCount(3, records.Select(record => record.Id).Distinct().ToArray());
        Assert.IsTrue(records.All(record => record.Record.GetString("body") == "Repeated"));
        Assert.AreEqual("Existing", records.Single(record => record.Id == id).Record.GetString("title"));
        Assert.IsTrue(JsonNode.DeepEquals(legacy, JsonNode.Parse(File.ReadAllText(
            Path.Combine(world.ChatRoot, "migration", RoomFacts.LegacyFileName)))));
        Assert.IsFalse(world.State.ContainsKey("canon"));
        facts.EnsureMigrated();
        CollectionAssert.AreEqual(records.Select(record => record.Id).ToArray(),
            RoomFacts.Records(facts.LibraryPath, default).Select(record => record.Id).ToArray());
    }

    [TestMethod]
    public void LegacyFactsOutsideCurrentWriteLimitsRemainAvailableAfterMigration()
    {
        var world = new Workspace(NewRoot());
        world.Select(world.InitialPreset().Id, null);
        var title = new string('x', 161);
        world.State["canon"] = new JsonArray(new JsonObject { ["title"] = title, ["body"] = "Legacy fact" });
        var legacy = world.State["canon"]!.DeepClone();
        var facts = new RoomFacts(world);
        facts.EnsureMigrated();
        Assert.AreEqual("Legacy fact", facts.Entries().Single().Body);
        Assert.AreEqual(title, facts.Entries().Single().Title);
        Assert.IsTrue(JsonNode.DeepEquals(legacy, JsonNode.Parse(File.ReadAllText(
            Path.Combine(world.ChatRoot, "migration", RoomFacts.LegacyFileName)))));
        Assert.IsFalse(world.State.ContainsKey("canon"));
    }

    [TestMethod]
    public void FactsLibraryRejectsAnOversizedTitleWithoutSavingOrNotifying()
    {
        var root = Directory.CreateTempSubdirectory("minirp-invalid-fact-");
        try
        {
            var world = new Workspace(root.FullName);
            world.Select(world.InitialPreset().Id, null);
            var skill = new WorldStateSkill(world, null);
            var resource = skill.FactsLibrary(new(), default);
            var before = world.State.DeepClone();
            var flow = LibraryChanges.Watch(RoomFacts.Library, resource.WatchPath!, () => resource.Authorize!(false));
            using var reader = flow.Topic.Open("shared", () => { }, flow.Authorize);
            using var db = resource.Open();
            db.Begin([RoomFacts.Store], "readwrite");
            var id = WorkspaceIds.New();
            Assert.ThrowsExactly<ArgumentException>(() => db.Put(RoomFacts.Store, id,
                new JsonObject { ["title"] = new string('x', 161), ["body"] = "Uncommitted fact." }));
            db.Abort();
            Assert.IsTrue(JsonNode.DeepEquals(before, world.State));
            Assert.IsFalse(reader.Read(out _));

            using var fresh = skill.FactsLibrary(new(), default).Open();
            fresh.Begin([RoomFacts.Store], "readonly");
            Assert.IsNull(fresh.Get(RoomFacts.Store, id));
            fresh.Commit();
        }
        finally { root.Delete(true); }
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
            const directory = await api.Storage.listLibraries();
            if (!directory.libraries.some(info => info.kind === "world" && info.modes.includes("modify") && info.modes.includes("watch")) ||
                !directory.queries.some(info => info.kind === "chats" && info.modes.includes("watch")))
                throw new Error("The directory did not describe the available world and chat Libraries.");
            const url = await api.Storage.getLibraryAssetURL("world", {});
            const rawDenied = async attempt => { try { await attempt(); return false; } catch { return true; } };
            if (!await rawDenied(() => api.Assets.open(url)) ||
                !await rawDenied(() => api.Assets.openWrite(url)) ||
                !await rawDenied(() => api.ContainerFS.open(url, ["read", "write"])))
                throw new Error("The world Library exposed raw bytes instead of typed records.");
            const modification = await api.Library.modify(url);
            const [world] = await Selector.where(Selector.key().eq("root")).select(modification.tables.world).result(); world.phase = "Library phase";
            await Transform.set(Selector.value(), world).apply(Selector.where(Selector.key().eq("root")).select(modification.tables["world"])); await modification.finish();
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
            const chatUrl = await api.Storage.getLibraryAssetURL("chats", {view:"directory"});
            await using chatDb = await api.Library.read(chatUrl);
            const [chats] = await Selector.where(Selector.key().eq("root")).select(chatDb.tables.chats).result(); await chatDb.finish();
            let byteRead = false;
            try { await api.Assets.open(chatUrl); }
            catch (error) { byteRead = error.toolResult.diagnostic.code === "invalid_arguments"; }
            if (!byteRead) throw new Error("The typed Library diagnostic did not identify the records API.");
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

        engine.Dispatch(new() { ["op"] = "message", ["agent"] = "env", ["text"] = "Verify the saved Library reference." });
        var followUp = await NextModel(engine, scripts);
        ReplyTool(engine, followUp, "exec", new() { ["code"] = """
            if (url.href !== (await api.Storage.getLibraryAssetURL("world", {})).href) throw new Error("The reference changed.");
            const reopened = await api.Library.read(url);
            const phase = ((await Selector.where(Selector.key().eq("root")).select(reopened.tables.world).result())[0]).phase;
            await reopened.finish();
            return {phase};
            """ });
        var checkedReference = await NextModel(engine, scripts);
        var receipt = JsonValues.ParseObject(checkedReference.GetString("body")).GetArray("messages")
            .Last(item => item.GetString("role") == "tool");
        Assert.AreEqual("Committed phase", JsonValues.ParseObject(receipt.GetString("content")).GetString("phase"));
        Reply(engine, checkedReference, "Reference verified.");
        await Until(engine, "completed", scripts);
    }

    [TestMethod]
    public void EnsembleEnvironmentDiscoversAllChatViewsWithoutMigratingRoomLibraries()
    {
        var root = NewRoot();
        var preset = WriteEnsemblePreset(root);
        var world = new Workspace(root, seedDefaultPreset: false);
        world.Select(preset, null);
        var room = new EnsembleConversation(world);
        var chat = room.List().Single(item => item.GetString("name") == "Bridge").GetString("id");
        var environment = room.CharacterSkill("", "", (_, _) => { }, (_, _, _) => new(), environment: true);
        var management = room.WorldSkill((_, _) => { }, _ => { });
        var enabled = new AgentSkill.Turn([environment, management, new WorldStateSkill(world, null).Create()]);
        Assert.IsFalse(ChatsLibrary.Exists(world.ChatRoot));
        Assert.IsFalse(WorldLibrary.Exists(world.ChatRoot));

        var directory = LibraryDiscovery.Directory(enabled.ListDataLibraries(default));
        var fixedViews = directory.GetArray("libraries").Where(item => item.GetString("kind") == "chats").ToArray();
        var read = fixedViews.Single(item => item.GetObject("scope").GetString("view") == "directory");
        var manage = fixedViews.Single(item => item.GetObject("scope").GetString("view") == "manage");
        CollectionAssert.AreEqual(new[] { "read", "watch" }, read.GetArray("modes").Select(item => JsonValues.GetText(item)).ToArray());
        CollectionAssert.AreEqual(new[] { "read", "modify", "watch" }, manage.GetArray("modes").Select(item => JsonValues.GetText(item)).ToArray());
        Assert.AreNotEqual(read.GetString("title"), manage.GetString("title"));
        var history = directory.GetArray("queries").Single(item => item.GetString("kind") == "chats");
        var historyScope = history.GetObject("scopeSchema").GetArray("oneOf").Single();
        Assert.AreEqual("history", historyScope.GetObject("properties").GetObject("view").GetString("const"));
        CollectionAssert.AreEqual(new[] { "view", "chat" }, historyScope.GetArray("required").Select(item => JsonValues.GetText(item)).ToArray());
        Assert.IsTrue(directory.GetArray("libraries").Any(item => item.GetString("kind") == "world"));
        Assert.IsFalse(ChatsLibrary.Exists(world.ChatRoot));
        Assert.IsFalse(WorldLibrary.Exists(world.ChatRoot));

        var character = room.CharacterSkill("ada", chat, (_, _) => { }, (_, _, _) => new());
        var characterDirectory = LibraryDiscovery.Directory(new AgentSkill.Turn([character]).ListDataLibraries(default));
        Assert.AreEqual("directory", characterDirectory.GetArray("libraries").Single().GetObject("scope").GetString("view"));
        Assert.HasCount(2, characterDirectory.GetArray("queries").Single().GetObject("scopeSchema").GetArray("oneOf"));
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
        var request = await NextModel(engine, scripts, includeBackground: item => HasSkill(item, "WorldState"));
        ReplyTool(engine, request, "exec", new() { ["code"] = $$$"""
            const {libraries, queries} = await api.Storage.listLibraries();
            const manage = libraries.find(item => item.kind === "chats" && item.scope.view === "manage" && item.modes.includes("modify"));
            if (!manage || !libraries.some(item => item.kind === "chats" && item.scope.view === "directory") ||
                !queries.some(item => item.kind === "chats" && item.scopeSchema.oneOf.some(scope => scope.properties.view.const === "history")))
                throw new Error("Missing authorized chat views");
            const url = await api.Storage.getLibraryAssetURL(manage.kind, manage.scope);
            await using db = await api.Library.read(url);
            const [root] = await Selector.where(Selector.key().eq("root")).select(db.tables.chats).result(); await db.finish();
            const index = root.directory.chats.findIndex(c => c.id === {{{JsonValues.Serialize(JsonValue.Create(lab))}}});
            const member = root.directory.chats[index].members.indexOf("bryn");
            const edit = {store:"chats",key:"root",pointer:`/directory/chats/${index}/members/${member}`,find:"bryn",replace:"ada"};
            if ((await api.Ripgrep.replace({asset:url, edits:[edit], dryRun:true})).changes !== 1) throw new Error("Dry run failed.");
            let rejected = false;
            try { await api.Ripgrep.replace({asset:url,dryRun:true,edits:[{...edit,replace:"unknown"}]}); } catch { rejected = true; }
            if (!rejected) throw new Error("Invalid membership accepted.");
            await api.Ripgrep.replace({asset:url, edits:[edit]}); return {saved:true};
            """ });
        var next = await NextModel(engine, scripts, includeBackground: item => HasSkill(item, "WorldState"));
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
        var scope = new JsonObject { ["view"] = "history", ["current"] = true };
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
            includeParticipation: false, historyStart: id => id == original ? visibleFrom : 3, defaultChat: () => scene,
            roomPath: Path.Combine(Path.GetTempPath(), original)))!;
        Assert.IsNotNull(handle.ScopePath);
        Assert.IsNull(handle.WatchPath);
        Assert.IsFalse(scope.ContainsKey("chat"));
        Assert.AreEqual(original, handle.LocatorScope.GetString("chat"));
        Assert.AreEqual("history", handle.LocatorScope.GetString("view"));
        Assert.IsFalse(handle.LocatorScope!.ContainsKey("current"));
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
