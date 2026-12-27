using System.Text.Json.Nodes;

namespace MiniRP.Core;

internal sealed partial class PluginRuntime
{
    private readonly Dictionary<(string Generation, string Preset, string Url), FlowTopic> topics = new();

    private FlowTopic Topic(PluginPackage owner, string preset, string url)
    {
        lock (PackageGate)
        {
            RequireScope(owner, preset);
            var key = (owner.Generation, preset, url);
            if (!topics.TryGetValue(key, out var topic)) topics.Add(key, topic = new());
            return topic;
        }
    }

    private void RetireTopics(PluginPackage[] installed)
    {
        lock (PackageGate)
        {
            foreach (var (key, topic) in topics)
            {
                if (installed.Any(p => p.Generation == key.Generation && Available(p, key.Preset))) continue;
                topics.Remove(key);
                topic.Retire();
            }
        }
    }

    private FlowSession.Binding PluginFlow(Invocation invocation, string url)
    {
        var preset = invocation.Environment.GetString("preset");
        if (url.StartsWith("minirp://assets/", StringComparison.Ordinal))
            return BindAssetFlow(url, preset, () =>
            {
                RequireInvocation(invocation);
                RequireHostSkill(invocation.Package, "assets.watch", invocation.SkillSource);
                return assets.ResolveAssetDeclaration(url, invocation.Package, preset);
            }, durable: false);
        var address = PluginActions.Parse(url);
        if (!preview && address.Package == AppActions && ExportsLifecycle(address.Url))
        {
            void Authorize()
            {
                RequireInvocation(invocation);
                RequireHostHook(invocation.Package, "hooks", address.Url);
            }
            Authorize();
            return new(Topic(invocation.Package, preset, address.Url), _ => Authorize(), _ => Authorize());
        }
        var owner = catalog.Current.FirstOrDefault(p => p.PackageName == address.Package);
        if (preview || owner is null || PluginSkillExports.Hook(owner, address) is not { } skill ||
            !PluginRpc.AllowsPlugin(skill.GetObject("access"), invocation.Package, owner))
            throw new UnauthorizedAccessException("Flow unavailable.");
        return new(Topic(owner, preset, address.Url), asset =>
        {
            RequireScope(owner, preset);
            RequireInvocation(invocation);
            if (asset is not null && !PluginAssetStore.CanReadAsset(owner, asset, invocation.Package))
                throw new UnauthorizedAccessException("This flow requires a readable Asset.");
        });
    }

    private FlowSession.Binding PluginLibraryFlow(Invocation invocation, string url) =>
        BindAssetFlow(url, invocation.Environment.GetString("preset"), () =>
        {
            RequireInvocation(invocation);
            RequireHostSkill(invocation.Package, "Library.watch", invocation.SkillSource);
            return assets.ResolveAssetDeclaration(url, invocation.Package, invocation.Environment.GetString("preset"));
        }, durable: false, library: true);

    private FlowSession.Binding AgentFlow(PluginPackage owner, string preset, string agent, string serviceUrl, string url,
        AgentAssets? assets)
    {
        if (preview || PluginSkillExports.Hook(owner, PluginActions.Parse(url)) is not { } skill ||
            skill.GetString("service") != serviceUrl || !PluginRpc.AllowsAgent(skill.GetObject("access"), agent, owner, HarnessExecution.AgentGroup))
            throw new UnauthorizedAccessException("Flow unavailable.");
        return new(Topic(owner, preset, url), asset =>
        {
            RequireScope(owner, preset);
            if (!PluginRpc.AllowsAgent(skill.GetObject("access"), agent, owner, HarnessExecution.AgentGroup))
                throw new UnauthorizedAccessException("Flow unavailable.");
            if (asset is not null && assets?.CanObserve(AssetUrl(owner, asset.Id)) != true)
                throw new UnauthorizedAccessException("This flow requires a readable Asset.");
        }, Durable: FlowOrigin.For(owner, PluginActions.Parse(url)));
    }

    private int PublishHook(PluginPackage owner, PluginActions.Address address, JsonObject environment,
        JsonObject payload, PluginAsset? asset = null, string? revision = null)
    {
        var preset = environment.GetString("preset");
        var depth = environment.GetInt32("_hook_depth");
        if (depth >= 8) throw new InvalidOperationException("Too many nested Hook notifications.");
        var skill = PluginSkillExports.Hook(owner, address) ?? throw new UnauthorizedAccessException("Only a Skill can publish a Hook.");
        var spec = PluginSkillExports.HookSpec(owner.Manifest, address.Id) ?? throw new UnauthorizedAccessException("The Hook is unavailable.");
        var data = payload.ContainsKey("data") ? payload["data"] : payload;
        ToolArguments.ValidateResult(data, PluginRpc.HookData(spec));
        var topic = Topic(owner, preset, address.Url);
        var deliveries = new List<Invocation>();
        foreach (var target in catalog.Current)
        {
            if (!Available(target, preset) ||
                target != owner && !PluginRpc.AllowsPlugin(skill.GetObject("access"), target, owner) ||
                asset is not null && !PluginAssetStore.CanReadAsset(owner, asset, target)) continue;

            if (Subscription(target, address.Url) is { } listener &&
                PrepareListener(target, listener, data, environment, owner) is { } delivery)
                deliveries.Add(delivery);
        }

        var count = 0;
        TaskCompletionSource<bool>? committed = null;
        if (deliveries.Count != 0)
        {
            var deliveryGate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            committed = deliveryGate;
            try
            {
                lock (PackageGate)
                {
                    var active = new List<Invocation>();
                    var required = new Dictionary<PluginIsolates.EventLoop, int>();
                    foreach (var delivery in deliveries)
                    {
                        if (!CanDispatchQueuedEvent(delivery) || isolates.For(delivery.Package) is not { } loop)
                            continue;
                        active.Add(delivery);
                        required[loop] = required.GetValueOrDefault(loop) + 1;
                    }
                    // Reserve every static listener before any business effect.
                    // A full queue must reject the publish before retry could duplicate it.
                    foreach (var (loop, countForLoop) in required)
                        if (!loop.HasCapacity(countForLoop))
                            throw new InvalidOperationException("The plugin event queue is full.");
                    foreach (var delivery in active)
                    {
                        if (!QueueEvent(delivery with { Committed = deliveryGate.Task }))
                            throw new InvalidOperationException("The plugin event queue is full.");
                        count++;
                    }
                }
            }
            catch
            {
                deliveryGate.TrySetResult(false);
                throw;
            }
        }

        try
        {
            if (FlowOrigin.For(owner, address) is { } origin)
            {
                try { agentHooks.Publish(owner, address, preset, payload, origin, revision); }
                catch (Exception error) when (error is IOException or InvalidOperationException or UnauthorizedAccessException)
                {
                    Fault(owner.Id, "The Agent notification could not be saved.");
                }
            }

            topic.Emit(data, asset, revision);
            committed?.TrySetResult(true);
        }
        catch
        {
            committed?.TrySetResult(false);
            throw;
        }
        return count;
    }

    private static JsonObject? Subscription(PluginPackage target, string url) => target.Manifest
        .GetObject("actions").GetObject("subscriptions")
        .FirstOrDefault(pair => PluginActions.Parse(pair.Key).Url == url).Value as JsonObject;

    private Invocation? PrepareListener(PluginPackage target, JsonObject listener, JsonNode? data, JsonObject environment,
        PluginPackage? owner = null, bool installation = false)
    {
        var service = PluginRpc.Parse(listener.GetString("service")).Service;
        var method = listener.GetString("method");
        var parameters = target.Manifest.GetObject("actions").GetObject("services").GetObject(service)
            .GetObject("methods").GetObject(method).GetObject("parameters");
        var input = data as JsonObject ?? new JsonObject { ["value"] = data?.DeepClone() };
        try
        {
            if (owner is null)
            {
                // Lifecycle events can include extra fields. Identify the variant before projecting.
                var fields = ToolArguments.SelectObject(input, parameters).GetObject("properties");
                input = new JsonObject(input.Where(pair => fields.ContainsKey(pair.Key))
                    .Select(pair => new KeyValuePair<string, JsonNode?>(pair.Key, pair.Value?.DeepClone())));
            }
            ToolArguments.Validate(input, parameters);
        }
        catch (Exception error) when (error is InvalidOperationException or ArgumentException)
        {
            Fault(target.Id, "The Hook payload did not match the listener Action.");
            return null;
        }
        var context = (JsonObject)environment.DeepClone();
        context["_hook_depth"] = context.GetInt32("_hook_depth") + 1;
        var evt = new JsonObject { ["name"] = "actions.call", ["arguments"] = input.DeepClone() };
        // Never wait on another plugin's queue or observe its return value.
        return new(target, method, evt, context, Installation: installation,
            AssetOwner: owner, RpcService: service, HookDelivery: true,
            Upstream: owner is not null && HarnessExecution.Current is { Kind: "plugin" } publisher &&
                publisher.Subject == PrincipalAccess.Plugin(owner).Subject ? publisher : null);
    }

    private bool QueueListener(PluginPackage target, JsonObject listener, JsonNode? data, JsonObject environment,
        PluginPackage? owner = null, bool installation = false) =>
        PrepareListener(target, listener, data, environment, owner, installation) is { } delivery &&
        QueueEvent(delivery);
}
