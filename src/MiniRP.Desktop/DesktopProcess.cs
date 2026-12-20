using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace MiniRP.Desktop;

internal static partial class DesktopProcess
{
    internal static Process? Start(ProcessStartInfo info)
    {
#if MINIRP_MACOS_COMPAT_EXEC
        if (OperatingSystem.IsMacOS())
        {
            var launcher = Path.Combine(AppContext.BaseDirectory, "process", "minirp-exec");
            if (!File.Exists(launcher)) throw new IOException("The macOS compatibility process launcher is missing.");
            if (!Path.IsPathFullyQualified(info.FileName))
                throw new Win32Exception(2, "The selected native tool was not found at an absolute path.");
            if (Access(info.FileName, 1) != 0) throw new Win32Exception(Marshal.GetLastPInvokeError()); // X_OK
            UseCompatibilityLauncher(info, launcher);
        }
#endif
        return Process.Start(info);
    }

    internal static void UseCompatibilityLauncher(ProcessStartInfo info, string launcher)
    {
        if (info.UseShellExecute || info.Arguments.Length != 0 || !Path.IsPathFullyQualified(info.FileName) ||
            !Path.IsPathFullyQualified(launcher))
            throw new ArgumentException("The compatibility launcher requires absolute native executable paths and an argument list.");
        // Tool selection happens at the existing trusted host call sites. The launcher
        // does not search PATH, interpret shell text, or introduce another process.
        info.ArgumentList.Insert(0, info.FileName);
        info.FileName = launcher;
    }

#if MINIRP_MACOS_COMPAT_EXEC
    [LibraryImport("/usr/lib/libSystem.B.dylib", EntryPoint = "access", StringMarshalling = StringMarshalling.Utf8, SetLastError = true)]
    private static partial int Access(string path, int mode);
#endif
}
