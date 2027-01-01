using System.Text.Json.Nodes;

namespace MiniRP.Core;

internal sealed partial class PluginRuntime
{
    // Adapt only host-owned result records. Do not rename user document keys or persisted wire fields.
    internal static JsonObject PublicResult(JsonObject result)
    {
        foreach (var (name, value) in result.ToArray())
        {
            var field = name switch
            {
                "asset_url" => "assetUrl", "resolved_url" => "resolvedUrl", "total_chars" => "totalChars",
                "source_url" => "sourceUrl", "sample_url" => "sampleUrl", "sample_mime" => "sampleMime",
                "source_width" => "sourceWidth", "source_height" => "sourceHeight", "duration_ms" => "durationMs",
                "start_ms" => "startMs", "rotation_degrees" => "rotationDegrees", "frame_rate" => "frameRate",
                "has_audio" => "hasAudio", "bit_rate" => "bitRate", "pixel_format" => "pixelFormat",
                "detected_mime" => "detectedMime", "page_count" => "pageCount", "page_size" => "pageSize",
                "form_type" => "formType", "pdf_version" => "pdfVersion", "scales_for_printing" => "scalesForPrinting",
                "first_page_width_points" => "firstPageWidthPoints", "first_page_height_points" => "firstPageHeightPoints",
                _ => null
            };
            if (field is null) continue;
            result.Remove(name);
            result[field] = value;
        }
        foreach (var field in new[] { "url", "assetUrl", "resolvedUrl", "sourceUrl", "sampleUrl" })
        {
            if (result[field] is not JsonValue address || !address.TryGetValue<string>(out var href)) continue;
            if (href.StartsWith("minirp://assets/", StringComparison.Ordinal)) result[field] = AssetUrlValue.Write(href);
            else if (MiniRP.Protocol.WebUrl.Parse(href) is { } web) result[field] = web.ToJson();
            else result.Remove(field);
        }
        return result;
    }

    private async Task<JsonNode?> Api(Invocation invocation, string method, JsonObject args, HashSet<string> grantedFiles,
        AssetReaders readers, StorageSession session, AssetCodecs codecs, CancellationToken ct)
    {
        var package = invocation.Package;
        var ctx = invocation.Environment;
        RequireScope(package, ctx.GetString("preset"));
        if (method == "storage.listLibraries") return DiscoverLibraries(package, ctx);
        if (method == "storage.listContainers") return DiscoverContainers(invocation, ct);
        if (method == "storage.getLibraryAssetURL")
            return LibraryReference(invocation, args.GetString("kind"), LibraryDiscovery.RequireScope(args));
        if (method == "storage.getContainerAssetURL")
            return GetContainerAssetURL(invocation, session, args.GetString("kind"), LibraryDiscovery.RequireScope(args), ct);
        if (method == "library.embed")
        {
            if (!package.Has("model")) throw new UnauthorizedAccessException("Embedding requires model access.");
            return await Embed(await LibraryEmbedding.ReadText(args, url => ResolveRawAsset(url, new()), ct), ct);
        }
        if (method == "skills.list") return DiscoverSkills(invocation);
        if (method == "skills.inspect") return InspectSkill(invocation, SkillUrl.ReadTarget(args["url"]));
        if (method is "harness.waitCommand" or "harness.cancelCommand")
        {
            if (args.Count != 1) throw new ArgumentException("Expected a workspace command request ID.");
            var request = WorkspaceIds.Require(args.GetString("request"));
            return method == "harness.waitCommand" ? await WaitCommand(invocation, request, ct) : CancelCommand(invocation, request, ct);
        }
        if (method is "Ripgrep.search" or "Ripgrep.replace" or "assets.grant" or "assets.revoke" ||
            method.StartsWith("containerFS.", StringComparison.Ordinal) || method.StartsWith("library.", StringComparison.Ordinal) ||
            method.StartsWith("assets.write", StringComparison.Ordinal))
        {
            if (!package.Signed && !package.BuiltIn) throw new UnauthorizedAccessException("A signed plugin is required.");
            if (method is "Ripgrep.search" or "Ripgrep.replace")
                return await session.Ripgrep(args, method == "Ripgrep.replace", url => ResolveRawAsset(url, new()), ct, RecheckAsset);
            if (method.StartsWith("library.", StringComparison.Ordinal)) AgentLibraryBridge.RequireGuestScope(method["library.".Length..], args);
            if (method.StartsWith("library.", StringComparison.Ordinal) &&
                args.GetString("url") is { } reference && reference.StartsWith(LibraryReferencePrefix, StringComparison.Ordinal))
                return await UseLibraryReference(invocation, session, method, reference, args, ct);
            if (method.StartsWith("library.", StringComparison.Ordinal) && !StorageSession.Owns(args.GetString("url")))
                return await session.Snapshot(method[8..], args, url => ResolveAsset(url, new()), ct, RecheckAsset);
            if (session.AccessLegacyData(method, args, ct, out var legacy)) return legacy;
            return await session.Call(method, args, ct);
        }
        if (preview && !(method.StartsWith("assets.", StringComparison.Ordinal) ||
            method == "skills.publishOutput" || method.StartsWith("hooks.", StringComparison.Ordinal) || method.StartsWith("text.", StringComparison.Ordinal) ||
            method.StartsWith("codecs.", StringComparison.Ordinal) || method is "ffmpeg.run" or "ffprobe.run"))
            throw new UnauthorizedAccessException("The preview runs with isolated settings, storage, actions and assets.");
        if (method.StartsWith("workspace.", StringComparison.Ordinal))
        {
            Require(package, "workspace.execute");
            if (ActiveWorkspace(invocation) is not { } workspace)
                throw new UnauthorizedAccessException("No Linux workspace is available to this invocation.");
            if (method == "workspace.startShell") return await workspace.StartPluginShell(args, ct);
            return await workspace.ShellAction(method["workspace.".Length..]).Execute(args, ct);
        }
        if (HarnessActions.ContainsKey(method))
            return await InvokeHarnessAction(package, invocation.SkillSource, method, invocation.Environment, args, ct);
        if (HostHandlers.TryGetValue(method, out var handler))
        {
            var dot = method.IndexOf('.');
            var contract = HostSkills.Value.GetObject(method[..dot]).GetObject("methods").GetObject(method[(dot + 1)..]);
            ToolArguments.Validate(args, contract.GetObject("parameters"));
            var result = await handler(new HostActions(invocation, readers, ResolveRawAsset), args, ct);
            ToolArguments.ValidateResult(result, contract.GetObject("returns"));
            return result;
        }
        if (method == "text.encode") return AssetCodecs.EncodeText(args);
        if (method == "text.decode") return AssetCodecs.DecodeText(args);
        if (method == "text.read") return await codecs.ReadText(ResolveRawAsset(args.GetString("url"), new()), args, ct);
        if (method.StartsWith("codecs.", StringComparison.Ordinal))
        {
            var (info, output) = await codecs.Media(method[7..], ResolveRawAsset(args.GetString("url"), new()), args, ct);
            if (output is null) return PublicResult(info);
            var opened = readers.Open(output);
            foreach (var (key, value) in PublicResult(info)) opened[key] = JsonValues.Clone(value);
            return opened;
        }
        if (method == "skills.publishOutput")
        {
            if (invocation.Output is not { } output)
                throw new UnauthorizedAccessException("Publishing output requires a Skill Action with an active Agent session.");
            if (args["text"] is not JsonValue value || !value.TryGetValue<string>(out var text))
                throw new ArgumentException("Supply the tool output as text.");
            return PublicResult(await output.Publish(text, ct));
        }
        if (method == "hooks.source")
            return WhileCurrent(package, ctx.GetString("preset"), () => PublishSkillHook(package, args, ctx));
        if (method is "assets.openRead" or "assets.open") return readers.Open(ResolveRawAsset(args.GetString("url"), args.GetObject("options")));
        if (method == "assets.describe") return Describe(args.GetString("url"), ResolveAsset(args.GetString("url"), new()));
        if (method == "assets.notifyChanged")
            return WhileCurrent(package, ctx.GetString("preset"), () => NotifyAssetChanged(package, args.GetString("url"), ctx));
        if (method == "assets.close")
        {
            await readers.Close(args.GetString("handle"));
            return null;
        }
        if (method.StartsWith("secrets.", StringComparison.Ordinal))
            return await PluginSecrets.Access(port, package, method[8..], args, ct);
        if (method is "ffmpeg.run" or "ffprobe.run" or "curl.run")
        {
            if (!package.Signed && !package.BuiltIn) throw new UnauthorizedAccessException("A signed plugin is required.");
            var tool = method[..method.IndexOf('.')];
            if (tool == "curl") Require(package, "http");
            var commands = new AgentAssetCommand(port, Path.GetDirectoryName(mediaFiles)!,
                url => ResolveRawAsset(url, new()), session.PrepareWrite, session.Capture);
            return await commands.InvokePlugin(package, tool, args, ct);
        }
        if (method is "picker.media" or "picker.file")
        {
            Require(package, "picker");
            var selection = await port.CallHost("plugin_picker", new() { ["picker"] = method[7..], ["plugin"] = package.Id,
                ["name"] = package.LocalizedName(ctx.GetString("locale")), ["arguments"] = args.DeepClone() }, ct);
            foreach (var item in selection.GetArray("files")) grantedFiles.Add(item.GetString("id"));
            return selection;
        }
        if (method == "attachments.open")
        {
            var id = args.GetString("id");
            if (!grantedFiles.Contains(id)) throw new UnauthorizedAccessException("This attachment was not granted to the handler.");
            var path = Path.Combine(files, Workspace.Safe(id));
            LibraryDb.RequireRawAccess(path);
            return readers.Open(new("application/octet-stream", new FileInfo(path).Length, token => PluginAssetStore.ReadFile(path, token)));
        }
        if (ResolveHostOperation(method) is ("harness", var action))
            return await InvokeSessionAction(package, ctx, action, args, grantedFiles, ct);
        throw new ArgumentException("Unknown plugin API method.");

        void RecheckAsset(string url)
        {
            RequireScope(package, ctx.GetString("preset"));
            // Recheck generated Skill documentation without rebuilding the SQLite document.
            if (url.StartsWith(HostSkillAsset, StringComparison.Ordinal))
                RequireHostReference(package, url, invocation.SkillSource, ActiveWorkspace(invocation));
            else _ = ResolveAsset(url, new());
        }

        AssetContent ResolveAsset(string url, JsonObject options) =>
            url.StartsWith(HostSkillAsset, StringComparison.Ordinal)
                ? HostSkillReference(package, url, invocation.SkillSource, ActiveWorkspace(invocation)) : StorageSession.Owns(url)
            ? session.Read(url) : invocation.OpenSuppliedAsset?.Invoke(url, options) ??
            (invocation.PresentAsset is not null
                ? throw new UnauthorizedAccessException(
                    "Use an Asset URL supplied in this session. Copy the exact minirp://assets/ URL from an attachment or an authorised tool result.")
                : MessageAttachments.IsAttachmentUrl(url)
                    ? throw new UnauthorizedAccessException("This workspace Asset was not supplied to the handler.")
                    : assets.OpenAsset(url, package, options, ctx));

        AssetContent ResolveRawAsset(string url, JsonObject options)
        {
            var asset = ResolveAsset(url, options);
            return StorageSession.Owns(url) ? asset : LibraryAssetAccess.Protect(asset);
        }
    }

    private async Task<JsonNode?> InvokeSessionAction(PluginPackage package, JsonObject ctx, string op, JsonObject args,
        HashSet<string> grantedFiles, CancellationToken ct)
    {
        // RequireHostSkill validates the declared method permission before dispatch.
        // Session-specific input checks remain here.
        if (op == "getSessionInfo")
        {
            if (args.Count != 0) throw new ArgumentException("This API reads only the current session.");
            return JsonValues.Clone(ctx[SessionInfoKey]);
        }
        if (op == "send" && args.GetArray("attachments").Any(item => !grantedFiles.Contains(item.GetString("id"))))
            throw new UnauthorizedAccessException("A sent attachment was not granted to this handler.");
        return await harness(package, ctx, op, args, ct);
    }

    private static readonly string[] DatabaseScopes = ["session", "chat", "room", "preset"];

    private JsonArray DiscoverContainers(Invocation invocation, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var containers = new JsonArray();
        var package = invocation.Package;
        if (!(package.Signed || package.BuiltIn)) return containers;
        containers.AddNode(LibraryDiscovery.Container("plugin", "Plugin files", new()));
        var environment = invocation.Environment;
        var declaredScopes = DeclaredStateScopes(package).ToHashSet(StringComparer.Ordinal);
        foreach (var scope in DatabaseScopes)
        {
            if (DatabaseScope(environment, scope).Length == 0) continue;
            if (!declaredScopes.Contains(scope) && !File.Exists(ScopedDatabase("data", package.StorageKey, environment, scope))) continue;
            containers.AddNode(LibraryDiscovery.Container("plugin", ScopeTitle(scope) + " plugin files", new() { ["scope"] = scope }));
        }
        if (!preview && package.Has("workspace.execute") && ActiveWorkspace(invocation) is not null)
            containers.AddNode(LibraryDiscovery.Container("workspace", "Linux workspace", new()));
        return containers;
    }

    private string GetContainerAssetURL(Invocation invocation, StorageSession session, string kind, JsonObject scope, CancellationToken ct)
    {
        var package = invocation.Package;
        if (!(package.Signed || package.BuiltIn))
            throw new UnauthorizedAccessException("Containers are unavailable in this invocation.");
        if (kind == "workspace")
        {
            LibraryDiscovery.RequireFixedScope(scope);
            if (preview) throw new UnauthorizedAccessException("The preview runs without a Linux workspace.");
            Require(package, "workspace.execute");
            return session.AttachWorkspace(ActiveWorkspace(invocation) ??
                throw new UnauthorizedAccessException("No Linux workspace is available to this invocation."));
        }
        if (kind != "plugin") throw new ArgumentException("Unknown container kind.");
        if (scope.Count == 0) return StorageContainer(session, invocation, invocation.Environment, ct);
        var selected = scope.GetString("scope");
        if (scope.Count != 1 || !DatabaseScopes.Contains(selected, StringComparer.Ordinal))
            throw new ArgumentException("Choose a plugin scope from Storage.listContainers().");
        return StateContainer(session, package, invocation.Environment, selected, ct);
    }

    private static string DatabaseScope(JsonObject environment, string scope) =>
        DatabaseScopes.Contains(scope, StringComparer.Ordinal) ? environment.GetString(scope) : "";

    private string ScopedDatabase(string area, string plugin, JsonObject environment, string scope)
    {
        if (!DatabaseScopes.Contains(scope, StringComparer.Ordinal))
            throw new ArgumentException("Unknown database scope. Choose session, chat, room, or preset.");
        var id = environment.GetString(scope);
        if (id.Length == 0)
        {
            var available = string.Join(", ", DatabaseScopes.Where(value => environment.GetString(value).Length > 0));
            var guidance = preview && scope is ("chat" or "room")
                ? " To test a card with chat or room data, pass the Action fixture to api.OpenUI.preview. To test the installed Action, invoke it from its real entry point."
                : " Invoke the handler from an entry point with the required scope.";
            throw new InvalidOperationException(
                $"Database scope '{scope}' is unavailable for this event. Available scopes: {(available.Length == 0 ? "none" : available)}.{guidance}");
        }
        var grouped = environment.GetBoolean("_ensemble");
        if (grouped && scope == "chat")
            return Path.Combine(root, area, plugin, "chat", WorkspaceIds.Require(environment.GetString("room")), WorkspaceIds.Require(id) + ".sqlite");
        if (!grouped && scope == "room") scope = "chat";
        return Path.Combine(root, area, plugin, scope,
            (scope == "session" ? Workspace.Safe(id) : WorkspaceIds.Require(id)) + ".sqlite");
    }
}
