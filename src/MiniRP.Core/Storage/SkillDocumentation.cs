using System.Text.Json.Nodes;

namespace MiniRP.Core;

internal sealed record SkillDocumentationFilter(
    IReadOnlySet<string> Actions, IReadOnlySet<string> Hooks, IReadOnlySet<string> Properties);

internal sealed record SkillReferenceV3(string Path, JsonObject[] Actions, JsonObject[] Hooks, JsonObject[] Properties);

internal sealed partial class LibraryDb
{
    internal void BeginSkillReference()
    {
        if (!HasStore("documentation") || !HasStore("methods"))
            throw new InvalidDataException("Missing Skill documentation or method index.");
        Begin(["documentation", "methods"], "readonly");
        SkillDocumentation.ValidateRoot(Get("documentation", "root") as JsonObject);
    }

    internal void BeginSkillReferenceV3()
    {
        var stores = Schema().GetObject("stores");
        if (stores.Count != SkillDocumentation.V3Stores.Length ||
            SkillDocumentation.V3Stores.Any(store => !stores.ContainsKey(store)) ||
            stores.Any(pair => !SkillDocumentation.V3Stores.Contains(pair.Key)))
            throw new InvalidDataException("Skill documentation requires only documentation, actions, hooks and properties stores.");
        Begin(SkillDocumentation.V3Stores, "readonly");
        SkillDocumentation.ValidateRoot(Get("documentation", "root") as JsonObject);
    }

    internal static byte[] ProjectSkillReferenceV3(byte[] source, SkillDocumentationFilter allowed)
    {
        using var library = new LibraryDb(MemoryDb.FromImage(source, writable: true), true);
        library.BeginSkillReferenceV3();
        JsonObject[] Select(string store, IReadOnlySet<string> keys) => keys.Order(StringComparer.Ordinal)
            .Select(key => library.Get(store, key) as JsonObject ??
                throw new InvalidDataException($"Missing Skill documentation record {store}/{key}."))
            .Select(record => (JsonObject)record.DeepClone()).ToArray();
        var actions = Select("actions", allowed.Actions);
        var hooks = Select("hooks", allowed.Hooks);
        var properties = Select("properties", allowed.Properties);
        var version = library.Version;
        library.Commit();
        library.Begin([], "versionchange", checked(version + 1));
        foreach (var store in new[] { "actions", "hooks", "properties" })
        {
            library.DeleteStore(store);
            library.CreateStore(store, new());
        }
        foreach (var action in actions) library.Put("actions", action.GetString("name"), action, true);
        foreach (var hook in hooks) library.Put("hooks", hook.GetString("name"), hook, true);
        foreach (var property in properties) library.Put("properties", property.GetString("name"), property, true);
        library.Commit();
        library.db.Execute("VACUUM");
        return library.db.Image();
    }

}

internal static class SkillDocumentation
{
    internal static readonly string[] V3Stores = ["documentation", "actions", "hooks", "properties"];
    private static readonly string[] DocFields = ["description", "usage", "examples"];
    private const int MaxDescription = 2048;
    private const int MaxUsage = 16000;
    private const int MaxExamples = 16;
    private const int MaxExample = 4096;

    internal static void ValidateRoot(JsonObject? root)
    {
        if (root is null || !root.Any(field => field.Value is JsonValue value &&
            value.TryGetValue<string>(out var text) && !string.IsNullOrWhiteSpace(text)))
            throw new InvalidDataException("Provide a nonempty guide at documentation/root in the Skill Library.");
    }

    private static string? Text(JsonObject value, string field)
    {
        if (!value.TryGetPropertyValue(field, out var node)) return null;
        if (node is JsonValue raw && raw.TryGetValue<string>(out var text)) return text;
        throw new InvalidDataException($"Skill documentation field '{field}' must be text.");
    }

    private static void ValidateDocFields(JsonObject record, string store, string name)
    {
        var description = Text(record, "description");
        if (string.IsNullOrWhiteSpace(description) || description.Length > MaxDescription)
            throw new InvalidDataException($"Skill documentation {store}/{name} needs a nonempty description.");
        if (record.ContainsKey("usage"))
        {
            var usage = Text(record, "usage");
            if (string.IsNullOrWhiteSpace(usage) || usage.Length > MaxUsage)
                throw new InvalidDataException($"Skill documentation {store}/{name} has invalid usage text.");
        }
        if (!record.TryGetPropertyValue("examples", out var examplesNode)) return;
        if (examplesNode is not JsonArray { Count: > 0 and <= MaxExamples } examples ||
            examples.Any(item => item is not JsonValue raw || !raw.TryGetValue<string>(out var example) ||
                string.IsNullOrWhiteSpace(example) || example.Length > MaxExample))
            throw new InvalidDataException($"Skill documentation {store}/{name} examples must be nonempty text entries.");
    }

    private static void ValidateRecord(JsonObject record, JsonObject expected, string store, string name)
    {
        var allowed = expected.Select(pair => pair.Key).Concat(DocFields).ToHashSet(StringComparer.Ordinal);
        foreach (var (field, _) in record)
            if (!allowed.Contains(field))
                throw new InvalidDataException($"Unexpected Skill documentation field {store}/{name}/{field}.");
        foreach (var (field, value) in expected)
        {
            if (field == "description") continue;
            if (!record.TryGetPropertyValue(field, out var actual) || !JsonNode.DeepEquals(value, actual))
                throw new InvalidDataException($"Skill documentation {store}/{name} does not match contract field '{field}'.");
        }
        ValidateDocFields(record, store, name);
    }

    private static JsonObject[] StoreRecords(LibraryDb docs, string store, JsonObject[] expected, string path)
    {
        var byName = new Dictionary<string, JsonObject>(StringComparer.Ordinal);
        foreach (var record in expected)
        {
            var name = record.GetString("name");
            if (!SkillNaming.Member(name) || !byName.TryAdd(name, record))
                throw new InvalidDataException($"Invalid or duplicate Skill documentation contract member {store}/{name}.");
        }
        var actual = docs.Scan(store, new()).Select(row => row.GetString("key")).ToArray();
        if (actual.Length != byName.Count || actual.Any(name => !byName.ContainsKey(name)))
            throw new InvalidDataException($"Skill documentation {store} must match the exported contract members in {path}.");
        return actual.Order(StringComparer.Ordinal).Select(name =>
        {
            if (docs.Get(store, name) is not JsonObject record)
                throw new InvalidDataException($"Skill documentation {store}/{name} must be an object.");
            ValidateRecord(record, byName[name], store, name);
            return (JsonObject)record.DeepClone();
        }).ToArray();
    }

    private static (string Name, JsonObject Record)[] SourceRecords(LibraryDb docs, string store, JsonObject[] expected, string path)
    {
        var names = expected.Select(record => record.GetString("name")).ToHashSet(StringComparer.Ordinal);
        var actual = docs.Scan(store, new()).Select(row => row.GetString("key")).ToArray();
        if (actual.Length != names.Count || actual.Any(name => !names.Contains(name)))
            throw new InvalidDataException($"Skill documentation {store} must match the exported contract members in {path}.");
        return actual.Order(StringComparer.Ordinal).Select(name =>
            (name, docs.Get(store, name) as JsonObject ??
                throw new InvalidDataException($"Skill documentation {store}/{name} must be an object.")))
            .Select(entry => (entry.name, (JsonObject)entry.Item2.DeepClone())).ToArray();
    }

    internal static Dictionary<string, string> ValidateV3(byte[] bytes, SkillReferenceV3 expected)
    {
        using var docs = LibraryDb.ReadImage(bytes);
        docs.BeginSkillReferenceV3();
        var descriptions = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (store, records) in new[]
                 {
                     ("actions", expected.Actions), ("hooks", expected.Hooks), ("properties", expected.Properties)
                 })
        {
            var actual = StoreRecords(docs, store, records, expected.Path);
            if (store == "properties") continue;
            var prefix = store == "actions" ? "a:" : "h:";
            foreach (var record in actual)
                descriptions.Add(prefix + record.GetString("name"), record.GetString("description"));
        }
        docs.Commit();
        return descriptions;
    }

    private static JsonObject MergeRecord(JsonObject source, JsonObject expected, string store, string name)
    {
        var merged = (JsonObject)expected.DeepClone();
        var compiledDescription = merged.GetString("description");
        merged.Remove("description");
        var allowed = expected.Select(pair => pair.Key).Concat(DocFields).ToHashSet(StringComparer.Ordinal);
        foreach (var (field, value) in source)
        {
            if (!allowed.Contains(field) || !recordValue(field, expected, value))
                throw new InvalidDataException($"Unexpected Skill documentation field {store}/{name}/{field}.");
        }
        var description = Text(source, "description");
        if (string.IsNullOrWhiteSpace(description)) description = compiledDescription;
        if (string.IsNullOrWhiteSpace(description))
            throw new InvalidDataException($"Skill documentation {store}/{name} needs a nonempty description.");
        merged["description"] = description;
        if (source.ContainsKey("usage")) merged["usage"] = source["usage"]!.DeepClone();
        if (source.ContainsKey("examples")) merged["examples"] = source["examples"]!.DeepClone();
        ValidateRecord(merged, expected, store, name);
        return merged;

        static bool recordValue(string field, JsonObject expected, JsonNode? value) =>
            field is "description" or "usage" or "examples" ||
            expected.TryGetPropertyValue(field, out var wanted) && JsonNode.DeepEquals(wanted, value);
    }

    private static byte[] BuildImage(JsonObject root, IEnumerable<JsonObject> actions, IEnumerable<JsonObject> hooks,
        IEnumerable<JsonObject> properties)
    {
        ValidateRoot(root);
        using var library = new LibraryDb(":memory:", true);
        library.Begin([], "versionchange", 1);
        foreach (var store in V3Stores) library.CreateStore(store, new());
        library.Put("documentation", "root", root);
        foreach (var record in actions) library.Put("actions", record.GetString("name"), record, true);
        foreach (var record in hooks) library.Put("hooks", record.GetString("name"), record, true);
        foreach (var record in properties) library.Put("properties", record.GetString("name"), record, true);
        library.Commit();
        return library.Image();
    }

    // Merge the compiled RPC contract into an author's v3 documentation Library.
    // The contract fields are never taken from author text; only prose is retained.
    internal static byte[] CompileV3(byte[] source, SkillReferenceV3 expected)
    {
        using var docs = LibraryDb.ReadImage(source);
        docs.BeginSkillReferenceV3();
        var root = (JsonObject)docs.Get("documentation", "root")!.DeepClone();
        var actions = SourceRecords(docs, "actions", expected.Actions, expected.Path);
        var hooks = SourceRecords(docs, "hooks", expected.Hooks, expected.Path);
        var properties = SourceRecords(docs, "properties", expected.Properties, expected.Path);
        docs.Commit();
        JsonObject[] Merged(string store, (string Name, JsonObject Record)[] actual, JsonObject[] contract) =>
            actual.Select(entry => MergeRecord(entry.Record,
                contract.Single(item => item.GetString("name") == entry.Name), store, entry.Name)).ToArray();
        var image = BuildImage(root, Merged("actions", actions, expected.Actions),
            Merged("hooks", hooks, expected.Hooks), Merged("properties", properties, expected.Properties));
        ValidateV3(image, expected);
        return image;
    }

    // Construct a standalone v3 reference from already canonical, contract-backed records.
    internal static byte[] CreateV3(JsonObject root, IEnumerable<JsonObject> actions, IEnumerable<JsonObject> hooks,
        IEnumerable<JsonObject>? properties = null)
    {
        var actionList = actions.ToArray();
        var hookList = hooks.ToArray();
        var propertyList = (properties ?? []).ToArray();
        var image = BuildImage(root, actionList, hookList, propertyList);
        using var docs = LibraryDb.ReadImage(image);
        docs.BeginSkillReferenceV3();
        var validatedActions = StoreRecords(docs, "actions", actionList, "generated");
        var validatedHooks = StoreRecords(docs, "hooks", hookList, "generated");
        var validatedProperties = StoreRecords(docs, "properties", propertyList, "generated");
        docs.Commit();
        ValidateV3(image, new("generated", validatedActions, validatedHooks, validatedProperties));
        return image;
    }

    // Build a v3 reference directly from the same bound members used by dispatch.
    // Implicit guidance stays in documentation/root and never enters the prompt.
    internal static byte[] ReferenceV3(JsonObject root, SkillReflection.Members members,
        Func<string, JsonObject?>? authored = null)
    {
        var actions = new List<JsonObject>();
        var properties = new List<JsonObject>();
        foreach (var member in members.Actions)
        {
            var name = member.GetString("name");
            var property = member.GetBoolean("property");
            var authoredRecord = authored?.Invoke(name);
            var record = property
                ? new JsonObject { ["name"] = name, ["signature"] = member.GetString("signature") }
                : new JsonObject
                {
                    ["name"] = name,
                    ["signature"] = member.GetString("signature"),
                    ["parameters"] = member["parameters"]?.DeepClone() ?? new JsonObject { ["type"] = "object" },
                    ["returns"] = member["returns"]?.DeepClone() ?? new JsonObject { ["type"] = "null" }
                };
            if (!property && member.ContainsKey("kind")) record["kind"] = member.GetString("kind");
            AddProse(record, member, authoredRecord);
            (property ? properties : actions).Add(record);
        }
        var hooks = new List<JsonObject>();
        foreach (var hook in members.Hooks)
        {
            var rawName = hook.GetString("name");
            var field = rawName.StartsWith("event:", StringComparison.Ordinal) ? rawName[6..] : rawName;
            var authoredRecord = authored?.Invoke(rawName) ?? (field != rawName ? authored?.Invoke(field) : null);
            var url = hook["url"] switch
            {
                JsonObject typed => typed.DeepClone(),
                JsonValue text when text.TryGetValue<string>(out var href) => SkillUrlValue.Write(href, "hook"),
                _ => throw new InvalidDataException("A Hook reference needs a URL.")
            };
            var signature = hook.GetString("signature");
            if (string.IsNullOrWhiteSpace(signature))
                signature = $"readonly {field}: HookField<{CodeMode.TypeOf(hook["data"])}>";
            var record = new JsonObject
            {
                ["name"] = field,
                ["kind"] = "event",
                ["url"] = url,
                ["signature"] = signature,
                ["data"] = hook["data"]?.DeepClone() ?? throw new InvalidDataException("A Hook needs a state schema.")
            };
            if (hook["event"] is JsonValue eventValue && eventValue.TryGetValue<string>(out var eventName) && eventName.Length > 0)
                record["event"] = eventName;
            AddProse(record, hook, authoredRecord);
            hooks.Add(record);
        }
        return CreateV3(root, actions, hooks, properties);

        static void AddProse(JsonObject record, JsonObject member, JsonObject? authoredRecord)
        {
            var description = authoredRecord?.GetString("description");
            if (string.IsNullOrWhiteSpace(description)) description = member.GetString("description");
            if (string.IsNullOrWhiteSpace(description))
                throw new InvalidDataException($"Skill documentation {record.GetString("name")} needs a description.");
            record["description"] = description;
            var usage = authoredRecord?.GetString("usage");
            if (string.IsNullOrWhiteSpace(usage)) usage = member.GetString("usage");
            if (!string.IsNullOrWhiteSpace(usage)) record["usage"] = usage;
            var examples = authoredRecord?["examples"] ?? member["examples"];
            if (examples is JsonArray array && array.Count > 0) record["examples"] = array.DeepClone();
        }
    }

    private static string AssetPath(JsonObject manifest, string documentation)
    {
        var asset = PluginUrls.Route(documentation, "assets").Split('/')[1];
        return manifest.GetArray("assets").Single(item => item.GetString("id") == asset).GetString("path");
    }

    internal static IEnumerable<(string Path, JsonObject[] Methods)> References(JsonObject manifest)
    {
        var services = manifest.GetObject("actions").GetObject("services");
        var references = new Dictionary<string, Dictionary<string, JsonObject>>(StringComparer.Ordinal);
        foreach (var skill in manifest.GetArray("skills").OfType<JsonObject>())
        {
            if (!PluginSkillExports.Public(skill)) continue;
            var path = AssetPath(manifest, skill.GetString("documentation"));
            if (!references.TryGetValue(path, out var methods))
                references.Add(path, methods = new(StringComparer.Ordinal));
            var (owner, service) = PluginRpc.Parse(skill.GetString("service"));
            foreach (var (name, spec) in services.GetObject(service).GetObject("hooks"))
            {
                var hook = spec!.DeepClone().AsObject();
                hook["kind"] = "event";
                hook["name"] = "event:" + name;
                hook["url"] = SkillUrlValue.Write($"minirp://hooks/{owner}/{PluginSkillExports.EventId(name)}", "hook");
                methods.Add("event:" + name, hook);
            }
            foreach (var (name, spec) in services.GetObject(service).GetObject("methods"))
            {
                var method = spec!.DeepClone().AsObject();
                method["name"] = name;
                if (methods.TryGetValue(name, out var prior) && !JsonNode.DeepEquals(prior, method))
                    throw new InvalidDataException("Conflicting method definitions need separate documentation Libraries.");
                methods[name] = method;
            }
        }
        return references.Select(pair => (pair.Key, pair.Value.Values.ToArray()));
    }

    internal static SkillReferenceV3[] ReferencesV3(JsonObject manifest, bool includeDescriptions)
    {
        var services = manifest.GetObject("actions").GetObject("services");
        var package = manifest.GetString("packageName");
        var references = new Dictionary<string, (Dictionary<string, JsonObject> Actions,
            Dictionary<string, JsonObject> Hooks, Dictionary<string, JsonObject> Properties)>(StringComparer.Ordinal);
        foreach (var skill in manifest.GetArray("skills").OfType<JsonObject>())
        {
            if (!PluginSkillExports.Public(skill)) continue;
            var path = AssetPath(manifest, skill.GetString("documentation"));
            if (!references.TryGetValue(path, out var reference))
                references.Add(path, reference = (new(StringComparer.Ordinal), new(StringComparer.Ordinal), new(StringComparer.Ordinal)));
            var (owner, id) = PluginRpc.Parse(skill.GetString("service"));
            if (owner != package || services[id] is not JsonObject service)
                throw new InvalidDataException("Skill must bind a local Action service.");
            foreach (var (name, spec) in service.GetObject("hooks"))
            {
                if (spec is not JsonObject hook) throw new InvalidDataException("Invalid Hook contract.");
                var record = new JsonObject
                {
                    ["name"] = name,
                    ["kind"] = "event",
                    ["url"] = SkillUrlValue.Write($"minirp://hooks/{package}/{PluginSkillExports.EventId(name)}", "hook"),
                    ["signature"] = hook.GetString("signature"),
                    ["data"] = hook["data"]?.DeepClone() ?? throw new InvalidDataException("A Hook needs a state schema.")
                };
                if (includeDescriptions && hook.GetString("description") is { Length: > 0 } hookDescription)
                    record["description"] = hookDescription;
                Add(reference.Hooks, record, "Hook");
            }
            foreach (var (name, spec) in service.GetObject("methods"))
            {
                if (spec is not JsonObject method) throw new InvalidDataException("Invalid Action contract.");
                var record = new JsonObject
                {
                    ["name"] = name,
                    ["signature"] = method.GetString("signature"),
                    ["parameters"] = method.GetObject("parameters").DeepClone(),
                    ["returns"] = method.GetObject("returns").DeepClone()
                };
                if (method.ContainsKey("kind")) record["kind"] = method.GetString("kind");
                if (includeDescriptions && method.GetString("description") is { Length: > 0 } actionDescription)
                    record["description"] = actionDescription;
                Add(reference.Actions, record, "Action");
            }
        }
        return references.OrderBy(pair => pair.Key, StringComparer.Ordinal).Select(pair =>
            new SkillReferenceV3(pair.Key, pair.Value.Actions.Values.ToArray(), pair.Value.Hooks.Values.ToArray(),
                pair.Value.Properties.Values.ToArray())).ToArray();

        static void Add(Dictionary<string, JsonObject> members, JsonObject record, string kind)
        {
            var name = record.GetString("name");
            if (members.TryGetValue(name, out var prior) && !JsonNode.DeepEquals(prior, record))
                throw new InvalidDataException($"Conflicting {kind} definitions need separate documentation Libraries.");
            members[name] = record;
        }
    }
}
