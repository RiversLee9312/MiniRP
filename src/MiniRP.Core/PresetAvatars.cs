using System.Text.Json.Nodes;

namespace MiniRP.Core;

internal static class PresetAvatars
{
    internal const int MaxBytes = 4 * 1024 * 1024;

    internal static JsonObject Entries(JsonObject config) =>
        config.GetObject("appearance").GetObject("character_avatars");

    internal static bool IsImage(string mime) => mime is "image/png" or "image/jpeg" or "image/webp";

    internal static async Task<JsonObject> Set(Workspace world, JsonObject config, string character, string url,
        Func<string, PluginRuntime.AssetContent> open, CancellationToken token)
    {
        var ensemble = config.GetObject("ensemble");
        if (config.GetString("chat_mode") != "ensemble" || character.Length == 0 ||
            !ensemble.GetArray("agents").Append(ensemble["player"]).Any(agent => agent.GetString("id") == character))
            throw new ArgumentException("Choose a character ID from this ensemble.");
        var appearance = config.GetObject("appearance");
        var avatars = appearance.GetObject("character_avatars");
        if (url.Length == 0)
        {
            avatars.Remove(character);
        }
        else
        {
            var image = open(url);
            var mime = image.MimeType.Split(';', 2)[0].Trim().ToLowerInvariant();
            if (!IsImage(mime) || image.Length > MaxBytes)
                throw new ArgumentException("Choose a PNG, JPEG or WebP image up to 4 MiB.");
            using var content = new MemoryStream();
            await foreach (var chunk in image.Chunks(token).WithCancellation(token))
            {
                if (content.Length + chunk.Length > MaxBytes)
                    throw new ArgumentException("Choose an image up to 4 MiB.");
                content.Write(chunk);
            }
            if (content.Length == 0) throw new ArgumentException("The image Asset is empty.");
            token.ThrowIfCancellationRequested();
            avatars[character] = await Store(world, mime, content.GetBuffer().AsMemory(0, (int)content.Length), token);
        }
        if (avatars.Parent is null) appearance["character_avatars"] = avatars;
        if (appearance.Parent is null) config["appearance"] = appearance;
        return new() { ["character"] = character, ["avatar"] = avatars[character]?.DeepClone(), ["staged"] = true };
    }

    internal static async Task<JsonObject> Store(Workspace world, string mime, ReadOnlyMemory<byte> content, CancellationToken token)
    {
        var id = WorkspaceIds.New();
        var folder = Path.Combine(world.Root, "attachments");
        Directory.CreateDirectory(folder);
        var temporary = Path.Combine(folder, id + ".avatar.tmp");
        try
        {
            await File.WriteAllBytesAsync(temporary, content, token);
            token.ThrowIfCancellationRequested();
            File.Move(temporary, Path.Combine(folder, id));
        }
        finally { File.Delete(temporary); }
        return new JsonObject { ["id"] = id, ["mime"] = mime };
    }

    internal static IEnumerable<string> Attachments(JsonObject config) => Entries(config)
        .Select(entry => entry.Value.GetString("id")).Where(WorkspaceIds.IsValid).Distinct(StringComparer.Ordinal);

    internal static JsonObject Open(Workspace world, PluginRuntime plugins, string preset, string character, string url)
    {
        var entry = Entries(world.Config).GetObject(character);
        if (preset != world.PresetId || !WorkspaceIds.IsValid(entry.GetString("id")) ||
            !IsImage(entry.GetString("mime")) || url != MessageAttachments.AssetUrl(entry))
            throw new UnauthorizedAccessException("This character avatar is not configured for the active preset.");
        return Open(plugins, entry, url);
    }

    internal static JsonObject Open(PluginRuntime plugins, JsonObject entry, string url)
    {
        var content = plugins.OpenAttachmentAsset(entry);
        if (content.Length is null or <= 0 or > MaxBytes) throw new InvalidDataException("Invalid avatar size.");
        return plugins.OpenDisplayAsset(content, url);
    }
}
