using System.IO.Compression;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json.Nodes;
using AssetContent = MiniRP.Core.PluginRuntime.AssetContent;
using static MiniRP.Core.PluginRuntime;

namespace MiniRP.Core;

internal sealed class PluginAssetStore(string root, string files, HostPort port, TimeProvider clock, object packageGate,
    Func<PluginPackage[]> packages, Func<PluginPackage, string, bool> available, Action<PluginPackage, string> requireScope,
    Func<PluginPackage, string, Func<bool>, bool> whileCurrent,
    Func<PluginPackage, PluginAsset, JsonObject, string, long?, int> assetChanged,
    Func<PluginPackage, string, JsonObject, JsonObject, CancellationToken, IAsyncEnumerable<byte[]>> generateAsset) : IAsyncDisposable
{
    private readonly AssetReaders hostAssets = new(clock);

    public Task Revoke(string generation) => hostAssets.Revoke(generation);

    public ValueTask DisposeAsync() => hostAssets.DisposeAsync();

    public AssetContent OpenAsset(string url, PluginPackage? caller, JsonObject options, JsonObject environment,
        JsonObject? attachment = null, bool agentRead = false)
    {
        var preset = environment.GetString("preset");
        var (package, asset) = ResolveAssetDeclaration(url, caller, preset);
        var role = environment.GetString("_library_role", environment.GetString("agent"));
        if (role == "copilot-search") role = "search";
        var checkLibrary = agentRead || (caller is not null && role.Length > 0);
        if (checkLibrary && !CanUseLibraryAsset(package, asset.Id, role))
            throw new UnauthorizedAccessException("The library restricts read access for this Agent.");
        if (JsonValues.Serialize(options).Length > 8192) throw new InvalidDataException("Asset options exceed 8 KiB.");
        var hasWritableStorage = asset.Writable && WorkspaceIds.IsValid(preset);
        var writable = hasWritableStorage && (!checkLibrary || CanUseLibraryAsset(package, asset.Id, role, write: true));
        if (hasWritableStorage)
        {
            var path = WritableAssetPath(package, preset, asset.Id);
            if (File.Exists(path))
                return new(asset.MimeType, new FileInfo(path).Length,
                    token => ReadWritableAsset(package, preset, path, token), package.Generation, Writable: writable, ChangeEvent: asset.ChangeEvent);
        }
        if (asset.Type == "file")
        {
            if (package.BuiltIn)
                return new(asset.MimeType, null, token => ReadResource(package.Resources![asset.Path], token), Writable: writable, ChangeEvent: asset.ChangeEvent);
            return new(asset.MimeType, null, token => ReadScopedArchive(package, preset, asset.Path, token), package.Generation,
                Writable: writable, ChangeEvent: asset.ChangeEvent);
        }
        var next = (JsonObject)environment.DeepClone();
        var depth = next.GetInt32("_asset_depth");
        if (depth >= 8) throw new InvalidOperationException("Asset reference nesting is too deep.");
        next["_asset_depth"] = depth + 1;
        var request = new JsonObject { ["name"] = "asset.requested", ["url"] = url,
            ["request"] = options.DeepClone(), ["sender"] = caller?.PackageName };
        if (attachment is not null) request["attachment"] = attachment.DeepClone();
        return new(asset.MimeType, null, token => generateAsset(package, package.Bind(asset.Handler), request, next, token), package.Generation,
            Writable: writable, ChangeEvent: asset.ChangeEvent);
    }

    public (PluginPackage Owner, PluginAsset Asset) ResolveAssetDeclaration(string url, PluginPackage? caller, string preset)
    {
        var (name, id) = ParseAssetUrl(url);
        var owner = packages().FirstOrDefault(item => item.PackageName == name)
            ?? throw new FileNotFoundException("Asset package is unavailable.");
        requireScope(owner, preset);
        var asset = owner.Assets?.GetValueOrDefault(id) ?? throw new FileNotFoundException("Asset is unavailable.");
        if (caller is not null && !CanReadAsset(owner, asset, caller))
            throw new UnauthorizedAccessException("The asset is private to its package or signer.");
        return (owner, asset);
    }

    public static bool CanReadAsset(PluginPackage owner, PluginAsset asset, PluginPackage caller) =>
        asset.Accessibility == "public" ||
        caller.Signer == owner.Signer && (caller.PackageName == owner.PackageName || asset.Accessibility == "protected" && caller.Signed);

    public JsonObject OpenHostAsset(string url, JsonObject environment, JsonObject? attachment)
    {
        var address = url.Split('?', 2);
        if (address.Length > 1 && attachment is null)
            throw new UnauthorizedAccessException("This attachment is unavailable.");
        if (attachment?["thumbnail"] is JsonObject legacy && legacy.GetString("base64") is { Length: > 0 and <= 180000 } data &&
            legacy.GetString("mime") is "image/png" or "image/jpeg" or "image/webp")
        {
            var bytes = Convert.FromBase64String(data);
            return hostAssets.Open(new(legacy.GetString("mime"), bytes.Length, token => ReadBytes(bytes, token)));
        }
        lock (packageGate) return hostAssets.Open(OpenAsset(address[0], null, new(), environment, attachment));
    }

    private static bool OwnsPresetBackgrounds(PluginPackage package, string preset) =>
        preset.Length > 0 && package.Signed && !package.BuiltIn && package.PresetId == preset;

    internal JsonArray PresetBackgroundAssets(string preset, string? locale = null)
    {
        var result = new JsonArray();
        foreach (var package in packages())
        {
            if (!OwnsPresetBackgrounds(package, preset) || !available(package, preset) || package.Assets is null) continue;
            var targets = package.Assets.Values.SelectMany(asset => asset.BackgroundVariants?.Values ?? []).ToHashSet(StringComparer.Ordinal);
            foreach (var asset in package.Assets.Values.Where(asset => PluginAsset.SupportsBackground(asset.MimeType) &&
                         (asset.BackgroundVariants is not null || !targets.Contains(asset.Id))))
            {
                var description = new JsonObject { ["url"] = AssetUrl(package, asset.Id), ["mime"] = asset.MimeType,
                    ["plugin"] = package.LocalizedName(locale) };
                if (asset.BackgroundVariants is { } variants)
                    description["variants"] = new JsonObject(variants.Select(entry =>
                        new KeyValuePair<string, JsonNode?>(entry.Key, JsonValue.Create(AssetUrl(package, entry.Value)))));
                result.AddNode(description);
            }
        }
        return result;
    }

    internal void RequirePresetBackground(string url, string preset) => _ = PresetBackground(url, preset);

    private (PluginPackage Package, PluginAsset Asset) PresetBackground(string url, string preset)
    {
        var (name, id) = ParseAssetUrl(url);
        var package = packages().FirstOrDefault(item => item.PackageName == name && OwnsPresetBackgrounds(item, preset))
            ?? throw new UnauthorizedAccessException("The background must be declared by an installed plugin owned by this preset.");
        requireScope(package, preset);
        if (package.Assets?.GetValueOrDefault(id) is not { } asset || !PluginAsset.SupportsBackground(asset.MimeType))
            throw new ArgumentException("Choose a declared image, GIF or video Asset.");
        return (package, asset);
    }

    internal JsonObject OpenPresetBackground(string url, string preset, string frame)
    {
        lock (packageGate)
        {
            var (package, asset) = PresetBackground(url, preset);
            var selected = asset.BackgroundVariants?.GetValueOrDefault(frame) ?? asset.Id;
            return hostAssets.Open(OpenAsset(AssetUrl(package, selected), null, new(), new() { ["preset"] = preset, ["agent"] = "chat" }));
        }
    }

    public async Task<JsonObject> PullHostAsset(string id, CancellationToken ct) =>
        await hostAssets.Pull(id, ct) is { } bytes ? new() { ["transfer"] = port.StageBinary(bytes) } : new() { ["done"] = true };

    public ValueTask CloseHostAsset(string id) => hostAssets.Close(id);

    internal JsonObject OpenDisplayAsset(AssetContent content, string url) =>
        hostAssets.Open(content with { Name = content.Name.Length > 0 ? content.Name : url[(url.LastIndexOf('/') + 1)..] });

    internal AssetContent OpenAgentAsset(string url, string publisher, string signer, JsonObject environment, JsonObject? options = null)
    {
        var package = AssetPublisher(publisher, signer, environment.GetString("preset"));
        return OpenAsset(url, package, options ?? new(), environment, agentRead: true);
    }

    public PluginPackage AssetPublisher(string publisher, string signer, string preset)
    {
        var packageName = PluginUrls.CanonicalPackage(publisher);
        var package = packages().FirstOrDefault(item => item.PackageName == packageName && item.Signer == signer)
            ?? throw new UnauthorizedAccessException("The skill that supplied this asset is unavailable.");
        requireScope(package, preset);
        return package;
    }

    internal AssetContent OpenAttachmentAsset(JsonObject attachment)
    {
        var file = new MessageAttachments(files).FileFor(attachment);
        if (!file.Exists || (file.Attributes & FileAttributes.ReparsePoint) != 0)
            throw new FileNotFoundException("The workspace Asset is unavailable.");
        return new(MessageAttachments.Mime(attachment), file.Length, token => ReadFile(file.FullName, token),
            Name: attachment.GetString("name"), Text: attachment.GetString("text"));
    }

    internal static AssetContent OpenSample(string path, string mime, string name) =>
        new(mime, new FileInfo(path).Length, token => ReadFile(path, token), Name: name);

    internal static JsonObject Describe(string url, AssetContent asset)
    {
        var route = PluginUrls.Route(url, "assets").Split('/');
        var metadata = new JsonObject
        {
            ["url"] = url, ["package"] = route[0], ["id"] = route[1],
            ["source"] = AgentAssetStorage.IsUrl(url) ? "agent_file" : MessageAttachments.IsAttachmentUrl(url) ? "workspace_file" : "plugin",
            ["length"] = asset.Length, ["mime"] = asset.MimeType.Split(';', 2)[0].Trim().ToLowerInvariant(),
            ["name"] = asset.Name.Length == 0 ? null : JsonValue.Create(asset.Name), ["writable"] = asset.Writable,
            ["listenable"] = asset.ChangeEvent.Length > 0
        };
        if (asset.ChangeEvent.Length > 0) metadata["changeEvent"] = asset.ChangeEvent;
        return metadata;
    }

    private async IAsyncEnumerable<byte[]> ReadScopedArchive(PluginPackage package, string preset, string path,
        [EnumeratorCancellation] CancellationToken ct)
    {
        requireScope(package, preset);
        await foreach (var bytes in ReadArchive(package, path, ct))
        {
            requireScope(package, preset);
            yield return bytes;
        }
    }

    private static async IAsyncEnumerable<byte[]> ReadArchive(PluginPackage package, string path, [EnumeratorCancellation] CancellationToken ct)
    {
        await using var file = new FileStream(package.ArchivePath, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete, 65536, useAsync: true);
        using var archive = new ZipArchive(file, ZipArchiveMode.Read, leaveOpen: true);
        var entry = archive.GetEntry(path) ?? throw new FileNotFoundException("Asset file is unavailable.");
        if (entry.Length > PluginPackage.MaxPackageBytes || PluginSignature.Hash(entry) != package.Hashes![path])
            throw new IOException("Asset file changed after signature verification.");
        await using var stream = entry.Open();
        await foreach (var bytes in ReadChunks(stream, ct)) yield return bytes;
    }

    private static async IAsyncEnumerable<byte[]> ReadResource(string name, [EnumeratorCancellation] CancellationToken ct)
    {
        await using var source = typeof(PluginRuntime).Assembly.GetManifestResourceStream(name)
            ?? throw new FileNotFoundException("Embedded asset is unavailable.");
        await foreach (var bytes in ReadChunks(source, ct)) yield return bytes;
    }

    public static async IAsyncEnumerable<byte[]> ReadFile(string path, [EnumeratorCancellation] CancellationToken ct)
    {
        await using var source = File.OpenRead(path);
        await foreach (var bytes in ReadChunks(source, ct)) yield return bytes;
    }

    internal static async IAsyncEnumerable<byte[]> ReadBytes(byte[] content, [EnumeratorCancellation] CancellationToken ct)
    {
        using var source = new MemoryStream(content);
        await foreach (var bytes in ReadChunks(source, ct)) yield return bytes;
    }

    internal static async IAsyncEnumerable<byte[]> ReadChunks(Stream input, [EnumeratorCancellation] CancellationToken ct)
    {
        while (true)
        {
            var buffer = new byte[HostPort.ChunkBytes];
            var count = await input.ReadAtLeastAsync(buffer, buffer.Length, false, ct);
            if (count == 0) yield break;
            yield return count == buffer.Length ? buffer : buffer[..count];
        }
    }

    private readonly SemaphoreSlim[] assetWriters = Enumerable.Range(0, 16).Select(_ => new SemaphoreSlim(1)).ToArray();
    internal const string WritableAssetArea = "writable-assets";

    private string WritableAssetPath(PluginPackage package, string preset, string id) =>
        Path.Combine(root, WritableAssetArea, package.StorageKey, WorkspaceIds.Require(preset), PluginPackage.Identifier(id));

    private async IAsyncEnumerable<byte[]> ReadWritableAsset(PluginPackage package, string preset, string path,
        [EnumeratorCancellation] CancellationToken ct)
    {
        requireScope(package, preset);
        await using var source = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete, 65536, useAsync: true);
        await foreach (var chunk in ReadChunks(source, ct))
        {
            requireScope(package, preset);
            yield return chunk;
        }
    }

    internal Task<JsonObject> EditAgentAsset(string url, string publisher, string signer, JsonObject environment,
        string method, JsonObject args, CancellationToken ct)
    {
        var (package, preset, id) = ResolveAssetWrite(url, publisher, signer, environment);
        return WriteAsset(url, package, preset, id, environment, async (output, token) =>
        {
            var asset = OpenAsset(url, package, new(), environment);
            await using var input = new AssetStream(asset, token);
            return await ApplyAssetEdit(method, input, output, args, token);
        }, ct);
    }

    internal static Task<int> ApplyAssetEdit(string method, Stream input, Stream output, JsonObject args, CancellationToken ct) =>
        method == "binPatch" ? PatchBytes(input, output, args, ct) : EditText(input, output, args, ct);

    internal Func<Stream, CancellationToken, Task<JsonObject>> PrepareAssetWrite(
        string url, string publisher, string signer, JsonObject environment)
    {
        var (package, preset, id) = ResolveAssetWrite(url, publisher, signer, environment);
        return (input, ct) => WriteAsset(url, package, preset, id, environment, async (output, token) =>
        {
            await input.CopyToAsync(output, token);
            return 1;
        }, ct);
    }

    private (PluginPackage Package, string Preset, string Id) ResolveAssetWrite(
        string url, string publisher, string signer, JsonObject environment)
    {
        var (name, id) = ParseAssetUrl(url);
        if (name != PluginUrls.CanonicalPackage(publisher)) throw new UnauthorizedAccessException("Only the Asset owner can grant edits.");
        var package = packages().FirstOrDefault(item => item.PackageName == name && item.Signer == signer)
            ?? throw new UnauthorizedAccessException("The Asset owner is unavailable.");
        var preset = WorkspaceIds.Require(environment.GetString("preset"));
        requireScope(package, preset);
        if (package.Assets?.GetValueOrDefault(id)?.Writable != true ||
            !CanUseLibraryAsset(package, id, environment.GetString("_library_role", environment.GetString("agent")), write: true))
            throw new UnauthorizedAccessException("This Asset is read-only.");
        return (package, preset, id);
    }

    private async Task<JsonObject> WriteAsset(string url, PluginPackage package, string preset, string id, JsonObject environment,
        Func<Stream, CancellationToken, Task<int>> write, CancellationToken ct)
    {
        var path = WritableAssetPath(package, preset, id);
        var writer = assetWriters[StringComparer.Ordinal.GetHashCode(path) & (assetWriters.Length - 1)];
        await writer.WaitAsync(ct);
        try
        {
            requireScope(package, preset);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var staging = path + "." + JsonValues.NewId() + ".tmp";
            try
            {
                int changes;
                long length;
                await using (var output = new FileStream(staging, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, useAsync: true))
                {
                    changes = await write(output, ct);
                    length = output.Length;
                    if (length > MessageAttachments.MaxAssetBytes) throw new IOException("The edited Asset is too large.");
                    await output.FlushAsync(ct);
                }
                ct.ThrowIfCancellationRequested();
                whileCurrent(package, preset, () =>
                {
                    File.Move(staging, path, overwrite: true);
                    if (package.Assets?.GetValueOrDefault(id) is { Listenable: true } asset)
                        assetChanged(package, asset, environment, "write", length);
                    return true;
                });
                return new() { ["url"] = url, ["changes"] = changes, ["size"] = length };
            }
            finally { File.Delete(staging); }
        }
        finally { writer.Release(); }
    }

    private static async Task<int> PatchBytes(Stream input, Stream output, JsonObject args, CancellationToken ct)
    {
        var offset = args.GetInt32("offset", -1);
        if (offset < 0) throw new ArgumentException("Provide a nonnegative byte offset.");
        byte[] Hex(string key)
        {
            if (args[key] is not JsonValue scalar || !scalar.TryGetValue<string>(out var text) || text.Length > 48000)
                throw new ArgumentException("Provide old_hex and new_hex as HEX strings up to 48,000 characters.");
            return text.Length == 0 ? [] : AssetGrep.ParseHex(text);
        }
        var expected = Hex("old_hex");
        var replacement = Hex("new_hex");
        if (expected.AsSpan().SequenceEqual(replacement)) throw new ArgumentException("The patch makes no changes.");
        var buffer = new byte[65536];
        while (offset > 0)
        {
            var count = await input.ReadAsync(buffer.AsMemory(0, Math.Min(buffer.Length, offset)), ct);
            if (count == 0) throw new ArgumentException("The byte offset is outside this Asset.");
            await output.WriteAsync(buffer.AsMemory(0, count), ct);
            offset -= count;
        }
        var current = new byte[expected.Length];
        await input.ReadExactlyAsync(current, ct);
        if (!current.AsSpan().SequenceEqual(expected)) throw new InvalidOperationException("The bytes at offset do not match old_hex.");
        await output.WriteAsync(replacement, ct);
        await input.CopyToAsync(output, ct);
        return 1;
    }

    private static async Task<int> EditText(Stream input, Stream output, JsonObject args, CancellationToken ct)
    {
        if (args["old_string"] is not JsonValue before || !before.TryGetValue<string>(out var old) || old.Length == 0 ||
            args["new_string"] is not JsonValue after || !after.TryGetValue<string>(out var replacement) || old == replacement)
            throw new ArgumentException("Provide different old_string and new_string values.");
        const int max = 8 * 1024 * 1024;
        using var source = new MemoryStream();
        var buffer = new byte[65536];
        while (await input.ReadAsync(buffer.AsMemory(), ct) is > 0 and var count)
        {
            if (source.Length + count > max) throw new IOException("Use bin_patch for Assets larger than 8 MiB.");
            source.Write(buffer, 0, count);
        }
        var bytes = source.GetBuffer().AsSpan(0, (int)source.Length);
        var (encoding, bom) = bytes.StartsWith("\uFEFF"u8) ? (new UTF8Encoding(false, true), 3) :
            bytes.StartsWith(new byte[] { 0xff, 0xfe }) ? ((Encoding)new UnicodeEncoding(false, false, true), 2) :
            bytes.StartsWith(new byte[] { 0xfe, 0xff }) ? (new UnicodeEncoding(true, false, true), 2) :
            (new UTF8Encoding(false, true), 0);
        var text = encoding.GetString(bytes[bom..]);
        var changes = 0;
        for (var next = 0; ; changes++)
        {
            var index = text.IndexOf(old, next, StringComparison.Ordinal);
            if (index < 0) break;
            next = index + old.Length;
            if ((long)text.Length + (changes + 1) * (long)(replacement.Length - old.Length) > max)
                throw new IOException("The text edit would exceed 8 MiB.");
        }
        if (changes == 0 || changes > 1 && !args.GetBoolean("replace_all"))
            throw new InvalidOperationException(changes == 0 ? "old_string was not found." : "old_string is ambiguous. Add context or use replace_all.");
        var edited = encoding.GetBytes(text.Replace(old, replacement, StringComparison.Ordinal));
        if (edited.Length + bom > max) throw new IOException("The text edit would exceed 8 MiB.");
        await output.WriteAsync(source.GetBuffer().AsMemory(0, bom), ct);
        await output.WriteAsync(edited, ct);
        return changes;
    }
}
