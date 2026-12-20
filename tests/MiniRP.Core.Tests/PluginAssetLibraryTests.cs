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
    public async Task AgentLibraryReplacementKeepsSignedSourceAndRechecksGrantBeforePublication()
    {
        var root = NewRoot();
        using var signer = Certificate();
        var archive = Pack(root, "editable-library", signer, """
            {"id":"editable-library","packageName":"test.editable_library","name":"Editable","apiVersion":2,"entry":"index.js",
             "assets":[{"id":"notes","type":"file","path":"notes.library","mimeType":"application/vnd.sqlite3","accessibility":"public","writable":true}],
             "libraries":[{"asset":"notes","title":"Notes","access":{"read":["env","chat"],"write":["env"]},
                           "entries":[{"asset":"notes","title":"Rules"}]}]}
            """, "globalThis.handlers = {};", directory =>
            {
                using var library = new LibraryDb(Path.Combine(directory, "notes.library"), true);
                library.Begin([], "versionchange", 1);
                library.CreateStore("entries", new());
                library.Put("entries", "root", new JsonObject { ["body"] = "Original" });
                library.Commit();
            });
        await using var runtime = new PluginRuntime(root, new HostPort(_ => { }), _ => { }, (_, _, _, _, _) => throw new InvalidOperationException());
        runtime.Load();
        var owner = runtime.Install(archive, inspect: false);
        var scope = new JsonObject { ["preset"] = WorkspaceIds.New() };
        const string url = "minirp://assets/test.editable_library/notes";
        using var grants = new MemoryDb(":memory:");
        AgentAssets For(string role) => new(runtime, grants, Path.Combine(root, "attachments"), () => scope, role: role);
        var editor = For("env");
        var reader = For("chat");
        var args = new JsonObject { ["asset"] = url, ["edits"] = new JsonArray(new JsonObject
            { ["store"] = "entries", ["key"] = "root", ["pointer"] = "/body", ["find"] = "Original", ["replace"] = "Changed" }) };
        async Task<string> Body()
        {
            var resource = await reader.LibraryResource(url, default);
            Assert.IsEmpty(resource.Image);
            using var db = await resource.OpenAsync(default);
            db.Begin(["entries"], "readonly");
            var body = db.Get("entries", "root").GetString("body");
            db.Commit();
            return body;
        }
        await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(() => editor.Ripgrep(args, true, default));
        editor.Grant(owner, JsonValue.Create(url));
        await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(() => reader.Ripgrep(args, true, default));
        args["dryRun"] = true;
        Assert.AreEqual(1, (await editor.Ripgrep(args, true, default)).GetInt32("changes"));
        Assert.AreEqual("Original", await Body());
        args["dryRun"] = false;
        await Assert.ThrowsAsync<OperationCanceledException>(() => editor.Ripgrep(args, true, new(true)));
        var checks = 0;
        await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(() => runtime.EditAgentAsset(url, owner.PackageName,
            owner.Signer, editor.LibraryEnvironment(), "ripgrep", args, default, () =>
            {
                if (++checks == 2) throw new UnauthorizedAccessException("Grant revoked during replacement.");
            }));
        Assert.AreEqual(2, checks);
        Assert.AreEqual("Original", await Body());
        var snapshot = await reader.LibraryResource(url, default);
        await Assert.ThrowsAsync<OperationCanceledException>(() => snapshot.OpenAsync(new(true)));
        using (var pinned = await snapshot.OpenAsync(default))
        {
            Assert.ThrowsExactly<UnauthorizedAccessException>(() => pinned.Begin(["entries"], "readwrite"));
            Assert.AreEqual(1, (await editor.Ripgrep(args, true, default)).GetInt32("changes"));
            Assert.AreEqual("Changed", await Body());
            pinned.Begin(["entries"], "readonly");
            Assert.AreEqual("Original", pinned.Get("entries", "root").GetString("body"));
            pinned.Commit();
            scope["preset"] = WorkspaceIds.New();
            Assert.ThrowsExactly<UnauthorizedAccessException>(() => snapshot.Authorize!(false));
        }
        Assert.IsEmpty(Directory.EnumerateFiles(Path.Combine(root, "attachments"), AgentAssetStorage.FilePrefix + "*"));
        Assert.AreEqual("Original", await Body());
        CollectionAssert.AreEqual(File.ReadAllBytes(archive), File.ReadAllBytes(runtime.ExportablePlugin(owner.Id)));
    }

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
        var edit = new JsonObject { ["find"] = "abc", ["replace"] = "xyz" };
        var textEdit = new JsonObject { ["edits"] = new JsonArray(edit) };
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => Edit("ripgrep", textEdit));
        await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(() => Edit("ripgrep", textEdit, "minirp://assets/test.editable/fixed"));
        await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(() => Edit("ripgrep", textEdit, publisher: "other.plugin"));
        Assert.AreEqual("abc abc", await Read(preset));
        edit["all"] = true;
        Assert.AreEqual(2, (await Edit("ripgrep", textEdit)).GetInt32("changes"));
        await Edit("ripgrep", new() { ["edits"] = new JsonArray(new JsonObject { ["start"] = 0, ["end"] = 3,
            ["expect"] = new JsonObject { ["base64"] = "eHl6" }, ["replace"] = new JsonObject { ["base64"] = "dw==" } }) });
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() =>
            Edit("ripgrep", new() { ["edits"] = new JsonArray(new JsonObject { ["start"] = 0, ["end"] = 1,
                ["expect"] = new JsonObject { ["base64"] = "/w==" }, ["replace"] = new JsonObject { ["base64"] = "AA==" } }) }));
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
             "actions":{},
             "assets":[{"id":"notes","type":"file","path":"notes.txt","mimeType":"text/plain","accessibility":"protected",
                        "writable":true,"listenable":true,"changeEvent":"minirp://actions/test.watch_owner/events/changed"}]}
            """, "globalThis.handlers = {};", directory =>
            {
                ExportHook(directory, "changed", assetChange: true);
                File.WriteAllText(Path.Combine(directory, "notes.txt"), "before");
            });
        var installed = runtime.Install(owner, inspect: false);
        var installedHook = PluginSkillExports.HookSpec(installed.Manifest, "changed")!;
        Assert.IsTrue(JsonNode.DeepEquals(PluginRpc.AssetChangedEventSchema, installedHook["data"]));
        var preset = WorkspaceIds.New();
        var excluded = WorkspaceIds.New();
        foreach (var (id, certificate, scope) in new[]
                 { ("peer", signer, PluginScope.Include(preset)), ("excluded", signer, PluginScope.Include(excluded)), ("stranger", stranger, PluginScope.Global) })
        {
            var listener = PackService(root, id, certificate,
                "update(input: {name: string; url: AssetURL; source: HookURL; sender: string; reason: string; assets: {asset: AssetURL}; size?: number}): Promise<void>",
                "update", $$$$"""
                {"id":"{{{{id}}}}","packageName":"test.{{{{id}}}}","name":"Asset watcher","groupId":"{{{{(id == "stranger" ? "test.stranger" : "test.watch_owner")}}}}","apiVersion":2,"entry":"index.js","permissions":["model"],
                 "actions":{"subscriptions":{"minirp://actions/test.watch_owner/events/changed":{"service":"minirp://actions/test.{{{{id}}}}/fixture","method":"update"}}},
                 "skills":[{"name":"Receiver","description":"Read asset change updates.","access":{"plugins":["same-signer"]}}]}
                """, """
                globalThis.handlers = {
                  async update(event, api) {
                    const page = await api.Text.read(event.arguments.assets.asset);
                    if (!Object.hasOwn(page, "nextOffset") || "next_offset" in page) throw new Error("Invalid text page");
                    const {text} = page;
                    await api.Sessions.generate({text: JSON.stringify({...event.arguments, text})});
                  }
                };
                """);
            runtime.Install(listener, inspect: false, initialScope: scope);
        }
        const string url = "minirp://assets/test.watch_owner/notes";
        var environment = new JsonObject { ["preset"] = preset };
        Task<JsonObject> Edit(string text) => runtime.EditAgentAsset(url, installed.PackageName, installed.Signer, environment,
            "ripgrep", new() { ["edits"] = new JsonArray(new JsonObject { ["find"] = text, ["replace"] = "after" }) }, deadline.Token);

        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => Edit("missing"));
        await Edit("before");
        var first = await deliveries.Reader.ReadAsync(deadline.Token);
        Assert.AreEqual("test.peer", first.Package);
        Assert.AreEqual(preset, first.Preset);
        Assert.AreEqual("asset.changed", first.Event.GetString("name"));
        Assert.AreEqual(url, AssetUrlValue.Read(first.Event["url"]));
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
        var discovered = from.PluginLibraryCatalog();
        using (var catalog = discovered.Open())
        {
            catalog.Begin(["entries"], "readonly");
            Assert.AreEqual(url, AssetUrlValue.Read(catalog.Get("entries", AssetUrlValue.Write(url))!["assetUrl"]));
            Assert.IsNull(catalog.Get("entries", url));
            catalog.Commit();
        }
        var unrelatedCatalog = unrelated.PluginLibraryCatalog();
        using (var catalog = unrelatedCatalog.Open())
        {
            catalog.Begin(["entries"], "readonly");
            Assert.IsNull(catalog.Get("entries", AssetUrlValue.Write(url)));
            catalog.Commit();
        }
        Assert.ThrowsExactly<UnauthorizedAccessException>(() => to.Open(url, new()));
        var created = await from.Files.CreateFile(new() { ["name"] = "hint.txt", ["text"] = "Take a compass." }, default);
        var owned = created.GetString("url", created.GetString("asset_url"));
        Assert.IsTrue(AgentAssetStorage.IsUrl(owned));
        var unknown = "minirp://assets/minirp.agent/" + WorkspaceIds.New();
        var previous = AgentMessageAttachments.Current.Value;
        try
        {
            Assert.ThrowsExactly<ArgumentException>(() => AgentMessageAttachments.Read(new() { ["attachments"] = new JsonArray(url) }, from));
            Assert.ThrowsExactly<UnauthorizedAccessException>(() => AgentMessageAttachments.Read(new() { ["attachments"] = new JsonArray(AssetUrlValue.Write(unknown)) }, from));
            AgentMessageAttachments.Current.Value = AgentMessageAttachments.Read(new() { ["attachments"] = new JsonArray(AssetUrlValue.Write(url), AssetUrlValue.Write(owned)) }, from);
            StringAssert.Contains(AgentMessageAttachments.PublicText("Use these files."), $"<{url}>");
            var message = new JsonObject();
            AgentMessageAttachments.Attach(message);
            Assert.AreEqual(owned, AssetUrlValue.Read(message.GetArray("asset_urls")[1]));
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
        Assert.ThrowsExactly<UnauthorizedAccessException>(() => discovered.Authorize!(false));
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
        const string url = "minirp://assets/test.restricted_library/handbook";
        JsonObject? Entry(AgentAssets assets)
        {
            var resource = assets.PluginLibraryCatalog();
            using var catalog = resource.Open();
            catalog.Begin(["entries"], "readonly");
            var result = catalog.Get("entries", AssetUrlValue.Write(url)) as JsonObject;
            catalog.Commit();
            return result;
        }
        Assert.IsTrue(Entry(envAssets).GetBoolean("writable"));
        Assert.IsFalse(Entry(chatAssets).GetBoolean("writable"));
        Assert.IsNull(Entry(searchAssets));
        Assert.ThrowsExactly<UnauthorizedAccessException>(() => searchAssets.Open(url, new()));
        Assert.ThrowsExactly<UnauthorizedAccessException>(() => chatAssets.PrepareWrite(url));
        using (var text = new MemoryStream(System.Text.Encoding.UTF8.GetBytes("Revised rules")))
            await envAssets.PrepareWrite(url)(text, default);
        using (var contents = new StreamReader(new AssetStream(chatAssets.Open(url, new()), default)))
            Assert.AreEqual("Revised rules", await contents.ReadToEndAsync());
        runtime.SetEnabled(installed.Id, false, scope);
        Assert.ThrowsExactly<UnauthorizedAccessException>(() => envAssets.PrepareWrite(url));
    }

    [TestMethod]
    public async Task AssetFlowRechecksCurrentGrantsAndDoesNotReplayClosedReaders()
    {
        var root = NewRoot();
        using var signer = Certificate();
        var archive = Pack(root, "agent-watch", signer, """
            {"id":"agent-watch","packageName":"test.agent_watch","name":"Watch fixture","apiVersion":2,"entry":"index.js",
             "actions":{},
             "assets":[{"id":"journal","type":"file","path":"journal.txt","mimeType":"text/plain","accessibility":"protected",
                        "writable":true,"listenable":true,"changeEvent":"minirp://actions/test.agent_watch/events/changed"},
                       {"id":"other","type":"file","path":"journal.txt","mimeType":"text/plain"}]}
            """, "globalThis.handlers = {};", directory =>
        {
            ExportHook(directory, "changed", assetChange: true);
            File.WriteAllText(Path.Combine(directory, "journal.txt"), "old");
        });
        var port = new HostPort(_ => { });
        await using var runtime = new PluginRuntime(root, port, _ => { }, (_, _, _, _, _) => throw new InvalidOperationException());
        runtime.Load();
        var owner = runtime.Install(archive, inspect: false);
        var preset = WorkspaceIds.New();
        var scope = new JsonObject { ["preset"] = preset };
        const string url = "minirp://assets/test.agent_watch/journal";
        const string otherUrl = "minirp://assets/test.agent_watch/other";
        using var db = new MemoryDb(Path.Combine(root, "grants.sqlite"));
        var assets = new AgentAssets(runtime, db, Path.Combine(root, "attachments"), () => scope);
        Assert.ThrowsExactly<UnauthorizedAccessException>(() => assets.WatchFlow(url));
        assets.Grant(owner, new JsonArray(url, otherUrl));
        Assert.ThrowsExactly<InvalidOperationException>(() => assets.WatchFlow(otherUrl));
        var flow = assets.WatchFlow(url);
        using var reader = flow.Topic.Open("shared", () => { }, flow.Authorize, flow.Matches);
        Task<JsonObject> Edit(string before, string after, string target) => runtime.EditAgentAsset(url, owner.PackageName,
            owner.Signer, new() { ["preset"] = target }, "ripgrep", new() { ["edits"] = new JsonArray(
                new JsonObject { ["find"] = before, ["replace"] = after }) }, default);
        await Edit("old", "different preset", WorkspaceIds.New());
        Assert.IsFalse(reader.Read(out _));
        await Edit("old", "first change", preset);
        Assert.IsTrue(reader.Read(out var change));
        var value = flow.Project!(change);
        Assert.AreEqual(url, AssetUrlValue.Read(value!["url"]));
        Assert.AreEqual("minirp://hooks/test.agent_watch/changed", SkillUrlValue.Read(value["source"], "hook"));
        using var newReader = flow.Topic.Open("shared", () => { }, flow.Authorize, flow.Matches);
        Assert.IsFalse(newReader.Read(out _));
        await Edit("first change", "new value", preset);
        runtime.SetEnabled(owner.Id, false, scope);
        Assert.ThrowsExactly<InvalidOperationException>(() => newReader.Read(out _));
        Assert.ThrowsExactly<UnauthorizedAccessException>(() => assets.WatchFlow(url));
    }
}
