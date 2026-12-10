using System.IO.Pipes;

namespace MiniRP.Desktop;

internal enum DesktopLaunchMode { Window, Browser, Service }

internal static class DesktopBackendHost
{
    internal static async Task Run(string root, string name, string browserData, DesktopLaunchMode mode)
    {
        Directory.CreateDirectory(root);
        using var ownership = await Acquire(root);
        var secrets = new DesktopSecretStorage(root);
        var settings = new EnvironmentSettings(root, secrets);
        settings.Load();
        await using var browser = new BrowserHost(root, new DesktopBrowserRuntime(root, browserData, settings["MINIRP_BROWSER"]));
        await using var backend = new DesktopBackend(root, settings, browser, secrets);
        await using var session = new WebSession(backend, settings, root);
        backend.SetInteractions(session.AskBrowser, session.OpenUi);
        browser.Setup = session.InstallBrowser;
        await using var lifetime = new NamedPipeClientStream(".", name, PipeDirection.In, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        await lifetime.ConnectAsync(15_000);
        using var shutdown = new CancellationTokenSource();
        var launcherClosed = StopWhenLauncherCloses(lifetime, shutdown);
        session.Start();
        try { await WebDesktop.Run(session, mode, browser, shutdown.Token); }
        catch (OperationCanceledException) when (shutdown.IsCancellationRequested) { }
        finally
        {
            await shutdown.CancelAsync();
            await launcherClosed;
            backend.SetInteractions(null, null);
            browser.Setup = null;
        }
    }

    private static async Task<FileStream> Acquire(string root)
    {
        var file = Path.Combine(root, ".minirp-desktop-host.lock");
        var deadline = Environment.TickCount64 + 2_000;
        while (true)
        {
            try { return new(file, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
            // A killed launcher closes its pipe before the backend finishes releasing workspace files.
            catch (IOException) when (Environment.TickCount64 < deadline) { await Task.Delay(100).ConfigureAwait(false); }
            catch (IOException error) { throw new IOException("Could not open this workspace. It may already have an active desktop frontend.", error); }
        }
    }

    private static async Task StopWhenLauncherCloses(NamedPipeClientStream lifetime, CancellationTokenSource shutdown)
    {
        try { await lifetime.CopyToAsync(Stream.Null, shutdown.Token); }
        catch (OperationCanceledException) when (shutdown.IsCancellationRequested) { return; }
        catch (IOException) { }
        await shutdown.CancelAsync();
    }
}
