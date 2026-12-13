namespace MiniRP.Core.Tests;

[TestClass]
public sealed class TestStorage
{
    private static readonly string[] TempVariables = ["TMP", "TEMP", "TMPDIR"];
    private static readonly Dictionary<string, string?> Previous = new(StringComparer.Ordinal);
    private static DirectoryInfo? run;
    private static FileStream? lease;

    [AssemblyInitialize]
    public static void IsolateTemporaryFiles(TestContext context)
    {
        var configured = Environment.GetEnvironmentVariable("MINIRP_BUILD_SCRATCH");
        var parent = Path.GetFullPath(string.IsNullOrEmpty(configured) ? Path.GetTempPath() : configured);
        // Chromium appends a SingletonSocket name to TMPDIR. Linux limits the entire socket path to 107 bytes.
        var root = Directory.CreateDirectory(Path.Combine(parent, OperatingSystem.IsLinux() ? "mr-tests" : "minirp-core-test-runs"));
        if (root.Attributes.HasFlag(FileAttributes.ReparsePoint))
            throw new IOException("The core test staging root must be a real directory.");
        PruneAbandonedRuns(root);

        var volume = DriveInfo.GetDrives().Where(drive => Contains(drive.Name, root.FullName))
            .MaxBy(drive => drive.Name.Length) ?? new DriveInfo(Path.GetPathRoot(root.FullName)!);
        const long minimum = 3L * 1024 * 1024 * 1024;
        var available = volume.AvailableFreeSpace;
        if (available < minimum)
            throw new IOException($"Insufficient disk space for core tests at {root.FullName}. " +
                $"{available / (1024 * 1024)} MiB free, {minimum / (1024 * 1024)} MiB required. " +
                "Free space or set MINIRP_BUILD_SCRATCH to another volume.");

        var id = OperatingSystem.IsLinux() ? System.Security.Cryptography.RandomNumberGenerator.GetHexString(16) : Guid.NewGuid().ToString("N");
        run = root.CreateSubdirectory($"run-{id}");
        try
        {
            lease = OpenLease(run, FileMode.CreateNew);
            var temporary = run.CreateSubdirectory("temp").FullName;
            foreach (var variable in TempVariables)
            {
                Previous.Add(variable, Environment.GetEnvironmentVariable(variable));
                Environment.SetEnvironmentVariable(variable, temporary);
            }
            if (!string.Equals(Path.TrimEndingDirectorySeparator(Path.GetTempPath()), temporary,
                OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
                throw new IOException("The test host did not adopt its isolated temporary directory.");
        }
        catch
        {
            CleanTemporaryFiles();
            throw;
        }
    }

    [AssemblyCleanup]
    public static void CleanTemporaryFiles()
    {
        foreach (var (variable, value) in Previous)
            Environment.SetEnvironmentVariable(variable, value);
        Previous.Clear();
        lease?.Dispose();
        lease = null;
        if (run is { } completed)
        {
            DeleteRun(completed);
            run = null;
        }
    }

    private static bool Contains(string path, string directory)
    {
        var relative = Path.GetRelativePath(path, directory);
        return !Path.IsPathRooted(relative) && relative != ".." && !relative.StartsWith($"..{Path.DirectorySeparatorChar}", StringComparison.Ordinal);
    }

    private static FileStream OpenLease(DirectoryInfo directory, FileMode mode) =>
        new(Path.Combine(directory.FullName, ".lease"), mode, FileAccess.ReadWrite, FileShare.None);

    private static void PruneAbandonedRuns(DirectoryInfo root)
    {
        var cutoff = DateTime.UtcNow.AddDays(-1);
        foreach (var candidate in root.EnumerateDirectories("run-*"))
        {
            var isRun = OperatingSystem.IsLinux()
                ? candidate.Name.Length == 20 && candidate.Name.Skip(4).All(char.IsAsciiHexDigit)
                : Guid.TryParseExact(candidate.Name.AsSpan(4), "N", out _);
            if (!isRun ||
                candidate.Attributes.HasFlag(FileAttributes.ReparsePoint))
                continue;
            var marker = new FileInfo(Path.Combine(candidate.FullName, ".lease"));
            if (!marker.Exists || marker.Attributes.HasFlag(FileAttributes.ReparsePoint) || marker.LastWriteTimeUtc > cutoff)
                continue;
            try
            {
                using (OpenLease(candidate, FileMode.Open)) { }
            }
            catch (IOException)
            {
                continue;
            }
            DeleteRun(candidate);
        }
    }

    private static void DeleteRun(DirectoryInfo directory)
    {
        try
        {
            directory.Refresh();
            if (directory.Exists && !directory.Attributes.HasFlag(FileAttributes.ReparsePoint))
                directory.Delete(recursive: true);
        }
        catch (IOException error)
        {
            Console.Error.WriteLine($"Could not remove test staging directory {directory.FullName}: {error.Message}");
        }
        catch (UnauthorizedAccessException error)
        {
            Console.Error.WriteLine($"Could not remove test staging directory {directory.FullName}: {error.Message}");
        }
    }
}
