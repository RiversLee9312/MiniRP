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
    public async Task SignedPluginUsesHostCommandsWithoutWorkspaceAndOnlyDeclaredOriginsAndAssets()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        var ct = timeout.Token;
        var root = Directory.CreateTempSubdirectory();
        using var server = new TcpListener(IPAddress.Loopback, 0);
        server.Start();
        var origin = $"http://{server.LocalEndpoint}";
        var host = new AssetCommandHost(root.FullName);
        var native = new[] { "curl", "ffmpeg", "ffprobe" }.All(name => File.Exists(AssetCommandHost.Executable(name)));
        if (Environment.GetEnvironmentVariable("MINIRP_NATIVE_COMMAND_TEST") == "1") Assert.IsTrue(native);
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
                    if (api.http || api.image || api.viewer || api.media.decodeAudio) fail("obsolete API");
                    const skills = await api.skills.list();
                    const media = skills.find(s => s.url === "minirp://skills/minirp.api/media");
                    if (!media || (await api.skills.open(media.url)) !== api.media) fail("missing host Skill");
                    if (api.workspace || skills.some(s => s.name === "workspace")) fail("unauthorized workspace");
                    const guide = await api.library.open(media.documentation);
                    const spec = await guide.transaction("methods","readonly",tx => tx.objectStore("methods").get("ffmpeg"));
                    const root = await guide.transaction("documentation","readonly",tx => tx.objectStore("documentation").get("root"));
                    if (!spec.signature.includes("NativeCommand") || !spec.description.includes("FFmpeg") ||
                        !root.types.NativeCommand.includes("read_assets")) fail("missing FFmpeg contract");
                    await guide.close();
                    const url = "{{{origin}}}/data";
                    for (const args of [["https://other.invalid"], [url,url], ["-L",url], ["--config","-",url],
                        ["--header","Host: other.invalid",url], ["--data-binary","@local",url], ["-o","local",url]]) {
                        let blocked = false;
                        try { await api.network.curl({args}); } catch { blocked = true; }
                        if (!blocked) fail("unrestricted curl");
                    }
                    const response = await api.network.curl({args:["--fail",url], seconds:10});
                    if (response.exit_code) fail(response.stderr);
                    const text = await api.text.decode((await api.assets.read(response.asset_url)).bytes);
                    await api.containerFS.close(response.asset_url);
                    const file = await api.containerFS.getFile(await api.storage.plugin(),"sample.wav",{create:true});
                    const audio = await api.containerFS.open(file,["read","write"]);
                    const result = await api.media.ffmpeg({args:["-v","error","-f","lavfi","-i","sine=duration=0.1","-f","wav",audio],write_assets:[audio]});
                    if (result.exit_code || result.written_assets[0] !== audio) fail(result.stderr);
                    const probe = await api.media.ffprobe({args:["-v","error","-show_entries","format=format_name","-of","json",audio],read_assets:[audio]});
                    if (probe.exit_code) fail(probe.stderr);
                    await api.containerFS.close(audio);
                    return api.text.encode(text + "/" + JSON.parse(probe.output).format.format_name);
                }};
                """);
            var plugin = runtime.Install(archive, false);
            var asset = runtime.OpenAgentAsset("minirp://assets/test.probe/out", plugin.PackageName, plugin.Signer,
                new() { ["preset"] = WorkspaceIds.New() });
            await using var stream = new AssetStream(asset, ct);
            using var reader = new StreamReader(stream);
            Assert.AreEqual("fixture/wav", await reader.ReadToEndAsync(ct));
            CollectionAssert.AreEqual(new[] { "curl", "ffmpeg", "ffprobe" }, calls);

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
