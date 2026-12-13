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

[TestClass]
public sealed class PluginAssetLibraryTests
{
    [TestMethod]
    public async Task WritableAssetEditsAreAtomicAndScopedToThePreset()
    {
        var root = NewRoot();
        using var signer = Certificate();
        var archive = Pack(root, "editable", signer, """
            {"id":"editable","packageName":"test.editable","name":"Editable","apiVersion":2,"entry":"index.js",
             "assets":[{"id":"notes","type":"file","path":"notes.txt","mimeType":"text/plain","writable":true},
                       {"id":"fixed","type":"file","path":"notes.txt","mimeType":"text/plain"}]}
            """, "globalThis.handlers = {};", folder => File.WriteAllText(Path.Combine(folder, "notes.txt"), "abc abc"));
        await using var runtime = new PluginRuntime(root, new HostPort(_ => { }), _ => { }, (_, _, _, _, _) => throw new InvalidOperationException());
        runtime.Load();
        var installed = runtime.Install(archive, inspect: false);
        const string url = "minirp://assets/test.editable/notes";
        var preset = new JsonObject { ["preset"] = WorkspaceIds.New() };
        var other = new JsonObject { ["preset"] = WorkspaceIds.New() };
        async Task<string> Read(JsonObject scope)
        {
            var asset = runtime.OpenAgentAsset(url, installed.PackageName, installed.Signer, scope);
            await using var input = new AssetStream(asset, default);
            using var reader = new StreamReader(input, leaveOpen: true);
            return await reader.ReadToEndAsync();
        }
        Task<JsonObject> Edit(string method, JsonObject args, string target = url, string publisher = "test.editable") =>
            runtime.EditAgentAsset(target, publisher, installed.Signer, preset, method, args, default);
        var textEdit = new JsonObject { ["old_string"] = "abc", ["new_string"] = "xyz" };
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => Edit("textEdit", textEdit));
        await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(() => Edit("textEdit", textEdit, "minirp://assets/test.editable/fixed"));
        await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(() => Edit("textEdit", textEdit, publisher: "other.plugin"));
        Assert.AreEqual("abc abc", await Read(preset));
        textEdit["replace_all"] = true;
        Assert.AreEqual(2, (await Edit("textEdit", textEdit)).GetInt32("changes"));
        await Edit("binPatch", new() { ["offset"] = 0, ["old_hex"] = "78 79 | 7a", ["new_hex"] = "77" });
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() =>
            Edit("binPatch", new() { ["offset"] = 0, ["old_hex"] = "ff", ["new_hex"] = "00" }));
        Assert.AreEqual("w xyz", await Read(preset));
        Assert.AreEqual("abc abc", await Read(other));
        CollectionAssert.AreEqual(File.ReadAllBytes(archive), File.ReadAllBytes(runtime.ExportablePlugin(installed.Id)));
    }

    [TestMethod]
    public async Task AssetChangesReachOnlyAuthorizedHooksAfterCommit()
    {
        var root = NewRoot();
        using var signer = Certificate();
        using var stranger = Certificate();
        using var scripts = new PluginScripts();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var deliveries = System.Threading.Channels.Channel.CreateUnbounded<(string Package, string Preset, JsonObject Event)>();
        HostPort? port = null;
        port = new(item =>
        {
            var kind = item.GetString("kind");
            if (kind == "plugin_script")
                port!.Reply(new() { ["id"] = item.GetString("id"),
                    ["result"] = scripts.Step(item, deadline.Token, port.TakeBinary, port.WriteBinary) });
            if (kind == "plugin_isolate_close") scripts.Close(item.GetString("isolate"));
        });
        await using var runtime = new PluginRuntime(root, port, item =>
        {
            if (item.GetString("kind") == "plugin_error")
                deliveries.Writer.TryComplete(new InvalidOperationException(item.GetString("message")));
        }, (package, scope, operation, args, _) =>
        {
            Assert.AreEqual("generate", operation);
            deliveries.Writer.TryWrite((package.PackageName, scope.GetString("preset"), JsonValues.ParseObject(args.GetString("text"))));
            return Task.FromResult<JsonNode?>(new JsonObject { ["text"] = "accepted" });
        });
        runtime.Load();
        var owner = Pack(root, "watch-owner", signer, """
            {"id":"watch-owner","packageName":"test.watch_owner","name":"Asset owner","apiVersion":2,"entry":"index.js",
             "actions":{"events":["changed"]},
             "assets":[{"id":"notes","type":"file","path":"notes.txt","mimeType":"text/plain","accessibility":"protected",
                        "writable":true,"listenable":true,"changeEvent":"minirp://actions/test.watch_owner/events/changed"}]}
            """, "globalThis.handlers = {};", directory =>
            {
                ExportHook(directory, "changed");
                File.WriteAllText(Path.Combine(directory, "notes.txt"), "before");
            });
        var installed = runtime.Install(owner, inspect: false);
        var preset = WorkspaceIds.New();
        var excluded = WorkspaceIds.New();
        foreach (var (id, certificate, scope) in new[]
                 { ("peer", signer, PluginScope.Include(preset)), ("excluded", signer, PluginScope.Include(excluded)), ("stranger", stranger, PluginScope.Global) })
        {
            var listener = PackService(root, id, certificate,
                "update(input: {name: string; url: string; source: string; sender: string; reason: string; assets: {asset: string}; size?: number}): Promise<void>",
                "update", $$$$"""
                {"id":"{{{{id}}}}","packageName":"test.{{{{id}}}}","name":"Asset watcher","apiVersion":2,"entry":"index.js","permissions":["model"],
                 "actions":{"subscriptions":{"minirp://actions/test.watch_owner/events/changed":{"service":"minirp://actions/test.{{{{id}}}}/fixture","method":"update"}}},
                 "skills":[{"name":"receiver","description":"Read asset change updates.","access":{"plugins":["same-signer"]}}]}
                """, """
                globalThis.handlers = {
                  async update(event, api) {
                    const {text} = await api.text.read(event.arguments.assets.asset);
                    await api.harness.generate({text: JSON.stringify({...event.arguments, text})});
                  }
                };
                """);
            runtime.Install(listener, inspect: false, initialScope: scope);
        }
        const string url = "minirp://assets/test.watch_owner/notes";
        var environment = new JsonObject { ["preset"] = preset };
        Task<JsonObject> Edit(string text) => runtime.EditAgentAsset(url, installed.PackageName, installed.Signer, environment,
            "textEdit", new() { ["old_string"] = text, ["new_string"] = "after" }, deadline.Token);

        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => Edit("missing"));
        await Edit("before");
        var first = await deliveries.Reader.ReadAsync(deadline.Token);
        Assert.AreEqual("test.peer", first.Package);
        Assert.AreEqual(preset, first.Preset);
        Assert.AreEqual("asset.changed", first.Event.GetString("name"));
        Assert.AreEqual(url, first.Event.GetString("url"));
        Assert.AreEqual("write", first.Event.GetString("reason"));
        Assert.AreEqual("after", first.Event.GetString("text"));
        Assert.AreEqual(5, first.Event.GetInt32("size"));

        var replace = runtime.PrepareAssetWrite(url, installed.PackageName, installed.Signer, new() { ["preset"] = excluded });
        using var input = new MemoryStream("replacement"u8.ToArray());
        await replace(input, deadline.Token);
        var next = await deliveries.Reader.ReadAsync(deadline.Token);
        Assert.AreEqual("test.excluded", next.Package);
        Assert.AreEqual(excluded, next.Preset);
        Assert.AreEqual("replacement", next.Event.GetString("text"));
        Assert.IsFalse(deliveries.Reader.TryRead(out _));
    }

    [TestMethod]
    public async Task LibraryEntriesAndForwardedAssetsRespectSessionAndPluginScope()
    {
        var root = NewRoot();
        using var signer = Certificate();
        var archive = Pack(root, "world-library", signer, """
            {"id":"world-library","packageName":"test.world_library","name":"Library fixture","apiVersion":2,"entry":"index.js",
             "assets":[{"id":"field-guide","type":"file","path":"guide.txt","mimeType":"text/plain","accessibility":"public"}],
             "libraries":[{"asset":"field-guide","title":"Field guide",
                           "entries":[{"asset":"field-guide","title":"Landmarks"}]}]}
            """, "globalThis.handlers = {};", directory => File.WriteAllText(Path.Combine(directory, "guide.txt"), "The observatory is north of town."));
        var port = new HostPort(_ => { });
        await using var runtime = new PluginRuntime(root, port, _ => { }, (_, _, _, _, _) => throw new InvalidOperationException());
        runtime.Load();
        var installed = runtime.Install(archive, inspect: false);
        var scope = new JsonObject { ["preset"] = WorkspaceIds.New() };
        using var fromDb = new MemoryDb(":memory:");
        using var toDb = new MemoryDb(":memory:");
        using var unrelatedDb = new MemoryDb(":memory:");
        var directory = Path.Combine(root, "attachments");
        var from = new AgentAssets(runtime, fromDb, directory, () => scope);
        var to = new AgentAssets(runtime, toDb, directory, () => scope);
        var unrelatedScope = new JsonObject { ["preset"] = WorkspaceIds.New() };
        var unrelated = new AgentAssets(runtime, unrelatedDb, directory, () => unrelatedScope);
        const string url = "minirp://assets/test.world_library/field-guide";
        runtime.SetScope(installed.Id, PluginScope.Include(scope.GetString("preset")));
        var library = new AgentSkill.Turn([new AgentLibrary(runtime, from, () => scope, "chat").Skill()], ["library"]);
        var found = await library.Invoke("query", new() { ["library"] = url, ["query"] = "observatory" }, default);
        Assert.AreEqual(url, found.GetArray("items").Single().GetString("asset_url"));
        var editor = new AgentSkill.Turn([new AgentLibrary(runtime, from, () => scope, "preset").Skill()], ["library"]);
        var reader = new AgentSkill.Turn([new AgentLibrary(runtime, to, () => scope, "chat").Skill()], ["library"]);
        var outsider = new AgentSkill.Turn([new AgentLibrary(runtime, unrelated, () => unrelatedScope, "chat").Skill()], ["library"]);
        var knowledge = await editor.Invoke("write_library_entry", new()
        {
            ["category"] = "Rules", ["title"] = "Tide calendar", ["body"] = "The estuary floods at night."
        }, default);
        var entry = knowledge.GetString("asset_url");
        Assert.IsTrue(reader.Offers("write_library_entry"));
        await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(() => reader.Invoke("write_library_entry", new()
        {
            ["asset_url"] = entry, ["category"] = "Rules", ["title"] = "Tide calendar", ["body"] = "Unauthorized update."
        }, default));
        var match = await reader.Invoke("query", new() { ["query"] = "estuary floods", ["category"] = "rules" }, default);
        Assert.AreEqual(entry, match.GetArray("items").Single().GetString("asset_url"));
        Assert.AreEqual("Rules", match.GetArray("items").Single().GetString("category"));
        var changed = await editor.Invoke("write_library_entry", new()
        {
            ["asset_url"] = entry, ["category"] = "Rules", ["title"] = "Tide calendar", ["body"] = "The estuary floods at dawn."
        }, default);
        Assert.AreEqual(entry, changed.GetString("asset_url"));
        var read = await reader.Invoke("read_library_entry", new() { ["asset_url"] = entry }, default);
        Assert.AreEqual("The estuary floods at dawn.", read.GetString("text"));
        const string marker = "The last entry records an eclipse.";
        var longBody = new string('x', 4100) + "\n" + marker;
        await editor.Invoke("write_library_entry", new()
        {
            ["asset_url"] = entry, ["category"] = "History", ["title"] = "Tide calendar", ["body"] = longBody
        }, default);
        var longRead = await reader.Invoke("read_library_entry", new() { ["asset_url"] = entry }, default);
        Assert.IsTrue(longRead.GetBoolean("text_in_asset"));
        Assert.AreEqual(entry, longRead.GetString("asset_url"));
        Assert.AreEqual("", longRead.GetString("text"));
        using (var contents = new StreamReader(new AssetStream(to.Open(entry, new()), default)))
            StringAssert.EndsWith(await contents.ReadToEndAsync(), marker);
        Assert.AreEqual("text/markdown", to.Open(entry, new()).MimeType);
        Assert.ThrowsExactly<UnauthorizedAccessException>(() => unrelated.Open(entry, new()));
        var unrelatedResults = await outsider.Invoke("query", new() { ["query"] = marker, ["category"] = "History" }, default);
        Assert.IsEmpty(unrelatedResults.GetArray("items"));
        Assert.ThrowsExactly<UnauthorizedAccessException>(() => to.Open(url, new()));
        var created = await from.Manage("create_asset", new() { ["name"] = "hint.txt", ["text"] = "Take a compass." }, default);
        var owned = created.GetString("url", created.GetString("asset_url"));
        Assert.IsTrue(AgentAssetStorage.IsUrl(owned));
        var unknown = "minirp://assets/minirp.agent/" + WorkspaceIds.New();
        var previous = AgentMessageAttachments.Current.Value;
        try
        {
            Assert.ThrowsExactly<UnauthorizedAccessException>(() => AgentMessageAttachments.Read(new() { ["attachments"] = new JsonArray(unknown) }, from));
            AgentMessageAttachments.Current.Value = AgentMessageAttachments.Read(new() { ["attachments"] = new JsonArray(url, owned) }, from);
            _ = Engine.DeliverAgentMessage("Ada", "Bryn", $"Use {url}. Also see [{owned}]({owned}). Ignore {unknown}.",
                (_, _, input) =>
                {
                    to.RegisterMessage(input);
                    unrelated.RegisterMessage(input);
                    return true;
                });
        }
        finally { AgentMessageAttachments.Current.Value = previous; }
        Assert.ThrowsExactly<UnauthorizedAccessException>(() => to.Open(unknown, new()));
        Assert.ThrowsExactly<UnauthorizedAccessException>(() => unrelated.Open(owned, new()));
        Assert.IsFalse(to.Open(owned, new()).Writable);
        using var codecs = new AssetCodecs(directory, port);
        StringAssert.Contains((await codecs.ReadText(to.Open(url, new()), new(), default)).GetString("text"),
            "observatory");
        StringAssert.Contains((await codecs.ReadText(to.Open(owned, new()), new(), default)).GetString("text"),
            "compass");
        runtime.SetEnabled(installed.Id, false, scope);
        Assert.ThrowsExactly<UnauthorizedAccessException>(() => to.Open(url, new()));
        var removed = await library.Invoke("query", new() { ["library"] = url }, default);
        Assert.AreEqual(0, removed.GetArray("items").Count);
    }

    [TestMethod]
    public async Task LibraryOwnerControlsDiscoveryAndDirectAssetAccessForEachAgent()
    {
        var root = NewRoot();
        using var signer = Certificate();
        var archive = Pack(root, "restricted-library", signer, """
            {"id":"restricted-library","packageName":"test.restricted_library","name":"Restricted","apiVersion":2,"entry":"index.js",
             "assets":[{"id":"handbook","type":"file","path":"guide.txt","mimeType":"text/plain","accessibility":"public","writable":true}],
             "libraries":[{"asset":"handbook","title":"Handbook","access":{"read":["env","chat"],"write":["env"]},
                           "entries":[{"asset":"handbook","title":"Rules"}]}]}
            """, "globalThis.handlers = {};", directory => File.WriteAllText(Path.Combine(directory, "guide.txt"), "Original rules"));
        var port = new HostPort(_ => { });
        await using var runtime = new PluginRuntime(root, port, _ => { }, (_, _, _, _, _) => throw new InvalidOperationException());
        runtime.Load();
        var installed = runtime.Install(archive, inspect: false);
        var scope = new JsonObject { ["preset"] = WorkspaceIds.New() };
        using var db = new MemoryDb(":memory:");
        var directory = Path.Combine(root, "attachments");
        var envAssets = new AgentAssets(runtime, db, directory, () => scope, role: "env");
        var chatAssets = new AgentAssets(runtime, db, directory, () => scope, role: "chat");
        var searchAssets = new AgentAssets(runtime, db, directory, () => scope, role: "search");
        var env = new AgentSkill.Turn([new AgentLibrary(runtime, envAssets, () => scope, "env").Skill()]);
        var chat = new AgentSkill.Turn([new AgentLibrary(runtime, chatAssets, () => scope, "chat").Skill()], ["library"]);
        var search = new AgentSkill.Turn([new AgentLibrary(runtime, searchAssets, () => scope, "search").Skill()], ["library"]);
        const string url = "minirp://assets/test.restricted_library/handbook";
        var browse = new JsonObject { ["library"] = url };
        Assert.IsTrue((await env.Invoke("query", browse, default)).GetArray("items").Single().GetBoolean("writable"));
        Assert.IsFalse((await chat.Invoke("query", browse, default)).GetArray("items").Single().GetBoolean("writable"));
        Assert.IsEmpty((await search.Invoke("query", browse, default)).GetArray("items"));
        Assert.IsTrue(search.Offers("write_library_entry"));
        var read = new JsonObject { ["asset_url"] = url };
        var update = new JsonObject { ["asset_url"] = url, ["body"] = "Revised rules" };
        await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(() => search.Invoke("read_library_entry", read, default));
        await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(() => chat.Invoke("write_library_entry", update, default));
        Assert.ThrowsExactly<UnauthorizedAccessException>(() => searchAssets.Open(url, new()));
        Assert.ThrowsExactly<UnauthorizedAccessException>(() => chatAssets.PrepareWrite(url));
        await env.Invoke("write_library_entry", update, default);
        Assert.AreEqual("Revised rules", (await chat.Invoke("read_library_entry", read, default)).GetString("text"));
        runtime.SetEnabled(installed.Id, false, scope);
        await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(() => env.Invoke("write_library_entry", update, default));
    }

    [TestMethod]
    public async Task AgentAssetSubscriptionsUseSessionGrantsAndTrackTheLatestCommittedChange()
    {
        var root = NewRoot();
        using var signer = Certificate();
        var archive = Pack(root, "agent-watch", signer, """
            {"id":"agent-watch","packageName":"test.agent_watch","name":"Watch fixture","apiVersion":2,"entry":"index.js",
             "actions":{"events":["changed"]},
             "assets":[{"id":"journal","type":"file","path":"journal.txt","mimeType":"text/plain","accessibility":"protected",
                        "writable":true,"listenable":true,"changeEvent":"minirp://actions/test.agent_watch/events/changed"},
                       {"id":"other","type":"file","path":"journal.txt","mimeType":"text/plain"}]}
            """, "globalThis.handlers = {};", directory => File.WriteAllText(Path.Combine(directory, "journal.txt"), "old"));
        var port = new HostPort(_ => { });
        PluginRuntime OpenRuntime() => new(root, port, _ => { }, (_, _, _, _, _) => throw new InvalidOperationException());
        var preset = WorkspaceIds.New();
        var otherPreset = WorkspaceIds.New();
        var scope = new JsonObject { ["preset"] = preset };
        const string url = "minirp://assets/test.agent_watch/journal";
        const string alias = "minichat://assets/test.agent_watch/journal";
        const string otherUrl = "minirp://assets/test.agent_watch/other";
        var args = new JsonObject { ["url"] = url };
        var grants = Path.Combine(root, "grants.sqlite");
        var session = Path.Combine(root, "session.sqlite");
        using var permissions = new MemoryDb(grants);
        using var db = new MemoryDb(session);
        using var secondSession = new MemoryDb(":memory:");
        AgentAssetWatches Watches(PluginRuntime runtime, MemoryDb database) =>
            new(database, new AgentAssets(runtime, permissions, Path.Combine(root, "attachments"), () => scope));

        await using (var runtime = OpenRuntime())
        {
            runtime.Load();
            var installed = runtime.Install(archive, inspect: false);
            var watches = Watches(runtime, db);
            Assert.ThrowsExactly<UnauthorizedAccessException>(() => watches.Set("watch_asset", args));
            var assets = new AgentAssets(runtime, permissions, Path.Combine(root, "attachments"), () => scope);
            assets.Grant(installed, new JsonArray(url, otherUrl));
            Assert.ThrowsExactly<InvalidOperationException>(() => watches.Set("watch_asset", new() { ["url"] = otherUrl }));
            var subscribed = watches.Set("watch_asset", args);
            Assert.IsTrue(subscribed.GetBoolean("watching"));
            Assert.AreEqual("minirp://actions/test.agent_watch/events/changed", subscribed.GetString("source"));
            Task<JsonObject> Edit(string before, string after, string target) => runtime.EditAgentAsset(url, installed.PackageName,
                installed.Signer, new() { ["preset"] = target }, "textEdit", new() { ["old_string"] = before, ["new_string"] = after }, default);
            await Edit("old", "different preset", otherPreset);
            var updates = new JsonArray();
            watches.AppendUpdates(updates, null);
            Assert.IsEmpty(updates);
            await Edit("old", "middle", preset);
            await Edit("middle", "final value", preset);
            // Resubscribing is idempotent and leaves pending changes available.
            watches.Set("watch_asset", args);
        }

        await using var reopened = OpenRuntime();
        reopened.Load();
        var restored = Watches(reopened, db);
        var history = new JsonArray();
        Watches(reopened, secondSession).AppendUpdates(history, null);
        Assert.IsEmpty(history);
        reopened.SetEnabled("agent-watch", false, scope);
        restored.AppendUpdates(history, null);
        Assert.IsEmpty(history);
        reopened.SetEnabled("agent-watch", true, scope);
        restored.AppendUpdates(history, null);
        restored.AppendUpdates(history, null);
        Assert.HasCount(1, history);
        StringAssert.Contains(history[0].GetString("content"), $"Watched Asset {url} changed (write, 11 bytes)");
        db.WriteInternal(restored.Acknowledgements());
        Watches(reopened, db).AppendUpdates(history, null);
        Assert.HasCount(1, history);
        var owner = PluginArchive.Verify(archive);
        await reopened.EditAgentAsset(url, owner.PackageName, owner.Signer, scope, "textEdit",
            new() { ["old_string"] = "final value", ["new_string"] = "after cancellation" }, default);
        reopened.SetEnabled("agent-watch", false, scope);
        Assert.IsFalse(Watches(reopened, db).Set("unwatch_asset", new() { ["url"] = alias }).GetBoolean("watching"));
        reopened.SetEnabled("agent-watch", true, scope);
        Watches(reopened, db).AppendUpdates(history, null);
        Assert.HasCount(1, history);
    }
}
