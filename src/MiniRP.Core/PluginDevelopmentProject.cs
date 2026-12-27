using System.Text.Json;
using System.Text.Json.Nodes;

namespace MiniRP.Core;

internal sealed class PluginDevelopmentProject(string root, string id, string preset, PluginRuntime runtime, Action changed)
{
    private const int MaxManifestBytes = 2 * 1024 * 1024;
    private string PackageId => "draft-" + id;
    private string PackageName => DraftPackageName(id);
    private string LegacyPackageName => DraftPackageName(id, legacy: true);

    internal static string DraftPackageName(string worker, bool legacy = false) =>
        (legacy ? "local.minichat.p" : "local.minirp.p") + worker.Replace("-", "", StringComparison.Ordinal);

    internal PluginRuntime.AssetContent? OpenPublicAsset(string url, JsonObject options)
    {
        if (PluginUrls.Route(url, "assets").Split('/') is not [var packageName, _] ||
            packageName != PackageName && packageName != LegacyPackageName) return null;
        return runtime.OpenDevelopmentPublicAsset(PackageId, DeploymentSigner(), url, options, preset);
    }

    public async Task<JsonNode?> Execute(PluginProjectAssets draft, string action, JsonObject args, CancellationToken ct, string imageOutput = "")
    {
        ct.ThrowIfCancellationRequested();
        switch (action)
        {
            case "pluginDebug":
            case "pluginPublish":
                return await draft.WithClosedFiles(() => Build(draft, action == "pluginPublish", args, ct), ct);
            case "pluginVerify":
                return await draft.WithClosedFiles(async () =>
                {
                    var package = runtime.DevelopmentDeployment(PackageId, DeploymentSigner());
                    var workspace = Path.Combine(root, ".verify-" + WorkspaceIds.New());
                    try { return await Verify(package, workspace, args, ct); }
                    finally { if (Directory.Exists(workspace)) Directory.Delete(workspace, recursive: true); }
                }, ct);
            case "openUiPreview":
                var card = PluginPackage.Identifier(args.GetString("id"));
                return await draft.WithClosedFiles(() => Build(draft, false, args, ct, card, imageOutput), ct);
            case "pluginUninstall":
                var removed = runtime.RemoveDevelopment(PackageId, DeploymentSigner(), preset);
                changed();
                return new JsonObject { ["removed"] = removed, ["id"] = PackageId };
            default:
                throw new ArgumentException("Unknown plugin development command.");
        }
    }

    private async Task<JsonNode?> Build(PluginProjectAssets draft, bool publish, JsonObject args, CancellationToken ct,
        string? card = null, string imageOutput = "")
    {
        var handler = args.ContainsKey("handler") ? SkillUrlValue.Read(args["handler"], "hook") : "";
        var build = Path.Combine(root, ".build-" + WorkspaceIds.New());
        var source = Path.Combine(build, "source");
        var artifact = Path.Combine(build, "draft.plugin");
        var preview = !publish && card is null ? Path.Combine(root, "preview") : Path.Combine(build, "preview");
        try
        {
            await draft.Stage(source, ct);
            var manifestPath = Path.Combine(source, PluginPackage.ManifestFile);
            if (!File.Exists(manifestPath)) throw new InvalidDataException("The draft needs manifest.library.");
            if (new FileInfo(manifestPath).Length > MaxManifestBytes) throw new IOException("The draft manifest is too large.");
            var manifest = LibraryDb.ReadDocument("manifest", await File.ReadAllBytesAsync(manifestPath, ct));
            var packageName = manifest.GetString("packageName");
            if (manifest.GetString("id") != PackageId || packageName != PackageName && packageName != LegacyPackageName)
                throw new InvalidDataException("Keep the draft's assigned id and packageName.");
            if (!manifest.ContainsKey("presetId"))
            {
                manifest["presetId"] = preset;
                await File.WriteAllBytesAsync(manifestPath, LibraryDb.Document("manifest", manifest), ct);
            }
            if (manifest.GetString("presetId") != preset)
                throw new InvalidDataException("Keep the draft's assigned presetId.");
            var signerPath = Path.Combine(root, "signer.json");
            var deploymentPath = Path.Combine(root, "deployment.json");
            var formerSigner = File.Exists(deploymentPath) ? DeploymentSigner() : null;
            if (formerSigner is not null && !File.Exists(signerPath))
                throw new InvalidOperationException("This project needs its original signing material to build an update.");
            var fingerprint = await runtime.PackDevelopment(source, artifact, signerPath, ct);
            if (formerSigner is not null && !formerSigner.Equals(fingerprint, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("The draft was not signed with its original deployment identity.");
            var tested = await runtime.Debug(artifact, preview, preset, handler,
                args.GetObject("event"), ct, card, args, imageOutput);
            if (card is not null) return tested;
            RequireExpectedResult(args, tested, publish ? "Draft check before installation" : "Draft Action check");
            if (!publish) return new JsonObject { ["ok"] = true, ["result"] = tested };
            ct.ThrowIfCancellationRequested();
            var package = runtime.Deploy(artifact, preset);
            AtomicFile.Write(deploymentPath, JsonValues.Serialize(new JsonObject { ["signer"] = fingerprint }));
            changed();
            var deployment = runtime.Descriptor(package);
            try
            {
                deployment["verification"] = await Verify(package, Path.Combine(build, "verify"), args, ct);
            }
            catch (Exception error) when (error is not OperationCanceledException)
            {
                deployment["verification"] = new JsonObject
                {
                    ["ok"] = false, ["generation"] = package.Generation, ["error"] = error.Message,
                };
            }
            return deployment;
        }
        finally
        {
            if (Directory.Exists(build)) Directory.Delete(build, recursive: true);
        }
    }

    private string DeploymentSigner()
    {
        var deployment = Path.Combine(root, "deployment.json");
        if (!File.Exists(deployment))
            throw new InvalidOperationException("This project has no deployment. Use pluginPublish before testing the installed plugin.");
        var signer = JsonValues.ParseObject(File.ReadAllText(deployment)).GetString("signer");
        if (signer.Length != 64 || signer.Any(value => !char.IsAsciiHexDigit(value)))
            throw new InvalidDataException("The project deployment has no valid signing identity.");
        return signer.ToUpperInvariant();
    }

    private async Task<JsonObject> Verify(PluginPackage package, string workspace, JsonObject args, CancellationToken ct)
    {
        var handler = args.ContainsKey("handler") ? SkillUrlValue.Read(args["handler"], "hook") : "";
        var result = await runtime.VerifyDeployment(package, workspace, preset, handler,
            args.GetObject("event"), ct);
        RequireExpectedResult(args, result, "Installed Action check");
        return new() { ["ok"] = true, ["generation"] = package.Generation, ["result"] = result };
    }

    private static void RequireExpectedResult(JsonObject args, JsonNode? result, string stage)
    {
        var field = args.ContainsKey("expectedResultJson") ? "expectedResultJson" : "expectedResult";
        if (!args.TryGetPropertyValue(field, out var expected)) return;
        if (field == "expectedResultJson")
        {
            if (args.ContainsKey("expectedResult")) throw new InvalidDataException("Supply only one of expectedResult or expectedResultJson.");
            if (expected is not JsonValue value || !value.TryGetValue<string>(out var text))
                throw new InvalidDataException("expectedResultJson must be a string containing a JSON value.");
            try { expected = JsonNode.Parse(text); }
            catch (JsonException error)
            {
                throw new InvalidDataException(
                    $"expectedResultJson must contain valid JSON. Parsing stopped on line {(error.LineNumber ?? 0) + 1}, byte {(error.BytePositionInLine ?? 0) + 1}.",
                    error);
            }
        }
        if (JsonNode.DeepEquals(expected, result)) return;
        var guidance = field == "expectedResult" && expected?.GetValueKind() == JsonValueKind.String &&
            result is JsonObject or JsonArray
            ? " Pass the JSON value directly to expectedResult, or serialize it into expectedResultJson."
            : " Check the fields, JSON types, and array order against the Action result.";
        throw new InvalidDataException($"{stage} failed. The result differs from {field}. " +
            $"Expected ({Kind(expected)}): {JsonValues.Serialize(expected)}. " +
            $"Actual handler result ({Kind(result)}): {JsonValues.Serialize(result)}.{guidance}");

        static JsonValueKind Kind(JsonNode? node) => node?.GetValueKind() ?? JsonValueKind.Null;
    }
}
