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

    public static void ClearLegacyTitle(JsonObject chat)
    {
        if (chat.ContainsKey("title_source") || chat.GetArray("messages").FirstOrDefault() is not JsonObject first)
        {
            return;
        }
        var content = first.GetString("content");
        if (chat.GetString("name") == content[..Math.Min(40, content.Length)])
        {
            chat["name"] = "";
        }
    }

    public static string Display(JsonObject chat)
    {
        var name = chat.GetString("name", chat.GetString("title"));
        if (name.Length > 0) return name;
        var preview = chat.GetArray("messages").FirstOrDefault(item => item.GetString("role") == "user").GetString("content");
        var end = Math.Min(preview.Length, 80);
        if (end < preview.Length && char.IsHighSurrogate(preview[end - 1])) end--;
        return preview[..end].Trim();
    }

    public static string Transcript(JsonArray messages)
    {
        var chat = messages.Where(message => message.GetString("agent", "chat") == "chat" &&
            message.GetString("role") is "user" or "assistant").ToArray();
        if (!chat.Any(message => message.GetString("role") == "user"))
        {
            return "";
        }
        return string.Join("\n\n", chat.Take(2).Concat(chat.Skip(2).TakeLast(6)).Select(message =>
        {
            var content = MessageAttachments.Text(message);
            return message.GetString("role") + ": " + content[..Math.Min(content.Length, 1600)];
        }));
    }

    public static string Normalize(string input)
    {
        var title = input.Split(['\r', '\n'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .FirstOrDefault()?.Trim('"', '“', '”', '*', '#', '`', ' ') ?? "";
        var text = new StringInfo(title);
        return text.SubstringByTextElements(0, Math.Min(64, text.LengthInTextElements));
    }
}
