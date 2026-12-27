using System.Text.Json.Nodes;

namespace MiniRP.Core;

internal sealed partial class PluginRuntime
{
    internal void WakeLocalFlows(string preset, string url = "") => agentHooks.WakeLocalFlows(preset, url);

    internal event Action<string, string>? AgentHookPublished
    {
        add => agentHooks.AgentHookPublished += value;
        remove => agentHooks.AgentHookPublished -= value;
    }

    internal void ReadAgentHooks(AgentSession session, string preset) => agentHooks.ReadAgentHooks(session, preset);
    internal FlowReceipt SubscribeFlow(AgentSession session, string preset, FlowOrigin origin, string mode) =>
        agentHooks.SubscribeFlow(session, preset, origin, mode);
    internal void UnsubscribeFlow(AgentSession session, string id) => agentHooks.UnsubscribeFlow(session, id);
    internal FlowSubscriptionStatus[] FlowSubscriptions(AgentSession session, string preset) => agentHooks.FlowSubscriptions(session, preset);
    internal bool CanDeliverFlow(AgentSession session, JsonObject input) => agentHooks.CanDeliverFlow(session, input);
    internal AgentLibraryBridge.Resource FlowValuesResource(AgentSession session) => agentHooks.FlowValuesResource(session);
}
