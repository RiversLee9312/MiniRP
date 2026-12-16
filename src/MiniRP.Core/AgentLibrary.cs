using System.Text.Json.Nodes;

namespace MiniRP.Core;

internal sealed class AgentLibrary(PluginRuntime runtime, string role)
{
    private const string Name = "library";

    internal AgentSkill Skill(AgentSkill? manual = null)
    {
        return new(Name, "Read and edit knowledge, world facts, cached web research, and plugin libraries. Each library owner sets its access rules.", new(),
            (_, _, _) => throw new UnauthorizedAccessException("That library tool is unavailable to this Agent."),
            Required: role == "env") { IsKnowledgeLibrary = true, PresentTool = manual?.PresentTool,
                Embed = runtime.EmbeddingProvider?.Invoke() is { Protocol: "openai" } ? runtime.Embed : null };
    }

}
