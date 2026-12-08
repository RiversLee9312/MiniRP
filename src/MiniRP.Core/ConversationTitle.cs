using System.Globalization;
using System.Text.Json.Nodes;

namespace MiniRP.Core;

internal static class ConversationTitle
{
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
