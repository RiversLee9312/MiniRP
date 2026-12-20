using System.Globalization;
using System.Text.Json.Nodes;

namespace MiniRP.Core;

internal static class ConversationTitle
{
    private static readonly Lazy<JsonObject> Labels = new(() => AgentLanguage.ReadLabels("ConversationLabels"));

    internal const string Brevity = "Use a concise title in the conversation's language: roughly 4–12 Chinese or Japanese characters, " +
        "3–8 Korean syllables or 2–5 short words in space-separated languages. Adapt naturally for other writing systems, " +
        "including Thai and languages with long compound words. Prefer a precise topic phrase; omit filler, summaries and punctuation.";

    internal static string Branch(string name, string? locale, bool ensemble = false)
    {
        if (string.IsNullOrWhiteSpace(name))
            name = AgentLanguage.Localized(Labels.Value.GetObject(ensemble ? "new_room" : "new_chat"), locale);
        var language = locale?.Split('-')[0].ToLowerInvariant();
        if (language is "ar" or "fa" or "he" or "iw" or "ur" || name.Any(IsRightToLeft))
            name = "\u2068" + name + "\u2069";
        return AgentLanguage.Localized(Labels.Value.GetObject("branch_title"), locale, "Branch of %1$s")
            .Replace("%1$s", name, StringComparison.Ordinal);
    }

    private static bool IsRightToLeft(char character) => character is >= '\u0590' and <= '\u08ff' or
        >= '\ufb1d' and <= '\ufdff' or >= '\ufe70' and <= '\ufefc';

    internal static string Name(JsonObject room) => room.GetString("name", room.GetString("title")) is { } name &&
        !string.IsNullOrWhiteSpace(name) ? name : "";

    internal static bool IsUntitledBranch(JsonObject room) => Name(room).Length == 0 && room.GetString("title_source") == "branch";

    // The old branch code prefixed the parent's first user-message preview when
    // its saved name was empty. Recover only those explicitly automatic branches
    // whose parent still provides evidence of that fallback. An unmarked title
    // may be a user's deliberate choice even when it equals a message.
    internal static bool RepairLegacyBranch(JsonObject room, Func<string, JsonObject?> parent,
        Func<string, string, string, bool> isRetryOf)
    {
        var visited = new HashSet<string>(StringComparer.Ordinal) { room.GetString("id") };
        var labels = Labels.Value.GetObject("branch_title");
        var remaining = 1024;
        bool Matches(string title, string sourceName) => sourceName.Length != 0 &&
            labels.Any(label => title == Branch(sourceName, label.Key));
        bool IsPreviewBranch(JsonObject branch, string title)
        {
            var parentId = branch.GetString("parent_chat");
            if (--remaining < 0 || branch.GetString("title_source") != "branch" || title.Length == 0 ||
                !WorkspaceIds.IsValid(parentId) || visited.Count >= 256 || !visited.Add(parentId)) return false;
            try
            {
                if (parent(parentId) is not { } source) return false;
                var sourceName = Name(source);
                if ((sourceName.Length == 0 || title == sourceName) && source.GetString("title_source") == "branch" &&
                    isRetryOf(parentId, branch.GetString("id"), branch.GetString("parent_message")) && IsPreviewBranch(source, title))
                    return true;
                if (sourceName.Length != 0) return Matches(title, sourceName) && IsPreviewBranch(source, sourceName);
                if (source.GetString("title_source") == "manual") return false;
                if (Matches(title, LegacyPreview(source))) return true;
                // An ancestor may already have been repaired. Strip only an
                // exact localized branch format, then verify its own ancestry.
                if (source.GetString("title_source") != "branch") return false;
                foreach (var candidate in BranchSources(title))
                    if (IsPreviewBranch(source, candidate)) return true;
                return false;
            }
            finally { visited.Remove(parentId); }
        }
        if (!IsPreviewBranch(room, Name(room))) return false;
        room["name"] = "";
        return true;
    }

    private static IEnumerable<string> BranchSources(string title)
    {
        var candidates = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (locale, label) in Labels.Value.GetObject("branch_title"))
        {
            var format = JsonValues.GetText(label).Split("%1$s", StringSplitOptions.None);
            if (format.Length != 2 || !title.StartsWith(format[0], StringComparison.Ordinal) ||
                !title.EndsWith(format[1], StringComparison.Ordinal) || title.Length <= format[0].Length + format[1].Length) continue;
            var source = title.Substring(format[0].Length, title.Length - format[0].Length - format[1].Length);
            if (source.StartsWith('\u2068') && source.EndsWith('\u2069')) source = source[1..^1];
            if (Branch(source, locale) == title && candidates.Add(source)) yield return source;
        }
    }

    private static string LegacyPreview(JsonObject room)
    {
        var preview = room.GetArray("messages").FirstOrDefault(item => item.GetString("role") == "user").GetString("content");
        var end = Math.Min(preview.Length, 80);
        if (end < preview.Length && char.IsHighSurrogate(preview[end - 1])) end--;
        return preview[..end].Trim();
    }

    public static string Normalize(string input)
    {
        var title = input.Split(['\r', '\n'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .FirstOrDefault()?.Trim('"', '“', '”', '*', '#', '`', ' ') ?? "";
        var text = new StringInfo(title);
        return text.SubstringByTextElements(0, Math.Min(64, text.LengthInTextElements));
    }
}
