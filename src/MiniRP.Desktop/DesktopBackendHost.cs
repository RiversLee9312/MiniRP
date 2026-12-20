using System.IO.Pipes;

namespace MiniRP.Desktop;

internal enum DesktopLaunchMode { Window, Browser, Service }

internal static class DesktopBackendHost
{
    internal static Task Run(string root, string name, string browserData, DesktopLaunchMode mode) =>
        Run(root, browserData, mode, CancellationToken.None, name);

    internal static Task RunInProcess(string root, string browserData, DesktopLaunchMode mode, CancellationToken token,
        Func<string, CancellationToken, Task>? nativeWindow = null) =>
        Run(root, browserData, mode, token, null, nativeWindow);

    private static async Task Run(string root, string browserData, DesktopLaunchMode mode,
        CancellationToken token, string? name, Func<string, CancellationToken, Task>? nativeWindow = null)
    {
        Directory.CreateDirectory(root);
        using var ownership = await Acquire(root, token);
        var secrets = new DesktopSecretStorage(root);
        var settings = new EnvironmentSettings(root, secrets);
        settings.Load();
        await using var browser = new BrowserHost(root, new DesktopBrowserRuntime(root, browserData, settings["MINIRP_BROWSER"]));
        await using var backend = new DesktopBackend(root, settings, browser, secrets);
        await using var session = new WebSession(backend, settings, root);
        backend.SetInteractions(session.AskBrowser, session.OpenUi);
        browser.Setup = session.InstallBrowser;
        await using var lifetime = name is null ? null : new NamedPipeClientStream(".", name, PipeDirection.In,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        if (lifetime is not null) await lifetime.ConnectAsync(15_000, token);
        using var shutdown = CancellationTokenSource.CreateLinkedTokenSource(token);
        var launcherClosed = lifetime is null ? Task.CompletedTask : StopWhenLauncherCloses(lifetime, shutdown);
        session.Start();
        try { await WebDesktop.Run(session, mode, browser, shutdown.Token, nativeWindow); }
        catch (OperationCanceledException) when (shutdown.IsCancellationRequested) { }
        finally
        {
            await shutdown.CancelAsync();
            await launcherClosed;
            // Keep the host request and event pumps active until the Core
            // has frozen, committed and closed its resident workspaces.
            using var closeLimit = new CancellationTokenSource(TimeSpan.FromMinutes(2));
            try { await backend.Query(new System.Text.Json.Nodes.JsonObject { ["op"] = "_workspace_shutdown" }, closeLimit.Token); }
            catch (Exception error) when (error is IOException or OperationCanceledException or InvalidOperationException)
            { System.Diagnostics.Trace.WriteLine(error.Message); }
            backend.SetInteractions(null, null);
            browser.Setup = null;
        }
    }

    private static async Task<FileStream> Acquire(string root, CancellationToken token)
    {
        var file = Path.Combine(root, ".minirp-desktop-host.lock");
        var deadline = Environment.TickCount64 + 2_000;
        while (true)
        {
            token.ThrowIfCancellationRequested();
            try { return new(file, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
            // A killed launcher closes its pipe before the backend finishes releasing workspace files.
            catch (IOException) when (Environment.TickCount64 < deadline) { await Task.Delay(100, token).ConfigureAwait(false); }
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
