using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using MiniRP.Protocol;

namespace MiniRP.Core;

internal sealed partial class SearchCache
{
    internal sealed record CacheAsset(string Url, string Hash, bool Page, JsonObject Metadata, string Content)
    {
        internal JsonObject ToRecord() => new()
        {
            ["hash"] = Hash, ["page"] = Page, ["metadata"] = Metadata.DeepClone(), ["content"] = Content
        };

        internal JsonObject LegacyRecord() => new()
        {
            ["hash"] = Hash, ["page"] = Page, ["metadata"] = Metadata.DeepClone()
        };
    }

    // ---- record encoding and public projection ----

    internal static string NewAssetUrl() => AssetPrefix + Guid.NewGuid().ToString("N");

    private static JsonObject NormalizeSource(JsonObject document) => ResearchAssets.ReadStoredUrlsStored(document);

    internal static CacheAsset Encode(JsonObject document, string url, bool page)
    {
        if (!ResearchAssets.IsUrl(url)) throw new ArgumentException("Invalid research Asset URL.");
        var metadata = NormalizeSource(document);
        metadata.Remove("ref");
        metadata.Remove("asset_url");
        metadata.Remove("assetUrl");
        var text = page ? metadata.GetString("content") : JsonValues.Serialize(ResearchAssets.WriteStoredUrlsStored(metadata));
        metadata.Remove("content");
        var bytes = Utf8.GetBytes(text);
        if (bytes.Length > MessageAttachments.MaxAssetBytes) throw new IOException("Research Asset is too large.");
        var stored = ResearchAssets.WriteStoredUrlsStored(page ? metadata : ResearchAssets.SearchMetadataStored(metadata));
        return new(url, ResearchAssets.Hash(bytes), page, stored, text);
    }

    internal static CacheAsset FromDocument(string url, ResearchAssets.Document document)
    {
        var metadata = ResearchAssets.WriteStoredUrlsStored(document.Metadata);
        var text = Utf8.GetString(document.Bytes);
        return new(url, ResearchAssets.Hash(document.Bytes), document.Page, metadata, text);
    }

    internal static ResearchAssets.Document Document(CacheAsset asset) =>
        new(asset.Page, (JsonObject)asset.Metadata.DeepClone(), Utf8.GetBytes(asset.Content));

    internal static JsonObject DocumentObject(CacheAsset asset)
    {
        JsonObject document;
        if (asset.Page)
        {
            document = ResearchAssets.ReadStoredUrlsStored(asset.Metadata);
            document["content"] = asset.Content;
        }
        else
        {
            try { document = ResearchAssets.ReadStoredUrlsStored(JsonValues.ParseObject(asset.Content)); }
            catch (JsonException error) { throw new InvalidDataException("Invalid cached search result.", error); }
        }
        document.Remove("asset_url");
        document.Remove("assetUrl");
        document.Remove("ref");
        document["asset_url"] = asset.Url;
        return document;
    }

    internal static JsonObject PublicRecord(CacheAsset asset, JsonObject document)
    {
        var result = (JsonObject)document.DeepClone();
        result.Remove("asset_url");
        result.Remove("assetUrl");
        result.Remove("ref");
        result["asset_url"] = asset.Url;
        result = PluginRuntime.PublicResult(result);
        if (!result.ContainsKey("assetUrl") || !result.ContainsKey("url"))
            throw new ArgumentException("A cached document needs a valid Asset URL and web URL.");
        return result;
    }

    internal static JsonObject PublicRecord(CacheAsset asset) => PublicRecord(asset, DocumentObject(asset));

    internal static JsonObject AssetReference(CacheAsset asset) => asset.LegacyRecord();

    private static CacheAsset ReadAssetRecord(string url, JsonNode? node)
    {
        if (node is not JsonObject record || record["hash"] is not JsonValue hashNode || !hashNode.TryGetValue<string>(out var hash) ||
            record["page"] is not JsonValue pageNode || !pageNode.TryGetValue<bool>(out var page) ||
            record["metadata"] is not JsonObject metadata || record["content"] is not JsonValue contentNode ||
            !contentNode.TryGetValue<string>(out var content))
            throw new InvalidDataException("Invalid search cache Asset record.");
        ResearchAssets.ValidHash(hash);
        var bytes = Utf8.GetBytes(content);
        if (ResearchAssets.Hash(bytes) != hash) throw new InvalidDataException("Search cache Asset checksum mismatch.");
        return new(url, hash, page, (JsonObject)metadata.DeepClone(), content);
    }
}
