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
        using var db = LibraryDb.ReadImage(LibraryGuide.Value);
        db.BeginSkillReferenceV3();
        var guide = db.Get("documentation", "root")!.AsObject();
        summary["instructions"] = string.Join("\n", new[] { instructions, guide.GetString("instructions") }.Where(s => s.Length > 0));
        var root = (JsonObject)guide.DeepClone();
        foreach (var (field, value) in summary) root[field] = value?.DeepClone();
        var authored = new Dictionary<string, JsonObject>(StringComparer.Ordinal);
        foreach (var store in new[] { "actions", "hooks", "properties" })
            foreach (var row in db.Scan(store, new()).Where(row => row?["value"] is JsonObject))
            {
                var record = (JsonObject)row!["value"]!.DeepClone();
                var key = row.GetString("key");
                authored[key] = record;
                if (store == "hooks") authored["event:" + key] = record;
            }
        db.Commit();
        return SkillDocumentation.ReferenceV3(root, members, name => authored.GetValueOrDefault(name));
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
            : SkillDocumentation.ReferenceV3(summary, members);
        return new("application/vnd.sqlite3", bytes.Length, token => PluginRuntime.ReadBytes(bytes, token));
    }

}
