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
        return new(urls, grants, sender.Published(string.Join('\n', urls.Select(AssetUrlValue.Read))));
    }

    internal static string PublicText(JsonObject args) => PublicText(args.GetString("text"));

    internal static string PublicText(string text)
    {
        var content = text.Trim();
        if (Current.Value is not { } files) return EnsembleConversation.RequireText(content);
        if (content.Length > 0) content = EnsembleConversation.RequireText(content) + "\n\n";
        return content + string.Join("\n", files.Urls.Select(item => $"<{AssetUrlValue.Read(item)}>"));
    }

    internal static void Attach(JsonObject message)
    {
        if (Current.Value is not { } files) return;
        message["asset_urls"] = files.Urls.DeepClone();
        message["_shared_assets"] = files.Grants.DeepClone();
        message["asset_links"] = files.Links.DeepClone();
    }

    // This is the storage migration boundary for rooms written with string URLs.
    internal static bool MigrateStoredRoom(JsonObject room)
    {
        var changed = MigrateStoredMessages(room.GetArray("messages"));
        changed |= MigrateStoredMessages(room.GetArray("blocks"));
        var ensemble = room.GetObject("ensemble");
        foreach (var chat in ensemble.GetArray("chats").Concat(ensemble.GetArray("archived_chats"))
            .Concat(ensemble.GetArray("rooms")).Concat(ensemble.GetArray("private_chats")))
        {
            changed |= MigrateStoredMessages(chat.GetArray("messages"));
            changed |= MigrateStoredMessages(chat.GetArray("blocks"));
        }
        return changed;
    }

    internal static bool MigrateStoredMessages(JsonArray messages)
    {
        var changed = false;
        foreach (var message in messages.OfType<JsonObject>())
        {
            if (message["asset_urls"] is JsonArray urls)
            {
                for (var index = 0; index < urls.Count; index++)
                    if (MigrateStoredUrl(urls[index]) is { } migrated)
                    {
                        urls[index] = migrated;
                        changed = true;
                    }
            }
            if (message["attachments"] is JsonArray attachments) changed |= MigrateStoredFiles(attachments);
            if (message["_media_descriptions"] is JsonArray descriptions) changed |= MigrateStoredFiles(descriptions);
        }
        return changed;
    }

    private static bool MigrateStoredFiles(JsonArray files)
    {
        var changed = false;
        foreach (var file in files.OfType<JsonObject>())
        {
            if (MessageAttachments.IsQuote(file)) continue;
            if (file["url"] is JsonValue empty && empty.TryGetValue<string>(out var text) && text.Length == 0)
            {
                file.Remove("url");
                changed = true;
            }
            else if (file["url"] is { } url && MigrateStoredUrl(url) is { } migrated)
            {
                file["url"] = migrated;
                changed = true;
            }
            if (file["thumbnail_url"] is JsonValue old && old.TryGetValue<string>(out var address))
            {
                var parts = address.Split('?', 2);
                if (parts.Length == 2 && parts[1] != "attachment=" + Workspace.Safe(file.GetString("id")))
                    throw new InvalidDataException("Invalid stored attachment thumbnail URL.");
                file["thumbnail_url"] = MigrateStoredUrl(JsonValue.Create(parts[0]));
                changed = true;
            }
            else if (file["thumbnail_url"] is { } thumbnail) _ = AssetUrlValue.Read(thumbnail);
        }
        return changed;
    }

    private static JsonObject? MigrateStoredUrl(JsonNode? url)
    {
        if (url is JsonValue legacy && legacy.TryGetValue<string>(out var address))
        {
            var route = PluginUrls.Route(address, "assets").Split('/');
            if (route is not [var owner, var id]) throw new InvalidDataException("Invalid stored message Asset URL.");
            var href = $"minirp://assets/{PluginUrls.CanonicalPackage(owner)}/{id}";
            return AssetUrlValue.Write(href);
        }
        _ = AssetUrlValue.Read(url);
        return null;
    }
}
