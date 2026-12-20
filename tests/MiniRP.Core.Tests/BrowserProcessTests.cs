using MiniRP.Desktop;
using System.Diagnostics;
using System.Text;

namespace MiniRP.Core.Tests;

[TestClass]
public sealed class BrowserProcessTests
{
    [TestMethod]
    public void CompatibilityLauncherPreservesToolArgumentsEnvironmentAndStreams()
    {
        var root = Path.GetTempPath();
        var tool = Path.Combine(root, "trusted tool");
        var launcher = Path.Combine(root, "compatibility launcher");
        var info = new ProcessStartInfo(tool)
        {
            UseShellExecute = false, WorkingDirectory = root, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardInputEncoding = Encoding.UTF8, StandardOutputEncoding = Encoding.UTF8
        };
        info.ArgumentList.Add("argument with spaces");
        info.ArgumentList.Add("literal; $HOME");
        info.Environment["MINIRP_FIXTURE"] = "fixture";
        DesktopProcess.UseCompatibilityLauncher(info, launcher);
        Assert.AreEqual(launcher, info.FileName);
        CollectionAssert.AreEqual(new[] { tool, "argument with spaces", "literal; $HOME" }, info.ArgumentList.ToArray());
        Assert.AreEqual(root, info.WorkingDirectory);
        Assert.AreEqual("fixture", info.Environment["MINIRP_FIXTURE"]);
        Assert.IsTrue(info.RedirectStandardInput && info.RedirectStandardOutput && info.RedirectStandardError && info.CreateNoWindow);
        Assert.AreEqual(Encoding.UTF8, info.StandardInputEncoding);
        Assert.AreEqual(Encoding.UTF8, info.StandardOutputEncoding);
        Assert.IsFalse(info.UseShellExecute);
    }

    [TestMethod]
    public void CompatibilityLauncherRejectsImplicitToolPathsAndShellArguments()
    {
        var root = Path.GetTempPath();
        var launcher = Path.Combine(root, "compatibility launcher");
        var tool = Path.Combine(root, "trusted tool");
        Assert.ThrowsExactly<ArgumentException>(() => DesktopProcess.UseCompatibilityLauncher(new("node"), launcher));
        Assert.ThrowsExactly<ArgumentException>(() => DesktopProcess.UseCompatibilityLauncher(new(tool) { UseShellExecute = true }, launcher));
        Assert.ThrowsExactly<ArgumentException>(() => DesktopProcess.UseCompatibilityLauncher(new(tool) { Arguments = "raw arguments" }, launcher));
    }

    [TestMethod]
    public async Task DriverInputIsPrivateAndItsPipeRemainsOpenUntilBackendClosesIt()
    {
        const string input = "private-driver-input-fixture";
        var fixture = Directory.CreateTempSubdirectory("minirp-window-pipe-");
        try
        {
            var script = Path.Combine(fixture.FullName, "window.mjs");
            await File.WriteAllTextAsync(script, """
                import { createInterface } from 'node:readline';
                const input = createInterface({ input: process.stdin });
                input.on('line', line => {
                    if (process.argv.length !== 2 || line !== 'private-driver-input-fixture') process.exit(2);
                    process.stdout.write('ready\n');
                });
                """);
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            await using var process = BrowserProcess.StartDriver(BrowserSelection.Node, fixture.FullName, [script]);
            await process.StandardInput.WriteAsync(Encoding.UTF8.GetBytes(input + "\n"), deadline.Token);
            await process.StandardInput.FlushAsync(deadline.Token);
            var exit = process.Exit(deadline.Token);
            using var output = new StreamReader(process.StandardOutput, leaveOpen: true);
            Assert.AreEqual("ready", await output.ReadLineAsync(deadline.Token));
            Assert.IsFalse(exit.IsCompleted, "The backend still owns the pipe.");
            await process.StandardInput.DisposeAsync();
            Assert.AreEqual(0, await exit);
        }
        finally { fixture.Delete(recursive: true); }
    }
}
