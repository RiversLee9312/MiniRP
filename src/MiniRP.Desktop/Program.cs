using MiniRP.Desktop;

if (args is ["--desktop-backend", var backendRoot, var pipeName, var browserData, var backendMode] &&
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

var graphicalHost = OperatingSystem.IsWindows() && string.Equals(Path.GetFileName(Environment.ProcessPath), "MiniRP.Web.exe", StringComparison.OrdinalIgnoreCase);
var noOpen = options.Contains("--no-open", StringComparer.Ordinal);
var browser = options.Contains("--web", StringComparer.Ordinal);
var windowed = !noOpen && (!browser || options.Contains("--web-window", StringComparer.Ordinal)) &&
    (OperatingSystem.IsWindows() || OperatingSystem.IsLinux());
var mode = noOpen ? DesktopLaunchMode.Service : windowed ? DesktopLaunchMode.Window : DesktopLaunchMode.Browser;
var userWorkspace = graphicalHost || options.Contains("--user-workspace", StringComparer.Ordinal);
var root = Path.GetFullPath(paths.FirstOrDefault() ?? (userWorkspace ? UserWorkspace() : Directory.GetCurrentDirectory()));

using var shutdown = new CancellationTokenSource();
ConsoleCancelEventHandler stop = (_, signal) => { signal.Cancel = true; shutdown.Cancel(); };
Console.CancelKeyPress += stop;
try { return await DesktopBackendProcess.Run(root, BrowserData(), mode, shutdown.Token); }
catch (OperationCanceledException) when (shutdown.IsCancellationRequested) { return 0; }
catch (Exception error)
{
    if (mode == DesktopLaunchMode.Window) await BrowserWindow.ShowError(error.Message);
    else Console.Error.WriteLine(error.Message);
    return 1;
}
finally { Console.CancelKeyPress -= stop; }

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
