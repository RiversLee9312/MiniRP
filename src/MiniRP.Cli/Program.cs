using System.Text.Json.Nodes;
using MiniRP.Cli;
using MiniRP.Protocol;
using Terminal.Gui.App;

if (args is ["--desktop-backend", var backendRoot, var pipeName, var browserData, var initialFrontend])
{
    try { await DesktopBackendHost.Run(backendRoot, pipeName, browserData, initialFrontend == "web"); }
    catch (Exception error)
    {
        Console.Error.WriteLine(error.Message);
        Environment.ExitCode = 1;
    }
    return;
}

var graphicalHost = OperatingSystem.IsWindows() && string.Equals(Path.GetFileName(Environment.ProcessPath), "MiniRP.Web.exe", StringComparison.OrdinalIgnoreCase);
var windowed = graphicalHost || (OperatingSystem.IsWindows() || OperatingSystem.IsLinux()) && args.Contains("--web-window", StringComparer.Ordinal);
var root = Path.GetFullPath(args.FirstOrDefault(value => !value.StartsWith("--", StringComparison.Ordinal)) ??
    (graphicalHost || args.Contains("--user-workspace", StringComparer.Ordinal) ? UserWorkspace() : Directory.GetCurrentDirectory()));
var web = windowed || args.Contains("--web", StringComparer.Ordinal);
var noOpen = args.Contains("--no-open", StringComparer.Ordinal);
var stdio = args.Contains("--stdio", StringComparer.Ordinal);
DesktopBackendProcess backend;
try { backend = await DesktopBackendProcess.Start(root, BrowserData(), web && !stdio, CancellationToken.None); }
catch (Exception error) when (error is IOException or InvalidOperationException or OperationCanceledException or System.ComponentModel.Win32Exception)
{
    if (windowed && !noOpen) await BrowserWindow.ShowError(error.Message);
    else Console.Error.WriteLine(error.Message);
    Environment.ExitCode = 1;
    return;
}
await using var connection = backend;

if (stdio)
{
    // Automation/debugging host for the exact same native core, with no alternate agent runtime.
    using var cancellation = new CancellationTokenSource();
    var pump = Task.Run(async () =>
    {
        try
        {
            await foreach (var batch in backend.Listen(cancellation.Token))
                foreach (var message in batch) Console.WriteLine(JsonValues.Serialize(message));
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
    });
    while (await Console.In.ReadLineAsync() is { } line)
    {
        try
        {
            backend.Send(JsonValues.ParseObject(line));
        }
        catch (DesktopCommandException error) { Console.WriteLine(JsonValues.Serialize(error.Error)); }
        catch (Exception error) { Console.WriteLine(JsonValues.Serialize(JsonValues.Error(error.Message))); }
    }
    cancellation.Cancel();
    await pump;
    return;
}

(string Preset, string Chat, string Conversation) selection = ("", "", "");
JsonObject? ready = null;
if (!web)
{
    var settings = new EnvironmentSettings(root);
    settings.Load();
    var language = new TerminalLanguage(settings.Desktop().GetObject("preferences").GetString("locale"));
    Terminal.Gui.Resources.Strings.Culture = language.Culture;
    using IApplication application = Application.Create().Init();
    var pluginFiles = new PluginFiles(root, language);
    backend.Picker = (message, ct) => pluginFiles.Choose(application, message, ct);
    backend.BrowserSetup = (size, install, ct) => BrowserSetupUi.Terminal(application, language, size, install, ct);
    var window = new MainWindow(backend, settings, pluginFiles, language);
    using (window)
    {
        application.Run(window);
        web = window.OpenWeb;
        selection = window.Selection;
        ready = window.Ready;
    }
    await window.PumpCompletion;
    backend.Picker = null;
    backend.BrowserSetup = null;
}
if (web)
{
    if (windowed && OperatingSystem.IsWindows() && !noOpen) BrowserWindow.DetachConsole();
    using var shutdown = new CancellationTokenSource();
    ConsoleCancelEventHandler stop = (_, signal) => { signal.Cancel = true; shutdown.Cancel(); };
    Console.CancelKeyPress += stop;
    try { await backend.OpenWeb(noOpen, windowed, ready, selection, shutdown.Token); }
    catch (OperationCanceledException) when (shutdown.IsCancellationRequested) { }
    catch (BrowserSetupDeferredException) when (windowed && !noOpen) { }
    catch (Exception error) when (windowed && !noOpen)
    {
        await BrowserWindow.ShowError(error.Message);
        Environment.ExitCode = 1;
    }
    finally { Console.CancelKeyPress -= stop; }
}

static string UserWorkspace()
{
    if (OperatingSystem.IsLinux())
    {
        var xdg = Environment.GetEnvironmentVariable("XDG_DATA_HOME");
        var data = Path.IsPathFullyQualified(xdg ?? "") ? xdg! :
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "share");
        return Path.Combine(data, "minirp");
    }
    return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MiniRP");
}

static string BrowserData()
{
    var directory = Environment.GetEnvironmentVariable("MINIRP_BROWSER_DATA_DIR");
    return Path.IsPathFullyQualified(directory ?? "") ? directory! : UserWorkspace();
}
