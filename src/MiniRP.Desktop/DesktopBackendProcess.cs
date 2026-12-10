using System.Diagnostics;
using System.IO.Pipes;
using System.Reflection;

namespace MiniRP.Desktop;

internal static class DesktopBackendProcess
{
    internal static async Task<int> Run(string root, string browserData, DesktopLaunchMode mode, CancellationToken token)
    {
        var name = "minirp-" + Guid.NewGuid().ToString("N");
        // Closing this pipe tells the backend to shut down, including when the launcher is killed.
        using var lifetime = new NamedPipeServerStream(name, PipeDirection.Out, 1, PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        var start = new ProcessStartInfo(Environment.ProcessPath ?? throw new IOException("Could not locate the MiniRP launcher."))
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true
        };
        if (Path.GetFileNameWithoutExtension(start.FileName).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
            start.ArgumentList.Add(Assembly.GetEntryAssembly()!.Location);
        foreach (var argument in new[] { "--desktop-backend", root, name, browserData, mode.ToString() })
            start.ArgumentList.Add(argument);

        using var child = Process.Start(start) ?? throw new IOException("Could not start the desktop backend.");
        var output = Relay(child.StandardOutput, Console.Out);
        var errors = Relay(child.StandardError, Console.Error);
        var exited = child.WaitForExitAsync();
        try
        {
            using var startup = CancellationTokenSource.CreateLinkedTokenSource(token);
            startup.CancelAfter(TimeSpan.FromSeconds(30));
            var connected = lifetime.WaitForConnectionAsync(startup.Token);
            if (await Task.WhenAny(connected, exited) == connected)
            {
                try { await connected; }
                catch (OperationCanceledException) when (!token.IsCancellationRequested)
                {
                    throw new TimeoutException("The desktop backend did not start in time.");
                }
                if (mode == DesktopLaunchMode.Window && OperatingSystem.IsWindows()) BrowserWindow.DetachConsole();
            }
            else await startup.CancelAsync();

            await exited.WaitAsync(token);
            if (child.ExitCode != 0 && mode == DesktopLaunchMode.Window)
                throw new IOException(await errors ?? "The desktop backend stopped unexpectedly.");
            return child.ExitCode;
        }
        finally
        {
            lifetime.Dispose();
            try { await exited.WaitAsync(TimeSpan.FromSeconds(10)); }
            catch (TimeoutException)
            {
                try { child.Kill(entireProcessTree: true); }
                catch (InvalidOperationException) when (child.HasExited) { }
                await exited;
            }
            await Task.WhenAll(output, errors);
        }
    }

    private static async Task<string?> Relay(StreamReader reader, TextWriter writer)
    {
        string? last = null;
        while (await reader.ReadLineAsync().ConfigureAwait(false) is { } line)
        {
            await writer.WriteLineAsync(line).ConfigureAwait(false);
            if (!string.IsNullOrWhiteSpace(line)) last = line;
        }
        return last;
    }
}
