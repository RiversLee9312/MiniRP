using System.Text.Json.Nodes;

namespace MiniRP.Core;

internal sealed partial class LibraryDb
{
    internal void BeginSkillReference()
    {
        var stores = Schema().GetObject("stores");
        if (stores.Count != SkillDocumentation.Stores.Length || SkillDocumentation.Stores.Any(name => !stores.ContainsKey(name)))
            throw new InvalidDataException("A Skill requires exactly metadata, exportedTypes, importedTypes, actions, hooks and cards.");
        Begin(SkillDocumentation.Stores, "readonly");
        if (Scan("metadata", new()).Count() != 1 || Get("metadata", "root") is not JsonObject)
            throw new InvalidDataException("A Skill Library must have exactly one metadata/root declaration.");
    }
}

internal sealed record SkillDocument(JsonObject Metadata, JsonObject[] Actions, JsonObject[] Hooks,
    JsonObject[] ExportedTypes, JsonObject[] ImportedTypes, JsonObject[] Cards);

internal static class SkillDocumentation
{
    internal static readonly string[] Stores = ["metadata", "exportedTypes", "importedTypes", "actions", "hooks", "cards"];

    internal static byte[] Create(JsonObject metadata, IEnumerable<JsonObject> actions, IEnumerable<JsonObject> hooks,
        IEnumerable<JsonObject>? exportedTypes = null, IEnumerable<JsonObject>? importedTypes = null,
        IEnumerable<JsonObject>? cards = null)
    {
        Version(metadata);
        using var db = new LibraryDb(":memory:", true);
        db.Begin([], "versionchange", 1);
        foreach (var name in Stores) db.CreateStore(name, new());
        db.Put("metadata", "root", metadata, true);
        void Write(string table, IEnumerable<JsonObject> values)
        {
            foreach (var value in values) db.Put(table, Key(table, value), value, true);
        }
        Write("actions", actions);
        Write("hooks", hooks);
        Write("exportedTypes", exportedTypes ?? []);
        Write("importedTypes", importedTypes ?? []);
        Write("cards", cards ?? []);
        db.Commit();
        return db.Image();
    }

    private static string Key(string table, JsonObject row) => table switch
    {
        "cards" => row.GetString("id"),
        "importedTypes" or "exportedTypes" => TypeIdentifier.Parse(row.GetString("id")).ToString(),
        _ => row.GetString("name")
    };

    internal static int Version(JsonObject row) => row["version"] is JsonValue value &&
        value.TryGetValue<int>(out var version) && version > 0
        ? version : throw new InvalidDataException("Skill version must be a positive integer.");

    internal static SkillDocument Read(byte[] image)
    {
        using var db = LibraryDb.ReadImage(image);
        db.BeginSkillReference();
        JsonObject[] Rows(string table) => db.AllRows(table).Select(row =>
            row?["value"] is JsonObject value && row["key"] is JsonValue key && key.TryGetValue<string>(out var id) &&
            id.Length > 0 && Key(table, value) == id ? value :
            throw new InvalidDataException($"Invalid key or declaration in {table}.")).ToArray();
        var metadata = db.Get("metadata", "root")!.AsObject();
        Version(metadata);
        var document = new SkillDocument(metadata, Rows("actions"), Rows("hooks"),
            Rows("exportedTypes"), Rows("importedTypes"), Rows("cards"));
        db.Commit();
        return document;
    }

    internal static byte[] Project(byte[] image, string environment)
    {
        return Project(Read(image), environment);
    }

    internal static byte[] Project(SkillDocument doc, string environment)
    {
        bool Visible(JsonObject item) => PluginSkillExports.Available(item, environment);
        JsonObject ProjectMember(JsonObject row, bool markEnvironment)
        {
            var item = row.DeepClone().AsObject();
            if (markEnvironment) item["availableIn"] = new JsonArray(environment);
            if (item["example"] is JsonObject example) example.Remove(environment == "plugin" ? "codemode" : "plugin");
            return item;
        }
        IEnumerable<JsonObject> Members(JsonObject[] rows, bool markEnvironment = true) =>
            rows.Where(Visible).Select(row => ProjectMember(row, markEnvironment));
        var exported = SkillTypeCatalog.Project(doc.ExportedTypes.Select(type => type.DeepClone().AsObject()).ToArray(), environment);
        var imports = doc.ImportedTypes.Where(item => SkillTypeCatalog.VisibleImport(item, environment));
        return Create(doc.Metadata, Members(doc.Actions), Members(doc.Hooks), exported, imports, Members(doc.Cards, markEnvironment: false));
    }
}

internal static class SkillTypeCatalog
{
    private static readonly Lazy<JsonObject> Types = new(() => JsonValues.ParseObject(PluginRuntime.Resource("MiniRP.SkillTypes.json")));

    internal static (JsonObject[] Exported, JsonObject[] Imported) For(string name, string environment)
    {
        var entry = Types.Value.GetObject(name);
        JsonObject[] Rows(string key) => entry.GetArray(key).OfType<JsonObject>().Select(o => o.DeepClone().AsObject()).ToArray();
        // A reference is projected only when this client's declaration needs it.
        // Shared Skill names can expose different signatures in each environment.
        var ids = entry.GetObject("importNames").GetArray(environment)
            .Select(item => JsonValues.GetText(item)).ToHashSet(StringComparer.Ordinal);
        var imports = Rows("importedTypes")
            .Where(item => ids.Contains(item.GetString("id")) && VisibleImport(item, environment))
            .ToArray();
        return (Project(Rows("exportedTypes"), environment), imports);
    }

    internal static string ClientId(string owner, string environment) =>
        Types.Value.GetObject(owner).GetObject("clientIds").GetString(environment,
            $"{(environment == "plugin" ? "minirp.api" : "minirp.base")}.{owner}.{owner}");

    internal static bool VisibleImport(JsonObject item, string environment)
    {
        var key = item.GetString("id");
        var id = TypeIdentifier.Parse(key);
        if (id.Package is not ("minirp.api" or "minirp.base")) return true;
        var type = Types.Value.GetObject(id.Skill).GetArray("exportedTypes")
            .FirstOrDefault(row => row.GetString("id") == key);
        return type is null ? id.Package == "minirp.base" && environment == "codemode"
            : PluginSkillExports.Available(type, environment);
    }

    internal static JsonObject[] Project(JsonObject[] types, string environment)
    {
        bool Visible(JsonObject item) => PluginSkillExports.Available(item, environment);
        void ProjectMember(JsonObject item)
        {
            item["availableIn"] = new JsonArray(environment);
            item.GetObject("example").Remove(environment == "plugin" ? "codemode" : "plugin");
        }
        var projected = types.Where(Visible).ToArray();
        foreach (var type in projected)
        {
            ProjectMember(type);
            var fields = type.GetObject("fields");
            foreach (var (name, value) in fields.ToArray())
                if (!Visible(value!.AsObject())) fields.Remove(name);
                else ProjectMember(value.AsObject());
            var methods = type.GetObject("methods");
            foreach (var (name, value) in methods.ToArray())
            {
                var overloads = value!.AsArray();
                for (var i = overloads.Count - 1; i >= 0; --i)
                    if (!Visible(overloads[i]!.AsObject())) overloads.RemoveAt(i);
                    else ProjectMember(overloads[i]!.AsObject());
                if (overloads.Count == 0) methods.Remove(name);
            }
        }
        return projected;
    }
}
