namespace MiniRP.Desktop;

internal static class DesktopExecutable
{
    internal static string? Find(string name, string? bundled = null)
    {
        if (bundled is not null && File.Exists(Path.Combine(bundled, name)))
            return Path.Combine(bundled, name);
        var directories = (Environment.GetEnvironmentVariable("PATH") ?? "")
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries).AsEnumerable();
        // Finder launchers do not receive the shell's Homebrew PATH.
        if (OperatingSystem.IsMacOS()) directories = directories.Where(Path.IsPathFullyQualified).Concat(["/opt/homebrew/bin", "/usr/local/bin"]);
        return directories.Select(path => Path.Combine(path, name)).FirstOrDefault(File.Exists);
    }
}
