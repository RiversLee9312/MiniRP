using System.Diagnostics;
using System.Text;
using System.Text.Json.Nodes;
using MiniRP.Desktop;

namespace MiniRP.Core.Tests;

[TestClass]
public sealed class OutputCompletenessTests
{
    [TestMethod]
    public async Task SessionPaginationReturnsCompleteLongNonBmpMessages()
    {
        var root = ExtensionTestFixtures.NewRoot();
        try
        {
            var workspace = new Workspace(root);
            var preset = workspace.InitialPreset().Id;
            workspace.Select(preset, null);
            workspace.Save();
            var room = workspace.ChatId;
            var longText = "start-" + new string('a', 8190) + "\U0001F600" + new string('b', 12000) + "-tail";
            var secondText = "second-" + new string('c', 9000) + "\U0001F642-end";
            using (var db = new MemoryDb(SessionFiles.Conversation(workspace.ChatRoot, "chat")))
            {
                db.Write("_context/history", new JsonArray(
                    new JsonObject { ["role"] = "user", ["content"] = longText },
                    new JsonObject { ["role"] = "assistant", ["content"] = secondText },
                    new JsonObject { ["role"] = "user", ["_harness_hidden"] = true, ["content"] = "hidden" }).ToJsonString(),
                    internalWrite: true);
            }
            using var signer = ExtensionTestFixtures.Certificate();
            var archive = ExtensionTestFixtures.Pack(root, "sessions", signer, """
                {"id":"sessions","packageName":"test.sessions","name":"Sessions","apiVersion":2,"entry":"index.js",
                 "permissions":["harness.read"],"actions":{"handlers":{"run":"run"}},
                 "hooks":{"plugin.command":"minirp://actions/test.sessions/hooks/run"}}
                """, PluginLibraryProbe.Source + """
                globalThis.handlers = { async run(event, api) {
                  const first = await sessionView(api, "session", {preset:event.preset, room:event.room, offset:0, limit:1});
                  const second = await sessionView(api, "session", {preset:event.preset, room:event.room, offset:1, limit:1});
                  await fixtureRecord(api, {scope:"preset", key:"result", content: JSON.stringify({first, second})});
                } };
                """);
            await using var engine = new Engine(root);
            using var scripts = new PluginScripts();
            engine.Dispatch(new() { ["op"] = "plugin_install", ["path"] = archive });
            await ExtensionTestFixtures.Until(engine, "plugin", scripts);
            engine.Dispatch(new() { ["op"] = "plugin_command", ["id"] = "sessions",
                ["arguments"] = new JsonObject { ["preset"] = preset, ["room"] = room } });
            var probe = new PluginLibraryProbe(root, "test.sessions", signer, preset);
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            string? text = null;
            while ((text = probe.Get("result")) is null)
            {
                foreach (var item in engine.Poll().OfType<JsonObject>())
                    ExtensionTestFixtures.Process(engine, item, scripts, deadline.Token);
                await Task.Delay(8, deadline.Token);
            }
            var result = JsonValues.ParseObject(text);
            var first = result.GetArray("first");
            Assert.AreEqual(1, first.Count);
            Assert.AreEqual("user", first[0].GetString("role"));
            Assert.AreEqual(longText, first[0].GetString("text"));
            var second = result.GetArray("second");
            Assert.AreEqual(1, second.Count);
            Assert.AreEqual("assistant", second[0].GetString("role"));
            Assert.AreEqual(secondText, second[0].GetString("text"));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [TestMethod]
    public async Task FfprobeActionReturnsCompleteOutputAndHonorsExplicitDestination()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var outputText = new string('x', 12 * 1024) + "\U0001F600-tail";
            var stderrText = new string('e', 3000) + "\U0001F642-last-error\n";
            HostPort? port = null;
            JsonObject? hostRequest = null;
            port = new(request =>
            {
                hostRequest = request;
                var directory = Path.Combine(root.FullName, "ffmpeg-runs", request.GetString("run"));
                File.WriteAllText(Path.Combine(directory, "stdout"), outputText, new UTF8Encoding(false));
                port!.Reply(new() { ["id"] = request.GetString("id"), ["result"] = new JsonObject
                {
                    ["exit_code"] = 0, ["stderr"] = stderrText
                } });
            });
            var written = new MemoryStream();
            const string destination = "minirp://assets/test.fixture/out";
            var commands = new AgentAssetCommand(port, root.FullName, _ => throw new UnauthorizedAccessException(),
                url => async (stream, ct) =>
                {
                    Assert.AreEqual(destination, url);
                    await stream.CopyToAsync(written, ct);
                    return new JsonObject { ["asset_url"] = url };
                }, (_, _, _) => throw new AssertFailedException("Unexpected output capture."));
            var turn = new AgentSkill.Turn([commands.Media("ffprobe", true, "chat")], ["FFprobe"]);
            var result = await turn.Invoke("run", new()
            {
                ["args"] = new JsonArray("-version"),
                ["assetUrl"] = AssetUrlValue.Write(destination)
            }, default, "FFprobe");
            Assert.IsNotNull(result);
            Assert.AreEqual("ffmpeg_run", hostRequest!.GetString("kind"));
            Assert.AreEqual(0, result.GetInt32("exitCode", -1));
            Assert.AreEqual(outputText, result.GetString("output"));
            Assert.AreEqual(stderrText, result.GetString("stderr"));
            Assert.AreEqual(destination, AssetUrlValue.Read(result["assetUrl"]));
            Assert.AreEqual(0, result.GetArray("writtenAssets").Count);
            Assert.AreEqual(Encoding.UTF8.GetByteCount(outputText), result.GetInt32("bytes"));
            Assert.AreEqual(outputText, Encoding.UTF8.GetString(written.ToArray()));

            var denied = new AgentAssetCommand(port, root.FullName, _ => throw new UnauthorizedAccessException(),
                _ => (_, _) => throw new UnauthorizedAccessException("The Asset is read-only."),
                (_, _, _) => throw new AssertFailedException("Unexpected output capture."));
            var deniedTurn = new AgentSkill.Turn([denied.Media("ffprobe", true, "chat")], ["FFprobe"]);
            await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(() => deniedTurn.Invoke("run", new()
            {
                ["args"] = new JsonArray("-version"),
                ["assetUrl"] = AssetUrlValue.Write(destination)
            }, default, "FFprobe"));
        }
        finally { root.Delete(true); }
    }

    [TestMethod]
    public async Task FfprobeActionReturnsCompleteOutputWithInternalAsset()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var outputText = new string('y', 12 * 1024) + "\U0001F600-end";
            HostPort? port = null;
            port = new(request =>
            {
                var directory = Path.Combine(root.FullName, "ffmpeg-runs", request.GetString("run"));
                File.WriteAllText(Path.Combine(directory, "stdout"), outputText, new UTF8Encoding(false));
                port!.Reply(new() { ["id"] = request.GetString("id"), ["result"] = new JsonObject { ["exit_code"] = 0 } });
            });
            const string capturedUrl = "minirp://assets/minirp.agent/fixture";
            var captured = new MemoryStream();
            var commands = new AgentAssetCommand(port, root.FullName, _ => throw new UnauthorizedAccessException(),
                _ => throw new UnauthorizedAccessException(),
                async (_, stream, ct) =>
                {
                    await stream.CopyToAsync(captured, ct);
                    return capturedUrl;
                });
            var turn = new AgentSkill.Turn([commands.Media("ffprobe", true, "chat")], ["FFprobe"]);
            var result = await turn.Invoke("run", new() { ["args"] = new JsonArray("-version") }, default, "FFprobe");
            Assert.IsNotNull(result);
            Assert.AreEqual(outputText, result.GetString("output"));
            Assert.AreEqual(capturedUrl, AssetUrlValue.Read(result["assetUrl"]));
            Assert.AreEqual(outputText, Encoding.UTF8.GetString(captured.ToArray()));
        }
        finally { root.Delete(true); }
    }

    [TestMethod]
    public async Task NativeCommandCapturesCompleteStderrAndReportsTheResourceLimit()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var python = PythonExecutable();
            var script = Path.Combine(root.FullName, "fake_ffprobe.py");
            const string stdout = "{\"format\":{\"format_name\":\"synthetic\"}}\U0001F600\U0001F600";
            var stderr = new string('e', 3000) + "\U0001F642" + new string('t', 600) + "\nLAST-ERROR-LINE\n";
            await File.WriteAllTextAsync(script, """
                import sys
                stdout = ('{"format":{"format_name":"synthetic"}}' + '\U0001F600' * 2)
                stderr = ('e' * 3000) + '\U0001F642' + ('t' * 600) + '\nLAST-ERROR-LINE\n'
                sys.stdout.buffer.write(stdout.encode('utf-8'))
                sys.stderr.buffer.write(stderr.encode('utf-8'))
                sys.exit(3)
                """);
            var host = new AssetCommandHost(root.FullName, _ => python);
            const string run = "0123456789ab";
            var directory = Directory.CreateDirectory(Path.Combine(root.FullName, "ffmpeg-runs", run));
            var response = await host.Handle(new()
            {
                ["run"] = run, ["tool"] = "ffprobe", ["seconds"] = 15,
                ["args"] = new JsonArray(script)
            }, default);
            Assert.AreEqual(3, response.GetInt32("exit_code"));
            Assert.AreEqual(stderr, response.GetString("stderr"));
            Assert.AreEqual(Encoding.UTF8.GetByteCount(stderr), Encoding.UTF8.GetByteCount(response.GetString("stderr")));
            StringAssert.EndsWith(response.GetString("stderr"), "LAST-ERROR-LINE\n");
            Assert.AreEqual(stdout, await File.ReadAllTextAsync(Path.Combine(directory.FullName, "stdout"), Encoding.UTF8));

            var limited = Path.Combine(directory.FullName, "limited-stderr");
            using var source = new MemoryStream(Encoding.UTF8.GetBytes("0123456789abcdefghij"));
            var error = await Assert.ThrowsExactlyAsync<IOException>(() =>
                AssetCommandHost.ReadErrors(source, limited, "ffprobe", default, 8));
            StringAssert.Contains(error.Message, "exceeded the Asset size limit.");
        }
        finally { root.Delete(recursive: true); }
    }

    private static string PythonExecutable()
    {
        foreach (var name in OperatingSystem.IsWindows() ? new[] { "python", "python3" } : new[] { "python3", "python" })
        {
            try
            {
                var info = new ProcessStartInfo(name) { UseShellExecute = false, RedirectStandardOutput = true,
                    RedirectStandardError = true, CreateNoWindow = true };
                info.ArgumentList.Add("-c");
                info.ArgumentList.Add("import sys; print(sys.executable)");
                using var probe = Process.Start(info);
                if (probe is null) continue;
                var path = probe.StandardOutput.ReadToEnd().Trim();
                if (!probe.WaitForExit(5000) || probe.ExitCode != 0 || !File.Exists(path)) continue;
                return path;
            }
            catch (System.ComponentModel.Win32Exception) { }
        }
        Assert.Inconclusive("Python is required for the synthetic native command fixture.");
        return "";
    }
}
