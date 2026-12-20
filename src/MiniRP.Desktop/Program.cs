using MiniRP.Desktop;
using System.Runtime.InteropServices;

if (!OperatingSystem.IsMacOS() && args is ["--desktop-backend", var backendRoot, var pipeName, var browserData, var backendMode] &&
    Enum.TryParse<DesktopLaunchMode>(backendMode, out var childMode) && Enum.IsDefined(childMode))
{
    try { await DesktopBackendHost.Run(backendRoot, pipeName, browserData, childMode); }
    catch (BrowserSetupDeferredException) when (childMode == DesktopLaunchMode.Window) { }
    catch (Exception error)
    {
        Console.Error.WriteLine(error.Message);
        return 1;
    }
    return 0;
}

var options = args.Where(value => value.StartsWith("--", StringComparison.Ordinal)).ToArray();
var paths = args.Where(value => !value.StartsWith("--", StringComparison.Ordinal)).ToArray();
if (paths.Length > 1 || options.Any(value => value is not ("--web" or "--web-window" or "--no-open" or "--user-workspace")))
{
    Console.Error.WriteLine("Expected a workspace path and WebUI launch options.");
    return 2;
}

var graphicalHost = (OperatingSystem.IsWindows() && string.Equals(Path.GetFileName(Environment.ProcessPath), "MiniRP.Web.exe", StringComparison.OrdinalIgnoreCase)) ||
    (OperatingSystem.IsMacOS() && MacAppBundle());
var noOpen = options.Contains("--no-open", StringComparer.Ordinal);
var browser = options.Contains("--web", StringComparer.Ordinal);
var windowed = !noOpen && (!browser || options.Contains("--web-window", StringComparer.Ordinal)) &&
    (OperatingSystem.IsWindows() || OperatingSystem.IsLinux() || OperatingSystem.IsMacOS());
var mode = noOpen ? DesktopLaunchMode.Service : windowed ? DesktopLaunchMode.Window : DesktopLaunchMode.Browser;
var userWorkspace = graphicalHost || options.Contains("--user-workspace", StringComparer.Ordinal);
var root = Path.GetFullPath(paths.FirstOrDefault() ?? (userWorkspace ? UserWorkspace() : Directory.GetCurrentDirectory()));

using var shutdown = new CancellationTokenSource();
ConsoleCancelEventHandler stop = (_, signal) => { signal.Cancel = true; shutdown.Cancel(); };
Console.CancelKeyPress += stop;
try
{
    if (OperatingSystem.IsMacOS())
    {
        using var terminate = PosixSignalRegistration.Create(PosixSignal.SIGTERM, signal =>
        {
            signal.Cancel = true;
            shutdown.Cancel();
        });
        if (mode == DesktopLaunchMode.Window)
        {
            // AppKit must enter its event loop on the original apphost thread, before any await.
            MacWindowHost.Run(root, BrowserData(), shutdown.Token);
        }
        else await DesktopBackendHost.RunInProcess(root, BrowserData(), mode, shutdown.Token);
        return 0;
    }
    return await DesktopBackendProcess.Run(root, BrowserData(), mode, shutdown.Token);
}
catch (OperationCanceledException) when (shutdown.IsCancellationRequested) { return 0; }
catch (Exception error)
{
    if (mode == DesktopLaunchMode.Window && OperatingSystem.IsMacOS()) MacWindowHost.ShowError(error.Message);
    else if (mode == DesktopLaunchMode.Window) await BrowserWindow.ShowError(error.Message);
    else Console.Error.WriteLine(error.Message);
    return 1;
}
finally { Console.CancelKeyPress -= stop; }

static string UserWorkspace()
{
    if (OperatingSystem.IsMacOS())
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Library", "Application Support", "MiniRP");
    if (OperatingSystem.IsLinux())
    {
        var xdg = Environment.GetEnvironmentVariable("XDG_DATA_HOME");
        var data = Path.IsPathFullyQualified(xdg ?? "") ? xdg! :
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "share");
        return Path.Combine(data, "minirp");
    }
    return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MiniRP");
}

static bool MacAppBundle()
{
    var path = Environment.ProcessPath;
    if (path is null) return false;
    var executableDirectory = new FileInfo(path).Directory!;
    var contents = executableDirectory.Parent;
    return executableDirectory.Name == "MacOS" && contents?.Name == "Contents" &&
        contents.Parent?.Name.EndsWith(".app", StringComparison.OrdinalIgnoreCase) == true;
}

static string BrowserData()
{
    var directory = Environment.GetEnvironmentVariable("MINIRP_BROWSER_DATA_DIR");
    return Path.IsPathFullyQualified(directory ?? "") ? directory! : UserWorkspace();
}
