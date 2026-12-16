using System.Text.Json.Nodes;

namespace MiniRP.Core;

internal sealed partial class StorageSession
{
    private readonly Dictionary<string, (string Path, string Mime)> outputs = new(StringComparer.Ordinal);

    internal Func<Stream, CancellationToken, Task<JsonObject>> PrepareWrite(string url)
    {
        var opened = Resolve(url, ResourceAccess.Write);
        if (opened.Managed != null || opened.Database != null || opened.Upload != null || opened.Readers != 0)
            throw new IOException("File in use.");
        return async (contents, token) =>
        {
            await WriteVersion(opened, contents.CopyToAsync, token);
            return new JsonObject { ["url"] = url };
        };
    }

    private async Task WriteVersion(OpenFile opened, Func<Stream, CancellationToken, Task> write, CancellationToken ct)
    {
        var pending = opened.File.Path + "." + WorkspaceIds.New() + ".tmp";
        try
        {
            await using (var upload = new FileStream(pending, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, useAsync: true))
                await write(upload, ct);
            await Replace(opened, pending, ct);
        }
        finally { File.Delete(pending); }
    }

    // A local handle expires when RunScript returns. Copy only an explicitly
    // declared result with delegation rights, under the original read lease.
    internal async Task<JsonNode?> CaptureResults(JsonNode? result, AgentToolOutput output,
        HashSet<string> captured, CancellationToken ct)
    {
        var copies = new Dictionary<string, string>(StringComparer.Ordinal);
        long remaining = MessageAttachments.MaxAssetBytes;
        async Task<string> Export(JsonNode? item)
        {
            if (item is not JsonValue value || !value.TryGetValue<string>(out var url))
                throw new InvalidDataException("Expected an Asset URL.");
            if (!Owns(url)) return url;
            if (copies.TryGetValue(url, out var copy)) return copy;
            if (!outputs.ContainsKey(url))
            {
                var handle = Resolve(url, ResourceAccess.Read | ResourceAccess.Ownership);
                if (handle.Managed is not null || handle.Remote is not null)
                    throw new UnauthorizedAccessException("Cannot delegate this file.");
            }
            var asset = Read(url);
            var snapshot = await output.StoreStream("action-output", asset.MimeType, null, async (stream, token) =>
            {
                await foreach (var chunk in asset.Chunks(token))
                {
                    remaining -= chunk.Length;
                    if (remaining < 0) throw new IOException("Action outputs are too large.");
                    await stream.WriteAsync(chunk, token);
                }
            }, ct);
            var issued = snapshot.GetString("asset_url");
            captured.Add(issued);
            copies.Add(url, issued);
            return issued;
        }

        if (result is not JsonArray array) return JsonValue.Create(await Export(result));
        var urls = new JsonArray();
        foreach (var item in array) urls.AddNode(JsonValue.Create(await Export(item)));
        return urls;
    }

    internal async Task<string> Capture(string tool, Stream contents, CancellationToken ct)
    {
        var url = Local + WorkspaceIds.New();
        var path = fs.TemporaryPath();
        await using var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, useAsync: true);
        outputs.Add(url, (path, tool == "ffprobe" ? "text/plain" : "application/octet-stream"));
        await contents.CopyToAsync(file, ct);
        return url;
    }
}
