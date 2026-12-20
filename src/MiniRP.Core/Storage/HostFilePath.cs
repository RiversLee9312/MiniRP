using System.Runtime.InteropServices;

namespace MiniRP.Core;

internal static partial class HostFilePath
{
    private const int DarwinCaseSensitive = 11; // _PC_CASE_SENSITIVE

    internal static StringComparison Comparison(string path)
    {
        if (OperatingSystem.IsWindows()) return StringComparison.OrdinalIgnoreCase;
        if (!OperatingSystem.IsMacOS()) return StringComparison.Ordinal;

        // APFS volumes can use either case-sensitive or case-insensitive names.
        // Check the backing directory even for a file that has not been created.
        for (string? current = Path.GetFullPath(path); current is not null; current = Path.GetDirectoryName(current))
        {
            if (!Directory.Exists(current) && !File.Exists(current)) continue;
            return PathConf(current, DarwinCaseSensitive) == 0
                ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        }
        return StringComparison.Ordinal;
    }

    internal static string Key(string path)
    {
        var fullPath = Path.GetFullPath(path);
        if (!OperatingSystem.IsMacOS()) return fullPath;

        // A path may cross from a sensitive volume to an insensitive mount.
        // Each component's aliasing rules belong to its parent directory.
        var parent = Path.GetPathRoot(fullPath)!;
        var key = parent;
        var ignoreCase = false;
        foreach (var name in fullPath[parent.Length..].Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
        {
            var sensitivity = PathConf(parent, DarwinCaseSensitive);
            if (sensitivity >= 0) ignoreCase = sensitivity == 0;
            // Keep exact spellings for an existing, unclassified volume.
            // A future child inherits the closest existing parent's rules.
            else if (Directory.Exists(parent)) ignoreCase = false;
            key = Path.Combine(key, ignoreCase ? name.Normalize().ToUpperInvariant() : name);
            parent = Path.Combine(parent, name);
        }
        return key;
    }

    [LibraryImport("libc", EntryPoint = "pathconf", StringMarshalling = StringMarshalling.Utf8)]
    private static partial nint PathConf(string path, int name);
}
