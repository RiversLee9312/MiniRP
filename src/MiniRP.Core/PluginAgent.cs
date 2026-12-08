using System.Text.Json.Nodes;

namespace MiniRP.Core;

internal sealed class PluginAgent(string name, AgentSession session, PageSource web)
{
    internal static string LanguageGuidance(string locale) =>
        "Report language: Use the user-facing language specified in the delegation for progress updates and the final report. " +
        $"Otherwise use the application language ({locale}). Keep code identifiers, API fields and quoted source text unchanged.";

    public Task<JsonObject> Run(string instruction, CancellationToken ct)
    {
        Task<JsonObject> Ask() => session.Run(session.Template.Instructions.Replace("{name}", name, StringComparison.Ordinal), instruction, ct);
        return session.Assets?.PresetResearch is { } research ? research.Run(session, web, Ask) : Ask();
    }
}
