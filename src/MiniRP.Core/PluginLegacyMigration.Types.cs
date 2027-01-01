using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace MiniRP.Core;

internal static partial class PluginLegacyMigration
{
    private static readonly Regex LegacyTypeToken = new(
        @"(?:""(?:\\.|[^""\\])*""|'(?:\\.|[^'\\])*'|\b[A-Za-z0-9]+(?:\.[A-Za-z0-9]+)*\b)",
        RegexOptions.CultureInvariant);

    private static byte[] UpgradeV4Types(byte[] image, string package)
    {
        using var db = LibraryDb.ReadImage(image);
        db.BeginSkillReference();
        JsonObject[] Rows(string table) => db.AllRows(table)
            .Select(row => row.GetObject("value")).ToArray();
        var document = new SkillDocument(db.Get("metadata", "root")!.AsObject(), Rows("actions"),
            Rows("hooks"), Rows("exportedTypes"), Rows("importedTypes"), Rows("cards"));
        db.Commit();
        return UpgradeTypes(document, package);
    }

    private static byte[] UpgradeTypes(SkillDocument document, string package)
    {
        var skill = document.Metadata.GetString("name");
        var sdk = JsonValues.ParseObject(PluginRuntime.Resource("MiniRP.SkillTypes.json"))
            .SelectMany(item => item.Value.GetArray("exportedTypes"))
            .Select(row => TypeIdentifier.Parse(row.GetString("id")))
            .ToDictionary(type => type.Name, StringComparer.Ordinal);
        Dictionary<string, TypeIdentifier> aliases = new(StringComparer.Ordinal);
        var imports = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entry in document.ImportedTypes)
        {
            var name = entry.GetString("name");
            var owner = entry.GetString("package");
            var declaringSkill = entry.GetString("skill");
            var identity = owner is "minirp.api" or "minirp.base"
                ? sdk.TryGetValue(name, out var builtIn) && builtIn.Skill == declaringSkill
                    ? builtIn : throw new InvalidDataException($"No current SDK declaration for {owner}.{declaringSkill}.{name}.")
                : TypeIdentifier.Parse($"{owner}.{declaringSkill}.{name}");
            if (owner != package && owner is not ("minirp.api" or "minirp.base"))
                throw new InvalidDataException($"Rebuild the legacy Skill from source with a signed provider and a current type pin for {identity}.");
            if (!aliases.TryAdd(entry.GetString("alias", name), identity))
                throw new InvalidDataException("Duplicate legacy type alias.");
            imports.Add(identity.ToString());
        }
        foreach (var entry in document.ExportedTypes)
        {
            var name = entry.GetString("name");
            var identity = TypeIdentifier.Parse($"{package}.{skill}.{name}");
            if (!aliases.TryAdd(name, identity)) throw new InvalidDataException("Conflicting legacy type declaration.");
            entry.Remove("name");
            entry["id"] = identity.ToString();
        }
        string Qualify(string text, HashSet<string>? generics) => LegacyTypeToken.Replace(text, match =>
        {
            var shortName = match.Value;
            if (!char.IsAsciiLetterUpper(shortName[0]) || generics?.Contains(shortName) == true)
                return shortName;
            if (!aliases.TryGetValue(shortName, out var identity) && !sdk.TryGetValue(shortName, out identity))
                return shortName;
            if (identity.Package != package || identity.Skill != skill) imports.Add(identity.ToString());
            return identity.ToString();
        });
        void Rewrite(JsonNode node, HashSet<string>? inherited)
        {
            if (node is JsonArray list)
            {
                foreach (var child in list.OfType<JsonNode>()) Rewrite(child, inherited);
                return;
            }
            if (node is not JsonObject record) return;
            var generics = inherited;
            if (record["typeParameters"] is JsonArray parameters)
            {
                generics = inherited is null ? new(StringComparer.Ordinal) : new(inherited, StringComparer.Ordinal);
                foreach (var parameter in parameters) generics.Add(parameter.GetString("name"));
            }
            foreach (var (name, value) in record.ToArray())
            {
                if (name is "type" or "constraint" or "default" && value is JsonValue scalar &&
                    scalar.TryGetValue<string>(out var expression))
                    record[name] = Qualify(expression, generics);
                else if (name is "extends" or "implements" && value is JsonArray bases)
                    for (var i = 0; i < bases.Count; i++)
                        bases[i] = Qualify(JsonValues.GetText(bases[i]), generics);
                else if (value is not null && name is not ("example" or "presentation"))
                    Rewrite(value, generics);
            }
        }
        foreach (var row in document.Actions.Concat(document.Hooks).Concat(document.ExportedTypes))
            Rewrite(row, null);
        document.Metadata["version"] = 1;
        return SkillDocumentation.Create(document.Metadata, document.Actions, document.Hooks,
            document.ExportedTypes, imports.Order(StringComparer.Ordinal).Select(id => new JsonObject { ["id"] = id }), document.Cards);
    }
}
