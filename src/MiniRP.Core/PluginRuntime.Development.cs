using System.Text.Json.Nodes;

namespace MiniRP.Core;

internal sealed partial class PluginRuntime
{
    internal const string CardPreviewOutput = "_card_preview_output";

    private async Task<JsonNode?> PreviewDraft(PluginPackage package, JsonObject context, JsonObject arguments,
        Provider? provider, Action<JsonObject>? attach, AgentAssets? assets, CancellationToken ct)
    {
        async Task<JsonNode?> Render(JsonObject environment)
        {
            var preview = await InvokeHarnessAction(package, BuiltInSkillIds.PluginDev,
                HostRoute.DevelopmentOpenUiPreview, environment, arguments, ct);
            foreach (var action in preview.GetArray("actions").OfType<JsonObject>())
            {
                if (action.GetString("type") != "link") continue;
                PublicResult(action);
                if (action["url"] is not JsonObject address || address.GetString("type") is not ("web" or "asset"))
                    throw new InvalidDataException("The preview contains an unsupported link URL.");
                SkillUrlValue.Read(address, address.GetString("type"));
            }
            return preview;
        }
        if (!arguments.GetBoolean("screenshot") && arguments["viewport"] is null) return await Render(context);
        if (provider is null || attach is null || !MessageAttachments.Supports(provider, "image/png"))
        {
            var result = await Render(context);
            if (result is JsonObject preview)
                preview["screenshot"] = new JsonObject { ["captured"] = false, ["reason"] = "Image input is unavailable for this model protocol." };
            return result;
        }

        var id = "openui-preview-" + JsonValues.NewId();
        var path = Path.Combine(files, id);
        var environment = (JsonObject)context.DeepClone();
        environment[CardPreviewOutput] = id;
        var retained = false;
        try
        {
            var result = await Render(environment);
            if (result.GetObject("screenshot").GetBoolean("captured"))
            {
                var attachment = new JsonObject { ["id"] = id, ["mime"] = "image/png", ["name"] = arguments.GetString("id") + ".png" };
                new MessageAttachments(files).Validate(new JsonArray(attachment.DeepClone()), provider);
                if (assets is not null) result!.AsObject()["assetUrl"] = AssetUrlValue.Write(assets.StoreFile(attachment));
                attach(attachment);
                retained = true;
            }
            return result;
        }
        finally { if (!retained && File.Exists(path)) File.Delete(path); }
    }

    public Task<string> PackDevelopment(string source, string path, string signer, CancellationToken ct) =>
        PluginArchive.Pack(source, path, (payload, token) => PluginDevelopmentSigner.Sign(signer, payload, port, token),
            draft =>
            {
                using var stream = File.OpenRead(draft);
                return catalog.ReadPackage(stream, ct: ct).Signer;
            }, ct, port, catalog.PlatformVerifier(ct));

    private AssetContent CatalogReference(PluginPackage package, JsonObject environment)
    {
        var preset = environment.GetString("preset");
        RequireScope(package, preset);
        return new("application/vnd.sqlite3", null, Read);

        async IAsyncEnumerable<byte[]> Read([System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
        {
            var text = new System.Text.StringBuilder();
            var cursor = 0;
            JsonObject page;
            do
            {
                RequireScope(package, preset);
                page = await port.CallHost("open_ui_catalog", new() { ["offset"] = cursor, ["length"] = 8000 }, ct, TimeSpan.FromSeconds(20));
                if (!page.GetBoolean("available")) break;
                text.Append(page.GetString("text"));
                if (text.Length > 1_048_576) throw new InvalidDataException("The OpenUI catalog is too large.");
                if (page["next_offset"] is null) break;
                var next = page.GetInt32("next_offset");
                if (next <= cursor || next > text.Length) throw new InvalidDataException("Invalid OpenUI catalog cursor.");
                cursor = next;
            } while (true);
            RequireScope(package, preset);
            var document = page.GetBoolean("available") ? new JsonObject { ["available"] = true, ["text"] = text.ToString() } : page;
            yield return LibraryDb.Document("catalog", document);
        }
    }

    public async Task<JsonNode?> Debug(string path, string workspace, string preset, string url, JsonObject input,
        CancellationToken ct, string? card = null, JsonObject? options = null, string imageOutput = "")
    {
        using var stream = File.OpenRead(path);
        var package = catalog.ReadPackage(stream, path, ct: ct);
        return await Debug(package, workspace, preset, url, input, ct, card, options, imageOutput);
    }

    internal async Task<JsonNode?> VerifyDeployment(PluginPackage package, string workspace, string preset,
        string url, JsonObject input, CancellationToken ct)
    {
        RequireCurrent(package);
        var result = await Debug(package with { Enabled = true }, workspace, preset, url, input, ct);
        RequireCurrent(package);
        return result;
    }

    private async Task<JsonNode?> Debug(PluginPackage package, string workspace, string preset, string url, JsonObject input,
        CancellationToken ct, string? card = null, JsonObject? options = null, string imageOutput = "")
    {
        await using var runtime = new PluginRuntime(workspace, port, emit,
            (_, _, _, _, _) => throw new UnauthorizedAccessException(), preview: true, mediaFiles: mediaFiles);
        runtime.SetPackages([package]);
        var environment = new JsonObject { ["preset"] = preset, ["session"] = "preview-" + JsonValues.NewId(), ["agent"] = "preset" };
        if (card is not null)
        {
            var ensemble = options.GetBoolean("ensemble");
            var chat = WorkspaceIds.New();
            environment["chat"] = chat;
            environment["room"] = ensemble ? WorkspaceIds.New() : chat;
            environment["_ensemble"] = ensemble;
            FindDeclaration(package, "cards", "id", card);
        }
        JsonNode? result;
        if (url.Length == 0)
        {
            await runtime.isolates.For(package)!.EnsureIsolate(package).Ready.WaitAsync(ct);
            result = new JsonObject { ["loaded"] = true, ["packageName"] = package.PackageName };
        }
        else
        {
            var handler = package.Bind(url);
            var fixture = (JsonObject)input.DeepClone();
            if (fixture.GetString("name").Length == 0) fixture["name"] = "actions.invoke";
            fixture["url"] = SkillUrlValue.Write(PluginActions.Parse(url).Url, "hook");
            result = await runtime.Invoke(new(package, handler, fixture, environment), ct);
        }
        if (card is null) return result;
        var request = runtime.Card(package, card, environment);
        request["width"] = options.GetInt32("width");
        request["dark"] = JsonValues.Clone(options?["dark"]);
        request["steps"] = options.GetArray("steps").DeepClone();
        request["capture_image"] = imageOutput.Length > 0;
        if (imageOutput.Length > 0) request["viewport"] = ImageViewport.Read(options ?? new())?.Describe();
        if (request.GetArray("steps").Count > 6 || JsonValues.Serialize(request.GetArray("steps")).Length > 6000)
            throw new ArgumentException("Supply up to six short preview steps.");
        var rendered = await port.CallHost("open_ui_preview", request, ct, TimeSpan.FromSeconds(25));
        var image = rendered.GetString("image_base64");
        rendered.Remove("image_base64");
        if (imageOutput.Length > 0 && rendered.GetObject("screenshot").GetBoolean("captured"))
        {
            if (image.Length is 0 or > 2_800_000) throw new InvalidDataException("Invalid preview screenshot size.");
            var png = Convert.FromBase64String(image);
            if (!png.AsSpan().StartsWith(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }))
                throw new InvalidDataException("Invalid preview screenshot format.");
            Directory.CreateDirectory(files);
            await File.WriteAllBytesAsync(Path.Combine(files, Workspace.Safe(imageOutput)), png, ct);
        }
        rendered["id"] = card;
        if (url.Length > 0) rendered["handlerResult"] = result;
        return rendered;
    }

    public PluginPackage Deploy(string path, string preset) => Install(path, inspect: false,
        PluginScope.Include(preset), new() { ["preset"] = preset });

    internal PluginPackage DevelopmentDeployment(string id, string signer)
    {
        var package = Installed(id);
        RequireDevelopmentSigner(package, signer);
        return package;
    }

    internal AssetContent OpenDevelopmentPublicAsset(string id, string signer, string url, JsonObject options, string preset)
    {
        lock (PackageGate)
        {
            var package = DevelopmentDeployment(id, signer);
            var (packageName, assetId) = ParseAssetUrl(url);
            if (package.PackageName != packageName)
                throw new UnauthorizedAccessException("Choose a public Asset declared by this project's deployed package.");
            var asset = package.Assets?.GetValueOrDefault(assetId);
            if (asset is null)
                throw new ArgumentException("The installed generation does not declare this Asset ID. Check the manifest's assets declarations and the installed generation.");
            if (asset.Accessibility != "public")
                throw new UnauthorizedAccessException(
                    "Choose a public Asset declared by this project's deployed package. This Asset requires an access grant.");
            return assets.OpenAsset(url, null, options, new() { ["preset"] = preset }) with { Writable = false };
        }
    }

    internal string DevelopmentStatus(string id, string signer, string preset)
    {
        if (signer.Length == 0) return "notInstalled";
        lock (PackageGate)
        {
            if (catalog.Current.Any(item => item.Id == id && item.Signer == signer &&
                (item.PresetId.Length == 0 || item.PresetId == preset))) return "installed";
            return IsBlockedDevelopment(id, signer, preset) ? "compatibilityDisabled" : "notInstalled";
        }
    }

    private bool IsBlockedDevelopment(string id, string signer, string preset) =>
        catalog.BlockedArchives.Any(item => Path.GetFileNameWithoutExtension(item.Key) == id &&
            item.Value.Id == id && item.Value.Signer == signer &&
            (item.Value.PresetId.Length == 0 || item.Value.PresetId == preset));

    public bool RemoveDevelopment(string id, string signer, string preset)
    {
        lock (PackageGate)
        {
            var package = catalog.Current.FirstOrDefault(item => item.Id == id);
            if (package is null)
            {
                if (!IsBlockedDevelopment(id, signer, preset))
                {
                    if (catalog.BlockedArchives.Any(item => Path.GetFileNameWithoutExtension(item.Key) == id))
                        throw new UnauthorizedAccessException("Only this project's signed deployment can be removed.");
                    return false;
                }
            }
            else
            {
                RequireDevelopmentSigner(package, signer);
                if (package.PresetId.Length > 0 && package.PresetId != preset)
                    throw new UnauthorizedAccessException("Only this preset's plugin can be removed.");
            }
            Uninstall(id);
            return true;
        }
    }

    private static void RequireDevelopmentSigner(PluginPackage package, string signer)
    {
        if (package.BuiltIn || !package.Signed || package.Signer != signer)
            throw new UnauthorizedAccessException("Only this project's signed deployment is accessible.");
    }
}
