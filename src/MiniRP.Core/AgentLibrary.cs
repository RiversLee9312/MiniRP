namespace MiniRP.Core;

internal sealed class AgentLibrary(PluginRuntime runtime, string role)
{
    internal const string Name = "Library";

    internal AgentSkill Skill(AgentSkill? manual = null, bool allowEmbedding = true)
    {
        return new(Name, "Use Library.read for queries and Library.transform for edits. Prefer await using to release either scope. Call finish() inside a transform to commit before it leaves scope. Use Library.watch when the resource provider supports change events. Read the Library guide for store, index and schema operations. Resource and provider permissions control access.", new(),
            (_, _, _) => throw new UnauthorizedAccessException("That library tool is unavailable to this Agent."),
            Required: role == "env") { IsLibrary = true, PresentTool = manual?.PresentTool,
                Embed = allowEmbedding && runtime.EmbeddingProvider?.Invoke() is { Protocol: "openai" } ? runtime.Embed : null };
    }

}
