using System.Text.Json.Nodes;

namespace MiniRP.Core;

internal sealed partial class PluginRuntime
{
    internal const string HostSkillAsset = "minirp://assets/minirp.api/";
    private const string HostSkillUrl = "minirp://skills/minirp.api/";
    private static readonly Lazy<JsonObject> HostSkills = new(() =>
        JsonValues.ParseObject(Resource("MiniRP.HostSkills.json")));

    private static readonly Lazy<HashSet<string>> Lifecycle = new(() =>
        HostSkills.Value.GetObject("hooks").GetArray("events")
            .SelectMany(item => new[] { item.GetString("event"), item.GetString("url") }).ToHashSet(StringComparer.Ordinal));

    internal static bool ExportsLifecycle(string key) => Lifecycle.Value.Contains(key);

    private static bool CanUseHostSkill(PluginPackage package, string name)
    {
        if (HostSkills.Value[name] is not JsonObject declaration || !(package.Signed || package.BuiltIn)) return false;
        var required = declaration.GetArray("permissions");
        if (name == "secrets" && !package.Has("http")) return false;
        return required.Count == 0 || required.Any(key => package.Has(JsonValues.GetText(key)));
    }

    // The isolate only receives bound methods. Enforce the same catalog at the
    // host boundary for protocol operations used by those methods.
    internal static void RequireHostSkill(PluginPackage caller, string operation)
    {
        var binding = operation switch
        {
            "actions.call" => "actions.stub",
            "assets.pull" or "assets.close" => "assets.open",
            "assets.writeStart" or "assets.writeChunk" or "assets.writeCommit" or "assets.writeAbort" => "assets.write",
            "containerFS.file" => "containerFS.getFile",
            "containerFS.directory" => "containerFS.getDirectory",
            "containerFS.list" => "containerFS.entries",
            "codecs.pdf_metadata" => "pdf.metadata",
            "codecs.pdf_page" => "pdf.renderPage",
            "codecs.pdf_create_page" => "pdf.createPage",
            "library.embed" => operation,
            _ when operation.StartsWith("library.", StringComparison.Ordinal) => "library.open",
            _ => operation
        };
        if (binding == "library.embed" && !caller.Has("model"))
            throw new UnauthorizedAccessException("Embedding requires model access.");
        var dot = binding.IndexOf('.');
        if (caller.BuiltIn && caller.Id == "base" && dot > 0 &&
            binding[..dot] is "development" or "manual" or "subagents" or "assetEdit" or "research" or "assetView" or "codecs")
            return;
        if (dot <= 0 || !CanUseHostSkill(caller, binding[..dot]) ||
            !HostSkills.Value.GetObject(binding[..dot]).GetObject("methods").ContainsKey(binding[(dot + 1)..]))
            throw new UnauthorizedAccessException("This host Skill method is unavailable.");
    }

    private static JsonObject HostSkillBindings(PluginPackage caller)
    {
        var bindings = new JsonObject();
        foreach (var (name, skill) in HostSkills.Value)
        {
            if (!CanUseHostSkill(caller, name)) continue;
            bindings[name] = new JsonArray(skill.GetObject("methods")
                .Where(method => name != "library" || method.Key != "embed" || caller.Has("model")).Select(pair => (JsonNode?)JsonValue.Create(pair.Key)).ToArray());
        }
        return bindings;
    }

    private JsonObject ServiceBindings(PluginPackage caller, string preset)
    {
        var result = new JsonObject();
        if (preview || !caller.Signed) return result;
        foreach (var target in catalog.Current)
        {
            if (!Available(target, preset)) continue;
            foreach (var skill in target.Manifest.GetArray("skills"))
            {
                var canRead = PluginRpc.AllowsPlugin(skill.GetObject("access"), caller, target);
                if (!canRead && target != caller) continue;
                var url = skill.GetString("service");
                var service = target.Manifest.GetObject("actions").GetObject("services").GetObject(PluginRpc.Parse(url).Service);
                result[url] = new JsonObject
                {
                    ["read"] = canRead, ["emit"] = target == caller,
                    ["methods"] = new JsonArray(service.GetObject("methods").Select(m => (JsonNode?)JsonValue.Create(m.Key)).ToArray()),
                    ["hooks"] = PluginSkillExports.HookUrls(target.PackageName, service)
                };
            }
        }
        return result;
    }

    private JsonArray DiscoverSkills(PluginPackage caller, JsonObject environment)
    {
        var available = new JsonArray();
        foreach (var (name, host) in HostSkills.Value)
        {
            if (!CanUseHostSkill(caller, name)) continue;
            var summary = new JsonObject { ["name"] = name, ["url"] = HostSkillUrl + name,
                ["description"] = host.GetString("description"), ["documentation"] = HostSkillAsset + name };
            available.AddNode(summary);
        }
        if (preview) return available;
        foreach (var target in catalog.Current)
        {
            if (!Available(target, environment.GetString("preset"))) continue;
            foreach (var skill in target.LocalizedManifest(environment.GetString("locale")).GetArray("skills").OfType<JsonObject>())
            {
                if (!PluginSkillExports.Public(skill) || !PluginRpc.AllowsPlugin(skill.GetObject("access"), caller, target)) continue;
                var summary = (JsonObject)skill.DeepClone();
                foreach (var field in new[] { "access", "stateEntries", "cards", "display", "assetResults" })
                    summary.Remove(field);
                summary["url"] = $"minirp://skills/{target.PackageName}/{skill.GetString("name")}";
                available.AddNode(summary);
            }
        }
        return available;
    }

    private static AssetContent HostSkillReference(PluginPackage caller, string url)
    {
        var name = url[HostSkillAsset.Length..];
        if (!CanUseHostSkill(caller, name)) throw new UnauthorizedAccessException("Skill unavailable.");
        return HostSkillReference(url);
    }

    internal static AssetContent HostSkillReference(string url)
    {
        var name = url[HostSkillAsset.Length..];
        if (HostSkills.Value[name] is not JsonObject host) throw new FileNotFoundException("Unknown host Skill.");
        var guide = LibraryDb.Document("documentation", new() { ["name"] = name,
            ["description"] = host.GetString("description"), ["permissions"] = host.GetArray("permissions").DeepClone(),
            ["types"] = host.GetObject("types").DeepClone() });
        var bytes = LibraryDb.WithReference(guide, host.GetObject("methods").Select(pair => pair.Value!.AsObject())
            .Concat(host.GetArray("events").OfType<JsonObject>()));
        return new("application/vnd.sqlite3", bytes.Length, token => ReadBytes(bytes, token), Name: name + ".library");
    }
}
