using System.Text.Json.Nodes;

namespace MiniRP.Core;

internal sealed partial class PluginRuntime : IAsyncDisposable
{
    private readonly string root;
    private readonly string files;
    private readonly HostPort port;
    private readonly Action<JsonObject> emit;
    private readonly Func<PluginPackage, JsonObject, string, JsonObject, CancellationToken, Task<JsonNode?>> harness;
    private readonly Action<JsonObject>? stateChanged;
    private readonly bool preview;
    private readonly string mediaFiles;
    private readonly CancellationTokenSource stop = new();
    private object PackageGate => catalog.Gate;
    private readonly PackageCatalog catalog;
    private readonly PluginAssetStore assets;
    private readonly ContainerFS storage;
    private readonly AgentHookJournal agentHooks;
    private readonly PluginIsolates isolates;
    internal sealed record Invocation(PluginPackage Package, string Handler, JsonObject Event, JsonObject Environment,
        bool Installation = false, Task<bool>? Committed = null, string? SkillSource = null,
        Func<string, JsonObject, AssetContent?>? OpenSuppliedAsset = null,
        Func<AssetContent, string, CancellationToken, Task<JsonObject>>? PresentAsset = null,
        AgentAssets.ResearchScope? Research = null, AgentToolOutput? Output = null, PluginPackage? AssetOwner = null,
        string? RpcService = null, string[]? RpcChain = null, AgentWorkspace? Workspace = null,
        bool HookDelivery = false,
        Func<StorageSession, JsonNode?, CancellationToken, Task<JsonNode?>>? ReceiveAssets = null, HarnessExecution? Upstream = null)
    {
        internal CancellationToken Admission { get; init; }
        internal bool SkillTool => SkillSource is not null;
        internal HarnessExecution Execution { get; } = HarnessExecution.Plugin(Package);
        internal HarnessExecution Caller { get; } = Upstream ?? HarnessExecution.Host();
    }

    public PluginRuntime(string workspace, HostPort port, Action<JsonObject> emit,
        Func<PluginPackage, JsonObject, string, JsonObject, CancellationToken, Task<JsonNode?>> harness, bool preview = false,
        Action<JsonObject>? stateChanged = null, TimeProvider? clock = null, string? mediaFiles = null)
    {
        root = Path.Combine(workspace, "plugins");
        files = Path.Combine(workspace, "attachments");
        this.mediaFiles = mediaFiles ?? files;
        this.port = port;
        this.emit = emit;
        this.harness = harness;
        this.stateChanged = stateChanged;
        this.preview = preview;
        storage = new ContainerFS(Path.Combine(root, "storage"));
        catalog = new(this);
        agentHooks = new(() => catalog.Current, () => Base.Value, SettingsPath, RequireScope, Available);
        assets = new(root, files, port, clock ?? TimeProvider.System, PackageGate, () => catalog.Current,
            Available, RequireScope, WhileCurrent, RouteAssetChange, GenerateAsset);
        isolates = new(PackageGate, stop.Token, port, emit, IsCurrent, CanDispatchQueuedEvent, Invoke, Fault);
    }

    internal bool HasLegacyPlugins => catalog.LegacyPackages.Length > 0;
    public void Load() => catalog.Load();

    public PluginPackage Install(string source, bool inspect, PluginScope? initialScope = null, JsonObject? environment = null) =>
        catalog.Install(source, inspect, initialScope, environment);

    public void Uninstall(string id) => catalog.Uninstall(id);

    private void SetPackages(PluginPackage[] installed) => catalog.Replace(installed);

    private void RetirePackages(PluginPackage[] former, PluginPackage[] installed)
    {
        foreach (var lease in activeInvocations) lease.RevokeRetired();
        PruneCommandReceipts();
        RetireTopics(installed);
        isolates.Retire(former, installed, assets.Revoke);
    }

    public JsonArray List(string? locale = null) => new(catalog.Current.Select(package => (JsonNode?)Descriptor(package, locale)).ToArray());

    internal Dictionary<string, long> RoomLoadingLimits(string preset, IEnumerable<string> participants)
    {
        var roles = participants.ToHashSet(StringComparer.Ordinal);
        var limits = new Dictionary<string, long>(StringComparer.Ordinal);
        foreach (var package in catalog.Current)
        {
            if (!Available(package, preset)) continue;
            foreach (var (role, maximum) in package.RoomLoadingProgress)
                if (roles.Contains(role)) limits[role] = limits.GetValueOrDefault(role) + maximum;
        }
        return limits;
    }

    public JsonObject Descriptor(PluginPackage package, string? locale = null) => new()
    {
        ["id"] = package.Id, ["name"] = package.LocalizedName(locale),
        ["description"] = package.Localization?.Text(package.Manifest, "description", locale) ?? package.Manifest.GetString("description"),
        ["packageName"] = package.PackageName, ["signer"] = package.Signer, ["groupId"] = package.GroupId, ["presetId"] = package.PresetId,
        ["version"] = package.Manifest.GetString("version"),
        ["builtIn"] = package.BuiltIn, ["enabled"] = package.Enabled, ["generation"] = package.Generation,
        ["scope"] = Scope(package).Describe(),
        ["permissions"] = package.Manifest.GetArray("permissions").DeepClone(),
        ["network"] = package.Manifest.GetArray("network").DeepClone(),
        ["attachments"] = package.LocalizedManifest(locale).GetArray("attachments").DeepClone(),
        ["command"] = Subscription(package, PluginActions.SystemUrl("plugin.command")) is not null ||
            PluginActions.Handler(package.Manifest.GetObject("hooks"), "plugin.command").Length > 0
    };

    public void Publish(string name, JsonObject @event, JsonObject environment, string? only = null, string? exclude = null)
    {
        if (!ExportsLifecycle(name)) return;
        var source = PluginActions.SystemUrl(name);
        if (only is null && environment.GetString("preset") is { Length: > 0 } preset)
        {
            var scope = new JsonObject();
            foreach (var field in new[] { "session", "chat", "room", "participant" })
                if (environment[field] is { } value) scope[field] = value.DeepClone();
            // Host lifecycle notifications disclose occurrence and scope. Agent transcripts and provider data stay private.
            agentHooks.Publish(Base.Value, PluginActions.Parse(source), preset,
                new() { ["name"] = name, ["_scope"] = scope });
        }
        foreach (var package in catalog.Current)
        {
            if ((only is not null && package.Id != only) || package.Id == exclude || !Available(package, environment.GetString("preset"))) continue;
            if (!CanUseHostSkill(package, "hooks")) continue;
            var listener = Subscription(package, source);
            var handler = listener is null ? package.Bind(PluginActions.Handler(package.Manifest.GetObject("hooks"), name)) : "";
            if (listener is null && handler.Length == 0) continue;
            // Context identifiers are available to every handler; transcript payloads require permission.
            var payload = package.Has("harness.read") || name is "plugin.command" or "settings.changed" ? (JsonObject)@event.DeepClone() : new JsonObject();
            payload["name"] = name;
            if (listener is not null)
                QueueListener(package, listener, payload, environment);
            else
                Enqueue(package, handler, payload, environment);
        }
    }

    private void PublishEnabled(PluginPackage package, JsonObject environment)
    {
        var listener = Subscription(package, PluginActions.SystemUrl("plugin.enabled"));
        var handler = package.Bind(PluginActions.Handler(package.Manifest.GetObject("hooks"), "plugin.enabled"));
        if (listener is null && handler.Length == 0) return;
        var scope = Scope(package);
        var preset = environment.GetString("preset");
        var selected = scope.Allows(preset) ? preset : scope.Presets.Order(StringComparer.Ordinal).FirstOrDefault(scope.Allows) ?? "";
        var context = selected == preset && scope.Allows(preset)
            ? (JsonObject)environment.DeepClone()
            : new JsonObject { ["preset"] = selected.Length == 0 ? null : JsonValue.Create(selected) };
        var payload = new JsonObject { ["name"] = "plugin.enabled" };
        var queued = listener is not null ? QueueListener(package, listener, payload, context, installation: true) :
            QueueEvent(new(package, handler, payload, context, Installation: true));
        if (!queued)
            Fault(package.Id, "The plugin was installed but its event queue could not accept plugin.enabled.");
    }

    public async Task<JsonArray> ProcessAttachments(JsonArray attachments, JsonObject environment, CancellationToken ct)
    {
        var native = new JsonArray();
        foreach (var attachment in attachments.OfType<JsonObject>())
        {
            var type = attachment.GetString("type");
            if (type.Length == 0)
            {
                native.AddNode(attachment.DeepClone());
                continue;
            }
            var plugin = catalog.Current.FirstOrDefault(package => package.Id == attachment.GetString("plugin")) ??
                throw new InvalidOperationException("Attachment plugin is unavailable.");
            var declaration = plugin.Manifest.GetArray("attachments").FirstOrDefault(item => item.GetString("id") == type);
            if (declaration is null || !declaration.GetArray("mimeTypes").Any(item => Matches(JsonValues.GetText(item), attachment.GetString("mime"))))
                throw new InvalidDataException("Attachment does not match the plugin type.");
            var payload = new JsonObject { ["name"] = "attachment.process", ["attachment"] = attachment.DeepClone() };
            if (await Invoke(new(plugin, plugin.Bind(declaration.GetString("handler")), payload, environment), ct) is not JsonObject result ||
                result.GetString("text") is not { Length: > 0 } text || text.Length > 64000)
                throw new InvalidDataException("Plugin attachment must return up to 64,000 characters of text.");
            var processed = (JsonObject)attachment.DeepClone();
            processed["text"] = text;
            if (plugin.UsesActions && declaration.GetString("thumbnail") is { Length: > 0 } thumbnail)
            {
                processed["thumbnail_url"] = AssetUrl(plugin, thumbnail) + "?attachment=" + Workspace.Safe(attachment.GetString("id"));
            }
            native.AddNode(processed);
        }
        return native;
    }

    private static bool Matches(string pattern, string mime) => pattern == mime || pattern == "*/*" ||
        (pattern.EndsWith("/*", StringComparison.Ordinal) && mime.StartsWith(pattern[..^1], StringComparison.Ordinal));

    private void Enqueue(PluginPackage package, string handler, JsonObject @event, JsonObject environment)
    {
        if (handler.Length > 0)
            EnqueueRoute(package, handler, (JsonObject)@event.DeepClone(), (JsonObject)environment.DeepClone());
    }

    private bool EnqueueRoute(PluginPackage package, string handler, JsonObject @event, JsonObject environment,
        Task<bool>? committed = null, PluginPackage? assetOwner = null) =>
        QueueEvent(new(package, handler, @event, environment, Committed: committed, AssetOwner: assetOwner));

    // Admission and lease registration share the same lock as scope and package changes.
    // Keep the lease through commit, queue wait and dispatch so reauthorization cannot
    // resurrect data accepted under a revoked grant.
    private bool QueueEvent(Invocation invocation)
    {
        lock (PackageGate)
        {
            if (!CanDispatchQueuedEvent(invocation) || isolates.For(invocation.Package) is not { } loop) return false;
            var cancellation = CancellationTokenSource.CreateLinkedTokenSource(loop.Token);
            var pending = new PluginIsolates.PendingEvent(invocation with { Admission = cancellation.Token },
                cancellation, RegisterInvocation(invocation, cancellation));
            if (loop.Queue.Writer.TryWrite(pending)) return true;
            pending.Dispose();
            return false;
        }
    }

    private bool CanDispatchQueuedEvent(Invocation invocation)
    {
        var preset = invocation.Environment.GetString("preset");
        return (invocation.Installation || Scope(invocation.Package).Allows(preset)) &&
            (invocation.AssetOwner is not { } owner || IsCurrent(owner) && Available(owner, preset));
    }

    private async Task<JsonNode?> Invoke(Invocation invocation, CancellationToken ct)
    {
        await foreach (var result in RunScript(invocation, binary: false, ct)) return result.Value;
        return null;
    }

    public Task<JsonNode?> InvokeBaseHook(string hook, JsonObject payload, JsonObject environment, CancellationToken ct)
    {
        var package = Base.Value;
        payload["name"] = hook;
        return Invoke(new(package, package.Bind(PluginActions.Handler(package.Manifest.GetObject("hooks"), hook)), payload, environment), ct);
    }

    private void RequireInvocation(Invocation invocation)
    {
        // CancelAsync marks the original token immediately, before linked callbacks run.
        invocation.Admission.ThrowIfCancellationRequested();
        if (invocation.Event.GetString("name") == "skill.tool" && !invocation.SkillTool)
            throw new UnauthorizedAccessException("Only the agent runtime can issue a skill.tool event.");
        var preset = invocation.Environment.GetString("preset");
        if (invocation.Installation) RequireCurrent(invocation.Package);
        else RequireScope(invocation.Package, preset);
        if (invocation.AssetOwner is { } source) RequireScope(source, preset);
    }

    public JsonObject OpenUrl(string value, JsonObject environment, string sender = "", bool platform = false)
    {
        if (!PluginPackage.IsInteractionUrl(value) || !Uri.TryCreate(value, UriKind.Absolute, out var uri))
            throw new ArgumentException("Invalid URL Interaction address.");
        if (uri.Host == "app")
        {
            if (!platform || uri.AbsolutePath is not ("/language" or "/providers" or "/models" or "/plugins") || uri.Query.Length > 0)
                throw new UnauthorizedAccessException("This app URL is unavailable.");
            return OpenAppAction(new(AppActions, "hooks", uri.AbsolutePath[1..]), platform);
        }
        else if (uri.Host == "plugins")
        {
            var parts = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length != 2) throw new ArgumentException("Expected plugin and route.");
            var plugin = catalog.Current.FirstOrDefault(item => item.Id == parts[0]) ??
                throw new ArgumentException("Target plugin is unavailable.");
            var handler = plugin.Manifest.GetObject("routes").GetString(parts[1]);
            if (handler.Length == 0) throw new ArgumentException("Target plugin does not declare this route.");
            return InvokeAction(plugin, handler, new() { ["name"] = "url.open", ["url"] = value, ["sender"] = sender, ["route"] = parts[1] },
                (JsonObject)environment.DeepClone());
        }
        throw new ArgumentException("Unknown URL Interaction host.");
    }

    private static void Require(PluginPackage package, string permission)
    {
        if (!package.Has(permission)) throw new UnauthorizedAccessException("Plugin permission is required: " + permission);
    }

    private void Fault(string id, string message) => Fault(id, message, upgrade: false);

    private void Fault(string id, string message, bool upgrade) => emit(new()
    {
        ["kind"] = "plugin_error", ["plugin"] = id, ["message"] = message, ["upgrade_required"] = upgrade
    });

    public async ValueTask DisposeAsync()
    {
        stop.Cancel();
        RetireTopics([]);
        try { await isolates.Stop(); }
        finally
        {
            storage.Dispose();
            await assets.DisposeAsync();
            stop.Dispose();
        }
    }
}
