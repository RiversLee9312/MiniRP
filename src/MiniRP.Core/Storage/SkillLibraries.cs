using System.Text.Json.Nodes;

namespace MiniRP.Core;

// Decode signed Skill assets into a private, per-package dispatch index. Neither
// this index nor any implementation address is accepted from the manifest.
internal static class SkillLibraries
{
    internal static IReadOnlyDictionary<string, SkillTypeScope> Load(JsonObject manifest,
        IReadOnlyDictionary<string, PluginAsset> assets, Func<string, byte[]> read, bool builtIn = false,
        SkillTypeDependencies? typeDependencies = null)
    {
        var owner = manifest.GetString("packageName");
        if (manifest.ContainsKey("cards") || manifest.ContainsKey("skills") && manifest["skills"] is not JsonArray ||
            manifest.GetObject("actions").Any(p => p.Key is not ("handlers" or "subscriptions")))
            throw new InvalidDataException("Declare Skills as Library references. Declare cards and Actions inside their Skill.");
        var dependencies = new HashSet<string>(StringComparer.Ordinal);
        if (manifest.ContainsKey("dependencies") && manifest["dependencies"] is not JsonArray)
            throw new InvalidDataException("Expected a list of runtime package dependencies.");
        foreach (var node in manifest.GetArray("dependencies"))
        {
            var dependency = PluginPackage.PackageIdentifier(JsonValues.GetText(node), allowReserved: true);
            if (dependency == owner || !dependencies.Add(dependency))
                throw new InvalidDataException("Invalid or duplicate runtime dependency.");
        }

        string PathOf(string url)
        {
            var (package, id) = PluginRuntime.ParseAssetUrl(url);
            if (package != owner || !assets.TryGetValue(id, out var asset) ||
                !manifest.GetArray("assets").Any(row => row.GetString("id") == id && row.GetString("type") == "file" &&
                    row.GetString("accessibility") == "public" && !row.GetBoolean("writable")) ||
                asset.MimeType != "application/vnd.sqlite3" || asset.Path == PluginPackage.ManifestFile ||
                !asset.Path.EndsWith(".library", StringComparison.Ordinal))
                throw new InvalidDataException("Skill and Knowledge references require a local, read-only public Library asset.");
            return asset.Path;
        }

        var documents = new Dictionary<string, (string Url, SkillDocument Document)>(StringComparer.Ordinal);
        var files = new HashSet<string>(StringComparer.Ordinal);
        var guides = new HashSet<(string, string)>();
        foreach (var reference in manifest.GetArray("skills"))
        {
            var url = JsonValues.GetText(reference);
            var path = PathOf(url);
            if (!files.Add(path)) throw new InvalidDataException("Each Skill must have its own Library.");
            var doc = SkillDocumentation.Read(read(path));
            var meta = doc.Metadata;
            Only(meta, "name", "version", "title", "summary", "important", "access", "guide", "stateEntries");
            var name = Text(meta, "name");
            if (!SkillNaming.Skill(name) || !documents.TryAdd(name, (url, doc)))
                throw new InvalidDataException("Duplicate or invalid Skill name.");
            foreach (var entry in doc.ExportedTypes)
            {
                var id = TypeIdentifier.Parse(entry.GetString("id"));
                if (id.Package != owner || id.Skill != name)
                    throw new InvalidDataException($"The Skill '{owner}.{name}' cannot export type '{id}'.");
            }
            Text(meta, "title", 120);
            Text(meta, "summary", 1024);
            if (meta.ContainsKey("important")) Text(meta, "important", 512, allowEmpty: true);
            PluginRpc.ValidateAccess(meta.GetObject("access"));
            if (meta.ContainsKey("guide"))
            {
                var guide = meta.GetObject("guide");
                Only(guide, "library", "table");
                var location = PathOf(AssetUrlValue.Read(guide["library"]));
                var table = Text(guide, "table", 128);
                if (guides.Add((location, table))) Knowledge(read(location), table);
            }
        }
        if (guides.Any(g => files.Contains(g.Item1))) throw new InvalidDataException("A Knowledge Library cannot be a Skill Library.");
        var sdk = SkillTypeScope.SdkResolver(builtIn ? "codemode" : "plugin");
        var scopes = new Dictionary<string, SkillTypeScope>(StringComparer.Ordinal);
        SkillTypeScope? Resolve(TypeIdentifier id, JsonObject import)
        {
            if (id.Package == owner || id.Package == "minirp.api" || (builtIn && id.Package == "minirp.base"))
            {
                Only(import, "id");
                if (id.Package == owner && scopes.TryGetValue(id.Skill, out var scope) && scope.FindExport(id) is not null)
                    return scope;
                return sdk(id);
            }
            PluginPackage.PackageIdentifier(id.Package);
            Only(import, "id", "signer", "version", "digest");
            var signer = Fingerprint(import, "signer");
            var version = SkillDocumentation.Version(import);
            var digest = Fingerprint(import, "digest");
            return typeDependencies?.Resolve(id, signer, version, digest)
                ?? throw new InvalidDataException($"No verified type dependency supplies '{id}'.");
        }
        foreach (var (name, (_, doc)) in documents)
            scopes.Add(name, new(doc.ExportedTypes, doc.ImportedTypes, Resolve));

        var actions = manifest["actions"] as JsonObject;
        if (actions is null && manifest.ContainsKey("actions")) throw new InvalidDataException("Invalid actions declaration.");
        if (actions is null) manifest["actions"] = actions = new();
        var contracts = new JsonObject();
        actions.Add("contracts", contracts);
        var skills = new JsonArray();
        manifest["skills"] = skills;
        var cards = new JsonArray();
        foreach (var (name, (url, doc)) in documents)
        {
            var meta = doc.Metadata;
            var skill = new JsonObject
            {
                ["name"] = name, ["description"] = meta.GetString("summary"), ["title"] = meta.GetString("title"),
                ["documentation"] = url, ["access"] = meta["access"]!.DeepClone(), ["version"] = SkillDocumentation.Version(meta)
            };
            foreach (var key in new[] { "important", "stateEntries", "guide" })
                if (meta.ContainsKey(key)) skill[key] = meta[key]?.DeepClone();
            skills.AddNode(skill);
            var methods = new JsonObject();
            var hooks = new JsonObject();
            contracts[name] = new JsonObject { ["methods"] = methods, ["hooks"] = hooks };
            var display = new JsonObject();
            var results = new JsonArray();
            var showable = new JsonArray();
            var locals = doc.Cards.Select(card => Text(card, "id")).ToHashSet(StringComparer.Ordinal);
            foreach (var card in doc.Cards.OrderBy(c => c.GetString("id"), StringComparer.Ordinal))
            {
                Only(card, "id", "title", "desc", "summary", "usage", "state", "labels", "program", "showable", "example");
                Text(card, "desc");
                Text(card, "program", 32000);
                Text(card, "title", 120);
                if (card.ContainsKey("state")) Text(card, "state");
                if (card.ContainsKey("usage")) Text(card, "usage", 16000);
                if (card.ContainsKey("summary")) Text(card, "summary");
                if (card.ContainsKey("example")) Examples(card, ["codemode"], false);
                if (card.RequireBoolean("showable")) showable.AddNode(card.GetString("id"));
                cards.AddNode(card.DeepClone());
            }
            if (showable.Count != 0) skill["cards"] = showable;
            var types = new SkillTypeCompiler(doc.ExportedTypes, scopes[name], builtIn);
            foreach (var action in doc.Actions)
            {
                var method = Text(action, "name", 48);
                var label = new JsonObject { ["title"] = Text(action, "title", 120) };
                if (action.ContainsKey("presentation"))
                {
                    var presentation = action.GetObject("presentation");
                    if (presentation.Count == 0 || presentation.Any(pair =>
                        pair.Key is not ("arguments" or "result") || !locals.Contains(JsonValues.GetText(pair.Value))))
                        throw new InvalidDataException("A presentation must reference a card in its own Skill.");
                    label["presentation"] = presentation.DeepClone();
                }
                if (action.ContainsKey("assetResult") && action.RequireBoolean("assetResult")) results.AddNode(method);
                if (builtIn)
                {
                    types.ValidateAction(action);
                    if (BaseEndpoint(name, method) is not { } endpoint) continue;
                    methods.Add(method, endpoint);
                }
                else methods.Add(method, types.Action(action));
                display.Add(method, label);
            }
            foreach (var hook in doc.Hooks) hooks.Add(Text(hook, "name", 48), types.Hook(hook));
            if (results.Count > 0) skill["assetResults"] = results;
            if (display.Count > 0) skill["display"] = display;
        }
        if (cards.Count > 0) manifest.Add("cards", cards);
        foreach (var asset in assets.Values.Where(asset => asset.Listenable))
        {
            var address = PluginActions.Parse(asset.ChangeEvent);
            if (!PluginActions.DeclaresEvent(manifest, address))
                throw new InvalidDataException("A listenable Asset needs a unique event source declared by its own plugin.");
            var hook = PluginSkillExports.HookSpec(manifest, address.Id)!;
            if (!JsonNode.DeepEquals(PluginRpc.HookData(hook), PluginRpc.AssetChangedEventSchema))
                throw new InvalidDataException("A listenable Asset must export a HookField<AssetChangedEvent>.");
        }
        return scopes;
    }

    private static string Fingerprint(JsonObject row, string field)
    {
        var value = Text(row, field, 64);
        if (value.Length != 64 || value.Any(c => !char.IsAsciiHexDigitUpper(c)))
            throw new InvalidDataException($"Skill type import {field} requires an uppercase SHA-256 fingerprint.");
        return value;
    }

    // Native handlers are selected by the host alone, never by a signed third-party document.
    private static JsonObject? BaseEndpoint(string skill, string method) => (skill, method) switch
    {
        ("Search", "search" or "openUrl") => new() { ["handler"] = "minirp://hooks/minirp.base/search" },
        ("Assets", _) when method.StartsWith("view", StringComparison.Ordinal) =>
            new() { ["handler"] = "minirp://hooks/minirp.base/view-asset" },
        ("Subagents", _) => new() { ["hostAction"] = "subagents." + method },
        ("PluginDev", _) when method != "preview" => new() { ["hostAction"] = "development." + method },
        _ => null
    };

    internal static void Knowledge(byte[] image, string table)
    {
        using var db = LibraryDb.ReadImage(image);
        if (!db.Schema().GetObject("stores").ContainsKey(table)) throw new InvalidDataException($"Knowledge table {table} does not exist.");
        db.Begin([table], "readonly");
        foreach (var row in db.AllRows(table))
        {
            var article = row.GetObject("value");
            Only(article, "id", "title", "summary", "content", "order");
            if (Text(article, "id") != row.GetString("key") ||
                article.ContainsKey("order") && (article["order"] is not JsonValue order || !order.TryGetValue<int>(out _)))
                throw new InvalidDataException($"Invalid article in {table}.");
            Text(article, "title");
            Text(article, "summary");
            Text(article, "content", PluginPackage.MaxPackageBytes);
        }
        db.Commit();
    }

    internal static string Text(JsonObject item, string key, int max = 4096, bool allowEmpty = false)
    {
        if (item[key] is JsonValue node && node.TryGetValue<string>(out var value) &&
            value.Length <= max && (allowEmpty || !string.IsNullOrWhiteSpace(value))) return value;
        throw new InvalidDataException($"Invalid or missing text field '{key}' in {item.GetString("name")}.");
    }

    internal static void Only(JsonObject row, params string[] names)
    {
        foreach (var field in row)
            if (!names.Contains(field.Key)) throw new InvalidDataException($"Unknown Skill field {field.Key}.");
    }

    internal static string[] Environments(JsonObject item, string[]? parent = null)
    {
        parent ??= ["plugin", "codemode"];
        if (!item.ContainsKey("availableIn")) return parent;
        var values = item.GetArray("availableIn").Select(node => JsonValues.GetText(node)).ToArray();
        if (values.Length == 0 || values.Distinct().Count() != values.Length || values.Any(v => !parent.Contains(v)))
            throw new InvalidDataException("Invalid Skill environment. Expected plugin or codemode.");
        return values;
    }

    internal static void Examples(JsonObject item, string[] environments, bool required)
    {
        if (!required && !item.ContainsKey("example")) return;
        var examples = item.GetObject("example");
        Only(examples, "codemode", "plugin");
        if (examples.Count == 0) throw new InvalidDataException("Provide a Skill example.");
        foreach (var (key, _) in examples) Text(examples, key, 16000);
        if (required)
            foreach (var environment in environments) Text(examples, environment, 16000);
    }
}
