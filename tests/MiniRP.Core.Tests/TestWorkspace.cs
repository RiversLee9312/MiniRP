namespace MiniRP.Core.Tests;

internal static class TestWorkspace
{
    public static string Root { get; } = FindRoot();

    private static string FindRoot() => FindRootAbove(AppContext.BaseDirectory) ?? FindRootAbove(Directory.GetCurrentDirectory()) ??
        FindRootAbove(Environment.GetEnvironmentVariable("MINIRP_TEST_WORKSPACE")) ??
        throw new DirectoryNotFoundException("Could not find the MiniRP source tree above the test output or working directory.");

    private static string? FindRootAbove(string? path)
    {
        if (string.IsNullOrEmpty(path)) return null;
        for (var directory = new DirectoryInfo(path); directory is not null; directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "global.json")) &&
                File.Exists(Path.Combine(directory.FullName, "src", "MiniRP.Core", "MiniRP.Core.csproj")))
                return directory.FullName;
        }

        return null;
    }
}
