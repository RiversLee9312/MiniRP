using System.Text.Json.Nodes;

namespace MiniRP.Core;

public sealed partial class Engine
{
    private sealed partial class RoomCopilot
    {
        public bool RemindReadiness(Workspace owner, string character, AgentSession receiver) =>
            readiness.RemindReadiness(owner, character, receiver);

        public void MarkReadinessStalled(Workspace owner, string character) => readiness.MarkReadinessStalled(owner, character);

        public void RetryReadiness() => readiness.RetryReadiness();

        public AgentSkill? ReadinessSkill(Workspace owner, string character) => readiness.ReadinessSkill(owner, character);

        public void CharacterAvailabilityChanged(Workspace owner) => readiness.CharacterAvailabilityChanged(owner);

        private bool PromoteQueuedResponse() => responseState.Promote(world.RoomInfo.GetBoolean(GreetingPending));
    }
}
