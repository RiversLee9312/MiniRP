using System.Diagnostics;
using System.Globalization;

namespace MiniRP.Desktop;

internal sealed class BrowserSetupDeferredException() : IOException("Browser download deferred. The next browser request can try again.");

internal static class BrowserSetupUi
{
    private const string Title = "MiniRP browser runtime";
    private const string Continue = "Download and continue";
    private const string Later = "Later";

    public static async Task<string> Desktop(CefRuntimeRelease release,
        Func<Action<CefInstallProgress>, CancellationToken, Task<string>> install, CancellationToken token)
    {
        if (OperatingSystem.IsWindows())
        {
            var helper = BrowserSelection.Helper("minirp-webview2");
            await using var prompt = BrowserProcess.Start(helper, "confirm", release.DownloadBytes.ToString(CultureInfo.InvariantCulture));
            var result = await prompt.Exit(token);
            if (result != 0) throw new BrowserSetupDeferredException();
            var control = Directory.CreateTempSubdirectory("minirp-browser-setup-");
            try
            {
                await using var progress = BrowserProcess.Start(helper, "progress", control.FullName);
                return await WithWindow(install, update =>
                {
                    var next = Path.Combine(control.FullName, "next");
                    var percent = update.Phase == "downloading" ? Percent(update) : -1;
                    File.WriteAllText(next, percent.ToString(CultureInfo.InvariantCulture));
                    File.Move(next, Path.Combine(control.FullName, "minirp-progress"), overwrite: true);
                }, progress.Exit, () => File.WriteAllText(Path.Combine(control.FullName, "minirp-done"), ""), token);
            }
            finally { BrowserProcess.Delete(control); }
        }
        if (BrowserSelection.FindOnPath("zenity") is { } zenity)
        {
            await using var prompt = BrowserProcess.Start(zenity, "--question", "--no-markup", "--title=" + Title,
                "--text=" + Describe(release), "--ok-label=" + Continue, "--cancel-label=" + Later);
            if (await prompt.Exit(token) != 0) throw new BrowserSetupDeferredException();
            var info = new ProcessStartInfo(zenity) { UseShellExecute = false, RedirectStandardInput = true };
            foreach (var argument in new[] { "--progress", "--no-markup", "--auto-close", "--title=" + Title,
                    "--text=Preparing CEF…", "--percentage=0" })
                info.ArgumentList.Add(argument);
            using var process = Process.Start(info) ?? throw new IOException("Could not open download progress.");
            async Task<int> Exit(CancellationToken stopping)
            {
                await process.WaitForExitAsync(stopping);
                return process.ExitCode;
            }
            void Write(string line)
            {
                try { process.StandardInput.WriteLine(line); process.StandardInput.Flush(); }
                catch (IOException) { }
            }
            try
            {
                return await WithWindow(install, update => Write("# " + Describe(update) + "\n" + Percent(update)),
                    Exit, () => Write("100"), token);
            }
            finally
            {
                if (!process.HasExited)
                {
                    try { process.Kill(entireProcessTree: true); }
                    catch (InvalidOperationException) { }
                }
            }
        }
        throw new IOException("Install Zenity to approve the browser download from the MiniRP window.");
    }

    private static async Task<string> WithWindow(Func<Action<CefInstallProgress>, CancellationToken, Task<string>> install,
        Action<CefInstallProgress> progress, Func<CancellationToken, Task<int>> waitForWindow, Action complete, CancellationToken token)
    {
        using var stopping = CancellationTokenSource.CreateLinkedTokenSource(token);
        var result = install(progress, stopping.Token);
        var closed = waitForWindow(stopping.Token);
        try
        {
            if (await Task.WhenAny(result, closed) == closed && !result.IsCompleted)
                await stopping.CancelAsync();
            return await result;
        }
        finally
        {
            complete();
            await Task.WhenAny(closed, Task.Delay(600));
            await stopping.CancelAsync();
            try { await closed; }
            catch (OperationCanceledException) { }
        }
    }

    private static string Describe(CefRuntimeRelease release) =>
        $"MiniRP needs CEF to open its WebUI window and let local page fetching read pages. Download size: {release.DownloadBytes / 1048576d:F0} MiB.";
    private static int Percent(CefInstallProgress p) => p.Phase == "downloading" && p.TotalBytes > 0
        ? (int)Math.Clamp(100d * p.BytesReceived / p.TotalBytes, 0, 99) : 99;
    private static string Describe(CefInstallProgress p) => p.Phase switch
    {
        "downloading" => $"Downloading CEF… {Percent(p)}%",
        "verifying" => "Verifying the browser download…",
        "extracting" => "Installing CEF…",
        _ => "Checking browser capabilities…"
    };
}
