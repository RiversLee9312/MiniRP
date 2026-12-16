using System.Collections.Concurrent;
using System.Collections.Frozen;
using System.Text.Json.Nodes;

namespace MiniRP.Core;

internal sealed record PluginScope(string Mode, FrozenSet<string> Presets)
{
    public static PluginScope Global { get; } = new("global", FrozenSet<string>.Empty);
    internal static PluginScope Include(string preset) =>
        new("include", new[] { WorkspaceIds.Require(preset) }.ToFrozenSet(StringComparer.Ordinal));

    public bool Allows(string preset) => Mode switch
    {
        "include" => Presets.Contains(preset),
        // A missing or noncanonical preset cannot establish that it is outside the exclusion set.
        "exclude" => WorkspaceIds.IsValid(preset) && !Presets.Contains(preset),
        "global" => true,
        _ => false
    };

    public JsonObject Describe() => new()
    {
        ["mode"] = Mode,
        ["presets"] = new JsonArray(Presets.Order(StringComparer.Ordinal).Select(id => (JsonNode?)JsonValue.Create(id)).ToArray())
    };

    public static PluginScope Parse(JsonObject value) => value.GetString("mode") switch
    {
        "global" => Global,
        "include" or "exclude" when value["presets"] is JsonArray presets =>
            new(value.GetString("mode"), presets.Select(item => WorkspaceIds.Require(JsonValues.GetText(item)))
                .ToFrozenSet(StringComparer.Ordinal)),
        _ => throw new ArgumentException("Choose a plugin scope.")
    };
}

internal sealed partial class PluginRuntime
{
    private readonly ConcurrentDictionary<string, PluginScope> scopes = new(StringComparer.Ordinal);

    public PluginScope Scope(PluginPackage package) => package.BuiltIn ? PluginScope.Global :
        scopes.GetOrAdd(package.StorageKey, _ =>
        {
            if (!File.Exists(SettingsPath(package))) return PluginScope.Global;
            using var db = SettingsDb(package);
            return db.Get("host/scope") is { } value ? PluginScope.Parse(JsonValues.ParseObject(value)) : PluginScope.Global;
        });

    // Package retirement already stops its isolate. Scope changes are narrower:
    // revoke only executions whose preset is no longer in scope, including RPC consumers.
    private readonly HashSet<InvocationLease> activeInvocations = [];

    private sealed class InvocationLease(PluginRuntime runtime, Invocation invocation,
        CancellationTokenSource cancellation) : IDisposable
    {
        internal void RevokeRetired()
        {
            if (!runtime.IsCurrent(invocation.Package) ||
                invocation.AssetOwner is { } owner && !runtime.IsCurrent(owner))
                _ = cancellation.CancelAsync();
        }

        internal void RevokeOutside(PluginPackage package, PluginScope scope)
        {
            if (invocation.Package.Generation != package.Generation &&
                invocation.AssetOwner?.Generation != package.Generation) return;
            if (!scope.Allows(invocation.Environment.GetString("preset")))
                _ = cancellation.CancelAsync();
        }

        public void Dispose()
        {
            lock (runtime.PackageGate) runtime.activeInvocations.Remove(this);
        }
    }

    private IDisposable TrackInvocation(Invocation invocation, CancellationTokenSource cancellation)
    {
        lock (PackageGate)
        {
            RequireInvocation(invocation);
            return RegisterInvocation(invocation, cancellation);
        }
    }

    private IDisposable RegisterInvocation(Invocation invocation, CancellationTokenSource cancellation)
    {
        var lease = new InvocationLease(this, invocation, cancellation);
        activeInvocations.Add(lease);
        return lease;
    }

    public void SetScope(string id, PluginScope scope)
    {
        lock (PackageGate)
        {
            var package = Installed(id);
            SaveScope(package, scope);
            foreach (var lease in activeInvocations) lease.RevokeOutside(package, scope);
            foreach (var (_, grant) in queuedMutations)
                if (grant.Generation == package.Generation &&
                    (!scope.Allows(grant.Origin) || !scope.Allows(grant.Target)))
                    grant.Revoked = true;
            foreach (var receipt in commandReceipts.Values)
                if (receipt.Generation == package.Generation &&
                    (!scope.Allows(receipt.Origin) || !scope.Allows(receipt.Target)))
                    RevokeCommandReceipt(receipt);
            foreach (var key in commandUpdates.Keys.Where(key => key.Generation == package.Generation).ToArray())
            {
                commandUpdates[key].Source.Binding.Topic.Retire();
                commandUpdates.Remove(key);
            }
            PruneCommandReceipts();
            RetireTopics(catalog.Current);
        }
    }

    public void SetEnabled(string id, bool enabled, JsonObject environment)
    {
        lock (PackageGate)
        {
            var package = Installed(id);
            if (package.BuiltIn) throw new InvalidOperationException("Built-in plugins are always enabled.");
            if (package.Enabled == enabled) return;
            using (var db = SettingsDb(package))
                agentHooks.SavePolicy(package, db, "host/enabled", enabled ? "true" : "false", enabled ? Scope(package) : null);
            var updated = package with { Enabled = enabled, Generation = JsonValues.NewId() };
            SetPackages(catalog.Current.Select(item => item.Id == id ? updated : item).ToArray());
            if (enabled) PublishEnabled(updated, environment);
        }
    }

    private bool ReadEnabled(PluginPackage package)
    {
        if (!File.Exists(SettingsPath(package))) return true;
        using var db = SettingsDb(package);
        return db.Get("host/enabled") != "false";
    }

    private bool Available(PluginPackage package, string preset) => package.Enabled && Scope(package).Allows(preset);

    private void SaveScope(PluginPackage package, PluginScope scope)
    {
        if (package.BuiltIn) throw new InvalidOperationException("Built-in plugins always run globally.");
        using var db = SettingsDb(package);
        agentHooks.SavePolicy(package, db, "host/scope", JsonValues.Serialize(scope.Describe()), scope,
            () => scopes[package.StorageKey] = scope);
    }

    private PluginPackage Installed(string id) => catalog.Current.FirstOrDefault(item => item.Id == id)
        ?? throw new ArgumentException("Unknown plugin.");

    public void RequireScope(string id, string preset) => RequireScope(Installed(id), preset);

    private bool IsCurrent(PluginPackage package) =>
        catalog.Current.Any(item => item.Generation == package.Generation);

    private void RequireCurrent(PluginPackage package)
    {
        if (!IsCurrent(package)) throw new InvalidOperationException("The plugin installation is no longer active.");
    }

    // Bind authorization to the host-created queue entry, never to fields supplied
    // by a client. Dropping a queue on shutdown also drops its outstanding grants.
    private sealed record MutationGrant(string Generation, string Origin, string Target)
    {
        internal bool Revoked { get; set; }
    }
    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<JsonObject, MutationGrant> queuedMutations = new();

    internal void QueueMutation(PluginPackage package, string origin, JsonObject command, WorkspaceCommandQueue queue)
    {
        lock (PackageGate)
        {
            var target = command.GetString("preset");
            RequireScope(package, origin);
            RequireScope(package, target);
            PruneCommandReceipts();
            if (commandReceipts.Values.Count(r => r.Generation == package.Generation && r.CompletedAt == 0) >= 256)
                throw new InvalidOperationException("Too many pending workspace commands.");
            var request = WorkspaceIds.Require(command.GetString("request"));
            var receipt = new CommandReceipt(request, package.Generation, origin, target);
            commandReceipts.Add(request, receipt);
            receiptCommands.Add(command, receipt);
            queuedMutations.Add(command, new(package.Generation, origin, target));
            try { queue.Enqueue(command); }
            catch
            {
                queuedMutations.Remove(command);
                receiptCommands.Remove(command);
                commandReceipts.Remove(request);
                throw;
            }
            PublishCommands(package.Generation, origin);
        }
    }

    internal void RequireMutation(JsonObject command)
    {
        lock (PackageGate)
        {
            if (!queuedMutations.TryGetValue(command, out var grant))
                throw new UnauthorizedAccessException("Missing workspace authorization.");
            queuedMutations.Remove(command);
            var package = Installed(command.GetString("_plugin"));
            if (package.Generation != grant.Generation)
                throw new InvalidOperationException("The queued operation belongs to an earlier plugin installation.");
            if (grant.Revoked || grant.Target != command.GetString("preset"))
                throw new UnauthorizedAccessException("The queued operation lost its preset authorization.");
            RequireScope(package, grant.Origin);
            RequireScope(package, grant.Target);
        }
    }

    public void RequireScope(PluginPackage package, string preset)
    {
        RequireCurrent(package);
        if (!Available(package, preset)) throw new UnauthorizedAccessException("The plugin is unavailable in this preset.");
    }

    public T WhileCurrent<T>(PluginPackage package, string preset, Func<T> operation)
    {
        lock (PackageGate)
        {
            RequireScope(package, preset);
            return operation();
        }
    }
}
