using System.Diagnostics;
using System.Globalization;

namespace MiniRP.Desktop;

internal static class LabTrace
{
#if MINIRP_PERFORMANCE_TRACE
    private static readonly object Gate = new();
    private static StreamWriter? writer = Open();

    private static StreamWriter? Open()
    {
        var path = Environment.GetEnvironmentVariable("MINIRP_LAB_TRACE");
        if (string.IsNullOrEmpty(path) || !Path.IsPathFullyQualified(path)) return null;
        try { return new StreamWriter(path + ".desktop.tsv", append: true) { AutoFlush = true }; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return null; }
    }

    internal static long Begin() => writer is null ? 0 : (long)(Stopwatch.GetTimestamp() * (1_000_000d / Stopwatch.Frequency));

    internal static void Record(string stage, long start, int count = 1)
    {
        if (start == 0) return;
        var end = Begin();
        lock (Gate)
        {
            try { writer?.WriteLine(string.Create(CultureInfo.InvariantCulture, $"{stage}\t{start}\t{end - start}\t{count}")); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { writer = null; }
        }
    }
#else
    internal static long Begin() => 0;
    internal static void Record(string stage, long start, int count = 1) { }
#endif
}
