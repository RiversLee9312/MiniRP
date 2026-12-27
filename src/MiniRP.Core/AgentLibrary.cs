namespace MiniRP.Core;

internal sealed class AgentLibrary(PluginRuntime runtime, string role)
{
    internal const string Name = "Library";

    internal AgentSkill Skill(AgentSkill? manual = null, bool allowEmbedding = true,
        Func<string, System.Text.Json.Nodes.JsonObject, CancellationToken, Task<AgentLibraryBridge.Resource?>>? dataLibrary = null)
    {
        return new(Name, "Use Library.read for queries and Library.transform for edits. Prefer await using to finish either scope automatically. Successful edits commit on finish or disposal; failed Library operations roll back. Use Library.watch when the resource provider supports change events. Flow notifications carry locators; read their original values with the read-only flows Library. Read the Library guide for store, index and schema operations. Resource and provider permissions control access.", new(),
            (_, _, _) => throw new UnauthorizedAccessException("That library tool is unavailable to this Agent."),
            Required: role == "env") { IsLibrary = true, PresentTool = manual?.PresentTool, DataLibrary = dataLibrary,
                Embed = allowEmbedding && runtime.EmbeddingProvider?.Invoke() is { Protocol: "openai" } ? runtime.Embed : null };
    }

}
