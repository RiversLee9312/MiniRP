using System.Text.Json.Nodes;

namespace MiniRP.Core;

internal static class LibraryEmbedding
{
    internal static async Task<string> ReadText(JsonObject input, Func<string, PluginRuntime.AssetContent> resolve,
        CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (input is { Count: 1 } && input["text"] is JsonValue value && value.TryGetValue<string>(out var text))
            return text;
        if (input is not { Count: 2 } || input.GetString("modality") is not ("text" or "image" or "video" or "audio"))
            throw new ArgumentException("Supply text or an Asset URL object and its modality.");
        var href = AssetUrlValue.Read(input["asset"]);
        var modality = input.GetString("modality");
        var asset = resolve(href);
        asset.Authorize?.Invoke();
        var mime = asset.MimeType.Split(';', 2)[0].Trim();
        if (asset.IsLibrary || !(mime.StartsWith(modality + "/", StringComparison.OrdinalIgnoreCase) ||
            modality == "text" && mime.Equals("application/json", StringComparison.OrdinalIgnoreCase)))
            throw new ArgumentException("The Asset media type does not match the embedding modality.");
        if (modality != "text") throw new InvalidOperationException("The configured embedding API only accepts text.");

        await using var stream = new AssetStream(asset, token, limit: 1024 * 1024);
        using var reader = await stream.OpenText(new(), token);
        text = await reader.ReadToEndAsync(token);
        token.ThrowIfCancellationRequested();
        resolve(href).Authorize?.Invoke();
        return text;
    }
}
