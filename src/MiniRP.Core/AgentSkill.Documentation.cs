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

    private static byte[] EmbeddedLibrary(string name)
    {
        using var source = typeof(AgentSkill).Assembly.GetManifestResourceStream($"MiniRP.BasePlugin.skills.{name}.library")
            ?? throw new InvalidDataException($"Missing built-in Skill resource {name}.");
        var data = new byte[checked((int)source.Length)];
        source.ReadExactly(data);
        return data;
    }

    private static readonly Lazy<SkillDocument> LibraryGuide = new(() => SkillDocumentation.Read(EmbeddedLibrary("library")));
    private static readonly Lazy<(string Key, JsonObject Value)[]> LibraryArticles = new(() =>
    {
        using var db = LibraryDb.ReadImage(EmbeddedLibrary("knowledge"));
        db.Begin([AgentLibrary.Name], "readonly");
        var articles = db.AllRows(AgentLibrary.Name).Select(row =>
            (Key: row.GetString("key"), Value: row.GetObject("value"))).ToArray();
        if (!articles.Any(article => article.Key == "overview"))
            throw new InvalidDataException("Missing built-in Library overview.");
        db.Commit();
        return articles;
    });

    private string? guideUrl;
    private string GuideUrl => guideUrl ??= ReferencePrefix + ReferenceId(SkillUrl + "/knowledge");
    private bool HasGuide => IsLibrary || !string.IsNullOrWhiteSpace(instructions);
    private string ShortDescription => description.Split('\n', 2)[0].Trim();

    // Keep session-specific guidance behind the same activation and visibility
    // checks as the Skill. Never mount the shared source containing other guides.
    private PluginRuntime.AssetContent? OpenGuide(string url)
    {
        if (OpenDocumentation is not null || !HasGuide || url != GuideUrl) return null;
        var articles = new List<(string, JsonObject)>();
        if (IsLibrary) articles.AddRange(LibraryArticles.Value);
        if (!string.IsNullOrWhiteSpace(instructions))
        {
            var id = IsLibrary ? "session" : "overview";
            articles.Add((id, new JsonObject
            {
                ["id"] = id, ["title"] = IsLibrary ? "Session libraries" : GetDisplayName(AgentLanguage.Default),
                ["summary"] = ShortDescription, ["content"] = instructions, ["order"] = articles.Count
            }));
        }
        return DocumentAsset(LibraryDb.Documents(PluginDevelopmentDocs.Table, articles));
    }

    private PluginRuntime.AssetContent DocumentAsset(byte[] bytes)
    {
        void CheckAccess()
        {
            if (Visible?.Invoke() == false) throw new UnauthorizedAccessException("Skill unavailable.");
        }
        return new("application/vnd.sqlite3", bytes.Length, token => PluginRuntime.ReadBytes(bytes, token), Authorize: CheckAccess);
    }

    private PluginRuntime.AssetContent Reference(SkillReflection.Members members, Func<string, bool> activeSkill)
    {
        if (OpenDocumentation is not null) return OpenDocumentation(activeSkill);
        var authored = IsLibrary ? LibraryGuide.Value
            : PluginToolSource is not null && ResourceOwner is null ? PluginRuntime.BaseSkillDocument(Name) : null;
        var metadata = new JsonObject
        {
            ["name"] = Name, ["title"] = GetDisplayName(AgentLanguage.Default),
            ["summary"] = authored?.Metadata.GetString("summary") ?? ShortDescription,
            ["access"] = authored?.Metadata["access"]?.DeepClone() ?? BuiltInSkillDocumentation.AgentAccess(Name)
        };
        if (!string.IsNullOrWhiteSpace(important)) metadata["important"] = important;
        if (HasGuide) metadata["guide"] = new JsonObject
        {
            ["library"] = AssetUrlValue.Write(GuideUrl), ["table"] = PluginDevelopmentDocs.Table
        };
        return DocumentAsset(BuiltInSkillDocumentation.Create(metadata, members, "codemode", authored));
    }

    internal static byte[] BuiltInReference(JsonObject guide, SkillReflection.Members members)
    {
        var name = guide.GetString("name");
        var metadata = new JsonObject
        {
            ["name"] = name, ["title"] = name, ["summary"] = guide.GetString("description"),
            ["access"] = new JsonObject { ["plugins"] = new JsonArray(guide.GetString("visibility")) }
        };
        return BuiltInSkillDocumentation.Create(metadata, members, "plugin");
    }
}
