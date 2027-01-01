using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace MiniRP.Core;

internal sealed partial class LibraryDb
{
    internal LibraryDb ConfigurePolicy(LibraryPolicy policy, string role)
    {
        ArgumentNullException.ThrowIfNull(policy);
        var checkedRole = LibraryPolicy.RequireRole(role);
        if (this.policy is not null)
        {
            if (!ReferenceEquals(this.policy, policy) || policyRole != checkedRole)
                throw new InvalidOperationException("A different managed Library policy is already attached.");
            return this;
        }
        if (transaction is not null)
            throw new InvalidOperationException("Attach the managed Library policy before starting a transaction.");
        this.policy = policy;
        policyRole = checkedRole;
        return this;
    }

    private LibraryStorePolicy? PolicyStore(string store) =>
        policy is null ? null : policy.Stores.GetValueOrDefault(store);

    private LibraryStorePolicy RequirePolicyAccess(string store, bool write)
    {
        var storePolicy = PolicyStore(store);
        if (storePolicy is null || !storePolicy.AllowsRead(policyRole!))
            throw new UnauthorizedAccessException("This managed Library store is unavailable.");
        if (write && !storePolicy.AllowsWrite(policyRole!))
            throw new UnauthorizedAccessException("This managed store is read-only.");
        return storePolicy;
    }

    private bool PolicyAllowsFieldRead(string store, string field)
    {
        if (policy is null) return true;
        var storePolicy = PolicyStore(store);
        return storePolicy is not null && storePolicy.AllowsRead(policyRole!) &&
            storePolicy.ShowsField(field, policyRole!);
    }

    // A schema is a role-specific view, just like rows and indexes. Never
    // forward raw policy objects, hidden names or key-specific validation rules.
    private static void ProjectManagedFields(JsonObject spec, LibraryStorePolicy managed, string role)
    {
        bool Visible(string name) => managed.ShowsField(TopField(name), role);
        var key = spec.GetString("keyPath");
        if (key.Length > 0 && !Visible(key)) spec.Remove("keyPath");
        var fields = spec.GetObject("fields");
        foreach (var (name, _) in fields.ToArray())
            if (!Visible(name)) fields.Remove(name);
        var required = managed.Schema.GetArray("required").Select(node => JsonValues.GetText(node)).ToHashSet(StringComparer.Ordinal);
        foreach (var (name, property) in managed.Schema.GetObject("properties"))
        {
            if (!Visible(name) || fields.ContainsKey(name)) continue;
            var type = property.GetString("type");
            fields[name] = new JsonObject
            {
                ["type"] = type is "string" or "number" or "integer" or "array" or "boolean" or "object" ? type : "json",
                ["optional"] = !required.Contains(name) && name != key, ["unique"] = name == key
            };
        }
        if (fields.Count != 0 && !spec.ContainsKey("fields")) spec.Add("fields", fields);
    }

    private static string TopField(string path) => path.Split('.', 2)[0];

    private void RequireKeyPathReadable(string store, string keyPath)
    {
        if (policy is null || keyPath.Length == 0) return;
        if (!PolicyAllowsFieldRead(store, TopField(keyPath)))
            throw new UnauthorizedAccessException("The store key is not readable for this managed Library role.");
    }

    private void RequireIndexKeyReadable(string store, string index)
    {
        if (policy is null) return;
        var row = db.Query("SELECT options FROM indexes WHERE store=? AND name=?", store, index).SingleOrDefault();
        var storePolicy = PolicyStore(store);
        if (row is null || storePolicy is null || !storePolicy.AllowsRead(policyRole!))
            throw new UnauthorizedAccessException("This managed Library index is unavailable.");
        var keyPath = JsonValues.ParseObject(row["options"]).GetString("keyPath");
        if (!storePolicy.ShowsField(TopField(keyPath), policyRole!))
            throw new UnauthorizedAccessException("This managed Library index is unavailable.");
    }

    private void RequireInlineKeyReadable(string store)
    {
        if (policy is null) return;
        var row = db.Query("SELECT options FROM stores WHERE name=?", store).SingleOrDefault();
        if (row is not null) RequireKeyPathReadable(store, JsonValues.ParseObject(row["options"]).GetString("keyPath"));
    }

    private JsonNode? MaskValue(string store, JsonNode? value)
    {
        if (policy is null || trusted || value is not JsonObject obj) return value;
        var storePolicy = PolicyStore(store);
        if (storePolicy is null || !storePolicy.HidesFields(policyRole!)) return value;
        foreach (var field in obj.Select(pair => pair.Key).ToArray())
            if (!storePolicy.ShowsField(field, policyRole!)) obj.Remove(field);
        return value;
    }

    private JsonNode? ReadStored(string store, string ordered, JsonNode? key, out bool exists)
    {
        if (session is not null)
        {
            var value = key is null ? null : session.Read(store, key);
            exists = value is not null;
            return value;
        }
        var row = db.Query("SELECT value FROM records WHERE store=? AND key=?", store, ordered).SingleOrDefault();
        exists = row is not null;
        return row is null ? null : JsonNode.Parse(row["value"]);
    }

    private void RequireDeletable(LibraryStorePolicy storePolicy, JsonNode? existing)
    {
        if (existing is not JsonObject obj) return;
        foreach (var (field, _) in obj)
        {
            if (storePolicy.Fields.TryGetValue(field, out var rule) && rule.IgnoreForDelete) continue;
            if (!storePolicy.AllowsField(field, policyRole!, write: true))
                throw new UnauthorizedAccessException($"Field '{field}' cannot be removed by this managed Library role.");
        }
    }

    private static void RequirePolicyKey(LibraryStorePolicy? storePolicy, JsonNode? key)
    {
        if (storePolicy?.ForbiddenKeyPrefixes is { } forbidden && key is JsonValue forbiddenText &&
            forbiddenText.TryGetValue<string>(out var forbiddenValue) &&
            forbidden.Any(prefix => forbiddenValue.StartsWith(prefix, StringComparison.Ordinal)))
            throw new UnauthorizedAccessException("Choose a public record key.");
        if (storePolicy?.UuidKeys == true &&
            (key is not JsonValue uuid || !uuid.TryGetValue<string>(out var id) || !WorkspaceIds.IsValid(id)))
            throw new ArgumentException("Use a UUID key.");
        if (storePolicy?.KeySchemas is { } schemas &&
            (key is not JsonValue keyNameNode || !keyNameNode.TryGetValue<string>(out var name) || !schemas.ContainsKey(name)))
            throw new ArgumentException("Use a declared record key.");
        if (storePolicy?.KeySchema is { } schema)
            LibraryRecordSchema.Validate(key, schema, "key");
    }

    private JsonNode? ApplyPolicyWrite(LibraryStorePolicy storePolicy, string store, JsonNode? value, JsonNode? existing,
        bool add, string? generatedField, JsonNode? key)
    {
        var clone = value?.DeepClone();
        if (storePolicy.Fields.Count > 0 && clone is not JsonObject)
            throw new ArgumentException($"Invalid record for store '{store}': $. must be a JSON object for managed field rules.");
        if (storePolicy.Fields.Count > 0 && clone is JsonObject input)
        {
            foreach (var (field, rule) in storePolicy.Fields)
            {
                if (rule.Normalize is not { } normalization || !normalization.AppliesTo(policyRole!)) continue;
                if (!input.TryGetPropertyValue(field, out var node) || node is null)
                {
                    if (normalization.DefaultValue is not null)
                    {
                        node = normalization.DefaultValue.DeepClone();
                        input[field] = node;
                    }
                    else if (normalization.Required)
                        throw new ArgumentException(normalization.ErrorMessage ?? $"Field '{field}' is required.");
                    else continue;
                }
                if (node is not JsonValue scalar || !scalar.TryGetValue<string>(out var text))
                    throw new ArgumentException(normalization.ErrorMessage ?? $"Field '{field}' must be a string.");
                if (!add && existing is JsonObject previous && previous.TryGetPropertyValue(field, out var oldNode) &&
                    JsonNode.DeepEquals(node, oldNode)) continue;
                input[field] = normalization.Apply(text);
            }
            if (!add && existing is JsonObject oldObj)
            {
                var merged = (JsonObject)input.DeepClone();
                foreach (var (field, oldValue) in oldObj)
                {
                    if (storePolicy.AllowsField(field, policyRole!, write: true)) continue;
                    if (input.ContainsKey(field))
                    {
                        if (!storePolicy.AllowsField(field, policyRole!, write: false))
                            throw new UnauthorizedAccessException($"Field '{field}' is not readable and cannot be supplied.");
                        if (!JsonNode.DeepEquals(input[field], oldValue))
                            throw new UnauthorizedAccessException($"Field '{field}' is read-only.");
                    }
                    else merged[field] = oldValue?.DeepClone();
                }
                foreach (var (field, _) in input)
                {
                    if (field == generatedField) continue;
                    if (!storePolicy.AllowsField(field, policyRole!, write: true) && !oldObj.ContainsKey(field))
                        throw new UnauthorizedAccessException($"Field '{field}' cannot be set by this managed Library role.");
                }
                clone = merged;
            }
            else
            {
                foreach (var (field, _) in input)
                {
                    if (field == generatedField) continue;
                    if (!storePolicy.AllowsField(field, policyRole!, write: true) || !storePolicy.AllowsField(field, policyRole!, write: false))
                        throw new UnauthorizedAccessException($"Field '{field}' cannot be set by this managed Library role.");
                }
            }
        }
        if (clone is JsonObject candidate)
        {
            var oldObj = add ? null : existing as JsonObject;
            foreach (var (field, rule) in storePolicy.Fields)
            {
                if (rule.Change is not { } change || oldObj is null || !change.Guards(policyRole!)) continue;
                var hadPrevious = oldObj.TryGetPropertyValue(field, out var previous);
                var hasCurrent = candidate.TryGetPropertyValue(field, out var current);
                var changed = hadPrevious != hasCurrent ||
                    hadPrevious && !JsonNode.DeepEquals(previous, current);
                if (!changed) continue;
                if (change.RequireNonEmptyWhenChanged && candidate[field] is JsonValue textValue &&
                    textValue.TryGetValue<string>(out var text) && text.Length == 0)
                    throw new ArgumentException($"Invalid record for store '{store}': $.{field} must not be empty.");
                if (!change.Allows(field, oldObj, candidate, policyRole!))
                {
                    if (!change.PreserveExisting)
                        throw new UnauthorizedAccessException($"Field '{field}' is protected.");
                    if (oldObj.TryGetPropertyValue(field, out var kept)) candidate[field] = kept?.DeepClone();
                    else candidate.Remove(field);
                    continue;
                }
                if (change.CompanionField is { } companion)
                    candidate[companion] = change.CompanionValue?.DeepClone();
            }
            foreach (var generation in storePolicy.Generations)
            {
                if (!generation.AppliesTo(policyRole!)) continue;
                if (generation.OnChangeOf is { } source)
                {
                    if (oldObj is null ? !generation.OnAdd : JsonNode.DeepEquals(oldObj[source], candidate[source])) continue;
                }
                else if (oldObj is null && !generation.OnAdd) continue;
                if (generation.OnlyWhenField is { } condition &&
                    !generation.OnlyWhenValues!.Contains(JsonValues.GetText(candidate[condition]))) continue;
                candidate[generation.Target] = generation.Materialize(oldObj?[generation.Target]);
            }
            clone = candidate;
        }
        if (storePolicy.KeySchemas is { } keySchemas)
        {
            if (key is not JsonValue keyText || !keyText.TryGetValue<string>(out var keyName) ||
                !keySchemas.TryGetValue(keyName, out var keySchema))
                throw new ArgumentException($"Invalid record key for store '{store}'.");
            LibraryRecordSchema.Validate(clone, keySchema, store);
        }
        LibraryRecordSchema.Validate(clone, storePolicy.Schema, store);
        return clone;
    }
}
