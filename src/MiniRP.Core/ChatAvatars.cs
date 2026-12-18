using System.Text.Json.Nodes;

namespace MiniRP.Core;

// Avatar IDs belong to the room or scene, never to a caller-supplied attachment.
internal static class ChatAvatars
{
    internal const string Key = "_chat_avatar";

    internal static JsonObject? Entry(JsonObject owner) =>
        owner[Key] is JsonObject entry && Valid(entry) ? (JsonObject)entry.DeepClone() : null;

    internal static bool Valid(JsonObject entry) => entry.Count == 2 &&
        WorkspaceIds.IsValid(entry.GetString("id")) && PresetAvatars.IsImage(entry.GetString("mime"));

    private static string Check(Workspace room, JsonObject command)
    {
        if (command.ContainsKey("_plugin") || command.ContainsKey("_character_origin") ||
            command.GetString("preset") != room.PresetId || !WorkspaceIds.IsValid(room.PresetId) ||
            !WorkspaceIds.IsValid(command.GetString("chat")))
            throw new UnauthorizedAccessException("Choose a chat in the current preset.");
        if (command["conversation"] is null) return "";
        if (command["conversation"] is JsonValue value && value.TryGetValue<string>(out var scene) &&
            (scene.Length == 0 || WorkspaceIds.IsValid(scene))) return scene;
        throw new ArgumentException("Invalid chat identifier.");
    }

    private static JsonObject Owner(Workspace room, EnsembleConversation? hub, string scene, string chat)
    {
        if (chat == room.ChatId)
        {
            if (scene.Length == 0) return room.Chat;
            if (hub is not null && ReferenceEquals(hub.SyncRoot, room.RoomGate) && hub.IsMember(scene, hub.PlayerId))
                return hub.Chat(scene);
        }
        throw new UnauthorizedAccessException("This chat is unavailable.");
    }

    internal static JsonObject Open(WorkspaceCatalog catalog, Workspace room, EnsembleConversation? hub,
        PluginRuntime plugins, JsonObject command)
    {
        var scene = Check(room, command);
        var chat = command.GetString("chat");
        JsonObject? entry;
        if (scene.Length == 0 && chat != room.ChatId)
            entry = catalog.Avatar(room.PresetId, chat);
        else
            lock (room.RoomGate)
            {
                if (chat != room.ChatId) throw new UnauthorizedAccessException("This chat is unavailable.");
                entry = scene.Length == 0 ? Entry(room.RoomInfo)
                    : hub is not null && ReferenceEquals(hub.SyncRoot, room.RoomGate)
                        ? hub.PlayerAvatar(scene) ?? hub.ArchivedAvatar(scene) : null;
            }
        var url = AssetUrlValue.Read(command["url"]);
        if (entry is null || !Valid(entry) || url != MessageAttachments.AssetUrl(entry))
            throw new UnauthorizedAccessException("This chat avatar is unavailable.");
        return PresetAvatars.Open(plugins, entry, url);
    }

    internal static async Task<JsonObject> Set(Workspace room, EnsembleConversation? hub, JsonObject command, CancellationToken token)
    {
        var scene = Check(room, command);
        var chat = command.GetString("chat");
        lock (room.RoomGate) Owner(room, hub, scene, chat);
        token.ThrowIfCancellationRequested();
        if (!command.TryGetPropertyValue("avatar", out var input)) throw new ArgumentException("Supply an avatar or null.");
        JsonObject? avatar = null;
        if (input is not null)
        {
            if (input is not JsonObject image || image.Count != 2 || !PresetAvatars.IsImage(image.GetString("mime")) ||
                image.GetString("base64") is not { Length: > 0 and <= (PresetAvatars.MaxBytes + 2) / 3 * 4 } encoded)
                throw new ArgumentException("Choose a PNG, JPEG or WebP image up to 4 MiB.");
            var mime = image.GetString("mime");
            byte[] bytes;
            try { bytes = Convert.FromBase64String(encoded); }
            catch (FormatException error) { throw new ArgumentException("Invalid encoded image.", error); }
            if (bytes.Length > PresetAvatars.MaxBytes || !Matches(bytes, mime))
                throw new ArgumentException("Invalid chat avatar.");
            avatar = await PresetAvatars.Store(room, mime, bytes, token);
        }
        try
        {
            lock (room.RoomGate)
            {
                token.ThrowIfCancellationRequested();
                Check(room, command);
                var owner = Owner(room, hub, scene, chat);
                var previous = owner[Key];
                if (avatar is null) owner.Remove(Key);
                else owner[Key] = avatar;
                try { room.Save(); }
                catch
                {
                    if (previous is null) owner.Remove(Key);
                    else owner[Key] = previous;
                    throw;
                }
            }
        }
        catch
        {
            if (avatar is not null) File.Delete(Path.Combine(room.Root, "attachments", avatar.GetString("id")));
            throw;
        }
        // Older snapshots can still refer to the previous image.
        return new()
        {
            ["kind"] = "chat_avatar_changed", ["preset"] = room.PresetId, ["chat"] = chat,
            ["conversation"] = scene, ["avatar"] = avatar?.DeepClone(), ["request"] = command.GetString("request")
        };
    }

    internal static bool Matches(ReadOnlySpan<byte> bytes, string mime) => mime switch
    {
        "image/png" => bytes is [137, 80, 78, 71, 13, 10, 26, 10, ..],
        "image/jpeg" => bytes is [255, 216, 255, ..],
        "image/webp" => bytes.Length >= 12 && bytes.StartsWith("RIFF"u8) && bytes[8..].StartsWith("WEBP"u8),
        _ => false
    };
}
