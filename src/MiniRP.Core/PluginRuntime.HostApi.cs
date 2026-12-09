using System.Text.Json.Nodes;

namespace MiniRP.Core;

internal sealed partial class PluginRuntime
{
    private async Task<JsonNode?> Api(Invocation invocation, string method, JsonObject args, HashSet<string> grantedFiles,
        AssetReaders readers, AssetCodecs codecs, CancellationToken ct)
    {
        var package = invocation.Package;
        var ctx = invocation.Environment;
        RequireScope(package, ctx.GetString("preset"));
        if (preview && !(method.StartsWith("db.", StringComparison.Ordinal) || method.StartsWith("state.", StringComparison.Ordinal) || method.StartsWith("assets.", StringComparison.Ordinal) ||
            method.StartsWith("actions.", StringComparison.Ordinal) || method.StartsWith("text.", StringComparison.Ordinal) ||
            method.StartsWith("codecs.", StringComparison.Ordinal) || method == "settings.get"))
            throw new UnauthorizedAccessException("The preview runs with isolated settings, storage, actions and assets.");
        if (method == "manual.read" && invocation.SkillTool && package.BuiltIn && package.Id == "base" && ctx.GetString("agent") is ("preset" or "plugin"))
            return PluginDevelopmentDocs.Read(args, presetOnly: ctx.GetString("agent") == "preset");
        if (method == "subagents.run" && invocation.SkillTool && package.BuiltIn && package.Id == "base")
            return await harness(package, ctx, "subagents", args, ct);
        if (method == "development.run" && invocation.SkillTool && package.BuiltIn && package.Id == "base")
            return await harness(package, ctx, "pluginDevelopment", args, ct);
        if (invocation.Research is { } research && package.BuiltIn && package.Id == "base" &&
            method.StartsWith("research.", StringComparison.Ordinal))
            return await ResearchApi(research, method[9..], args, ct);
        if (method == "assetView.present" && invocation.PresentAsset is { } present)
        {
            var url = args.GetString("url");
            var asset = args.GetString("handle") is { Length: > 0 } handle ? readers.Content(handle) : ResolveAsset(url, new());
            return await present(asset, url, ct);
        }
        if (invocation.SkillTool && invocation.PresentAsset is not null && method is "assetView.grep" or "assetView.rawGrep")
        {
            var asset = ResolveAsset(args.GetString("url"), new());
            if (package.BuiltIn && package.Id == "base" && ctx.GetString("agent") == "plugin" && !args.ContainsKey("limit"))
            {
                args = (JsonObject)args.DeepClone();
                args["limit"] = 6;
            }
            return method == "assetView.grep" ? await codecs.Grep(asset, args, ct) : await AssetGrep.Raw(asset, args, ct);
        }
        if (invocation.EditSuppliedAsset is { } edit && method is "assetEdit.binPatch" or "assetEdit.textEdit")
            return await edit(method[10..], args.GetString("url"), args, ct);
        if (method == "text.encode") return AssetCodecs.EncodeText(args);
        if (method == "text.decode") return AssetCodecs.DecodeText(args);
        if (method == "text.read") return await codecs.ReadText(ResolveAsset(args.GetString("url"), new()), args, ct);
        if (method.StartsWith("codecs.", StringComparison.Ordinal))
        {
            var (info, output) = await codecs.Media(method[7..], ResolveAsset(args.GetString("url"), new()), args, ct);
            if (output is null) return info;
            var opened = readers.Open(output);
            foreach (var (key, value) in info) opened[key] = JsonValues.Clone(value);
            return opened;
        }
        if (method is "state.get" or "state.set") return State(package, ctx, args, method == "state.set");
        if (method == "url.open" && !package.UsesActions) return OpenUrl(args.GetString("url"), ctx, package.Id, package.BuiltIn);
        if (method == "actions.publishOutput")
        {
            if (invocation.Output is not { } output)
                throw new UnauthorizedAccessException("Publishing output requires a Skill Action with an active Agent session.");
            if (args["text"] is not JsonValue value || !value.TryGetValue<string>(out var text))
                throw new ArgumentException("Supply the tool output as text.");
            return await output.Publish(text, args.GetString("name", "tool-output.txt"), args.GetString("mime", "text/plain"), ct);
        }
        if (method.StartsWith("actions.", StringComparison.Ordinal))
            return WhileCurrent(package, ctx.GetString("preset"), () => DispatchAction(package, method, args, ctx));
        if (method == "assets.open") return readers.Open(ResolveAsset(args.GetString("url"), args.GetObject("options")));
        if (method == "assets.describe") return Describe(args.GetString("url"), ResolveAsset(args.GetString("url"), new()));
        if (method == "assets.notifyChanged")
            return WhileCurrent(package, ctx.GetString("preset"), () => NotifyAssetChanged(package, args.GetString("url"), ctx));
        if (method == "assets.close")
        {
            await readers.Close(args.GetString("handle"));
            return null;
        }
        if (method == "settings.get")
        {
            Require(package, "settings");
            return SettingValue(package, args.GetString("key"));
        }
        if (method.StartsWith("secretStorage.", StringComparison.Ordinal))
            return await PluginSecrets.Access(port, package, method[14..], args, ct);
        if (method.StartsWith("db.", StringComparison.Ordinal))
        {
            Require(package, "db");
            return WhileCurrent(package, ctx.GetString("preset"), () => Database(package.StorageKey, ctx, method[3..], args));
        }
        if (method == "http.request")
        {
            Require(package, "http");
            return await Http(package, args, ct);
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
            return readers.Open(new("application/octet-stream", new FileInfo(path).Length, token => PluginAssetStore.ReadFile(path, token)));
        }
        if (method == "attachments.read" && !package.UsesActions)
            return await ReadGrantedAttachment(args, grantedFiles, ct);
        if (method.StartsWith("harness.", StringComparison.Ordinal))
            return await InvokeHarness(package, ctx, method[8..], args, grantedFiles, ct);
        throw new ArgumentException("Unknown plugin API method.");

        AssetContent ResolveAsset(string url, JsonObject options) => invocation.OpenSuppliedAsset?.Invoke(url, options) ??
            (invocation.PresentAsset is not null
                ? throw new UnauthorizedAccessException(
                    "Use an Asset URL supplied in this session. Copy the exact minirp://assets/ URL from an attachment or an authorised tool result.")
                : MessageAttachments.IsAttachmentUrl(url)
                    ? throw new UnauthorizedAccessException("This workspace Asset was not supplied to the handler.")
                    : assets.OpenAsset(url, package, options, ctx));
    }

    private async Task<JsonObject> ReadGrantedAttachment(JsonObject args, HashSet<string> grantedFiles, CancellationToken ct)
    {
        var id = args.GetString("id");
        if (!grantedFiles.Contains(id)) throw new UnauthorizedAccessException("This attachment was not granted to the handler.");
        await using var stream = File.OpenRead(Path.Combine(files, Workspace.Safe(id)));
        stream.Position = Math.Clamp(args.GetInt32("offset"), 0, stream.Length);
        var start = stream.Position;
        var content = new byte[(int)Math.Min(256 * 1024, stream.Length - start)];
        await stream.ReadExactlyAsync(content, ct);
        return new JsonObject { ["base64"] = Convert.ToBase64String(content), ["offset"] = start, ["total"] = stream.Length,
            ["nextOffset"] = stream.Position < stream.Length ? JsonValue.Create(stream.Position) : null };
    }

    private async Task<JsonNode?> InvokeHarness(PluginPackage package, JsonObject ctx, string op, JsonObject args,
        HashSet<string> grantedFiles, CancellationToken ct)
    {
        Require(package, op == "generate" ? "model" :
            op is "getSessionInfo" or "readSession" or "readChat" or "listRooms" or "readRoom" or "listChats" or "listPresets" or "getPreset" or "getWorldDate" ? "harness.read" : "harness.write");
        if (op == "getSessionInfo")
        {
            if (args.Count != 0) throw new ArgumentException("This API reads only the current session.");
            return JsonValues.Clone(ctx[SessionInfoKey]);
        }
        if (op == "send" && args.GetArray("attachments").Any(item => !grantedFiles.Contains(item.GetString("id"))))
            throw new UnauthorizedAccessException("A sent attachment was not granted to this handler.");
        return await harness(package, ctx, op, args, ct);
    }

    private JsonObject Database(string plugin, JsonObject context, string operation, JsonObject args)
    {
        var scope = args.GetString("scope", "session");
        using var db = new MemoryDb(ScopedDatabase("data", plugin, context, scope));
        var method = operation switch
        {
            "get" => "db_read", "put" => "db_write", "patch" => "db_patch", "delete" => "db_delete",
            "list" => "db_list", "search" => "db_search", _ => throw new ArgumentException("Unknown database operation.")
        };
        if (args.GetString("content").Length > 256 * 1024 || args.GetString("new_string").Length > 256 * 1024)
            throw new ArgumentException("Plugin database entry is too large.");
        if (operation == "get" && db.Get(args.GetString("key")) is null) return new() { ["missing"] = true };
        if (operation != "search") return db.Call(method, args);
        var query = (JsonObject)args.DeepClone();
        query["scope"] = args.GetString("match", "all");
        return db.Call(method, query);
    }

    private static readonly string[] DatabaseScopes = ["session", "chat", "room", "preset"];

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
                ? " To test a card with chat or room data, pass the Action fixture to plugin_card_preview. To test the installed Action, invoke it from its real entry point."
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

    private async Task<JsonObject> Http(PluginPackage plugin, JsonObject args, CancellationToken ct)
    {
        if (!PluginPackage.TryHttp(args.GetString("url"), out var url) ||
            !plugin.Manifest.GetArray("network").Any(origin => JsonValues.GetText(origin) == url.GetLeftPart(UriPartial.Authority)))
            throw new UnauthorizedAccessException("This HTTP(S) origin is not declared in the plugin manifest.");
        var method = args.GetString("method", "GET").ToUpperInvariant();
        if (method is not ("GET" or "HEAD" or "POST" or "PUT" or "PATCH" or "DELETE") || args.GetString("body").Length > 256 * 1024)
            throw new ArgumentException("Unsupported HTTP request.");
        var request = (JsonObject)args.DeepClone();
        request["method"] = method;
        request["url"] = url.AbsoluteUri;
        request["timeout_ms"] = Math.Clamp(args.GetInt32("timeout_ms", 15000), 1000, 30000);
        return await port.CallHost("plugin_http", request, ct);
    }
}
