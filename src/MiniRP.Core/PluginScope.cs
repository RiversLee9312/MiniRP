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
        internal void Recheck()
        {
            if (!runtime.IsCurrent(invocation.Package) || !runtime.CanDispatchQueuedEvent(invocation))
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
            RecheckAdmissions();
            RevokeScopedCommands(package, scope);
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

    private const string PermissionPolicy = "host/denied-permissions";

    private PluginPackage ReadPolicy(PluginPackage package)
    {
        if (!File.Exists(SettingsPath(package))) return package;
        using var db = SettingsDb(package);
        var denied = JsonNode.Parse(db.Get(PermissionPolicy) ?? "[]")?.AsArray()
            .Select(value => JsonValues.GetText(value)).ToArray() ?? [];
        return package with { Enabled = db.Get("host/enabled") != "false", DeniedPermissions = denied };
    }

    public void SetPermission(string id, string permission, bool allowed)
    {
        lock (PackageGate)
        {
            var package = Installed(id);
            if (package.BuiltIn || !package.DeclaresPermission(permission))
                throw new InvalidOperationException("Choose a declared permission on an installed third-party plugin.");
            if (package.Has(permission) == allowed) return;
            var denied = package.DeniedPermissions.ToHashSet(StringComparer.Ordinal);
            if (allowed) denied.Remove(permission);
            else denied.Add(permission);
            var blocked = denied.Order(StringComparer.Ordinal).ToArray();
            using (var db = SettingsDb(package))
                db.WriteInternal((PermissionPolicy, JsonValues.Serialize(new JsonArray(blocked.Select(value =>
                    (JsonNode?)JsonValue.Create(value)).ToArray()))));
            var updated = package with { DeniedPermissions = blocked, Generation = JsonValues.NewId() };
            SetPackages(catalog.Current.Select(item => item.Id == id ? updated : item).ToArray());
        }
    }

    private bool Available(PluginPackage package, string preset)
    {
        if (!package.Enabled || !Scope(package).Allows(preset)) return false;
        if (!package.Manifest.ContainsKey("dependencies")) return true;
        var packages = catalog.Current;
        var visited = new HashSet<string>(StringComparer.Ordinal);
        bool Ready(PluginPackage current)
        {
            if (!visited.Add(current.PackageName)) return true;
            foreach (var node in current.Manifest.GetArray("dependencies"))
            {
                var name = JsonValues.GetText(node);
                if (name == "minirp.api") continue;
                var peer = packages.SingleOrDefault(p => p.PackageName == name);
                if (peer is null || !peer.Enabled || !Scope(peer).Allows(preset) || !MatchesTypes(current, peer) || !Ready(peer)) return false;
            }
            return true;
        }
        return Ready(package);
    }

    private static bool MatchesTypes(PluginPackage consumer, PluginPackage peer)
    {
        foreach (var pin in consumer.SkillTypeImports)
        {
            if (pin.Id.Package != peer.PackageName) continue;
            if (!pin.Matches(peer) || PluginSkillExports.Find(peer, pin.Id.Skill) is not { } skill ||
                !PluginRpc.AllowsPlugin(skill.GetObject("access"), consumer, peer)) return false;
        }
        return true;
    }

    // A dependency can leave the preset while its consumer is queued or running.
    // Once revoked, that admission stays revoked even if the grant returns.
    private void RecheckAdmissions()
    {
        foreach (var lease in activeInvocations) lease.Recheck();
        foreach (var (_, grant) in queuedMutations)
        {
            var package = catalog.Current.FirstOrDefault(item => item.Generation == grant.Generation);
            if (package is null || !Available(package, grant.Origin) || !Available(package, grant.Target))
                grant.Revoked = true;
        }
    }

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
            if (commandReceipts.Values.Count(r => r.Generation == package.Generation && r.Pending) >= 256)
                throw new InvalidOperationException("Too many pending workspace commands.");
            var request = WorkspaceIds.Require(command.GetString("request"));
            var receipt = new CommandReceipt(request, package, origin, target);
            SaveCommand(receipt);
            commandReceipts.Add(request, receipt);
            receiptCommands.Add(command, receipt);
            queuedMutations.Add(command, new(package.Generation, origin, target));
            try { queue.Enqueue(command); }
            catch
            {
                queuedMutations.Remove(command);
                receiptCommands.Remove(command);
                commandReceipts.Remove(request);
                using var db = SettingsDb(package);
                db.WriteInternal((ReceiptKey(request), null));
                throw;
            }
            receipt.Flow.Emit(receipt.Value(), null);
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
