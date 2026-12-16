using System.Text;
using System.Text.Json.Nodes;

namespace MiniRP.Core;

public sealed partial class AgentSkill
{
    internal Func<PluginRuntime.AssetContent>? OpenDocumentation { get; init; }
    private const string ReferencePrefix = "minirp://assets/minirp.skills/";
    private readonly string important = Important;

    private string? referenceUrl;
    private string ReferenceUrl => Documentation ?? (referenceUrl ??= ReferencePrefix + ReferenceId(Name));

    internal static string ReferenceId(string input)
    {
        return ContentHash.Hex(Encoding.UTF8.GetBytes(input));
    }

    internal IReadOnlyList<JsonObject> HookReferences { get; init; } = [];

    private PluginRuntime.AssetContent Reference()
    {
        if (OpenDocumentation is not null) return OpenDocumentation();
        var guide = LibraryDb.Document("documentation", new()
        {
            ["name"] = Name, ["description"] = description, ["important"] = important, ["instructions"] = instructions
        });
        var bytes = LibraryDb.WithReference(guide, tools.Select(CodeMode.DescribeTool).Concat(HookReferences));
        return new("application/vnd.sqlite3", bytes.Length, token => PluginRuntime.ReadBytes(bytes, token));
    }

    private static AgentSkill DocumentationOnly() => new("library", "Read the documentation of active Skills.",
        new(), (_, _, _) => throw new UnauthorizedAccessException("Choose an active Skill documentation Library."), Required: true);

}
