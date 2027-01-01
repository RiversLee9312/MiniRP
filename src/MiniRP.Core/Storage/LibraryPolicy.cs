using System.Collections.Frozen;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Text.Json.Nodes;

namespace MiniRP.Core;

// Host-declared record rules for a managed Library. Callers never supply these
// values: the trusted owner attaches the policy and the caller's role to the
// connection, so guest arguments cannot widen access or redefine a record.
internal sealed class LibraryAccessRule
{
    internal LibraryAccessRule(IEnumerable<string> read, IEnumerable<string> write)
    {
        Read = LibraryPolicy.NormalizeRoles(read, nameof(read));
        Write = LibraryPolicy.NormalizeRoles(write, nameof(write));
        if (!Write.IsSubsetOf(Read))
            throw new ArgumentException("Write roles must also be readable roles.");
    }

    internal IReadOnlySet<string> Read { get; }
    internal IReadOnlySet<string> Write { get; }

    internal bool Allows(string role, bool write) => Match(write ? Write : Read, role);

    internal static bool Match(IReadOnlySet<string> roles, string role) =>
        roles.Contains("*") || roles.Contains(role);
}

// Generic declarative string normalization for managed field values. The
// pipeline is fixed data, not a host callback.
internal sealed class LibraryStringNormalization
{
    internal LibraryStringNormalization(IEnumerable<string>? roles = null, bool trim = false,
        bool firstNonEmptyLine = false, string? trimCharacters = null, int? maxTextElements = null,
        int? minLength = null, int? maxLength = null, bool oneLine = false,
        JsonNode? defaultValue = null, bool required = false, string? errorMessage = null)
    {
        if (roles is not null)
        {
            Roles = LibraryPolicy.NormalizeRoles(roles, nameof(roles));
            if (Roles.Count == 0) throw new ArgumentException("Specify at least one normalization role.", nameof(roles));
        }
        if (trimCharacters is not null && (trimCharacters.Length == 0 || trimCharacters.Contains('\0')))
            throw new ArgumentException("Invalid normalization character set.", nameof(trimCharacters));
        if (maxTextElements is <= 0) throw new ArgumentOutOfRangeException(nameof(maxTextElements));
        if (minLength is < 0) throw new ArgumentOutOfRangeException(nameof(minLength));
        if (maxLength is < 0) throw new ArgumentOutOfRangeException(nameof(maxLength));
        if (minLength is not null && maxLength is not null && minLength > maxLength)
            throw new ArgumentException("Minimum length cannot exceed maximum length.", nameof(minLength));
        if (defaultValue is not null &&
            (defaultValue is not JsonValue value || !value.TryGetValue<string>(out _)))
            throw new ArgumentException("A field default must be a string.", nameof(defaultValue));
        if (defaultValue is not null && required)
            throw new ArgumentException("A field default already satisfies a required field.", nameof(required));
        Trim = trim;
        FirstNonEmptyLine = firstNonEmptyLine;
        TrimCharacters = trimCharacters;
        MaxTextElements = maxTextElements;
        MinLength = minLength;
        MaxLength = maxLength;
        OneLine = oneLine;
        DefaultValue = defaultValue?.DeepClone();
        Required = required;
        ErrorMessage = errorMessage;
    }

    internal IReadOnlySet<string>? Roles { get; }
    internal bool Trim { get; }
    internal bool FirstNonEmptyLine { get; }
    internal string? TrimCharacters { get; }
    internal int? MaxTextElements { get; }
    internal int? MinLength { get; }
    internal int? MaxLength { get; }
    internal bool OneLine { get; }
    internal JsonNode? DefaultValue { get; }
    internal bool Required { get; }
    internal string? ErrorMessage { get; }

    internal bool AppliesTo(string role) => Roles is null || LibraryAccessRule.Match(Roles, role);

    internal string Apply(string value)
    {
        if (FirstNonEmptyLine)
            value = value.Split(['\r', '\n'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
                .FirstOrDefault() ?? "";
        if (TrimCharacters is not null) value = value.Trim(TrimCharacters.ToCharArray());
        else if (Trim) value = value.Trim();
        if (MaxTextElements is { } maximum)
        {
            var text = new StringInfo(value);
            if (text.LengthInTextElements > maximum) value = text.SubstringByTextElements(0, maximum);
        }
        if (OneLine && value.Any(char.IsControl))
            throw new ArgumentException(ErrorMessage ?? "Use a one-line value.");
        if (MinLength is { } minimum && value.Length < minimum)
            throw new ArgumentException(ErrorMessage ?? $"Use at least {minimum} characters.");
        if (MaxLength is { } limit && value.Length > limit)
            throw new ArgumentException(ErrorMessage ?? $"Use at most {limit} characters.");
        return value;
    }
}

// Optional declarative protection for replacing an existing field value. The
// old value may change when it is empty, when a sibling state field has an
// editable value, or when a guarded caller confirms with a boolean field. A
// blocked change either preserves the old value or rejects the operation.
internal sealed class LibraryFieldChangePolicy
{
    internal LibraryFieldChangePolicy(IEnumerable<string> roles, bool allowIfExistingEmpty = false,
        string? stateField = null, IEnumerable<string>? editableStates = null, string? confirmField = null,
        IEnumerable<string>? confirmRoles = null, bool preserveExisting = false,
        bool requireNonEmptyWhenChanged = false, string? companionField = null, JsonNode? companionValue = null)
    {
        GuardRoles = LibraryPolicy.NormalizeRoles(roles, nameof(roles));
        if (GuardRoles.Count == 0) throw new ArgumentException("Specify at least one guarded role.", nameof(roles));
        if (stateField is not null || editableStates is not null)
        {
            if (stateField is null || editableStates is null)
                throw new ArgumentException("A field state condition needs both a field and editable values.");
            EditableStates = LibraryPolicy.NormalizeRoles(editableStates, nameof(editableStates));
            if (EditableStates.Count == 0) throw new ArgumentException("Specify at least one editable state.", nameof(editableStates));
            StateField = stateField;
        }
        if (confirmRoles is not null)
        {
            if (confirmField is null) throw new ArgumentException("Confirmation roles need a confirmation field.", nameof(confirmRoles));
            ConfirmRoles = LibraryPolicy.NormalizeRoles(confirmRoles, nameof(confirmRoles));
            if (ConfirmRoles.Count == 0) throw new ArgumentException("Specify at least one confirmation role.", nameof(confirmRoles));
        }
        if ((companionField is null) != (companionValue is null))
            throw new ArgumentException("A companion update needs both a field and a value.");
        AllowIfExistingEmpty = allowIfExistingEmpty;
        ConfirmField = confirmField;
        PreserveExisting = preserveExisting;
        RequireNonEmptyWhenChanged = requireNonEmptyWhenChanged;
        CompanionField = companionField;
        CompanionValue = companionValue?.DeepClone();
    }

    internal IReadOnlySet<string> GuardRoles { get; }
    internal bool AllowIfExistingEmpty { get; }
    internal string? StateField { get; }
    internal IReadOnlySet<string>? EditableStates { get; }
    internal string? ConfirmField { get; }
    internal IReadOnlySet<string>? ConfirmRoles { get; }
    internal bool PreserveExisting { get; }
    internal bool RequireNonEmptyWhenChanged { get; }
    internal string? CompanionField { get; }
    internal JsonNode? CompanionValue { get; }

    internal bool Guards(string role) => LibraryAccessRule.Match(GuardRoles, role);

    internal bool Allows(string field, JsonObject existing, JsonObject candidate, string role)
    {
        if (!Guards(role)) return true;
        if (AllowIfExistingEmpty && (!existing.TryGetPropertyValue(field, out var old) || old is null ||
            old is JsonValue scalar && scalar.TryGetValue<string>(out var value) && value.Length == 0)) return true;
        if (StateField is { } stateField && EditableStates is not null &&
            existing.TryGetPropertyValue(stateField, out var stateNode) &&
            stateNode is JsonValue stateValue && stateValue.TryGetValue<string>(out var state) &&
            EditableStates.Contains(state)) return true;
        if (ConfirmField is { } confirmField && candidate.GetBoolean(confirmField) &&
            (ConfirmRoles is null || LibraryAccessRule.Match(ConfirmRoles, role))) return true;
        return false;
    }
}

// Generic deterministic field generation on a write. A constant may reset a
// control field; the local-date value stamps the trusted commit day when a
// source field changes. Generation is declarative policy data, never a callback.
internal sealed class LibraryFieldGeneration
{
    internal LibraryFieldGeneration(string target, string? onChangeOf = null, JsonNode? constant = null,
        bool hostLocalDate = false, IEnumerable<string>? roles = null, string? onlyWhenField = null,
        IEnumerable<string>? onlyWhenValues = null, int? increment = null, bool onAdd = false)
    {
        if (string.IsNullOrEmpty(target)) throw new ArgumentException("A generated field target is required.", nameof(target));
        if ((hostLocalDate ? 1 : 0) + (constant is not null ? 1 : 0) + (increment is not null ? 1 : 0) != 1)
            throw new ArgumentException("Choose exactly one generated constant, host local date or increment.");
        if (increment is 0) throw new ArgumentException("A generated increment must be nonzero.", nameof(increment));
        if (onAdd && onChangeOf is null && increment is null)
            throw new ArgumentException("Only an increment generation can apply on add.", nameof(onAdd));
        if (onChangeOf is not null && onChangeOf.Length == 0) throw new ArgumentException("Invalid changed source field.", nameof(onChangeOf));
        if (roles is not null)
        {
            Roles = LibraryPolicy.NormalizeRoles(roles, nameof(roles));
            if (Roles.Count == 0) throw new ArgumentException("Specify at least one generation role.", nameof(roles));
        }
        if (onlyWhenField is not null || onlyWhenValues is not null)
        {
            if (onlyWhenField is null || onlyWhenValues is null)
                throw new ArgumentException("A generation condition needs both a field and values.");
            OnlyWhenValues = LibraryPolicy.NormalizeRoles(onlyWhenValues, nameof(onlyWhenValues));
            if (OnlyWhenValues.Count == 0) throw new ArgumentException("Specify at least one generation value.", nameof(onlyWhenValues));
            OnlyWhenField = onlyWhenField;
        }
        Target = target;
        OnChangeOf = onChangeOf;
        Constant = constant?.DeepClone();
        HostLocalDate = hostLocalDate;
        Increment = increment;
        OnAdd = onAdd;
    }

    internal string Target { get; }
    internal string? OnChangeOf { get; }
    internal JsonNode? Constant { get; }
    internal bool HostLocalDate { get; }
    internal int? Increment { get; }
    internal bool OnAdd { get; }
    internal IReadOnlySet<string>? Roles { get; }
    internal string? OnlyWhenField { get; }
    internal IReadOnlySet<string>? OnlyWhenValues { get; }

    internal bool AppliesTo(string role) => Roles is null || LibraryAccessRule.Match(Roles, role);

    internal JsonNode? Materialize(JsonNode? previous = null) => Increment is { } step
        ? JsonValue.Create(unchecked((previous is JsonValue value && value.TryGetValue<int>(out var current) ? current : 0) + step))
        : HostLocalDate
            ? JsonValue.Create(DateOnly.FromDateTime(DateTime.Today).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture))
            : Constant?.DeepClone();
}

internal sealed class LibraryFieldPolicy
{
    internal LibraryFieldPolicy(IEnumerable<string>? read = null, IEnumerable<string>? write = null,
        LibraryStringNormalization? normalize = null, LibraryFieldChangePolicy? change = null,
        bool hidden = false, bool ignoreForDelete = false)
    {
        if (read is null && write is null)
            throw new ArgumentException("Specify at least one read or write role set for a field rule.");
        Read = read is null ? null : LibraryPolicy.NormalizeRoles(read, nameof(read));
        Write = write is null ? null : LibraryPolicy.NormalizeRoles(write, nameof(write));
        Normalize = normalize;
        Change = change;
        Hidden = hidden;
        IgnoreForDelete = ignoreForDelete;
    }

    // Null inherits the store rule for that operation.
    internal IReadOnlySet<string>? Read { get; }
    internal IReadOnlySet<string>? Write { get; }
    internal LibraryStringNormalization? Normalize { get; }
    internal LibraryFieldChangePolicy? Change { get; }
    internal bool Hidden { get; }
    internal bool IgnoreForDelete { get; }
}

// Each declared store has a complete validation schema and explicit store
// access. Field rules refine read/write access for top-level record fields.
internal sealed class LibraryStorePolicy
{
    internal LibraryStorePolicy(JsonObject schema, LibraryAccessRule access,
        IReadOnlyDictionary<string, LibraryFieldPolicy>? fields = null,
        IEnumerable<LibraryFieldGeneration>? generations = null, bool uuidKeys = false, bool allowClear = true,
        LibraryFieldPolicy? defaultField = null, IReadOnlyDictionary<string, JsonObject>? keySchemas = null,
        JsonObject? keySchema = null, IEnumerable<string>? forbiddenKeyPrefixes = null)
    {
        ArgumentNullException.ThrowIfNull(schema);
        ArgumentNullException.ThrowIfNull(access);
        Schema = (JsonObject)schema.DeepClone();
        LibraryRecordSchema.ValidateSchema(Schema);
        Access = access;
        UuidKeys = uuidKeys;
        AllowClear = allowClear;
        var copy = new Dictionary<string, LibraryFieldPolicy>(StringComparer.Ordinal);
        if (fields is not null)
            foreach (var (name, rule) in fields)
            {
                ArgumentNullException.ThrowIfNull(rule);
                copy.Add(name, rule);
            }
        Fields = new ReadOnlyDictionary<string, LibraryFieldPolicy>(copy);
        var properties = Schema["properties"] as JsonObject;
        if (Fields.Count > 0 && !(Schema["type"] is JsonValue rootType &&
            rootType.TryGetValue<string>(out var typeName) && typeName == "object"))
            throw new ArgumentException("A store schema with field rules must declare type \"object\".");
        bool Declared(string name) => name.Length is > 0 and <= 200 && !name.Contains('\0') &&
            properties is not null && properties.ContainsKey(name);
        foreach (var (name, rule) in Fields)
        {
            if (name.Length is 0 or > 200 || name.Contains('\0'))
                throw new ArgumentException("Invalid managed field name.");
            if (!Declared(name))
                throw new ArgumentException($"Field rule '{name}' must name a property declared in the store schema.");
            var read = rule.Read ?? Access.Read;
            var write = rule.Write ?? Access.Write;
            if (!write.IsSubsetOf(read))
                throw new ArgumentException($"Write roles for field '{name}' must also be readable roles.");
            if (rule.Change is { } change)
            {
                if (change.StateField is { } state && !Declared(state))
                    throw new ArgumentException($"Field change protection for '{name}' names an undeclared state field.");
                if (change.ConfirmField is { } confirm && !Declared(confirm))
                    throw new ArgumentException($"Field change protection for '{name}' names an undeclared confirmation field.");
                if (change.CompanionField is { } companion && !Declared(companion))
                    throw new ArgumentException($"Field change protection for '{name}' names an undeclared companion field.");
            }
        }
        var list = generations?.ToArray() ?? [];
        foreach (var generation in list)
        {
            ArgumentNullException.ThrowIfNull(generation);
            if (!Declared(generation.Target) || generation.OnChangeOf is { } source && !Declared(source) ||
                generation.OnlyWhenField is { } condition && !Declared(condition))
                throw new ArgumentException("A generated field must name declared record properties.");
        }
        Generations = list;
        if (defaultField is not null)
        {
            var defaultRead = defaultField.Read ?? Access.Read;
            var defaultWrite = defaultField.Write ?? Access.Write;
            if (!defaultWrite.IsSubsetOf(defaultRead))
                throw new ArgumentException("Write roles for default managed fields must also be readable roles.");
            if (defaultField.Change is not null || defaultField.Normalize is not null)
                throw new ArgumentException("A default managed field rule cannot normalize or protect individual fields.");
        }
        DefaultField = defaultField;
        if (keySchemas is not null)
        {
            var keyed = new Dictionary<string, JsonObject>(StringComparer.Ordinal);
            foreach (var (key, declared) in keySchemas)
            {
                if (key.Length is 0 or > 200 || key.Contains('\0'))
                    throw new ArgumentException("Invalid managed record key.");
                ArgumentNullException.ThrowIfNull(declared);
                var keyedSchema = (JsonObject)declared.DeepClone();
                LibraryRecordSchema.ValidateSchema(keyedSchema);
                keyed.Add(key, keyedSchema);
            }
            KeySchemas = new ReadOnlyDictionary<string, JsonObject>(keyed);
        }
        if (keySchema is not null)
        {
            KeySchema = (JsonObject)keySchema.DeepClone();
            LibraryRecordSchema.ValidateSchema(KeySchema);
        }
        if (forbiddenKeyPrefixes is not null)
        {
            var prefixes = new HashSet<string>(StringComparer.Ordinal);
            foreach (var prefix in forbiddenKeyPrefixes)
            {
                if (prefix.Length is 0 or > 200 || prefix.Contains('\0'))
                    throw new ArgumentException("Invalid forbidden key prefix.");
                prefixes.Add(prefix);
            }
            ForbiddenKeyPrefixes = prefixes.ToFrozenSet(StringComparer.Ordinal);
        }
    }

    internal JsonObject Schema { get; }
    internal LibraryAccessRule Access { get; }
    internal IReadOnlyDictionary<string, LibraryFieldPolicy> Fields { get; }
    internal IReadOnlyList<LibraryFieldGeneration> Generations { get; }
    internal bool UuidKeys { get; }
    internal bool AllowClear { get; }
    internal LibraryFieldPolicy? DefaultField { get; }
    internal IReadOnlyDictionary<string, JsonObject>? KeySchemas { get; }
    internal JsonObject? KeySchema { get; }
    internal IReadOnlySet<string>? ForbiddenKeyPrefixes { get; }

    internal bool AllowsRead(string role) => Access.Allows(role, false);
    internal bool AllowsWrite(string role) => Access.Allows(role, true);

    internal bool AllowsField(string field, string role, bool write)
    {
        if (!Fields.TryGetValue(field, out var rule))
        {
            if (DefaultField is not { } fallback) return Access.Allows(role, write);
            return LibraryAccessRule.Match(write ? fallback.Write ?? Access.Write : fallback.Read ?? Access.Read, role);
        }
        return LibraryAccessRule.Match(write ? rule.Write ?? Access.Write : rule.Read ?? Access.Read, role);
    }

    internal bool ShowsField(string field, string role) =>
        (Fields.GetValueOrDefault(field) ?? DefaultField)?.Hidden != true && AllowsField(field, role, false);

    internal bool HidesFields(string role) =>
        Fields.Keys.Any(field => !ShowsField(field, role)) || DefaultField is not null && !ShowsField("", role);
}

// The policy is immutable host data. A Library with no policy keeps the legacy
// unrestricted behavior; a managed Library denies stores not declared here.
internal sealed class LibraryPolicy
{
    internal LibraryPolicy(IReadOnlyDictionary<string, LibraryStorePolicy> stores)
    {
        ArgumentNullException.ThrowIfNull(stores);
        var copy = new Dictionary<string, LibraryStorePolicy>(StringComparer.Ordinal);
        foreach (var (name, store) in stores)
        {
            if (name.Length is 0 or > 200 || name.Contains('\0'))
                throw new ArgumentException("Invalid managed store name.");
            ArgumentNullException.ThrowIfNull(store);
            copy.Add(name, store);
        }
        Stores = new ReadOnlyDictionary<string, LibraryStorePolicy>(copy);
    }

    internal IReadOnlyDictionary<string, LibraryStorePolicy> Stores { get; }

    internal static IReadOnlySet<string> NormalizeRoles(IEnumerable<string> roles, string parameter)
    {
        ArgumentNullException.ThrowIfNull(roles, parameter);
        var result = new HashSet<string>(StringComparer.Ordinal);
        foreach (var role in roles)
        {
            if (string.IsNullOrEmpty(role) || role.Length > 100 || role.Trim() != role ||
                role.Any(char.IsControl))
                throw new ArgumentException("Invalid Library role.", parameter);
            result.Add(role);
        }
        return result.ToFrozenSet(StringComparer.Ordinal);
    }

    internal static string RequireRole(string role)
    {
        if (string.IsNullOrEmpty(role) || role.Length > 100 || role.Trim() != role ||
            role.Any(char.IsControl) || role == "*")
            throw new ArgumentException("Expected a concrete caller role for the managed Library.", nameof(role));
        return role;
    }
}
