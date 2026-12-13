using Org.BouncyCastle.Crypto.Digests;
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
        var digest = new Sha256Digest();
        var bytes = Encoding.UTF8.GetBytes(input);
        digest.BlockUpdate(bytes, 0, bytes.Length);
        var result = new byte[digest.GetDigestSize()];
        digest.DoFinal(result, 0);
        return Convert.ToHexStringLower(result);
    }

    private PluginRuntime.AssetContent Reference()
    {
        if (OpenDocumentation is not null) return OpenDocumentation();
        var guide = LibraryDb.Document("documentation", new()
        {
            ["name"] = Name, ["description"] = description, ["important"] = important, ["instructions"] = instructions
        });
        var bytes = LibraryDb.WithReference(guide, tools.Select(CodeMode.DescribeTool));
        return new("application/vnd.sqlite3", bytes.Length, token => PluginRuntime.ReadBytes(bytes, token));
    }

    private static AgentSkill DocumentationOnly() => new("library", "Read the documentation of active Skills.",
        new(), (_, _, _) => throw new UnauthorizedAccessException("Choose an active Skill documentation Library."), Required: true);

    private static JsonObject ReferenceTransaction() => MiniRP.Core.Tools.Define("transaction",
        "Read Skill documentation. Get a method by name from methods, or scan the store. Native guides are in documentation at key root.",
        new()
        {
            ["url"] = MiniRP.Core.Tools.String(), ["store"] = MiniRP.Core.Tools.String(), ["mode"] = MiniRP.Core.Tools.String(),
            ["operations"] = new JsonObject { ["type"] = "array", ["items"] = new JsonObject { ["type"] = "object" } }
        }, "url", "store", "operations");
}
