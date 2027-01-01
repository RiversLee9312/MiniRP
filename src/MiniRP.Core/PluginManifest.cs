using System.IO.Compression;
using System.Text;
using System.Text.Json.Nodes;

namespace MiniRP.Core;

internal sealed record PluginPackage(string Id, string Name, string Source, JsonObject Manifest, bool BuiltIn = false,
    IReadOnlyDictionary<string, string>? Pages = null, string Signer = "", string ArchivePath = "",
    IReadOnlyDictionary<string, string>? Hashes = null, IReadOnlyDictionary<string, PluginAsset>? Assets = null,
    IReadOnlyDictionary<string, string>? Resources = null, IReadOnlyDictionary<string, string>? Modules = null)
{
    public const int MaxPackageBytes = 128 * 1024 * 1024;
    internal const int MaxScriptBytes = 2 * 1024 * 1024;
    public static readonly string[] Agents = ["chat", "env", "preset", "search", "fetch", "temporary"];
    public string PackageName => Manifest.GetString("packageName", Id);
    internal string GroupId => BuiltIn ? "base" : Manifest.ContainsKey("groupId")
        ? ValidateGroup(Manifest, Signed) : PackageName;

    internal static string ValidateGroup(JsonObject manifest, bool signed)
    {
        if (!signed) throw new InvalidDataException("A plugin group requires a verified signer.");
        return GroupIdentifier(manifest.GetString("groupId"));
    }

    internal void CheckGroup(IEnumerable<PluginPackage> installed)
    {
        var group = GroupId;
        foreach (var peer in installed)
            if (peer.GroupId == group && (peer.BuiltIn != BuiltIn || !Signed || !peer.Signed ||
                !Signer.Equals(peer.Signer, StringComparison.OrdinalIgnoreCase)))
                throw new InvalidDataException("Plugin group belongs to another signer.");
    }

    public string PresetId => Manifest.GetString("presetId");
    public bool Signed => Signer.Length > 0;
    internal IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>> SkillDescriptions { get; init; } =
        new Dictionary<string, IReadOnlyDictionary<string, string>>(StringComparer.Ordinal);

    internal string MemberDescription(string documentation, string member, JsonObject contract)
    {
        var (_, id) = PluginRuntime.ParseAssetUrl(documentation);
        if (Assets?.GetValueOrDefault(id) is { } asset && SkillDescriptions.TryGetValue(asset.Path, out var descriptions) &&
            descriptions.TryGetValue(member, out var description))
            return description;
        return contract.GetString("description");
    }

    internal string Generation { get; init; } = JsonValues.NewId();
    internal bool Enabled { get; init; } = true;
    internal string[] DeniedPermissions { get; init; } = [];
    internal PluginTypePin[] SkillTypeImports { get; init; } = [];
    internal IReadOnlyDictionary<string, PluginTypeExport> SkillTypeExports { get; init; } =
        new Dictionary<string, PluginTypeExport>(StringComparer.Ordinal);
    internal PluginManifestLocalization? Localization { get; } = PluginManifestLocalization.Read(Manifest, BuiltIn);
    internal IReadOnlyDictionary<string, int> RoomLoadingProgress { get; } = ReadRoomLoadingProgress(Manifest);
    internal JsonObject LocalizedManifest(string? locale) => Localization?.Project(Manifest, locale) ?? Manifest;
    internal string LocalizedName(string? locale) => Localization?.Text(Manifest, "name", locale) ?? Name;
    internal string StorageKey => Signed ? PackageName + "." + Signer : Id;
    internal string Bind(string value) => PluginActions.Bind(Manifest, value);

    private static Dictionary<string, int> ReadRoomLoadingProgress(JsonObject manifest)
    {
        var limits = new Dictionary<string, int>(StringComparer.Ordinal);
        if (!manifest.TryGetPropertyValue("roomLoading", out var declaration)) return limits;
        if (manifest.GetInt32("apiVersion") != 2 || declaration is not JsonObject { Count: 1 } loading ||
            loading["progress"] is not JsonObject { Count: > 0 } progress)
            throw new InvalidDataException("Declare roomLoading.progress as a nonempty map of character IDs to maximum progress.");
        foreach (var (character, maximum) in progress)
        {
            try { PresetDesign.Id(character); }
            catch (ArgumentException error) { throw new InvalidDataException("Invalid character ID in roomLoading.progress.", error); }
            if (maximum is not JsonValue number || !number.TryGetValue<int>(out var value) || value < 1)
                throw new InvalidDataException("Each roomLoading.progress maximum must be a positive integer.");
            limits.Add(character, value);
        }
        return limits;
    }

    internal const string ManifestFile = "manifest.library";
    internal const int ManifestLimit = 2 * 1024 * 1024;
    internal const int SkillContractVersion = 5;

    internal static JsonObject ReadManifest(Stream input, long length)
    {
        if (length is < 100 or > ManifestLimit) throw new InvalidDataException("Invalid manifest.library size.");
        var bytes = new byte[length];
        input.ReadExactly(bytes);
        return LibraryDb.ReadDocument("manifest", bytes);
    }

    internal sealed record ArchiveIdentity(string Id, string PackageName, string Signer, bool Legacy, string PresetId = "",
        string Name = "", string Version = "")
    {
        internal string StorageKey => PackageName + "." + Signer;
    }

    // An incompatible archive can reserve its installed identity without loading its code.
    internal static ArchiveIdentity? ReadArchivedIdentity(Stream stream, Func<byte[], byte[], string>? platformVerifier)
    {
        using var archive = OpenArchive(stream);
        if (archive.GetEntry(PluginSignature.EntryName) is null) return null;
        var (signer, _) = PluginSignature.Verify(archive, platformVerifier);
        var entry = archive.GetEntry(ManifestFile) ?? archive.GetEntry("manifest.json")
            ?? throw new InvalidDataException("The signed plugin has no manifest.");
        if (entry.Length is <= 0 or > ManifestLimit) throw new InvalidDataException("Invalid plugin manifest size.");
        using var input = entry.Open();
        var manifest = entry.FullName == ManifestFile ? ReadManifest(input, entry.Length) :
            JsonNode.Parse(input) as JsonObject ?? throw new InvalidDataException("Expected a legacy plugin manifest.");
        var id = Identifier(manifest.GetString("id"));
        if (id is "base" or "licenses") throw new InvalidDataException("This plugin identifier is reserved.");
        var package = manifest.GetString("packageName");
        var legacyName = !PluginPackageName.IsValid(package) && UsesReverseDomainIdentifier(package);
        if (!legacyName) PackageIdentifier(package);
        return new(id, package, signer, legacyName || entry.FullName == "manifest.json" || UsesLegacySkillContract(manifest),
            manifest.GetString("presetId"), manifest.GetString("name"), manifest.GetString("version"));
    }

    private static bool UsesLegacySkillContract(JsonObject manifest) =>
        manifest.GetInt32("skillContractVersion") < SkillContractVersion ||
        manifest.GetObject("actions").ContainsKey("events") ||
        Settings(manifest.GetArray("settings")).Any(setting =>
            setting["icon"] is JsonValue || setting["assetUrl"] is JsonValue || setting["url"] is JsonValue) ||
        manifest.GetArray("skills").Any(skill =>
            skill.GetString("name") is { Length: > 0 and <= 48 } name && char.IsAsciiLetterLower(name[0]) &&
            name.All(c => char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c) || c is '-' or '_'));

    public static PluginPackage Read(Stream stream, string archivePath = "",
        Func<byte[], byte[], string>? platformVerifier = null, CancellationToken ct = default) =>
        ReadWithTypeScopes(stream, out _, archivePath, platformVerifier, ct: ct);

    internal static PluginPackage ReadWithTypeScopes(Stream stream, out IReadOnlyDictionary<string, SkillTypeScope> scopes,
        string archivePath = "", Func<byte[], byte[], string>? platformVerifier = null,
        SkillTypeDependencies.Budget? budget = null, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        budget ??= new();
        using var archive = OpenArchive(stream, budget);
        if (archive.Entries.Any(e => e.FullName.Equals("manifest.json", StringComparison.OrdinalIgnoreCase)) ||
            archive.GetEntry(ManifestFile) is not { } entryFile)
            throw new InvalidDataException("Legacy plugin disabled. Ask PresetAgent to migrate it to manifest.library.");
        var (certificate, hashes) = PluginSignature.Verify(archive, platformVerifier);
        JsonObject manifest;
        using (var input = entryFile.Open()) manifest = ReadManifest(input, entryFile.Length);
        if (UsesLegacySkillContract(manifest))
            throw new InvalidDataException("Legacy plugin disabled. Ask PresetAgent to upgrade the plugin to the standard Skill contract.");
        if (manifest.GetInt32("skillContractVersion") != SkillContractVersion)
            throw new InvalidDataException("This plugin requires a different Skill contract version.");
        PackageIdentifier(manifest.GetString("packageName"));
        manifest = PluginManifestEncoding.Decode(manifest);
        var id = Identifier(manifest.GetString("id"));
        if (id is "base" or "licenses") throw new InvalidDataException("This plugin identifier is reserved.");
        var name = manifest.GetString("name").Trim();
        var version = manifest.GetInt32("apiVersion");
        if (name.Length is 0 or > 120 || version != 2)
            throw new InvalidDataException("A plugin name and supported apiVersion are required.");
        var signed = version == 2;
        if (manifest.ContainsKey("tools"))
            throw new InvalidDataException("Expose Actions through a Skill Library.");
        if (manifest.ContainsKey("groupId")) ValidateGroup(manifest, signed);
        if (manifest.ContainsKey("presetId")) WorkspaceIds.Require(manifest.GetString("presetId"));
        var entry = manifest.GetString("entry");
        var isModule = signed && entry.EndsWith(".mjs", StringComparison.Ordinal);
        if (!SafePath(entry) || SkillTypeDependencies.IsReservedPath(entry) || !isModule && !entry.EndsWith(".js", StringComparison.Ordinal))
            throw new InvalidDataException("Plugin entry must be a .js script or a .mjs module inside the archive.");
        var assets = signed ? ReadAssets(manifest, hashes!.ContainsKey) : new(StringComparer.Ordinal);
        var typeDependencies = new SkillTypeDependencies(manifest.GetString("packageName"), certificate,
            manifest.ContainsKey("groupId") ? manifest.GetString("groupId") : null,
            archive.Entries.Select(file => file.FullName), path =>
            {
                var proof = archive.GetEntry(path)!;
                return (proof.Open(), proof.Length);
            }, platformVerifier, budget, ct);
        scopes = SkillLibraries.Load(manifest, assets, path =>
        {
            ct.ThrowIfCancellationRequested();
            var file = archive.GetEntry(path) ?? throw new InvalidDataException("Missing Skill or Knowledge Library.");
            using var input = file.Open();
            var data = new byte[checked((int)file.Length)];
            input.ReadExactly(data);
            return data;
        }, typeDependencies: typeDependencies);
        var typeImports = typeDependencies.Complete();
        var typeLibraries = manifest.GetArray("skills").Select(skill =>
        {
            var (_, asset) = PluginRuntime.ParseAssetUrl(skill.GetString("documentation"));
            return (Name: skill.GetString("name"), Version: skill.GetInt32("version"), Path: assets[asset].Path);
        }).ToArray();
        var typeDigest = SkillTypeDependencies.ContractDigest(typeLibraries.Select(library => library.Path), hashes!);
        var typeExports = typeLibraries.ToDictionary(library => library.Name,
            library => new PluginTypeExport(library.Version, typeDigest), StringComparer.Ordinal);
        PluginRuntime.ValidateLibraries(manifest, signed, assets);
        AgentTemplate.ValidateDeclarations(manifest, signed, assets);
        foreach (var node in manifest.GetArray("agentTemplates"))
        {
            var url = JsonValues.GetText(node);
            var template = archive.GetEntry(assets[PluginUrls.Route(url, "assets").Split('/')[1]].Path)
                ?? throw new InvalidDataException("Missing template Library.");
            using var input = template.Open();
            AgentTemplate.Read(url, input, template.Length);
        }
        if (signed) PluginActions.Validate(manifest);
        PluginRuntime.ValidateStateDeclarations(manifest, signed);
        PluginRuntime.ValidateToolPresentations(manifest, signed);

        ValidateHooks(manifest, manifest.GetObject("hooks"), signed);
        ValidateAttachments(manifest, assets, signed);
        ValidateAccess(manifest);
        var pages = ReadSettings(archive, manifest, assets, signed);
        if (signed && manifest.ContainsKey("routes")) throw new InvalidDataException("Declare plugin endpoints in a standard Skill.");
        foreach (var (route, handler) in manifest.GetObject("routes"))
        {
            Identifier(route);
            Handler(JsonValues.GetText(handler));
        }
        var modules = isModule ? ReadModules(archive, entry) : null;
        return new(id, name, isModule ? "" : ReadEntry(archive, entry, MaxScriptBytes), manifest, Pages: pages,
            Signer: certificate, ArchivePath: archivePath, Hashes: hashes, Assets: assets, Modules: modules)
        {
            SkillTypeImports = typeImports,
            SkillTypeExports = typeExports
        };
    }

    private static ZipArchive OpenArchive(Stream stream, SkillTypeDependencies.Budget? budget = null)
    {
        if (stream.Length > MaxPackageBytes) throw new InvalidDataException("Plugin package is too large.");
        var archive = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: true);
        try
        {
            if (archive.Entries.Count is 0 or > 256)
                throw new InvalidDataException("Plugin archive exceeds its limits.");
            long length = 0;
            foreach (var entry in archive.Entries)
            {
                if (entry.Length < 0 || entry.Length > MaxPackageBytes - length)
                    throw new InvalidDataException("Plugin archive exceeds its limits.");
                length += entry.Length;
            }
            budget?.AddBytes(length);
            if (archive.Entries.Any(entry => !SafePath(entry.FullName.TrimEnd('/')) || (entry.ExternalAttributes & 0xF0000000) == 0xA0000000) ||
                archive.Entries.Select(entry => entry.FullName.TrimEnd('/')).Distinct(StringComparer.OrdinalIgnoreCase).Count() != archive.Entries.Count)
                throw new InvalidDataException("Plugin archive contains duplicate entries.");
            return archive;
        }
        catch
        {
            archive.Dispose();
            throw;
        }
    }

    private static void ValidateAttachments(JsonObject manifest, IReadOnlyDictionary<string, PluginAsset> assets, bool signed)
    {
        var types = new HashSet<string>(StringComparer.Ordinal);
        foreach (var type in manifest.GetArray("attachments"))
        {
            if (!types.Add(Identifier(type.GetString("id"))) || type.GetString("name").Trim().Length == 0 ||
                type.GetArray("mimeTypes").Count == 0 || type.GetArray("mimeTypes").Any(mime => !JsonValues.GetText(mime).Contains('/')))
                throw new InvalidDataException("Attachment needs a unique id, name and MIME types.");
            if (signed) PluginActions.BindRequired(manifest, type.GetString("handler"));
            else Handler(type.GetString("handler"));
            if (type.GetString("thumbnail") is { Length: > 0 } thumbnail)
            {
                if (!signed) Handler(thumbnail);
                else if (!assets.TryGetValue(thumbnail, out var preview) ||
                    preview.MimeType is not ("image/png" or "image/jpeg" or "image/webp") || preview.Accessibility != "private")
                    throw new InvalidDataException("An attachment thumbnail must reference a private image asset.");
            }
        }
    }

    private static void ValidateAccess(JsonObject manifest)
    {
        foreach (var permission in manifest.GetArray("permissions").Select(item => JsonValues.GetText(item)))
        {
            if (permission is not ("harness.read" or "harness.write" or "http" or "picker" or "model" or "secrets" or "workspace.execute"))
                throw new InvalidDataException("Unknown plugin permission: " + permission);
        }
        foreach (var origin in manifest.GetArray("network").Select(item => JsonValues.GetText(item)))
        {
            if (!TryHttp(origin, out var uri) || uri.GetLeftPart(UriPartial.Authority) != origin)
                throw new InvalidDataException("Network access must declare exact HTTP(S) origins.");
        }
    }

    private static Dictionary<string, string> ReadSettings(ZipArchive archive, JsonObject manifest,
        IReadOnlyDictionary<string, PluginAsset> assets, bool signed)
    {
        var settings = new HashSet<string>(StringComparer.Ordinal);
        var pages = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var setting in Settings(manifest.GetArray("settings")))
        {
            var key = Identifier(setting.GetString("key"));
            var kind = setting.GetString("type");
            if (!settings.Add(key) || kind is not ("boolean" or "choice" or "text" or "page" or "group" or "link" or "markdown" or "openui") ||
                (kind != "markdown" && setting.GetString("title").Trim().Length == 0))
                throw new InvalidDataException("A setting needs a unique key, supported type and title.");
            if (setting.GetString("binding").Length > 0)
                throw new InvalidDataException("Private platform bindings are reserved. Use settings and URL Interaction.");
            if (signed && setting.ContainsKey("icon"))
            {
                var (owner, icon) = PluginRuntime.ParseAssetUrl(setting.GetString("icon"));
                if (owner != manifest.GetString("packageName") || !assets.TryGetValue(icon, out var image) ||
                    image.MimeType is not ("image/png" or "image/jpeg" or "image/webp"))
                    throw new InvalidDataException("A setting icon must reference a PNG, JPEG or WebP Asset from the same plugin.");
            }
            if (kind == "openui")
            {
                var (owner, card) = PluginRuntime.ParseAssetUrl(setting.GetString("assetUrl"));
                if (!signed || owner != manifest.GetString("packageName") || !assets.TryGetValue(card, out var declaration) ||
                    declaration.MimeType != "text/plain" ||
                    setting.ContainsKey("program") || setting.ContainsKey("content") || setting.ContainsKey("markdown"))
                    throw new InvalidDataException("OpenUI settings require a text/plain Asset URL from the same signed plugin.");
            }
            if (kind == "markdown" && setting.GetString("content").Length == 0 && setting.GetString("markdown").Length == 0)
                throw new InvalidDataException("Markdown needs inline text or a bundled resource.");
            if (setting.GetString("content") is { Length: > 0 } content)
            {
                if (!signed) pages[key] = ReadEntry(archive, content, 64 * 1024);
                else if (!assets.TryGetValue(content, out var asset) || asset.MimeType != "text/markdown")
                    throw new InvalidDataException("A Markdown setting must reference a Markdown asset.");
            }
            if (kind == "choice" && (setting.GetArray("options").Count is 0 or > 20 ||
                setting.GetArray("options").Any(option => option.GetString("value").Length == 0 || option.GetString("title").Length == 0)))
                throw new InvalidDataException("Choices need options with values and titles.");
            if (kind is "boolean" or "choice" or "text")
                PluginSettingsLibrary.ValidateDeclaration(setting, kind);
            if (kind == "link")
            {
                var url = setting.GetString("url");
                if (signed) PluginActions.BindRequired(manifest, url);
                else if (!IsLegacyInteractionUrl(url))
                    throw new InvalidDataException("Links must use a registered MiniRP Action.");
            }
        }
        return pages;
    }

    public static IEnumerable<JsonObject> Settings(JsonArray items, int depth = 0)
    {
        if (depth > 5 || items.Count > 50) throw new InvalidDataException("Settings layout exceeds its limits.");
        foreach (var item in items.OfType<JsonObject>())
        {
            yield return item;
            foreach (var child in Settings(item.GetArray("items"), depth + 1)) yield return child;
        }
    }

    internal static Dictionary<string, PluginAsset> ReadAssets(JsonObject manifest, Func<string, bool> exists)
    {
        var assets = new Dictionary<string, PluginAsset>(StringComparer.Ordinal);
        var changeSources = new HashSet<string>(StringComparer.Ordinal);
        foreach (var asset in manifest.GetArray("assets"))
        {
            var id = Identifier(asset.GetString("id"));
            var kind = asset.GetString("type");
            var mime = asset.GetString("mimeType");
            var access = asset.GetString("accessibility", "private");
            var path = asset.GetString("path");
            var handler = asset.GetString("handler");
            var variants = ReadBackgroundVariants(asset, mime);
            var listenable = asset.GetBoolean("listenable");
            var changeEvent = asset.GetString("changeEvent");
            if (asset is JsonObject obj && obj.TryGetPropertyValue("writable", out var writable) &&
                (writable is not JsonValue flag || !flag.TryGetValue<bool>(out _)))
                throw new InvalidDataException("Asset writable must be a boolean.");
            if (asset is JsonObject declaration &&
                (declaration.TryGetPropertyValue("listenable", out var value) &&
                    (value is not JsonValue listen || !listen.TryGetValue<bool>(out _)) ||
                 declaration.ContainsKey("changeEvent") &&
                    (declaration["changeEvent"] is not JsonValue source || !source.TryGetValue<string>(out _) || !listenable)))
                throw new InvalidDataException("An Asset change event requires listenable: true and an Event URL.");
            if (listenable)
            {
                var address = PluginActions.Parse(changeEvent);
                if (address.Package != manifest.GetString("packageName") || !changeSources.Add(address.Id))
                    throw new InvalidDataException("A listenable Asset needs a unique local Hook.");
            }
            if (access is not ("private" or "protected" or "public") || !MimeType(mime) ||
                !assets.TryAdd(id, new(id, kind, mime, access, path, handler, asset.GetBoolean("writable"), variants, changeEvent)))
                throw new InvalidDataException("Assets need unique IDs, a MIME type and valid accessibility.");
            if (kind == "dynamic" && path.Length == 0) PluginActions.BindRequired(manifest, handler);
            else if (kind != "file" || handler.Length > 0 || !SafePath(path) || SkillTypeDependencies.IsReservedPath(path) || !exists(path))
                throw new InvalidDataException("An asset must reference a signed archive file or a dynamic handler.");
        }
        foreach (var asset in assets.Values)
            if (asset.BackgroundVariants is { } variants &&
                variants.Values.Any(id => !assets.TryGetValue(id, out var variant) || !PluginAsset.SupportsBackground(variant.MimeType)))
                throw new InvalidDataException("Background variants must reference image, GIF or video Assets declared in the same plugin.");
        return assets;
    }

    private static Dictionary<string, string>? ReadBackgroundVariants(JsonNode? asset, string mime)
    {
        if (asset is not JsonObject declaration || !declaration.TryGetPropertyValue("backgroundVariants", out var value))
            return null;
        if (!PluginAsset.SupportsBackground(mime) || value is not JsonObject { Count: > 0 } variants)
            throw new InvalidDataException("Declare background variants on a supported media Asset.");
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (frame, target) in variants)
        {
            if (frame is not ("square" or "landscape" or "portrait") ||
                target is not JsonValue id || !id.TryGetValue<string>(out var text))
                throw new InvalidDataException("Use square, landscape or portrait with an Asset ID.");
            result.Add(frame, Identifier(text));
        }
        return result;
    }

    private static bool IsLegacyInteractionUrl(string value) => value.Length <= 4096 &&
        Uri.TryCreate(value, UriKind.Absolute, out var uri) && PluginUrls.IsScheme(uri.Scheme) && uri.UserInfo.Length == 0 && uri.Fragment.Length == 0;

    internal bool DeclaresPermission(string permission) =>
        Manifest.GetArray("permissions").Any(value => JsonValues.GetText(value) == permission);

    public bool Has(string permission) => DeclaresPermission(permission) && !DeniedPermissions.Contains(permission, StringComparer.Ordinal);

    internal static bool TryHttp(string value, out Uri uri)
    {
        if (Uri.TryCreate(value, UriKind.Absolute, out var parsed) && parsed.Scheme is "http" or "https" && parsed.UserInfo.Length == 0 && parsed.Host.Length > 0)
        {
            uri = parsed;
            return true;
        }
        uri = null!;
        return false;
    }

    internal static string Identifier(string value)
    {
        if (!SafeIdentifier(value)) throw new InvalidDataException("Invalid plugin identifier.");
        return value;
    }

    internal static bool SafeIdentifier(string value) => value.Length is > 0 and <= 48 &&
        char.IsAsciiLetterLower(value[0]) &&
        value.All(c => char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c) || c is '-' or '_');

    internal static string PackageIdentifier(string value, bool allowReserved = false)
    {
        if (!PluginPackageName.IsValid(value))
            throw new InvalidDataException("packageName requires 1 to 150 lowercase ASCII letters, digits or dots and cannot begin or end with a dot.");
        if (!allowReserved && (value is "base" or "minirp" or "minichat" || PluginUrls.IsReservedPackage(value)))
            throw new InvalidDataException("This plugin packageName is reserved.");
        return value;
    }

    internal static string GroupIdentifier(string value) => UsesReverseDomainIdentifier(value)
        ? value : throw new InvalidDataException("A reverse-domain groupId is required.");

    private static bool UsesReverseDomainIdentifier(string value) => value.Length <= 150 &&
        !PluginUrls.IsReservedPackage(value) && value.Split('.') is { Length: >= 2 } segments && segments.All(segment =>
            segment.Length is > 0 and <= 48 && char.IsAsciiLetterLower(segment[0]) &&
            segment.All(c => char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c) || c == '_'));

    internal static bool SafePath(string path) => path.Length is > 0 and <= 240 && path.Split('/').All(segment =>
        segment is not ("" or "." or "..") && segment.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_'));

    private static bool MimeType(string value) => value.Length <= 128 && value.Split('/') is [var major, var minor] &&
        major.Length > 0 && minor.Length > 0 && value.All(c => char.IsAsciiLetterOrDigit(c) || c is '/' or '-' or '+' or '.');

    private static void ValidateHooks(JsonObject manifest, JsonObject hooks, bool urls)
    {
        foreach (var (name, handler) in hooks)
        {
            if (!PluginRuntime.ExportsLifecycle(name)) throw new InvalidDataException("Unknown plugin event: " + name);
            if (urls) PluginActions.BindRequired(manifest, JsonValues.GetText(handler));
            else Handler(JsonValues.GetText(handler));
        }
    }

    internal static void Handler(string name)
    {
        if (name.Length is 0 or > 64 || name.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('_' or '$')))
            throw new InvalidDataException("Invalid JavaScript handler name.");
    }

    private static string ReadEntry(ZipArchive archive, string name, int limit)
    {
        var entry = archive.GetEntry(name) ?? throw new InvalidDataException("Missing " + name);
        return ReadText(entry, limit, out _);
    }

    private static Dictionary<string, string> ReadModules(ZipArchive archive, string entry)
    {
        var modules = new Dictionary<string, string>(StringComparer.Ordinal);
        var remaining = MaxScriptBytes;
        foreach (var file in archive.Entries)
        {
            var path = file.FullName;
            if (SkillTypeDependencies.IsReservedPath(path) ||
                !(path.EndsWith(".js", StringComparison.Ordinal) || path.EndsWith(".mjs", StringComparison.Ordinal))) continue;
            modules.Add(path, ReadText(file, remaining, out var size));
            remaining -= size;
        }
        if (!modules.ContainsKey(entry)) throw new InvalidDataException("Missing " + entry);
        return modules;
    }

    private static string ReadText(ZipArchiveEntry entry, int limit, out int size)
    {
        if (entry.Length > limit) throw new InvalidDataException("Plugin text size limit exceeded while reading " + entry.FullName + ".");
        using var source = entry.Open();
        using var buffer = new MemoryStream();
        var chunk = new byte[8192];
        for (var count = source.Read(chunk); count > 0; count = source.Read(chunk))
        {
            if (buffer.Length + count > limit)
                throw new InvalidDataException("Plugin text size limit exceeded while reading " + entry.FullName + ".");
            buffer.Write(chunk, 0, count);
        }
        size = (int)buffer.Length;
        try { return new UTF8Encoding(false, true).GetString(buffer.GetBuffer(), 0, size).TrimStart('\uFEFF'); }
        catch (DecoderFallbackException error) { throw new InvalidDataException("Invalid UTF-8 in " + entry.FullName + ".", error); }
    }
}
