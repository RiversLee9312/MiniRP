using System.Text;
using System.Text.Json.Nodes;

namespace MiniRP.Core;

public sealed partial class AgentSkill
{
    internal Func<Func<string, bool>, PluginRuntime.AssetContent>? OpenDocumentation { get; init; }
    internal string? DocumentationMemberOwner { get; init; }
    private const string ReferencePrefix = "minirp://assets/minirp.skills/";
    private readonly string important = Important;

    private string? referenceUrl;
    private string ReferenceUrl => Documentation ?? (referenceUrl ??= ReferencePrefix + ReferenceId(Name));

    internal static string ReferenceId(string input)
    {
        return ContentHash.Hex(Encoding.UTF8.GetBytes(input));
    }

    internal IReadOnlyList<JsonObject> HookReferences { get; init; } = [];
    private IEnumerable<JsonObject> RegisteredHooks =>
        HookReferences.Where(hook => HookUrls?.Any(entry => JsonValues.GetText(entry.Value) == hook.GetString("url")) == true);

    private static readonly Lazy<byte[]> LibraryGuide = new(() =>
    {
        using var source = typeof(AgentSkill).Assembly.GetManifestResourceStream("MiniRP.BasePlugin.skills.library.library")!;
        var data = new byte[source.Length];
        source.ReadExactly(data);
        return data;
    });

    private byte[] LibraryReference(JsonObject summary, SkillReflection.Members members)
    {
        using var db = LibraryDb.EditImage(LibraryGuide.Value);
        db.Begin(["documentation", "methods"], "readwrite");
        var guide = db.Get("documentation", "root");
        summary["instructions"] = string.Join("\n", new[] { instructions, guide.GetString("instructions") }.Where(s => s.Length > 0));
        db.Put("documentation", "root", summary);
        var allowed = new HashSet<string>(StringComparer.Ordinal);
        foreach (var method in members.Actions.Concat(members.Hooks))
        {
            var name = method.GetString("name");
            var reference = db.Get("methods", name)?.DeepClone().AsObject() ?? new JsonObject();
            foreach (var (field, value) in method) reference[field] = value?.DeepClone();
            db.Put("methods", name, reference);
            allowed.Add(name);
        }
        db.Commit();
        return LibraryDb.ProjectSkillReference(db.Image(), allowed);
    }

    private PluginRuntime.AssetContent Reference(SkillReflection.Members members, Func<string, bool> activeSkill)
    {
        if (OpenDocumentation is not null) return OpenDocumentation(activeSkill);
        var summary = new JsonObject
        {
            ["name"] = Name, ["description"] = description, ["important"] = important, ["instructions"] = instructions
        };
        if (ClientMethods.Any()) summary["types"] = members.ReferencedTypes(PluginRuntime.AgentHostTypes(Name));
        var bytes = IsLibrary ? LibraryReference(summary, members)
            : LibraryDb.WithReference(LibraryDb.Document("documentation", summary),
                members.Actions.Concat(members.Hooks));
        return new("application/vnd.sqlite3", bytes.Length, token => PluginRuntime.ReadBytes(bytes, token));
    }

}
