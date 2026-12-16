using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;

namespace MiniRP.Core;

internal sealed partial class PluginRuntime
{
    internal sealed record AssetContent(string MimeType, long? Length, Func<CancellationToken, IAsyncEnumerable<byte[]>> Chunks,
        string Generation = "", string Name = "", string Text = "", bool Writable = false, string ChangeEvent = "",
        bool LibraryFile = false, Action? Authorize = null)
    {
        internal bool IsLibrary => LibraryFile || Name.EndsWith(".library", StringComparison.OrdinalIgnoreCase) ||
            MimeType.Equals("application/vnd.sqlite3", StringComparison.OrdinalIgnoreCase);
    }

    internal static string AssetUrl(PluginPackage package, string id) => $"{PluginUrls.Scheme}://assets/{package.PackageName}/{id}";

    internal static (string Package, string Id) ParseAssetUrl(string url)
    {
        if (PluginUrls.Route(url, "assets").Split('/') is not [var package, var id] ||
            package.Length is < 1 or > 150 || !package.All(character => char.IsAsciiLetterLower(character) ||
                char.IsAsciiDigit(character) || character is '.' or '_'))
            throw new ArgumentException("Invalid Asset URL.");
        var owner = PluginUrls.CanonicalPackage(package);
        if (owner == "minirp.licenses" && id is "dependencies" or "project-license") owner = "minirp.base";
        return (owner, PluginPackage.Identifier(id));
    }

    internal const string WritableAssetArea = PluginAssetStore.WritableAssetArea;

    public JsonObject OpenHostAsset(string url, JsonObject environment, JsonObject? attachment) =>
        assets.OpenHostAsset(url, environment, attachment);

    public Task<JsonObject> PullHostAsset(string id, CancellationToken ct) => assets.PullHostAsset(id, ct);

    public ValueTask CloseHostAsset(string id) => assets.CloseHostAsset(id);

    internal JsonObject OpenDisplayAsset(AssetContent content, string url) => assets.OpenDisplayAsset(content, url);

    internal AssetContent OpenAgentAsset(string url, string publisher, string signer, JsonObject environment, JsonObject? options = null,
        Func<string, bool>? activeSkill = null) =>
        assets.OpenAgentAsset(url, publisher, signer, environment, options, activeSkill);

    internal AssetContent OpenAttachmentAsset(JsonObject attachment) => assets.OpenAttachmentAsset(attachment);

    internal JsonArray PresetBackgroundAssets(string preset, string? locale = null) => assets.PresetBackgroundAssets(preset, locale);

    internal void RequirePresetBackground(string url, string preset) => assets.RequirePresetBackground(url, preset);

    internal JsonObject OpenPresetBackground(string url, string preset, string frame) => assets.OpenPresetBackground(url, preset, frame);

    internal Task<JsonObject> EditAgentAsset(string url, string publisher, string signer, JsonObject environment,
        string method, JsonObject args, CancellationToken ct, Action? checkGrant = null) =>
        assets.EditAgentAsset(url, publisher, signer, environment, method, args, ct, checkGrant);

    internal Func<Stream, CancellationToken, Task<JsonObject>> PrepareAssetWrite(
        string url, string publisher, string signer, JsonObject environment) => assets.PrepareAssetWrite(url, publisher, signer, environment);

    internal static Task<int> ApplyAssetEdit(string method, Stream input, Stream output, JsonObject args, CancellationToken ct) =>
        PluginAssetStore.ApplyAssetEdit(method, input, output, args, ct);

    internal static AssetContent OpenSample(string path, string mime, string name) => PluginAssetStore.OpenSample(path, mime, name);

    internal static JsonObject Describe(string url, AssetContent asset) => PluginAssetStore.Describe(url, asset);

    internal static IAsyncEnumerable<byte[]> ReadBytes(byte[] content, CancellationToken ct) => PluginAssetStore.ReadBytes(content, ct);

    internal static IAsyncEnumerable<byte[]> ReadChunks(Stream input, CancellationToken ct) => PluginAssetStore.ReadChunks(input, ct);

    private async IAsyncEnumerable<byte[]> GenerateAsset(PluginPackage package, string handler, JsonObject request,
        JsonObject environment, [EnumeratorCancellation] CancellationToken ct)
    {
        await foreach (var output in RunScript(new(package, handler, request, environment), binary: true, ct))
            if (output.Bytes is { } bytes) yield return bytes;
    }

}
