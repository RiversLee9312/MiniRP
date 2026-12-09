using System.Collections.Concurrent;
using System.IO.Pipes;
using System.Text.Json.Nodes;
using MiniRP.Protocol;

namespace MiniRP.Cli;

/// <summary>The only process that opens Harness and chooses the active desktop frontend.</summary>
internal sealed class DesktopBackendHost(DesktopBackend backend, BrowserHost browser, EnvironmentSettings settings,
    DesktopProcessPipe pipe, string root) : IAsyncDisposable
{
    private readonly CancellationTokenSource terminal = new();
    private readonly SemaphoreSlim subscription = new(1);
    private readonly ConcurrentDictionary<string, Func<Action<CefInstallProgress>, CancellationToken, Task<string>>> downloads = new();
    private CancellationTokenSource? forwarding;
    private Task feed = Task.CompletedTask;
    private int webActive;

    internal static async Task Run(string root, string name, string browserData, bool web)
    {
        Directory.CreateDirectory(root);
        using var ownership = await Acquire(root);
        await using var transport = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        await transport.ConnectAsync(15_000);
        var secrets = new DesktopSecretStorage(root);
        var settings = new EnvironmentSettings(root, secrets);
        settings.Load();
        await using var browser = new BrowserHost(root, new DesktopBrowserRuntime(root, browserData, settings["MINIRP_BROWSER"]));
        await using var backend = new DesktopBackend(root, settings, browser, secrets, web);
        await using var pipe = new DesktopProcessPipe(transport);
        await using var host = new DesktopBackendHost(backend, browser, settings, pipe, root);
        backend.SetInteractions(host.PickInTerminal);
        browser.Setup = host.OfferBrowser;
        pipe.Start(host.Dispatch);
        await pipe.Completion;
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

    private async Task<JsonObject> Dispatch(string method, JsonObject input, CancellationToken token)
    {
        if (method == "ready") return new();
        if (method == "web")
        {
            await RunWeb(input, token).ConfigureAwait(false);
            return new();
        }

        using var active = CancellationTokenSource.CreateLinkedTokenSource(token, terminal.Token);
        active.Token.ThrowIfCancellationRequested();
        switch (method)
        {
            case "send":
                if (input.GetString("op") == "configure") settings.Load();
                backend.Send(input);
                break;
            case "query": return await backend.Query(input, active.Token).ConfigureAwait(false);
            case "binary": return new() { ["data"] = Convert.ToBase64String(backend.TakeBinary(input.GetString("transfer"))) };
            case "subscribe": await Subscribe(active.Token).ConfigureAwait(false); break;
            case "unsubscribe": await Unsubscribe().ConfigureAwait(false); break;
            case "browser_download": return await DownloadBrowser(input, active.Token).ConfigureAwait(false);
            default: throw new ArgumentException("Unknown desktop backend operation.");
        }
        return new();
    }

    private async Task Subscribe(CancellationToken cancellation)
    {
        await subscription.WaitAsync(cancellation).ConfigureAwait(false);
        try
        {
            if (forwarding is not null) throw new InvalidOperationException("The terminal is already subscribed.");
            forwarding = CancellationTokenSource.CreateLinkedTokenSource(terminal.Token);
            feed = Forward(forwarding.Token);
        }
        finally { subscription.Release(); }
    }

    private async Task Unsubscribe()
    {
        await subscription.WaitAsync().ConfigureAwait(false);
        try
        {
            if (forwarding is null) return;
            await forwarding.CancelAsync().ConfigureAwait(false);
            try { await feed.ConfigureAwait(false); }
            finally { forwarding.Dispose(); forwarding = null; }
        }
        finally { subscription.Release(); }
    }

    private async Task Forward(CancellationToken cancellation)
    {
        try
        {
            await foreach (var batch in backend.Listen(cancellation).ConfigureAwait(false))
            {
                var entries = new JsonArray(batch.Select(item => (JsonNode?)item.DeepClone()).ToArray());
                await pipe.Notify(new() { ["events"] = entries }, cancellation).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
        catch (Exception error) when (error is IOException or ObjectDisposedException) { }
    }

    private async Task RunWeb(JsonObject input, CancellationToken token)
    {
        if (Interlocked.Exchange(ref webActive, 1) != 0) throw new InvalidOperationException("WebUI is already active.");
        await terminal.CancelAsync().ConfigureAwait(false);
        await Unsubscribe().ConfigureAwait(false);
        settings.Load();
        backend.Send(settings.Configure(web: true));
        var selection = (input.GetString("preset"), input.GetString("chat"), input.GetString("conversation"));
        await using var session = new WebSession(backend, settings, root, input["ready"] as JsonObject, selection);
        backend.SetInteractions(session.AskBrowser, session.OpenUi);
        browser.Setup = session.InstallBrowser;
        session.Start();
        try { await WebDesktop.Run(session, input.GetBoolean("no_open"), input.GetBoolean("windowed") ? browser : null, token).ConfigureAwait(false); }
        finally { backend.SetInteractions(null); browser.Setup = null; }
    }

    private async Task<string> OfferBrowser(CefRuntimeRelease release,
        Func<Action<CefInstallProgress>, CancellationToken, Task<string>> install, CancellationToken token)
    {
        using var active = CancellationTokenSource.CreateLinkedTokenSource(token, terminal.Token);
        var id = Guid.NewGuid().ToString("N");
        downloads[id] = install;
        try
        {
            var reply = await pipe.Call("browser_setup", new() { ["install"] = id, ["total"] = release.DownloadBytes }, active.Token).ConfigureAwait(false);
            return reply.GetString("path");
        }
        finally { downloads.TryRemove(id, out _); }
    }

    private async Task<JsonObject> PickInTerminal(JsonObject request, CancellationToken token)
    {
        using var active = CancellationTokenSource.CreateLinkedTokenSource(token, terminal.Token);
        return await pipe.Call("picker", request, active.Token).ConfigureAwait(false);
    }

    private async Task<JsonObject> DownloadBrowser(JsonObject input, CancellationToken token)
    {
        var id = input.GetString("install");
        if (!downloads.TryRemove(id, out var install)) throw new InvalidOperationException("The browser download request has expired.");
        var path = await install(update => pipe.Notify(new() { ["install"] = id, ["phase"] = update.Phase,
            ["received"] = update.BytesReceived, ["total"] = update.TotalBytes }, token).GetAwaiter().GetResult(), token).ConfigureAwait(false);
        return new() { ["path"] = path };
    }

    public async ValueTask DisposeAsync()
    {
        await terminal.CancelAsync().ConfigureAwait(false);
        await Unsubscribe().ConfigureAwait(false);
        terminal.Dispose();
        subscription.Dispose();
    }
}
