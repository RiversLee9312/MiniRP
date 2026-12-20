using System.Runtime.InteropServices;

namespace MiniRP.Desktop;

internal static partial class MacWindowHost
{
    private const string Library = "minirp-webkit";
    private static string LibraryPath => Path.Combine(AppContext.BaseDirectory, "browser", "libminirp-webkit.dylib");
    private static readonly Lazy<IntPtr> NativeHandle = new(() => NativeLibrary.Load(LibraryPath));

    static MacWindowHost()
    {
        NativeLibrary.SetDllImportResolver(typeof(MacWindowHost).Assembly, (name, _, _) =>
            name == Library ? NativeHandle.Value : IntPtr.Zero);
    }

    // Cocoa runs on the original main thread. The backend owns its normal workspace
    // and HTTP lifetime on a worker, and hands the access URL over in memory.
    internal static void Run(string root, string browserData, CancellationToken token)
    {
        if (!File.Exists(LibraryPath))
            throw new IOException("Build the MiniRP macOS window host, or launch MiniRP with --web.");
        // Resolve the interface before a backend thread can register cancellation.
        foreach (var symbol in new[] { "minirp_window_run", "minirp_window_stop", "minirp_window_error" })
            NativeLibrary.GetExport(NativeHandle.Value, symbol);

        using var shutdown = CancellationTokenSource.CreateLinkedTokenSource(token);
        var ready = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var backend = Task.Run(() => DesktopBackendHost.RunInProcess(root, browserData, DesktopLaunchMode.Window,
            shutdown.Token, async (url, stopping) =>
            {
                ready.TrySetResult(url);
                using var registration = stopping.Register(StopNative);
                // Cancellation requests a native stop. Keep the registration alive
                // until the main-thread window loop has actually returned.
                await closed.Task;
            }));

        try
        {
            var first = Task.WhenAny(ready.Task, backend).GetAwaiter().GetResult();
            if (first == backend)
            {
                backend.GetAwaiter().GetResult();
                return;
            }
            token.ThrowIfCancellationRequested();
            var result = RunNative(ready.Task.GetAwaiter().GetResult());
            if (result != 0) throw new IOException("The MiniRP macOS window exited unexpectedly.");
        }
        finally
        {
            closed.TrySetResult();
            shutdown.Cancel();
            backend.GetAwaiter().GetResult();
        }
    }

    internal static void ShowError(string detail)
    {
        try { ShowErrorNative(detail); }
        catch (Exception error) when (error is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        {
            Console.Error.WriteLine(detail);
        }
    }

    [LibraryImport(Library, EntryPoint = "minirp_window_run", StringMarshalling = StringMarshalling.Utf8)]
    private static partial int RunNative(string url);

    [LibraryImport(Library, EntryPoint = "minirp_window_stop")]
    private static partial void StopNative();

    [LibraryImport(Library, EntryPoint = "minirp_window_error", StringMarshalling = StringMarshalling.Utf8)]
    private static partial void ShowErrorNative(string detail);
}
