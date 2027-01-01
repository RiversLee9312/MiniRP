using System.Text.Json.Nodes;

namespace MiniRP.Core;

// An import binds one exported Type Identifier. Its fields, base types and aliases are
// resolved against the declaring Skill, never against the importing Skill.
internal sealed class SkillTypeScope
{
    internal sealed record Binding(SkillTypeScope Owner, JsonObject Declaration);

    private readonly Dictionary<TypeIdentifier, Binding> exports = new();
    private readonly Dictionary<TypeIdentifier, JsonObject> imports = new();
    private readonly Dictionary<TypeIdentifier, Binding> resolved = new();
    private readonly Func<TypeIdentifier, JsonObject, SkillTypeScope?> resolve;
    internal bool IsSdk { get; }

    internal SkillTypeScope(JsonObject[] exported, JsonObject[] imported, Func<TypeIdentifier, JsonObject, SkillTypeScope?> resolve,
        bool sdk = false)
    {
        this.resolve = resolve;
        IsSdk = sdk;
        foreach (var row in exported)
        {
            var id = TypeIdentifier.Parse(row.GetString("id"));
            if (!exports.TryAdd(id, new(this, row))) throw new InvalidDataException("Duplicate type " + id);
        }
        foreach (var row in imported)
        {
            var id = TypeIdentifier.Parse(row.GetString("id"));
            if (exports.ContainsKey(id) || !imports.TryAdd(id, row))
                throw new InvalidDataException("Duplicate type " + id);
        }
    }

    internal Binding? FindExport(TypeIdentifier id) => exports.GetValueOrDefault(id);

    internal Binding? Find(TypeIdentifier id)
    {
        if (exports.TryGetValue(id, out var declared) || resolved.TryGetValue(id, out declared)) return declared;
        if (!imports.TryGetValue(id, out var entry)) return null;
        var binding = resolve(id, entry)?.FindExport(id)
            ?? throw new InvalidDataException($"Unknown imported type '{id}'.");
        resolved.Add(id, binding);
        return binding;
    }

    internal void ValidateImports()
    {
        foreach (var id in imports.Keys) _ = Find(id);
    }

    // Keep the cache local to one package compilation. The SDK import graph
    // contains cycles, so load only the Skills actually referenced by a shape.
    internal static Func<TypeIdentifier, SkillTypeScope?> SdkResolver(string environment = "plugin")
    {
        var scopes = new Dictionary<string, SkillTypeScope>(StringComparer.Ordinal);
        SkillTypeScope? Get(TypeIdentifier id)
        {
            if (id.Package is not ("minirp.api" or "minirp.base")) return null;
            if (!scopes.TryGetValue(id.Skill, out var scope))
            {
                var (exported, imported) = SkillTypeCatalog.For(id.Skill, environment);
                scopes[id.Skill] = scope = new(exported, imported, (target, _) => Get(target), sdk: true);
            }
            return scope.FindExport(id) is not null ? scope : null;
        }
        return Get;
    }
}
