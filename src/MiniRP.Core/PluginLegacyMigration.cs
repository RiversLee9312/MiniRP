using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace MiniRP.Core;

internal sealed record LegacyDraftMigration(string Id, string PackageName, string Signer, string SourceSha256);

// Explicit, offline conversion of an authentic legacy signed archive into an
// editable draft using the current Skill contract. Only the signed declarations and author prose are
// read; archived JavaScript is copied as text and is never executed.
internal static partial class PluginLegacyMigration
{
    internal const string MarkerFile = ".minirp-migration.json";
    private const int MarkerFormat = 1;
    private const int MaxMarkerBytes = 16 * 1024;
    private const int MaxDraftFiles = 255;

    internal static LegacyDraftMigration Migrate(string archivePath, string destinationDirectory,
        string? expectedSigner = null, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(archivePath) || string.IsNullOrWhiteSpace(destinationDirectory))
            throw new ArgumentException("Choose a signed legacy plugin archive and a new draft directory.");
        var archiveFull = Path.GetFullPath(archivePath);
        var destinationFull = Path.GetFullPath(destinationDirectory);
        if (!File.Exists(archiveFull)) throw new FileNotFoundException("Choose a signed legacy plugin archive.", archivePath);
        if (File.Exists(destinationFull)) throw new InvalidOperationException("The draft destination is occupied by a file.");
        if (Directory.Exists(destinationFull) &&
            string.Equals(Path.TrimEndingDirectorySeparator(archiveFull), Path.TrimEndingDirectorySeparator(destinationFull),
                StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Choose a separate draft directory.");

        var info = new FileInfo(archiveFull);
        if (info.Length > PluginPackage.MaxPackageBytes) throw new InvalidDataException("Plugin package is too large.");
        byte[] archiveBytes;
        using (var input = new FileStream(archiveFull, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            if (input.Length > PluginPackage.MaxPackageBytes) throw new InvalidDataException("Plugin package is too large.");
            archiveBytes = new byte[input.Length];
            input.ReadExactly(archiveBytes);
        }
        ct.ThrowIfCancellationRequested();
        var sourceSha256 = Convert.ToHexString(ContentHash.Compute(archiveBytes));

        PluginPackage.ArchiveIdentity? identity;
        using (var probe = new MemoryStream(archiveBytes, writable: false))
            identity = PluginPackage.ReadArchivedIdentity(probe, null);
        if (identity is null) throw new InvalidDataException("The plugin archive must be signed.");
        PluginPackage.PackageIdentifier(identity.PackageName);
        if (expectedSigner is { Length: > 0 })
        {
            if (expectedSigner.Length != 64 || !expectedSigner.All(char.IsAsciiHexDigit))
                throw new ArgumentException("The expected signer must be a SHA-256 certificate fingerprint.");
            if (!identity.Signer.Equals(expectedSigner, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("The plugin archive signer does not match the expected signer.");
        }

        // Repeating a successful migration for the same destination is idempotent
        // and never overwrites edits made in the draft.
        if (Directory.Exists(destinationFull))
        {
            if (File.Exists(Path.Combine(destinationFull, MarkerFile)) && TryReadMarker(destinationFull) is { } prior &&
                prior.Format == MarkerFormat && prior.SkillContractVersion == PluginPackage.SkillContractVersion &&
                prior.SourceSha256 == sourceSha256 && prior.Id == identity.Id &&
                prior.PackageName == identity.PackageName && prior.Signer == identity.Signer)
                return new(identity.Id, identity.PackageName, identity.Signer, sourceSha256);
            throw new InvalidOperationException("The destination already exists. Choose a new draft directory.");
        }

        var parent = Path.GetDirectoryName(destinationFull) ?? throw new ArgumentException("Choose a draft directory.");
        Directory.CreateDirectory(parent);
        var temporary = Path.Combine(parent, "." + Path.GetFileName(destinationFull) + ".migrate-" +
            Guid.NewGuid().ToString("N") + ".tmp");
        Directory.CreateDirectory(temporary);
        try
        {
            WriteDraft(archiveBytes, temporary, identity, sourceSha256, ct);
            Directory.Move(temporary, destinationFull);
        }
        catch
        {
            TryDelete(temporary);
            throw;
        }
        return new(identity.Id, identity.PackageName, identity.Signer, sourceSha256);
    }

    internal static void RequireOriginalSigner(string sourceDirectory, string? packageId, string? packageName,
        string? actualSigner)
    {
        if (TryReadMarker(sourceDirectory) is not { } marker) return;
        if (marker.Format != MarkerFormat || marker.SkillContractVersion != PluginPackage.SkillContractVersion)
            throw new InvalidDataException("The migrated draft has invalid provenance metadata.");
        if (string.IsNullOrEmpty(actualSigner) || !marker.Signer.Equals(actualSigner, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("A migrated draft can only be signed by its original signer.");
        if (!string.Equals(marker.Id, packageId, StringComparison.Ordinal) ||
            !string.Equals(marker.PackageName, packageName, StringComparison.Ordinal))
            throw new InvalidOperationException("A migrated draft must keep its original plugin identity.");
    }

    private static void WriteDraft(byte[] archiveBytes, string destination, PluginPackage.ArchiveIdentity identity,
        string sourceSha256, CancellationToken ct)
    {
        using var archive = new ZipArchive(new MemoryStream(archiveBytes, writable: false), ZipArchiveMode.Read);
        foreach (var entry in archive.Entries)
        {
            ct.ThrowIfCancellationRequested();
            if (entry.FullName.EndsWith('/')) throw new InvalidDataException("Plugin archive contains a directory entry.");
            if (entry.FullName.Equals(MarkerFile, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Plugin archive contains a reserved file.");
        }
        var manifests = archive.Entries.Where(entry => entry.FullName == PluginPackage.ManifestFile ||
            entry.FullName.Equals("manifest.json", StringComparison.OrdinalIgnoreCase)).ToArray();
        if (manifests.Length != 1) throw new InvalidDataException("The plugin archive needs one manifest.");
        var manifestEntry = manifests[0];
        var manifestBytes = ReadEntry(manifestEntry, PluginPackage.ManifestLimit);
        JsonObject rawManifest;
        if (manifestEntry.FullName == PluginPackage.ManifestFile)
        {
            using var input = new MemoryStream(manifestBytes, writable: false);
            rawManifest = PluginPackage.ReadManifest(input, manifestBytes.Length);
        }
        else
        {
            try
            {
                using var input = new MemoryStream(manifestBytes, writable: false);
                rawManifest = JsonNode.Parse(input) as JsonObject ??
                    throw new InvalidDataException("Expected a legacy plugin manifest.");
            }
            catch (JsonException error) { throw new InvalidDataException("Invalid legacy plugin manifest.", error); }
        }

        // These legacy keys are decoded solely at the offline repair boundary.
        var legacy = rawManifest.GetArray("skills").DeepClone().AsArray();
        rawManifest.Remove("skills");
        var manifest = PluginManifestEncoding.Decode(rawManifest, legacyDraft: true);
        foreach (var item in legacy.OfType<JsonObject>())
            foreach (var key in new[] { "service", "documentation" })
                if (item[key] is JsonObject typed) item[key] = typed.GetString("href");
        manifest["skills"] = legacy;
        if (manifest.GetString("id") != identity.Id || manifest.GetString("packageName") != identity.PackageName)
            throw new InvalidDataException("The plugin manifest identity does not match the verified signer identity.");
        var assets = ValidateLegacyManifest(manifest, archive);
        var packageName = manifest.GetString("packageName");
        var v4 = manifest.GetInt32("skillContractVersion") == 4;
        var services = manifest.GetObject("actions").GetObject("services");

        var serviceSources = new Dictionary<string, List<(string Interface, string Declaration)>>(StringComparer.Ordinal);
        var contracts = new Dictionary<string, ServiceContract>(StringComparer.Ordinal);
        foreach (var (serviceId, serviceNode) in services)
        {
            ct.ThrowIfCancellationRequested();
            if (serviceNode is not JsonObject spec || spec.GetString("source") is not { Length: > 0 } source ||
                !PluginPackage.SafePath(source) || !(source.EndsWith(".ts", StringComparison.Ordinal) ||
                    source.EndsWith(".mts", StringComparison.Ordinal)) ||
                spec.GetString("interface") is not { Length: > 0 } interfaceName ||
                !TsIdentifier(interfaceName))
                throw new InvalidDataException("The legacy plugin cannot be converted automatically. Repair its TypeScript service declarations first.");
            var methodSpecs = spec.GetObject("methods");
            var hookSpecs = spec.GetObject("hooks");
            var lines = new List<string>();
            var methods = new List<MethodContract>();
            foreach (var (methodName, methodNode) in methodSpecs)
            {
                if (methodNode is not JsonObject method) throw new InvalidDataException("Invalid RPC method.");
                var parameters = NormalizeSchema(method.GetObject("parameters"), 0);
                var returns = NormalizeSchema(method.GetObject("returns"), 0);
                var stream = method.GetString("kind") == "stream";
                var signature = MethodSignature(methodName, parameters, returns, stream);
                lines.Add(signature);
                methods.Add(new(methodName, signature, parameters, returns, stream));
            }
            var hooks = new List<HookContract>();
            foreach (var (hookName, hookNode) in hookSpecs)
            {
                if (hookNode is not JsonObject hook) throw new InvalidDataException("Invalid Hook contract.");
                // Only the offline reader for old signed packages recognizes
                // the SDK event that v2 emitted without its state schema.
                var legacyAssetEvent = !hook.ContainsKey("data") &&
                    string.Concat(hook.GetString("signature").Where(c => !char.IsWhiteSpace(c)))
                        == $"readonly{hookName}:HookField<AssetChangedEvent>";
                var data = NormalizeSchema(legacyAssetEvent ? PluginRpc.AssetChangedEventSchema : PluginRpc.HookData(hook), 0);
                var signature = HookSignature(hookName, data);
                lines.Add(signature);
                hooks.Add(new(hookName, signature, data));
            }
            if (lines.Count == 0) throw new InvalidDataException("The legacy plugin has an empty RPC service.");
            var declaration = "interface " + interfaceName + " {\n" +
                string.Join("\n", lines.Select(line => "    " + line)) + "\n}\n";
            if (!serviceSources.TryGetValue(source, out var declarations))
                serviceSources.Add(source, declarations = []);
            if (declarations.Any(item => item.Interface == interfaceName && item.Declaration != declaration))
                throw new InvalidDataException("Conflicting legacy TypeScript interface declarations.");
            if (!declarations.Any(item => item.Interface == interfaceName))
                declarations.Add((interfaceName, declaration));
            contracts.Add(serviceId, new(methods, hooks));
        }

        var guides = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        var names = new Dictionary<string, string>(StringComparer.Ordinal);
        var references = new JsonArray();
        if (v4)
            foreach (var item in legacy)
            {
                ct.ThrowIfCancellationRequested();
                var url = AssetUrlValue.Read(item);
                var (owner, id) = PluginRuntime.ParseAssetUrl(url);
                if (owner != packageName || !assets.TryGetValue(id, out var asset) || archive.GetEntry(asset.Path) is not { } source)
                    throw new InvalidDataException("A legacy Skill must name a local Library.");
                if (!guides.TryAdd(asset.Path, UpgradeV4Types(ReadEntry(source, PluginPackage.MaxPackageBytes), packageName)))
                    throw new InvalidDataException("A legacy Skill Library is referenced twice.");
                references.AddNode(url);
            }
        foreach (var item in v4 ? Enumerable.Empty<JsonObject>() : legacy.OfType<JsonObject>())
        {
            ct.ThrowIfCancellationRequested();
            var name = item.GetString("name");
            var url = item.GetString("documentation");
            var (package, id) = PluginRuntime.ParseAssetUrl(url);
            if (PluginUrls.Route(item.GetString("service"), "actions").Split('/') is not [var owner, var key] ||
                owner != packageName || !contracts.TryGetValue(key, out var contract) || !names.TryAdd(key, name) ||
                package != owner || !assets.TryGetValue(id, out var asset))
                throw new InvalidDataException("A legacy Skill must bind a local implementation and reference.");
            var input = archive.GetEntry(asset.Path) ?? throw new InvalidDataException("Missing Skill guide.");
            var knowledge = "guide-" + references.Count;
            var path = knowledge + ".library";
            var guide = UpgradeGuide(ReadEntry(input, PluginPackage.MaxPackageBytes), item, contract,
                AssetUrlValue.Write($"minirp://assets/{owner}/{knowledge}"));
            if (!guides.TryAdd(asset.Path, guide.Skill) || !guides.TryAdd(path, guide.Knowledge))
                throw new InvalidDataException("Separate shared or overlapping Skill guides before migrating.");
            manifest.GetArray("assets").AddNode(new JsonObject { ["id"] = knowledge, ["path"] = path, ["type"] = "file",
                ["accessibility"] = "public", ["mimeType"] = "application/vnd.sqlite3" });
            references.AddNode(url);
        }
        if (names.Count != contracts.Count) throw new InvalidDataException("Unbound legacy Action.");
        manifest["skills"] = references;
        manifest.GetObject("actions").Remove("services");

        var oldEntry = manifest.GetString("entry");
        var generatedSources = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        var excluded = new HashSet<string>(StringComparer.Ordinal) { manifestEntry.FullName };
        if (archive.GetEntry(PluginSignature.EntryName) is { } signatureEntry) excluded.Add(signatureEntry.FullName);
        excluded.UnionWith(guides.Keys);
        if (services.Count > 0)
        {
            string? entrySource = serviceSources.Keys.FirstOrDefault(source => PluginCompiler.Output(source) == oldEntry);
            entrySource ??= oldEntry.EndsWith(".mjs", StringComparison.Ordinal) ? oldEntry[..^4] + ".mts" :
                oldEntry.EndsWith(".js", StringComparison.Ordinal) ? oldEntry[..^3] + ".ts" : null;
            if (entrySource is null || !PluginPackage.SafePath(entrySource) || !EntrySource(entrySource))
                throw new InvalidDataException("The legacy archive entry cannot be mapped to an editable TypeScript source.");
            if (!serviceSources.TryGetValue(entrySource, out var entryDeclarations))
                serviceSources.Add(entrySource, entryDeclarations = []);
            manifest["entry"] = entrySource;
            foreach (var (source, declarations) in serviceSources)
            {
                ct.ThrowIfCancellationRequested();
                var compiledOutput = PluginCompiler.Output(source);
                if (archive.GetEntry(source) is not null)
                    throw new InvalidDataException("The legacy archive already contains source path: " + source);
                var compiledEntry = archive.GetEntry(compiledOutput) ??
                    throw new InvalidDataException("Missing compiled source for " + source + ".");
                var code = DecodeUtf8(ReadEntry(compiledEntry, PluginPackage.MaxScriptBytes), compiledOutput).TrimEnd();
                var builder = new StringBuilder(code.Replace("globalThis.services", "globalThis.skills", StringComparison.Ordinal));
                if (source == entrySource)
                    foreach (var (old, name) in names)
                        builder.AppendLine().Append("globalThis.skills.").Append(name)
                            .Append(" = globalThis.skills[").Append(JsonValues.Serialize(JsonValue.Create(old))).AppendLine("];")
                            .Append("delete globalThis.skills[").Append(JsonValues.Serialize(JsonValue.Create(old))).AppendLine("];");
                foreach (var (_, declaration) in declarations.OrderBy(item => item.Interface, StringComparer.Ordinal))
                {
                    if (builder.Length > 0) builder.Append("\n\n");
                    builder.Append(declaration.TrimEnd('\n'));
                    builder.Append('\n');
                }
                generatedSources.Add(source, new UTF8Encoding(false).GetBytes(builder.ToString()));
                excluded.Add(compiledOutput);
            }
        }

        manifest["skillContractVersion"] = PluginPackage.SkillContractVersion;
        var draftManifest = PluginManifestEncoding.Encode(manifest);
        var manifestDocument = LibraryDb.Document("manifest", draftManifest);
        TryVerifyManifest(manifestDocument, identity);

        var outputs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        long total = 0;
        var files = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        var copied = new Dictionary<string, ZipArchiveEntry>(StringComparer.Ordinal);
        void Register(string path, long size)
        {
            if (!PluginPackage.SafePath(path) || path.Equals(PluginSignature.EntryName, StringComparison.OrdinalIgnoreCase) ||
                !outputs.Add(PluginCompiler.Output(path)))
                throw new InvalidDataException("Invalid or conflicting package entry: " + path);
            if (outputs.Count >= MaxDraftFiles + 1 || (total += size) > PluginPackage.MaxPackageBytes - 65536)
                throw new InvalidDataException("The migrated draft exceeds the plugin package limits.");
        }
        files.Add(PluginPackage.ManifestFile, manifestDocument);
        Register(PluginPackage.ManifestFile, manifestDocument.Length);
        foreach (var (path, bytes) in guides)
        {
            files.Add(path, bytes);
            Register(path, bytes.Length);
        }
        foreach (var (path, bytes) in generatedSources)
        {
            files.Add(path, bytes);
            Register(path, bytes.Length);
        }
        foreach (var entry in archive.Entries)
        {
            ct.ThrowIfCancellationRequested();
            if (excluded.Contains(entry.FullName)) continue;
            copied.Add(entry.FullName, entry);
            Register(entry.FullName, entry.Length);
        }

        var encoding = new UTF8Encoding(false);
        foreach (var (path, bytes) in files.OrderBy(pair => pair.Key, StringComparer.Ordinal))
        {
            var target = DraftPath(destination, path);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            using var output = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            output.Write(bytes);
        }
        foreach (var (path, entry) in copied.OrderBy(pair => pair.Key, StringComparer.Ordinal))
        {
            ct.ThrowIfCancellationRequested();
            var target = DraftPath(destination, path);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            using var input = entry.Open();
            using var output = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            CopyBounded(input, output, entry.Length, ct);
        }
        var projection = manifest.DeepClone().AsObject();
        SkillLibraries.Load(projection, PluginPackage.ReadAssets(projection, path => files.ContainsKey(path) || copied.ContainsKey(path)),
            path => files.TryGetValue(path, out var bytes) ? bytes : ReadEntry(copied[path], PluginPackage.MaxPackageBytes));
        PluginActions.Validate(projection);

        var marker = new JsonObject
        {
            ["format"] = MarkerFormat, ["id"] = identity.Id, ["packageName"] = identity.PackageName,
            ["signer"] = identity.Signer, ["sourceSha256"] = sourceSha256,
            ["skillContractVersion"] = PluginPackage.SkillContractVersion
        };
        File.WriteAllText(DraftPath(destination, MarkerFile), JsonValues.Serialize(marker), encoding);
    }

    private static Dictionary<string, PluginAsset> ValidateLegacyManifest(JsonObject manifest, ZipArchive archive)
    {
        var id = PluginPackage.Identifier(manifest.GetString("id"));
        if (id is "base" or "licenses") throw new InvalidDataException("This plugin identifier is reserved.");
        var name = manifest.GetString("name").Trim();
        if (name.Length is 0 or > 120 || manifest.GetInt32("apiVersion") != 2)
            throw new InvalidDataException("A plugin name and supported apiVersion are required.");
        if (manifest.ContainsKey("tools") || manifest.ContainsKey("routes"))
            throw new InvalidDataException("The legacy plugin cannot be converted automatically. Repair its manifest first.");
        if (manifest.ContainsKey("groupId"))
            PluginPackage.GroupIdentifier(manifest.GetString("groupId"));
        if (manifest.ContainsKey("presetId")) WorkspaceIds.Require(manifest.GetString("presetId"));
        var entry = manifest.GetString("entry");
        if (!PluginPackage.SafePath(entry) ||
            !(entry.EndsWith(".js", StringComparison.Ordinal) || entry.EndsWith(".mjs", StringComparison.Ordinal)) ||
            archive.GetEntry(entry) is null)
            throw new InvalidDataException("Signed legacy archives need a JavaScript entry inside the archive.");
        var assets = PluginPackage.ReadAssets(manifest, path => archive.GetEntry(path) is not null);
        PluginRuntime.ValidateLibraries(manifest, true, assets);
        AgentTemplate.ValidateDeclarations(manifest, true, assets);
        foreach (var node in manifest.GetArray("agentTemplates"))
        {
            var url = JsonValues.GetText(node);
            var asset = assets[PluginUrls.Route(url, "assets").Split('/')[1]];
            var templateEntry = archive.GetEntry(asset.Path) ?? throw new InvalidDataException("Missing template Library.");
            var bytes = ReadEntry(templateEntry, AgentTemplate.MaxBytes);
            using var input = new MemoryStream(bytes, writable: false);
            AgentTemplate.Read(url, input, bytes.Length);
        }
        return assets;
    }

    private static (byte[] Skill, byte[] Knowledge) UpgradeGuide(byte[] bytes, JsonObject skill,
        ServiceContract contract, JsonObject url)
    {
        using var old = LibraryDb.ReadImage(bytes);
        var v2 = old.Schema().GetObject("stores").ContainsKey("methods");
        old.Begin(v2 ? ["documentation", "methods"] : ["documentation", "actions", "hooks"], "readonly");
        if (old.Get("documentation", "root") is not JsonObject root || !root.Any(p => p.Value is JsonValue value &&
            value.TryGetValue<string>(out var prose) && !string.IsNullOrWhiteSpace(prose)))
            throw new InvalidDataException("Missing legacy guide text.");
        var name = skill.GetString("name");
        var meta = new JsonObject { ["name"] = name, ["title"] = skill.GetString("title", name),
            ["summary"] = skill.GetString("description"), ["access"] = skill["access"]?.DeepClone(),
            ["guide"] = new JsonObject { ["library"] = url, ["table"] = "articles" } };
        if (skill.ContainsKey("important")) meta["important"] = skill["important"]!.DeepClone();
        JsonObject Read(string key, bool hook)
        {
            var record = old.Get(v2 ? "methods" : hook ? "hooks" : "actions", v2 && hook ? "event:" + key : key);
            if (record is not JsonObject row || string.IsNullOrWhiteSpace(row.GetString("description")))
                throw new InvalidDataException($"Missing legacy contract guide description for {key}.");
            var doc = new JsonObject { ["name"] = key, ["summary"] = row.GetString("description"),
                ["desc"] = row.GetString("usage", row.GetString("description")) };
            var example = row.GetArray("examples").FirstOrDefault();
            if (example is not null || !hook)
            {
                var text = example is null ? $"await skill.{key}(input)" : JsonValues.GetText(example);
                doc["example"] = new JsonObject { ["plugin"] = text, ["codemode"] = text };
            }
            return doc;
        }
        var actions = contract.Methods.Select(method =>
        {
            var doc = Read(method.Name, false);
            doc["title"] = method.Name;
            if (method.Stream) doc["kind"] = "stream";
            var args = new JsonArray();
            foreach (var (key, schema) in method.Parameters.GetObject("properties"))
                args.AddNode(new JsonObject { ["name"] = key, ["desc"] = key, ["type"] = TypeSource(schema!.AsObject()),
                    ["optional"] = !method.Parameters.GetArray("required").Any(item => JsonValues.GetText(item) == key) });
            doc["arguments"] = args;
            doc["result"] = new JsonObject { ["type"] = TypeSource(method.Returns), ["desc"] = doc.GetString("summary") };
            return doc;
        }).ToArray();
        var hooks = contract.Hooks.Select(hook =>
        {
            var row = Read(hook.Name, true);
            row["type"] = TypeSource(hook.Data);
            return row;
        }).ToArray();
        if ((v2 ? old.Scan("methods", new()).Count : old.Scan("actions", new()).Count + old.Scan("hooks", new()).Count)
            != actions.Length + hooks.Length) throw new InvalidDataException("Unexpected legacy guide members.");
        old.Commit();
        using var knowledge = new LibraryDb(":memory:", true);
        knowledge.Begin([], "versionchange", 1);
        knowledge.CreateStore("articles", new());
        knowledge.Put("articles", "overview", new JsonObject { ["id"] = "overview", ["title"] = root.GetString("title", name),
            ["summary"] = meta.GetString("summary"), ["content"] = root.GetString("body", JsonValues.Serialize(root)) });
        knowledge.Commit();
        return (UpgradeTypes(new(meta, actions, hooks, [], [], []), ""), knowledge.Image());
    }

    private static string MethodSignature(string name, JsonObject parameters, JsonObject returns, bool stream)
    {
        var arguments = IsEmptyObject(parameters) ? "" : "input: " + TypeSource(parameters);
        var nullResult = returns.Count == 1 && returns.GetString("type") == "null";
        var resultShape = stream
            ? "AsyncIterable<" + (nullResult ? "void" : TypeSource(returns)) + ">"
            : "Promise<" + (nullResult ? "void" : TypeSource(returns)) + ">";
        return $"{name}({arguments}): {resultShape}";
    }

    private static string HookSignature(string name, JsonObject data) =>
        $"readonly {name}: HookField<{TypeSource(data)}>";

    private static bool IsEmptyObject(JsonObject schema) =>
        schema.GetString("type") == "object" && !schema.ContainsKey("format") && !schema.ContainsKey("oneOf") &&
        schema.GetObject("properties").Count == 0 && schema.GetArray("required").Count == 0 &&
        schema.ContainsKey("additionalProperties") && !schema.GetBoolean("additionalProperties", true);

    private static string TypeSource(JsonObject schema)
    {
        if (schema["oneOf"] is JsonArray oneOf)
        {
            if (oneOf.Count is < 2 or > 32) throw new InvalidDataException("Unsupported legacy RPC union.");
            return "(" + string.Join(" | ", oneOf.Select(item =>
                TypeSource(item as JsonObject ?? throw new InvalidDataException("Unsupported legacy RPC union.")))) + ")";
        }
        if (schema["enum"] is JsonArray values)
        {
            if (values.Count is < 2 or > 32) throw new InvalidDataException("Unsupported legacy RPC enum.");
            return "(" + string.Join(" | ", values.Select(Literal)) + ")";
        }
        if (schema.ContainsKey("const")) return Literal(schema["const"]);
        var type = schema.GetString("type");
        if (schema.ContainsKey("format"))
        {
            var format = schema.GetString("format");
            if (format == "typed-url")
            {
                var kind = schema.GetString("kind");
                if (!SkillUrlValue.IsKind(kind)) throw new InvalidDataException("Unsupported legacy RPC URL type.");
                return $"TypedURL<{Literal(JsonValue.Create(kind)!)}>";
            }
            return format switch
            {
                "blob" => "Blob", "buffer" => "ArrayBuffer", "bytes" => "Uint8Array",
                _ => throw new InvalidDataException("Unsupported legacy RPC format.")
            };
        }
        switch (type)
        {
            case "string": return "string";
            case "number": return "number";
            case "boolean": return "boolean";
            case "null": return "null";
            case "array":
                return "Array<" + TypeSource(schema.GetObject("items")) + ">";
            case "object":
                var required = schema.GetArray("required").Select(item => JsonValues.GetText(item))
                    .ToHashSet(StringComparer.Ordinal);
                var fields = schema.GetObject("properties").Select(pair =>
                    pair.Key + (required.Contains(pair.Key) ? "" : "?") + ": " +
                    TypeSource(pair.Value as JsonObject ?? throw new InvalidDataException("Unsupported legacy RPC field.")) + ";").ToArray();
                return fields.Length == 0 ? "{}" : "{ " + string.Join(" ", fields) + " }";
            default:
                throw new InvalidDataException("Unsupported legacy RPC schema. Repair the plugin's TypeScript service first.");
        }
    }

    private static string Literal(JsonNode? value)
    {
        if (value is not JsonValue raw || value.GetValueKind() is not (JsonValueKind.String or JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False))
            throw new InvalidDataException("Unsupported legacy RPC literal.");
        _ = raw;
        return JsonValues.Serialize(value);
    }

    // Canonicalize schema arrays the same way the compiler emits them so the
    // migrated draft documentation matches recompiled contract fields.
    private static JsonObject NormalizeSchema(JsonNode? node, int depth)
    {
        if (depth > 12 || node is not JsonObject schema) throw new InvalidDataException("Unsupported legacy RPC schema.");
        if (schema["oneOf"] is JsonArray branches)
        {
            if (branches.Count is < 2 or > 32) throw new InvalidDataException("Unsupported legacy RPC union.");
            return new JsonObject
            {
                ["type"] = "object",
                ["oneOf"] = new JsonArray(branches.Select(item => NormalizeSchema(item, depth + 1)).ToArray<JsonNode?>())
            };
        }
        if (schema.ContainsKey("enum"))
        {
            if (schema["enum"] is not JsonArray) throw new InvalidDataException("Unsupported legacy RPC enum.");
            return (JsonObject)schema.DeepClone();
        }
        if (schema.ContainsKey("const")) return (JsonObject)schema.DeepClone();
        var type = schema.GetString("type");
        if (schema.ContainsKey("format"))
        {
            if (schema.GetString("format") is "blob" or "buffer" or "bytes") return (JsonObject)schema.DeepClone();
            if (schema.GetString("format") == "typed-url") return (JsonObject)schema.DeepClone();
            throw new InvalidDataException("Unsupported legacy RPC format.");
        }
        switch (type)
        {
            case "string" or "number" or "boolean" or "null":
                return (JsonObject)schema.DeepClone();
            case "integer":
                throw new InvalidDataException("Unsupported legacy RPC schema. Repair the plugin's TypeScript service first.");
            case "array":
                return new JsonObject { ["type"] = "array", ["items"] = NormalizeSchema(schema["items"], depth + 1) };
            case "object":
                var oldRequired = schema.GetArray("required").Select(item => JsonValues.GetText(item))
                    .ToHashSet(StringComparer.Ordinal);
                var properties = new JsonObject();
                var required = new JsonArray();
                foreach (var (key, value) in schema.GetObject("properties"))
                {
                    properties[key] = NormalizeSchema(value, depth + 1);
                    if (oldRequired.Contains(key)) required.AddNode(key);
                }
                return new JsonObject
                {
                    ["type"] = "object", ["properties"] = properties, ["required"] = required,
                    ["additionalProperties"] = false
                };
            default:
                throw new InvalidDataException("Unsupported legacy RPC schema. Repair the plugin's TypeScript service first.");
        }
    }

    private static void TryVerifyManifest(byte[] document, PluginPackage.ArchiveIdentity identity)
    {
        var manifest = LibraryDb.ReadDocument("manifest", document);
        if (manifest.GetString("id") != identity.Id || manifest.GetString("packageName") != identity.PackageName ||
            manifest.GetInt32("skillContractVersion") != PluginPackage.SkillContractVersion)
            throw new InvalidDataException("The migrated manifest failed verification.");
        _ = PluginManifestEncoding.Decode(manifest);
    }

    private static byte[] ReadEntry(ZipArchiveEntry entry, int limit)
    {
        if (entry.Length < 0 || entry.Length > limit)
            throw new InvalidDataException("Plugin entry exceeds its size limit: " + entry.FullName);
        var bytes = new byte[entry.Length];
        using var input = entry.Open();
        input.ReadExactly(bytes);
        return bytes;
    }

    private static string DecodeUtf8(byte[] bytes, string name)
    {
        try { return new UTF8Encoding(false, true).GetString(bytes); }
        catch (DecoderFallbackException error) { throw new InvalidDataException("Invalid UTF-8 in " + name + ".", error); }
    }

    private static void CopyBounded(Stream input, Stream output, long expected, CancellationToken ct)
    {
        var buffer = new byte[65536];
        long total = 0;
        int count;
        while ((count = input.Read(buffer, 0, buffer.Length)) > 0)
        {
            ct.ThrowIfCancellationRequested();
            total += count;
            if (total > expected) throw new InvalidDataException("A ZIP entry exceeds its declared size.");
            output.Write(buffer, 0, count);
        }
        if (total != expected) throw new InvalidDataException("A ZIP entry is truncated.");
    }

    private static string DraftPath(string destination, string relative)
    {
        if (!PluginPackage.SafePath(relative) || relative.Split('/').Any(IsWindowsAlias))
            throw new InvalidDataException("Unsafe draft path: " + relative);
        return Path.Combine(destination, relative.Replace('/', Path.DirectorySeparatorChar));
    }

    private static bool IsWindowsAlias(string component)
    {
        var stem = component.Split('.', 2)[0].ToUpperInvariant();
        return component.EndsWith('.') || stem is "CON" or "PRN" or "AUX" or "NUL" ||
            stem.Length == 4 && (stem.StartsWith("COM", StringComparison.Ordinal) || stem.StartsWith("LPT", StringComparison.Ordinal)) &&
            char.IsAsciiDigit(stem[3]);
    }

    private static bool EntrySource(string path) =>
        path.EndsWith(".ts", StringComparison.Ordinal) || path.EndsWith(".mts", StringComparison.Ordinal);

    private static bool TsIdentifier(string value) =>
        value.Length is > 0 and <= 64 && (char.IsAsciiLetter(value[0]) || value[0] is '_' or '$') &&
        value.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '$');

    private static Marker? TryReadMarker(string directory)
    {
        var path = Path.Combine(directory, MarkerFile);
        if (!File.Exists(path)) return null;
        try
        {
            var info = new FileInfo(path);
            if (info.Length is <= 0 or > MaxMarkerBytes) throw new InvalidDataException("Invalid migration metadata size.");
            if ((File.GetAttributes(path) & (FileAttributes.ReparsePoint | FileAttributes.Directory)) != 0)
                throw new InvalidDataException("Invalid migration metadata file.");
            var document = JsonValues.ParseObject(File.ReadAllText(path, new UTF8Encoding(false, true)));
            var signer = document.GetString("signer");
            var source = document.GetString("sourceSha256");
            var id = document.GetString("id");
            var package = document.GetString("packageName");
            if (document.GetInt32("format") != MarkerFormat || document.GetInt32("skillContractVersion") != PluginPackage.SkillContractVersion ||
                signer.Length != 64 || !signer.All(char.IsAsciiHexDigit) || source.Length != 64 ||
                !source.All(char.IsAsciiHexDigit) || id.Length is 0 or > 48 || package.Length is 0 or > 150)
                throw new InvalidDataException("Invalid migration metadata.");
            return new(document.GetInt32("format"), id, package, signer.ToUpperInvariant(), source.ToUpperInvariant(),
                document.GetInt32("skillContractVersion"));
        }
        catch (Exception error) when (error is JsonException or ArgumentException or IOException or UnauthorizedAccessException)
        {
            throw new InvalidDataException("Invalid migration metadata.", error);
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (Directory.Exists(path)) Directory.Delete(path, recursive: true);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }

    private sealed record Marker(int Format, string Id, string PackageName, string Signer, string SourceSha256,
        int SkillContractVersion);

    private sealed record MethodContract(string Name, string Signature, JsonObject Parameters, JsonObject Returns, bool Stream);
    private sealed record HookContract(string Name, string Signature, JsonObject Data);
    private sealed record ServiceContract(List<MethodContract> Methods, List<HookContract> Hooks);

}
