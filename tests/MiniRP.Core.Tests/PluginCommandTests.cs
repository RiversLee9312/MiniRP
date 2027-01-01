using System.Net;
using System.Net.Sockets;
using System.Text.Json.Nodes;
using MiniRP.Desktop;
using static MiniRP.Core.Tests.ExtensionTestFixtures;

namespace MiniRP.Core.Tests;

[TestClass]
public sealed class PluginCommandTests
{
    [TestMethod]
    public async Task DiscoveredHostSkillsOpenTheSameAuthorizedMethodsAndReferenceLibraries()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            using var signer = Certificate();
            using var scripts = new PluginScripts();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(45));
            HostPort? port = null;
            port = new(item => Assert.IsTrue(Script(port!, scripts, item, timeout.Token)));
            await using var runtime = new PluginRuntime(root.FullName, port, _ => { }, (_, _, _, _, _) => throw new AssertFailedException());
            runtime.Load();
            var archive = Pack(root.FullName, "directory", signer, """
                {"name":"Directory","packageName":"test.directory","id":"directory","apiVersion":2,"entry":"index.js",
                 "permissions":["harness.read"],"actions":{"handlers":{"run":"run"}},
                 "assets":[{"type":"dynamic","id":"out","handler":"minirp://hooks/test.directory/run",
                   "mimeType":"text/plain","accessibility":"public"}]}
                """, """
                globalThis.handlers = { async run(_, api) {
                    const names = new Set();
                    for (const item of await api.Skills.list()) {
                        if (!item.url.href.startsWith("minirp://skills/minirp.api/")) continue;
                        const skill = await api.Skills.open(item.url);
                        if (!skill || api[item.name] !== skill || names.has(item.name))
                            throw new Error("Invalid Skill projection " + item.name);
                        names.add(item.name);
                        await using db = await api.Library.read(item.documentation);
                        const [doc] = await Selector.where(Selector.key().eq("root")).select(db.tables.metadata).result();
                        if (doc.name !== item.name || !Number.isInteger(doc.version) || doc.version < 1 ||
                            !doc.title || !doc.summary || !doc.access || "service" in doc)
                            throw new Error("Wrong metadata " + item.name);
                        const declared = new Set();
                        const keys = {key: Selector.key()};
                        for (const row of await Selector.all().select(db.tables.actions).result(keys)) declared.add("a:" + row.key);
                        for (const row of await Selector.all().select(db.tables.hooks).result(keys)) declared.add("h:" + row.key);
                        const clientId = "minirp.api." + item.name + "." + item.name;
                        const [client] = await Selector.where(Selector.key().eq(clientId)).select(db.tables.exportedTypes).result();
                        for (const key of Object.keys(client?.fields ?? {})) declared.add("p:" + key);
                        for (const key of Object.keys(skill))
                            if (!declared.has("a:" + key) && !declared.has("h:" + key) && !declared.has("p:" + key))
                                throw new Error("Missing documentation " + item.name + "." + key);
                        if (item.name === "Sessions" && (declared.has("a:send") || client.methods.send || skill.send))
                            throw new Error("Write capability leaked into read-only projection");
                    }
                    for (const name of ["Harness","Sessions","Ripgrep","FFmpeg","FFprobe","Library","ContainerFS","CodeMode"])
                        if (!names.has(name)) throw new Error("Missing Skill " + name);
                    return api.Text.encode("verified");
                }};
                """);
            var plugin = runtime.Install(archive, false);
            var output = runtime.OpenAgentAsset("minirp://assets/test.directory/out", plugin.PackageName, plugin.Signer,
                new() { ["preset"] = WorkspaceIds.New() });
            await using var stream = new AssetStream(output, timeout.Token);
            using var reader = new StreamReader(stream);
            Assert.AreEqual("verified", await reader.ReadToEndAsync(timeout.Token));
        }
        finally { root.Delete(true); }
    }

    [TestMethod]
    public void OnlySignedPluginsReceiveHostCommandSkillsAndCurlRequiresHttp()
    {
        var caller = new PluginPackage("reader", "Reader", "", new() { ["packageName"] = "test.reader" }, Signer: new string('b', 64));
        foreach (var grant in new[] { false, true, false })
        {
            caller.Manifest["permissions"] = grant ? new JsonArray("http") : new JsonArray();
            var bindings = PluginRuntime.HostSkillBindings(caller);
            Assert.AreEqual(grant, bindings.ContainsKey("curl"));
            foreach (var name in new[] { "Curl", "FFmpeg", "FFprobe" })
            {
                var id = name.ToLowerInvariant();
                var method = id + ".run";
                Assert.ThrowsExactly<UnauthorizedAccessException>(() => PluginRuntime.RequireHostSkill(caller with { Signer = "" }, method));
                if (name == "Curl" && !grant)
                {
                    Assert.ThrowsExactly<UnauthorizedAccessException>(() => PluginRuntime.RequireHostSkill(caller, method));
                    continue;
                }
                PluginRuntime.RequireHostSkill(caller, method);
                Assert.AreEqual(name, bindings[id].GetString("name"));
                Assert.AreEqual("run", JsonValues.GetText(bindings[id].GetArray("methods").Single()));
            }
            foreach (var old in new[] { "network.curl", "media.ffmpeg", "media.ffprobe" })
                Assert.ThrowsExactly<UnauthorizedAccessException>(() => PluginRuntime.RequireHostSkill(caller, old));
        }
    }

    [TestMethod]
    public Task SignedPluginUsesHostCommandsWithoutWorkspaceAndOnlyDeclaredOriginsAndAssets() =>
        ExerciseSignedPluginCommands(includeMedia: true,
            requireNative: Environment.GetEnvironmentVariable("MINIRP_NATIVE_COMMAND_TEST") == "1");

    [TestMethod]
    public Task PublishedCurlRuntimeServesSignedPluginWithoutMediaRuntime()
    {
        if (Environment.GetEnvironmentVariable("MINIRP_NATIVE_CURL_TEST") != "1")
            Assert.Inconclusive("Set MINIRP_NATIVE_CURL_TEST=1 with the verified Curl runtime.");
        return ExerciseSignedPluginCommands(includeMedia: false, requireNative: true);
    }

    private static async Task ExerciseSignedPluginCommands(bool includeMedia, bool requireNative)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        var ct = timeout.Token;
        var root = Directory.CreateTempSubdirectory();
        using var server = new TcpListener(IPAddress.Loopback, 0);
        server.Start();
        var origin = $"http://{server.LocalEndpoint}";
        var host = new AssetCommandHost(root.FullName);
        var commands = includeMedia ? new[] { "curl", "ffmpeg", "ffprobe" } : new[] { "curl" };
        var native = commands.All(name => File.Exists(AssetCommandHost.Executable(name)));
        if (requireNative) Assert.IsTrue(native);
        var calls = new List<string>();
        try
        {
            using var signer = Certificate();
            using var scripts = new PluginScripts();
            HostPort? port = null;
            port = new(item =>
            {
                if (Script(port!, scripts, item, ct)) return;
                calls.Add(item.GetString("tool"));
                _ = Respond(item);
            });
            await using var runtime = new PluginRuntime(root.FullName, port, _ => { }, (_, _, _, _, _) => throw new AssertFailedException());
            runtime.Load();
            var archive = Pack(root.FullName, "probe", signer, $$$"""
                {"name":"Probe","packageName":"test.probe","id":"probe","apiVersion":2,"entry":"index.js",
                 "permissions":["http"],"network":["{{{origin}}}"],"actions":{"handlers":{"run":"run"}},
                 "assets":[{"type":"dynamic","id":"out","handler":"minirp://hooks/test.probe/run",
                   "mimeType":"text/plain","accessibility":"public"}]}
                """, $$$"""
                globalThis.handlers = { async run(_, api) {
                    const fail = message => { throw new Error(message); };
                    if (api.http || api.image || api.viewer || api.Media || api.Network) fail("obsolete API");
                    const skills = await api.Skills.list();
                    const media = skills.find(s => s.url.href === "minirp://skills/minirp.api/FFmpeg");
                    if (!media || (await api.Skills.open(media.url)) !== api.FFmpeg) fail("missing host Skill");
                    if (api.Workspace || skills.some(s => s.name === "Workspace")) fail("unauthorized workspace");
                    for (const name of ["Curl","FFmpeg","FFprobe"]) {
                        const found = skills.find(s => s.name === name);
                        if (!found || (await api.Skills.open(found.url)) !== api[name]) fail("missing command " + name);
                        for (const input of [{args:["-version"],read_assets:[]},{args:[1]},{args:[],seconds:1.5},
                            {args:["-version"],writeAssets:["not-an-asset"]},{args:["-version"],stdinAsset:"minirp://assets/test.foreign/unknown"}]) {
                            let blocked = false;
                            try { await api[name].run(input); } catch { blocked = true; }
                            if (!blocked) fail("invalid command accepted");
                        }
                    }
                    await using guide = await api.Library.read(media.documentation);
                    const [spec] = await Selector.where(Selector.key().eq("run")).select(guide.tables.actions).result();
                    const [root] = await Selector.where(Selector.key().eq("root")).select(guide.tables.metadata).result();
                    const commandId = "minirp.api.CodeMode.NativeCommand";
                    const [imported] = await Selector.where(Selector.key().eq(commandId)).select(guide.tables.importedTypes).result();
                    if (root.name !== "FFmpeg" || spec.arguments[0].type !== commandId || !spec.desc.includes("FFmpeg") ||
                        imported?.id !== commandId || !spec.example.plugin) fail("missing FFmpeg contract");
                    await guide.finish();
                    const types = skills.find(s => s.name === "CodeMode");
                    await using declarations = await api.Library.read(types.documentation);
                    const [command] = await Selector.where(Selector.key().eq(imported.id)).select(declarations.tables.exportedTypes).result();
                    if (command?.id !== commandId || command.fields.readAssets.type !== "minirp.api.Assets.AssetURL[]" ||
                        !command.fields.readAssets.optional)
                        fail("missing command input type");
                    await declarations.finish();
                    const url = "{{{origin}}}/data";
                    for (const args of [["https://other.invalid"], [url,url], ["-L",url], ["--config","-",url],
                        ["--header","Host: other.invalid",url], ["--data-binary","@local",url], ["-o","local",url]]) {
                        let blocked = false;
                        try { await api.Curl.run({args}); } catch { blocked = true; }
                        if (!blocked) fail("unrestricted curl");
                    }
                    const response = await api.Curl.run({args:["--fail",url], seconds:10});
                    if (response.exitCode !== 0 || "exit_code" in response || "asset_url" in response) fail(response.stderr || "invalid Curl result");
                    const text = await api.Text.decode((await api.Assets.read(response.assetUrl)).bytes);
                    await api.ContainerFS.close(response.assetUrl);
                    if (!{{{(includeMedia ? "true" : "false")}}}) return api.Text.encode(text);
                    const file = await api.ContainerFS.getFile(await api.Storage.getContainerAssetURL("plugin", {}),"sample.wav",{create:true});
                    const audio = await api.ContainerFS.open(file,["read","write"]);
                    const result = await api.FFmpeg.run({args:["-v","error","-f","lavfi","-i","sine=duration=0.1","-f","wav",audio.href],writeAssets:[audio]});
                    if (result.exitCode || result.writtenAssets[0]?.href !== audio.href) fail(result.stderr);
                    const probe = await api.FFprobe.run({args:["-v","error","-show_entries","format=format_name","-of","json",audio.href],readAssets:[audio]});
                    if (probe.exitCode !== 0 || "written_assets" in probe) fail(probe.stderr || "invalid FFprobe result");
                    await api.ContainerFS.close(audio);
                    return api.Text.encode(text + "/" + JSON.parse(probe.output).format.format_name);
                }};
                """);
            var plugin = runtime.Install(archive, false);
            var asset = runtime.OpenAgentAsset("minirp://assets/test.probe/out", plugin.PackageName, plugin.Signer,
                new() { ["preset"] = WorkspaceIds.New() });
            await using var stream = new AssetStream(asset, ct);
            using var reader = new StreamReader(stream);
            Assert.AreEqual(includeMedia ? "fixture/wav" : "fixture", await reader.ReadToEndAsync(ct));
            CollectionAssert.AreEqual(commands, calls);

            async Task Respond(JsonObject item)
            {
                var reply = new JsonObject { ["id"] = item.GetString("id") };
                try
                {
                    var tool = item.GetString("tool");
                    if (native)
                    {
                        var serving = tool == "curl" ? Serve() : Task.CompletedTask;
                        reply["result"] = await host.Handle(item, ct);
                        await serving;
                    }
                    else
                    {
                        var dir = Path.Combine(root.FullName, tool == "curl" ? "curl-runs" : "ffmpeg-runs", item.GetString("run"));
                        if (tool == "ffmpeg") File.WriteAllText(Path.Combine(dir, "write-0"), "wave");
                        if (tool == "ffprobe") Assert.AreEqual("wave", File.ReadAllText(Path.Combine(dir, "read-0")));
                        File.WriteAllText(Path.Combine(dir, "stdout"), tool switch
                        {
                            "curl" => "fixture", "ffprobe" => """{"format":{"format_name":"wav"}}""", _ => ""
                        });
                        reply["result"] = new JsonObject { ["exit_code"] = 0 };
                    }
                }
                catch (Exception ex) { reply["error"] = ex.Message; }
                port!.Reply(reply);
            }

            async Task Serve()
            {
                using var client = await server.AcceptTcpClientAsync(ct);
                var socket = client.GetStream();
                using var request = new StreamReader(socket);
                Assert.AreEqual("GET /data HTTP/1.1", await request.ReadLineAsync(ct));
                while (await request.ReadLineAsync(ct) is { Length: > 0 }) { }
                await socket.WriteAsync("HTTP/1.1 200 OK\r\nContent-Length: 7\r\nConnection: close\r\n\r\nfixture"u8.ToArray(), ct);
            }
        }
        finally { root.Delete(true); }
    }
}
