using System.Text.Json.Nodes;

namespace MiniRP.Core;

internal sealed partial class LibraryDb
{
    internal void BeginSkillReference()
    {
        if (!HasStore("documentation") || !HasStore("methods"))
            throw new InvalidDataException("Missing Skill documentation or method index.");
        Begin(["documentation", "methods"], "readonly");
        if (Get("documentation", "root") is not JsonObject guide ||
            !guide.Any(field => field.Value is JsonValue value && value.TryGetValue<string>(out var text) &&
                !string.IsNullOrWhiteSpace(text)))
            throw new InvalidDataException("Provide a nonempty guide at documentation/root in the Skill Library.");
    }

    internal static byte[] ProjectSkillReference(byte[] source, IReadOnlySet<string> allowed)
    {
        using var library = new LibraryDb(MemoryDb.FromImage(source, writable: true), true);
        library.BeginSkillReference();
        var methods = allowed.Order(StringComparer.Ordinal).Select(key => library.Get("methods", key)).OfType<JsonObject>().ToArray();
        library.Commit();
        library.Begin([], "versionchange", checked(library.Version + 1));
        library.DeleteStore("methods");
        library.CreateStore("methods", new());
        foreach (var method in methods) library.Put("methods", method.GetString("name"), ReferenceValue(method), true);
        library.Commit();
        // Rebuild the file so pages formerly containing a hidden record cannot
        // be recovered by a caller who reads the raw Asset instead of using Library.
        library.db.Execute("VACUUM");
        return library.db.Image();
    }

    // The source Library belongs to the author. Only the copy inside the signed
    // archive receives the compiled reference. Native skills use the same layout.
    internal static byte[] WithReference(byte[] source, IEnumerable<JsonObject> methods)
    {
        using var library = new LibraryDb(MemoryDb.FromImage(source, writable: true), true);
        library.Begin([], "versionchange", checked(library.Version + 1));
        if (library.HasStore("methods")) library.DeleteStore("methods");
        library.CreateStore("methods", new());
        foreach (var method in methods) library.Put("methods", method.GetString("name"), ReferenceValue(method), true);
        library.Commit();
        return library.db.Image();
    }

    private static JsonObject ReferenceValue(JsonObject method)
    {
        if (method.GetString("kind") != "event" || method["url"] is not JsonValue address ||
            !address.TryGetValue<string>(out var href)) return method;
        var reference = (JsonObject)method.DeepClone();
        reference["url"] = SkillUrlValue.Write(href, "hook");
        return reference;
    }
}

internal static class SkillDocumentation
{
    internal static IEnumerable<(string Path, JsonObject[] Methods)> References(JsonObject manifest)
    {
        var services = manifest.GetObject("actions").GetObject("services");
        var references = new Dictionary<string, Dictionary<string, JsonObject>>(StringComparer.Ordinal);
        foreach (var skill in manifest.GetArray("skills").OfType<JsonObject>())
        {
            if (!PluginSkillExports.Public(skill)) continue;
            var asset = PluginUrls.Route(skill.GetString("documentation"), "assets").Split('/')[1];
            var path = manifest.GetArray("assets").Single(a => a.GetString("id") == asset).GetString("path");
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
}
