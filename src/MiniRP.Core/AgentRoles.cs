namespace MiniRP.Core;

internal static class AgentRoles
{
    internal static readonly string[] All = ["chat", "env", "preset", "copilot", "temporary",
        "model-help", "media-description", "plugin-generation"];
    // Retired roles remain accepted in installed plugin declarations and saved
    // traces, but no session is created for them.
    internal static readonly string[] Retired = ["search", "fetch", "plugin"];
}
