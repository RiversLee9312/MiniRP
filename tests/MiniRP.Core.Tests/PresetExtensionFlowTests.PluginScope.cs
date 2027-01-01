using System.IO.Compression;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.ClearScript;
using MiniRP.Desktop;
using MiniRP.Core;

using static MiniRP.Core.Tests.ExtensionTestFixtures;

namespace MiniRP.Core.Tests;

public sealed partial class PresetExtensionFlowTests
{
    [TestMethod]
    public async Task PluginPresetScopeFiltersSettingsAndHarnessAndPersistsAcrossRestarts()
    {
        var root = NewRoot();
        var workspace = new Workspace(root);
        var initialPreset = workspace.InitialPreset().Id;
        var outpost = workspace.CreatePreset("Outpost");
        workspace.Select(outpost, null);
        workspace.Save();
        var room = workspace.ChatId;
        using (var sessionDb = new MemoryDb(SessionFiles.Conversation(workspace.ChatRoot, "chat")))
            sessionDb.Write("_context/history", """
                [{"role":"user","content":"Visible message"},
                 {"role":"system","_harness_delta":true,"content":"Internal change"},
                 {"role":"user","content":"No result submitted. Complete with a submission tool or fail_request."}]
                """, internalWrite: true);
        using var signer = Certificate();
        using var scripts = new PluginScripts();
        var path = Pack(root, "scoped", signer, """
            {"id":"scoped","packageName":"test.scoped","name":"Scoped","apiVersion":2,"entry":"index.js",
             "permissions":["harness.read"], "actions":{"handlers":{"run":"run"}},
             "hooks":{"plugin.command":"minirp://hooks/test.scoped/run"},
             "settings":[{"key":"preview","type":"boolean","title":"Preview","default":true}]}
            """, PluginLibraryProbe.Source + """
            globalThis.handlers = { async run(event, api) {
              const presets = await sessionView(api, "presets", {limit: 10});
              let denied = false;
              if (api.Sessions.getPreset || api.Sessions.setPrompt || api.Sessions.setSearchMode)
                throw new Error("Preset data must use an authorized Library.");
              try { await sessionView(api, "rooms", {preset: event.excludedPreset}); } catch { denied = true; }
              const badIds = [
                ["readRoom", {room: "old-room"}],
                ["readChat", {chat: "bridge"}],
                ["listRooms", {preset: "00000000-0000-0000-0000-000000000000"}]
              ];
              const malformed = [];
              for (const [method, args] of badIds) {
                try { await sessionView(api, ({readRoom:"room",readChat:"chat",listRooms:"rooms"})[method], args); }
                catch (error) { if (String(error.message).includes("UUID")) malformed.push(method); }
              }
              const session = await sessionView(api, "session", {room:event.room});
              let roomConflict = false, participantDenied = false;
              try { await sessionView(api, "session", {room:event.room, chat:event.otherRoom}); }
              catch (error) { roomConflict = String(error.message).includes("same."); }
              try { await sessionView(api, "session", {room:event.room, participant:"ada"}); }
              catch (error) { participantDenied = String(error.message).includes("no character sessions"); }
              await fixtureRecord(api, {scope: "preset", key: "result", content: JSON.stringify({presets, denied, malformed, session, roomConflict, participantDenied})});
            } };
            """);

        await using (var engine = new Engine(root))
        {
            engine.Dispatch(new() { ["op"] = "plugin_install", ["path"] = path });
            await Until(engine, "plugin", scripts);
            engine.Dispatch(new() { ["op"] = "plugin_scope", ["id"] = "scoped",
                ["scope"] = new JsonObject { ["mode"] = "include", ["presets"] = new JsonArray(outpost) } });
            var plugins = await Until(engine, "plugins", scripts);
            Assert.IsFalse(plugins.GetArray("items").Where(item => item.GetBoolean("builtIn"))
                .Any(item => item.GetObject("scope").GetString("mode") != "global"));
            engine.Dispatch(new() { ["op"] = "home", ["preset"] = initialPreset });
            await Until(engine, "home", scripts);
            engine.Dispatch(new() { ["op"] = "plugin_settings" });
            Assert.IsFalse((await Until(engine, "plugin_settings", scripts)).GetArray("items")
                .Any(item => item.GetString("plugin") == "scoped"));
        }

        await using var reloaded = new Engine(root);
        reloaded.Dispatch(new() { ["op"] = "plugins_list" });
        var installed = (await Until(reloaded, "plugins", scripts)).GetArray("items")
            .Single(item => item.GetString("id") == "scoped");
        Assert.AreEqual("include", installed.GetObject("scope").GetString("mode"));
        reloaded.Dispatch(new() { ["op"] = "home", ["preset"] = outpost });
        await Until(reloaded, "home", scripts);
        reloaded.Dispatch(new() { ["op"] = "plugin_settings" });
        Assert.IsTrue((await Until(reloaded, "plugin_settings", scripts)).GetArray("items")
            .Any(item => item.GetString("plugin") == "scoped"));

        reloaded.Dispatch(new() { ["op"] = "plugin_command", ["id"] = "scoped",
            ["arguments"] = new JsonObject { ["excludedPreset"] = initialPreset, ["room"] = room, ["otherRoom"] = WorkspaceIds.New() } });
        var db = new PluginLibraryProbe(root, "test.scoped", signer, outpost);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        string? text;
        while ((text = db.Get("result")) is null)
        {
            foreach (var item in reloaded.Poll().OfType<JsonObject>()) Process(reloaded, item, scripts, deadline.Token);
            await Task.Delay(8, deadline.Token);
        }
        var result = JsonValues.ParseObject(text);
        Assert.IsTrue(result.GetBoolean("denied"));
        Assert.IsTrue(result.GetBoolean("roomConflict"));
        Assert.IsTrue(result.GetBoolean("participantDenied"));
        Assert.AreEqual("Visible message", result.GetArray("session").Single().GetString("text"));
        Assert.AreEqual(outpost, result.GetArray("presets").Single().GetString("id"));
        CollectionAssert.AreEquivalent(new[] { "readRoom", "readChat", "listRooms" },
            result.GetArray("malformed").Select(item => JsonValues.GetText(item)).ToArray());
    }

    [TestMethod]
    public async Task DeclaredTemplateCanBeReadEditedAndAssignedWithinItsPreset()
    {
        var root = NewRoot();
        var world = new Workspace(root);
        world.UsePreset(world.InitialPreset().Id);
        using var signer = Certificate();
        const string url = "minirp://assets/test.templates/editor";
        var archive = Pack(root, "templates", signer, """
            {"id":"templates","name":"Templates","apiVersion":2,"packageName":"test.templates","entry":"index.js",
             "agentTemplates":["minirp://assets/test.templates/editor"],
             "assets":[{"id":"editor","type":"file","path":"editor.library","mimeType":"application/vnd.sqlite3","accessibility":"public"}]}
            """, "globalThis.handlers = {};", dir => File.WriteAllBytes(Path.Combine(dir, "editor.library"),
                LibraryDb.Document("template", new() { ["role"] = "temporary", ["name"] = "Editor", ["instructions"] = "Review the supplied draft." })));
        await using var runtime = new PluginRuntime(root, new HostPort(_ => { }), _ => { },
            (_, _, _, _, _) => Task.FromResult<JsonNode?>(null));
        runtime.Load();
        var installed = runtime.Install(archive, inspect: false, initialScope: PluginScope.Include(world.PresetId));
        var token = CancellationToken.None;
        var staged = (JsonObject)world.Config.DeepClone();
        using var mount = new PresetContainer(world, null, runtime, staged);
        var tools = new AgentSkill.Turn([mount.Editing()]);
        Assert.IsFalse(tools.Offers("edit_agent_template"));
        Assert.IsFalse(tools.Offers("set_value"));
        var container = await tools.ManagedFile("getContainer", new(), token);
        async Task<string> Open(string path)
        {
            var file = await tools.ManagedFile("getFile", new() { ["container"] = container!.DeepClone(), ["path"] = path }, token);
            return JsonValues.GetText(await tools.ManagedFile("open", new() { ["file"] = file }, token));
        }
        async Task<JsonObject> Read(string handle, string store)
        {
            using var bridge = new AgentLibraryBridge(async (url, ct) => await tools.LibraryFile(url, ct) ?? throw new UnauthorizedAccessException());
            var scoped = new LibraryProjectionFixture.Invocation(bridge, handle, token);
            await scoped.Start("readonly", store);
            var value = await scoped.ReadOne(store, "root");
            await scoped.Finish();
            return value!.AsObject();
        }
        async Task Write(string handle, string store, JsonObject value)
        {
            using var bridge = new AgentLibraryBridge(async (url, ct) => await tools.LibraryFile(url, ct) ?? throw new UnauthorizedAccessException());
            var scoped = new LibraryProjectionFixture.Invocation(bridge, handle, token);
            await scoped.Start("readwrite", store);
            await scoped.Call("put", new() { ["store"] = store, ["key"] = "root", ["value"] = value.DeepClone() });
            await scoped.Finish();
        }
        var catalog = await Open("catalog.library");
        Assert.IsTrue((await Read(catalog, "catalog")).GetArray("templates").Any(item => AssetUrlValue.Read(item) == url));
        await tools.ManagedFile("close", new() { ["url"] = catalog }, token);
        await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(() => Read(catalog, "catalog"));
        var presetFile = await Open("preset.library");
        await Assert.ThrowsExactlyAsync<IOException>(() => Open("preset.library"));
        var document = await Read(presetFile, "preset");
        document.GetObject("agentTemplates")["temporary"] = AssetUrlValue.Write(url);
        await Write(presetFile, "preset", document);
        await tools.ManagedFile("close", new() { ["url"] = presetFile }, token);
        var handle = await Open("templates/temporary.library");
        var copy = await Read(handle, "template");
        copy["instructions"] = "Check chronology.";
        await Write(handle, "template", copy);
        var local = AssetUrlValue.Read((await Read(handle, "template"))["url"]);
        await tools.ManagedFile("close", new() { ["url"] = handle }, token);
        Assert.AreEqual(local, AssetUrlValue.Read(staged.GetObject("agentTemplates")["temporary"]));
        Assert.AreNotEqual(local, AssetUrlValue.Read(world.Config.GetObject("agentTemplates")["temporary"]));
        world.CommitConfig(staged);
        Assert.AreEqual("Check chronology.", (await AgentTemplate.Resolve(local, world, world.Config, runtime, token)).Instructions);
        Assert.AreEqual("Review the supplied draft.", (await runtime.ReadAgentTemplate(url, world.PresetId, token)).Instructions);
        foreach (var role in AgentTemplate.Roles)
        {
            var source = await runtime.ReadAgentTemplate(AgentTemplate.BaseUrl(role), world.PresetId, token);
            Assert.AreEqual(AgentTemplate.BuiltIn(role), source);
            var factory = new AgentSession.Factory(new HostPort(_ => { }), runtime, null, () => "");
            using var session = factory.Open(source, ":memory:", () => throw new AssertFailedException(),
                () => new JsonObject { ["agent"] = role }, _ => { });
            Assert.AreSame(source, session.Template);
        }
        var other = world.CreatePreset("Other");
        await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(() => runtime.ReadAgentTemplate(url, other, token));
        var assigned = (JsonObject)world.Config.DeepClone();
        assigned.GetObject("agentTemplates")["temporary"] = AssetUrlValue.Write(url);
        Assert.AreEqual(url, (await AgentTemplate.Assigned("temporary", world, assigned, runtime, token)).Url);
        runtime.SetEnabled(installed.Id, false, new() { ["preset"] = world.PresetId });
        await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(() => runtime.ReadAgentTemplate(url, world.PresetId, token));
        Assert.AreEqual(AgentTemplate.BuiltIn("temporary"), await AgentTemplate.Assigned("temporary", world, assigned, runtime, token));
        Assert.AreEqual(url, AssetUrlValue.Read(assigned.GetObject("agentTemplates")["temporary"]));
        runtime.SetEnabled(installed.Id, true, new() { ["preset"] = world.PresetId });
        Assert.AreEqual(url, (await AgentTemplate.Assigned("temporary", world, assigned, runtime, token)).Url);
        Assert.AreEqual("Check chronology.", (await AgentTemplate.Resolve(local, world, world.Config, runtime, token)).Instructions);
    }
}
