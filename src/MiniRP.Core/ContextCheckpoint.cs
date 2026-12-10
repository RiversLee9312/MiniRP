using System.Text.Json;
using System.Text.Json.Nodes;

namespace MiniRP.Core;

internal static class ContextCheckpoint
{
    private const string ArchiveLabel = "\nFull archive: ";
    private const string ArchiveFooter = ". Read previous_summary in this archive for the preceding checkpoint.";
    public const string ArchivePlaceholder = "_archive/public/history/000000000000";

    public static bool IsValid(string text) => !string.IsNullOrWhiteSpace(text) &&
        !text.Contains("｜DSML", StringComparison.OrdinalIgnoreCase) &&
        !text.Contains("<|DSML", StringComparison.OrdinalIgnoreCase) &&
        !text.Contains("<tool_call", StringComparison.OrdinalIgnoreCase) &&
        !text.Contains("</tool_call", StringComparison.OrdinalIgnoreCase) &&
        !text.Contains("<function_call", StringComparison.OrdinalIgnoreCase) &&
        !text.Contains("</function_call", StringComparison.OrdinalIgnoreCase);

    public static string WithArchive(string text, string key) => text + ArchiveLabel + key + ArchiveFooter;

    public static string Recover(MemoryDb db, string summary)
    {
        if (IsValid(summary)) return summary;
        var latest = ArchiveKey(summary);
        if (latest is null) return "";

        var visited = new HashSet<string>(StringComparer.Ordinal);
        var key = latest;
        while (key is not null && visited.Add(key) && db.Get(key) is { } archive)
        {
            try { summary = JsonNode.Parse(archive).GetString("previous_summary"); }
            catch (JsonException) { break; }
            if (IsValid(summary))
                return summary + "\nRead newer conversation records in " + latest + " and its preceding archives as needed.";
            key = ArchiveKey(summary);
        }

        return WithArchive("Read the conversation records in the archive as needed.", latest);
    }

    private static string? ArchiveKey(string summary)
    {
        if (!summary.EndsWith(ArchiveFooter, StringComparison.Ordinal)) return null;
        var start = summary.LastIndexOf(ArchiveLabel, StringComparison.Ordinal);
        if (start < 0) return null;
        var key = summary[(start + ArchiveLabel.Length)..^ArchiveFooter.Length];
        return !key.Any(char.IsWhiteSpace) && (key.StartsWith("_archive/history/", StringComparison.Ordinal) ||
            key.StartsWith("_archive/public/history/", StringComparison.Ordinal)) ? key : null;
    }
}
