using System.Text.Json.Nodes;

namespace MiniRP.Core;

internal sealed partial class PluginRuntime
{
    internal event Action<string, string>? AgentHookPublished
    {
        add => agentHooks.AgentHookPublished += value;
        remove => agentHooks.AgentHookPublished -= value;
    }

    internal JsonObject SubscribeAgent(AgentSession session, string preset, string source, bool watch) =>
        agentHooks.SubscribeAgent(session, preset, source, watch);

    internal void ReadAgentHooks(AgentSession session, string preset) => agentHooks.ReadAgentHooks(session, preset);
}
