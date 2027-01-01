using System.IO.Compression;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json.Nodes;
using AssetContent = MiniRP.Core.PluginRuntime.AssetContent;
using static MiniRP.Core.PluginRuntime;

namespace MiniRP.Core;

internal sealed class PluginAssetStore(string root, string files, HostPort port, object packageGate,
    Func<PluginPackage[]> packages, Func<PluginPackage, string, bool> available, Action<PluginPackage, string> requireScope,
    Func<PluginPackage, string, Func<bool>, bool> whileCurrent,
    Func<PluginPackage, PluginAsset, JsonObject, string, long?, int> assetChanged,
    Func<PluginPackage, string, JsonObject, JsonObject, CancellationToken, IAsyncEnumerable<byte[]>> generateAsset) : IAsyncDisposable
{
    private readonly AssetReaders hostAssets = new();

    public Task Revoke(string generation) => hostAssets.Revoke(generation);

    public ValueTask DisposeAsync() => hostAssets.DisposeAsync();

    public AssetContent OpenAsset(string url, PluginPackage? caller, JsonObject options, JsonObject environment,
        JsonObject? attachment = null, bool agentRead = false, Func<string, bool>? activeSkill = null)
    {
        var preset = environment.GetString("preset");
        var (package, asset) = ResolveAssetDeclaration(url, caller, preset);
        var role = environment.GetString("_library_role", environment.GetString("agent"));
        if (role == "copilot-search") role = "search";
        var checkLibrary = agentRead || (caller is not null && role.Length > 0);
        if (checkLibrary && !CanUseLibraryAsset(package, asset.Id, role))
            throw new UnauthorizedAccessException("The library restricts read access for this Agent.");
        if (asset.Type == "file")
        {
            if (PluginSkillExports.DocumentationBindings(package, asset.Path) is { Length: > 0 } documentation)
                return OpenSkillReference(package, asset, documentation, caller, preset, role, agentRead, activeSkill, guides: false);
            if (PluginSkillExports.DocumentationBindings(package, asset.Path, guides: true) is { Length: > 0 } guides)
                return OpenSkillReference(package, asset, guides, caller, preset, role, agentRead, activeSkill, guides: true);
        }
        if (JsonValues.Serialize(options).Length > 8192) throw new InvalidDataException("Asset options exceed 8 KiB.");
        var library = asset.Type == "file" && asset.Path.EndsWith(".library", StringComparison.OrdinalIgnoreCase);
        var hasWritableStorage = asset.Writable && WorkspaceIds.IsValid(preset);
        var binding = AssetBinding(asset, preset);
        var writable = hasWritableStorage && (!checkLibrary || CanUseLibraryAsset(package, asset.Id, role, write: true));
        if (hasWritableStorage)
        {
            var path = WritableAssetPath(package, preset, asset.Id);
            if (File.Exists(path))
                return new(asset.MimeType, new FileInfo(path).Length,
                    token => ReadWritableAsset(package, preset, path, token), package.Generation, Writable: writable,
                    ChangeEvent: asset.ChangeEvent, LibraryFile: library, Authorize: () => requireScope(package, preset), AccessBinding: binding);
        }
        if (asset.Type == "file")
        {
            if (package.BuiltIn)
                return new(asset.MimeType, null, token => ReadResource(package.Resources![asset.Path], token), Writable: writable,
                    ChangeEvent: asset.ChangeEvent, LibraryFile: library, AccessBinding: binding);
            return new(asset.MimeType, null, token => ReadScopedArchive(package, preset, asset.Path, token), package.Generation,
                Writable: writable, ChangeEvent: asset.ChangeEvent, LibraryFile: library, Authorize: () => requireScope(package, preset), AccessBinding: binding);
        }
        var next = (JsonObject)environment.DeepClone();
        var depth = next.GetInt32("_asset_depth");
        if (depth >= 8) throw new InvalidOperationException("Asset reference nesting is too deep.");
        next["_asset_depth"] = depth + 1;
        var request = new JsonObject { ["name"] = "asset.requested", ["url"] = AssetUrlValue.Write(url),
            ["request"] = options.DeepClone(), ["sender"] = caller?.PackageName };
        if (attachment is not null) request["attachment"] = attachment.DeepClone();
        return new(asset.MimeType, null, token => generateAsset(package, package.Bind(asset.Handler), request, next, token), package.Generation,
            Writable: writable, ChangeEvent: asset.ChangeEvent);
    }

    internal static LibraryAccessBinding? AssetBinding(PluginAsset asset, string preset) =>
        asset.Writable && WorkspaceIds.IsValid(preset) ? new("preset", preset) : null;

    private AssetContent OpenSkillReference(PluginPackage owner, PluginAsset asset, PluginSkillExports.Binding[] bindings,
        PluginPackage? caller, string preset, string role, bool agentRead, Func<string, bool>? activeSkill, bool guides)
    {
        var group = HarnessExecution.AgentGroup;
        bool Allowed(PluginSkillExports.Binding skill)
        {
            if (AssetUrl(owner, asset.Id) != (guides ? skill.GuideLibrary : skill.Documentation)) return false;
            if (guides && (agentRead || role.Length > 0) &&
                !CanUseLibraryAsset(owner, ParseAssetUrl(skill.Documentation).Id, role)) return false;
            return agentRead
                ? activeSkill?.Invoke(skill.Name) == true && PluginRpc.AllowsAgent(skill.Access, role, owner, group)
                : caller is not null && PluginRpc.AllowsPlugin(skill.Access, caller, owner);
        }
        var selected = bindings.Where(Allowed).ToArray();
        if (selected.Length == 0) throw new UnauthorizedAccessException("Skill documentation is unavailable.");

        void Authorize()
        {
            requireScope(owner, preset);
            if (!agentRead && caller is not null) requireScope(caller, preset);
            if (!selected.All(Allowed)) throw new UnauthorizedAccessException("Skill documentation is unavailable.");
        }

        async IAsyncEnumerable<byte[]> Read([EnumeratorCancellation] CancellationToken ct)
        {
            Authorize();
            var raw = owner.BuiltIn ? ReadResource(owner.Resources![asset.Path], ct) : ReadScopedArchive(owner, preset, asset.Path, ct);
            var image = await LibraryDb.ReadBytes(new(asset.MimeType, null, _ => raw), MessageAttachments.MaxAssetBytes, ct);
            var filtered = guides ? ProjectGuides(image, selected, ct)
                : SkillDocumentation.Project(image, agentRead ? "codemode" : "plugin");
            await foreach (var chunk in ReadBytes(filtered, ct))
            {
                Authorize();
                yield return chunk;
            }
        }

        Authorize();
        return new(asset.MimeType, null, Read, owner.Generation, Name: asset.Id + ".library", LibraryFile: true, Authorize: Authorize);
    }

    // Build a fresh image so neither unrelated tables nor stale SQLite pages
    // and full-text terms can accompany an authorized article.
    private static byte[] ProjectGuides(byte[] image, PluginSkillExports.Binding[] selected, CancellationToken ct)
    {
        using var source = LibraryDb.ReadImage(image);
        using var result = new LibraryDb(":memory:", true);
        var tables = selected.Select(skill => skill.GuideTable).Distinct(StringComparer.Ordinal).ToArray();
        var stores = source.Schema().GetObject("stores");
        source.Begin(tables, "readonly");
        result.Begin([], "versionchange", source.Version);
        foreach (var table in tables)
        {
            ct.ThrowIfCancellationRequested();
            var options = stores.GetObject(table);
            var indexes = options.GetObject("indexes");
            options.Remove("indexes");
            result.CreateStore(table, options);
            foreach (var (name, index) in indexes) result.CreateIndex(table, name, index!.AsObject());
            var inline = options.GetString("keyPath").Length > 0;
            foreach (var row in source.AllRows(table))
            {
                ct.ThrowIfCancellationRequested();
                result.Put(table, inline ? null : row["key"], row["value"], add: true);
            }
        }
        source.Commit();
        result.Commit();
        return result.Image();
    }

    public (PluginPackage Owner, PluginAsset Asset) ResolveAssetDeclaration(string url, PluginPackage? caller, string preset)
    {
        var (name, id) = ParseAssetUrl(url);
        var owner = packages().FirstOrDefault(item => item.PackageName == name)
            ?? throw new FileNotFoundException("Asset package is unavailable.");
        requireScope(owner, preset);
        var asset = owner.Assets?.GetValueOrDefault(id) ?? throw new FileNotFoundException("Asset is unavailable.");
        if (caller is not null && !CanReadAsset(owner, asset, caller))
            throw new UnauthorizedAccessException("This asset is restricted to its owner or trusted group.");
        return (owner, asset);
    }

    public static bool CanReadAsset(PluginPackage owner, PluginAsset asset, PluginPackage caller) =>
        asset.Accessibility == "public" ||
        ReferenceEquals(owner, caller) ||
        (caller.Signed || caller.BuiltIn) && (owner.Signed || owner.BuiltIn) &&
        PrincipalAccess.Plugin(owner).Allows(asset.Accessibility, PrincipalAccess.Plugin(caller));

    public JsonObject OpenHostAsset(string url, JsonObject environment, JsonObject? attachment)
    {
        if (attachment?["thumbnail"] is JsonObject legacy && legacy.GetString("base64") is { Length: > 0 and <= 180000 } data &&
            legacy.GetString("mime") is "image/png" or "image/jpeg" or "image/webp")
        {
            var bytes = Convert.FromBase64String(data);
            return hostAssets.Open(new(legacy.GetString("mime"), bytes.Length, token => ReadBytes(bytes, token)));
        }
        lock (packageGate) return hostAssets.Open(OpenAsset(url, null, new(), environment, attachment));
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
                var description = new JsonObject { ["url"] = AssetUrlValue.Write(AssetUrl(package, asset.Id)), ["mime"] = asset.MimeType,
                    ["plugin"] = package.LocalizedName(locale) };
                if (asset.BackgroundVariants is { } variants)
                    description["variants"] = new JsonObject(variants.Select(entry =>
                        new KeyValuePair<string, JsonNode?>(entry.Key, AssetUrlValue.Write(AssetUrl(package, entry.Value)))));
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

    internal AssetContent OpenAgentAsset(string url, string publisher, string signer, JsonObject environment, JsonObject? options = null,
        Func<string, bool>? activeSkill = null)
    {
        var package = AssetPublisher(publisher, signer, environment.GetString("preset"));
        return OpenAsset(url, package, options ?? new(), environment, agentRead: true, activeSkill: activeSkill);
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

    internal void RequireLibraryWatch(PluginPackage package, string preset, PluginAsset asset, LibraryAccessContext context)
    {
        if (asset.Writable && WorkspaceIds.IsValid(preset))
        {
            var path = WritableAssetPath(package, preset, asset.Id);
            if (File.Exists(path))
            {
                LibraryDb.RequireDeclaredWatch(path, context);
                return;
            }
        }
        CheckPackagedLibrary(package, asset, library => library.RequireDeclaredLibraryAction("watch", context));
    }

    private static void CheckPackagedLibrary(PluginPackage package, PluginAsset asset, Action<LibraryDb> check)
    {
        if (asset.Type != "file") return;
        if (package.BuiltIn)
        {
            using var source = typeof(PluginRuntime).Assembly.GetManifestResourceStream(package.Resources![asset.Path])
                ?? throw new FileNotFoundException("Embedded asset is unavailable.");
            Check(source, null);
        }
        else
        {
            using var file = new FileStream(package.ArchivePath, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            using var archive = new ZipArchive(file, ZipArchiveMode.Read);
            var entry = archive.GetEntry(asset.Path) ?? throw new FileNotFoundException("Asset file is unavailable.");
            using var source = entry.Open();
            Check(source, () =>
            {
                if (entry.Length > PluginPackage.MaxPackageBytes || PluginSignature.Hash(entry) != package.Hashes![asset.Path])
                    throw new IOException("Asset file changed after signature verification.");
            });
        }

        void Check(Stream source, Action? verify)
        {
            Span<byte> header = stackalloc byte[72];
            if (source.ReadAtLeast(header, header.Length, throwOnEndOfStream: false) != header.Length ||
                !LibraryDb.IsLibraryHeader(header)) return;
            verify?.Invoke();
            using var image = new MemoryStream();
            image.Write(header);
            source.CopyTo(image);
            using var library = LibraryDb.ReadImage(image.ToArray());
            check(library);
        }
    }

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
        string method, JsonObject args, CancellationToken ct, Action? checkGrant = null)
    {
        var (package, preset, id) = ResolveAssetWrite(url, publisher, signer, environment);
        if (method != "ripgrep") throw new ArgumentException("Unknown Asset edit operation.");
        var dryRun = args.GetBoolean("dryRun");
        return WriteAsset(url, package, preset, id, environment, async (staging, token) =>
        {
            checkGrant?.Invoke();
            var asset = OpenAsset(url, package, new(), environment, agentRead: true);
            if (!asset.IsLibrary)
            {
                await using var input = new AssetStream(asset, token);
                return await WriteStream(staging, (output, ct) => ApplyAssetEdit(method, input, output, args, ct), token);
            }

            // Keep the signed package and the current overlay immutable. Stream into
            // the same staging file that will be published under the writer lock.
            await WriteStream(staging, async (output, ct) =>
            {
                await foreach (var chunk in asset.Chunks(ct))
                {
                    if (output.Length + chunk.Length > MessageAttachments.MaxAssetBytes)
                        throw new IOException("The Asset is too large.");
                    await output.WriteAsync(chunk, ct);
                }
                return 0;
            }, token);
            token.ThrowIfCancellationRequested();
            // Validate the existing schema before allowing a writable open to
            // initialize an empty or unrelated database.
            using (var validation = new LibraryDb(staging, false)) { }
            using var library = new LibraryDb(staging, true);
            void Check(bool _)
            {
                requireScope(package, preset);
                checkGrant?.Invoke();
            }
            return StorageSession.RipgrepLibrary(library, args, true, Check, null, token).GetInt32("changes");
        }, ct, dryRun, checkGrant);
    }

    internal static async Task<int> ApplyAssetEdit(string method, Stream input, Stream output, JsonObject args, CancellationToken ct)
    {
        if (method == "ripgrep")
        {
            using var data = new MemoryStream();
            var buffer = new byte[65536];
            for (int count; (count = await input.ReadAsync(buffer, ct)) > 0;)
            {
                if (data.Length + count > MessageAttachments.MaxAssetBytes) throw new IOException("The Asset is too large.");
                await data.WriteAsync(buffer.AsMemory(0, count), ct);
            }
            var (result, updated) = StorageSession.RipgrepImage(data.ToArray(), args, true, ct);
            if (updated is null) throw new InvalidOperationException("A dry run cannot publish an Asset.");
            await output.WriteAsync(updated, ct);
            return result.GetInt32("changes");
        }
        throw new ArgumentException("Unknown Asset edit operation.");
    }

    internal Func<Stream, CancellationToken, Task<JsonObject>> PrepareAssetWrite(
        string url, string publisher, string signer, JsonObject environment)
    {
        var (package, preset, id) = ResolveAssetWrite(url, publisher, signer, environment);
        return (input, ct) => WriteAsset(url, package, preset, id, environment, (staging, token) =>
            WriteStream(staging, async (output, token) =>
            {
                await input.CopyToAsync(output, token);
                return 1;
            }, token), ct);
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

    private static async Task<int> WriteStream(string staging, Func<Stream, CancellationToken, Task<int>> write, CancellationToken ct)
    {
        await using var output = new FileStream(staging, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, useAsync: true);
        var changes = await write(output, ct);
        await output.FlushAsync(ct);
        return changes;
    }

    private async Task<JsonObject> WriteAsset(string url, PluginPackage package, string preset, string id, JsonObject environment,
        Func<string, CancellationToken, Task<int>> write, CancellationToken ct, bool dryRun = false, Action? checkGrant = null)
    {
        var path = WritableAssetPath(package, preset, id);
        var writer = assetWriters[StringComparer.Ordinal.GetHashCode(path) & (assetWriters.Length - 1)];
        await writer.WaitAsync(ct);
        try
        {
            requireScope(package, preset);
            if (File.Exists(path)) LibraryDb.RequireRawAccess(path, write: true);
            else if (package.Assets?.GetValueOrDefault(id) is { } source)
                CheckPackagedLibrary(package, source, library => library.RequireRawAccess(write: true));
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var staging = path + "." + JsonValues.NewId() + ".tmp";
            try
            {
                var changes = await write(staging, ct);
                var length = new FileInfo(staging).Length;
                if (length > MessageAttachments.MaxAssetBytes) throw new IOException("The edited Asset is too large.");
                ct.ThrowIfCancellationRequested();
                checkGrant?.Invoke();
                whileCurrent(package, preset, () =>
                {
                    ct.ThrowIfCancellationRequested();
                    if (dryRun) return true;
                    File.Move(staging, path, overwrite: true);
                    if (package.Assets?.GetValueOrDefault(id) is { Listenable: true } asset)
                        assetChanged(package, asset, environment, "write", length);
                    return true;
                });
                if (dryRun) return new() { ["changes"] = changes };
                return new() { ["url"] = url, ["changes"] = changes, ["size"] = length };
            }
            finally { File.Delete(staging); }
        }
        finally { writer.Release(); }
    }

}
