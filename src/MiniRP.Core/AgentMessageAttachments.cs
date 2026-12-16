using System.Text.Json.Nodes;

namespace MiniRP.Core;

internal sealed record AgentMessageAttachments(JsonArray Urls, JsonObject Grants, JsonObject Links)
{
    internal static readonly AsyncLocal<AgentMessageAttachments?> Current = new();

    internal static AgentMessageAttachments? Read(JsonObject args, AgentAssets? sender)
    {
        if (!args.ContainsKey("attachments")) return null;
        if (args["attachments"] is not JsonArray urls) throw new ArgumentException("attachments must be an array of Asset URLs.");
        if (urls.Count == 0) return null;
        if (sender is null) throw new UnauthorizedAccessException("This session has no shareable Assets.");
        var grants = sender.Forward(urls);
        return new(urls, grants, sender.Published(string.Join('\n', urls.Select(item => JsonValues.GetText(item)))));
    }

    internal static string PublicText(JsonObject args) => PublicText(args.GetString("text"));

    internal static string PublicText(string text)
    {
        var content = text.Trim();
        if (Current.Value is not { } files) return EnsembleConversation.RequireText(content);
        if (content.Length > 0) content = EnsembleConversation.RequireText(content) + "\n\n";
        return content + string.Join("\n", files.Urls.Select(item => $"<{JsonValues.GetText(item)}>"));
    }

    internal static void Attach(JsonObject message)
    {
        if (Current.Value is not { } files) return;
        message["asset_urls"] = files.Urls.DeepClone();
        message["_shared_assets"] = files.Grants.DeepClone();
        message["asset_links"] = files.Links.DeepClone();
    }
}
