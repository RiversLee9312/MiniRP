using System.Text.Json.Nodes;

namespace MiniRP.Core;

// Accessed under the room gate. The stored keys also read older room saves.
internal sealed class CopilotResponse
{
    private enum Stage { Idle, Queued, WaitingForReply, Replied, Posted }

    private readonly JsonObject saved;
    private string startedId = "";
    private string recoveredId = "";

    public CopilotResponse(JsonObject saved)
    {
        this.saved = saved;
        if (BlocksRoom(saved) && ResponseId.Length == 0) saved["response_id"] = WorkspaceIds.New();
    }

    public static bool BlocksRoom(JsonNode? state) => state.GetBoolean("awaiting_status");

    private string ResponseId => saved.GetString("response_id");
    private string QueuedId => saved.GetString("queued_response_id");

    private Stage Current => !BlocksRoom(saved) ? (HasQueued ? Stage.Queued : Stage.Idle) :
        !saved.GetBoolean("response_acknowledged") ? Stage.WaitingForReply :
        saved.GetBoolean("response_posted") ? Stage.Posted : Stage.Replied;

    public bool HasQueued => QueuedId.Length > 0;
    public bool IsActive => Current is Stage.WaitingForReply or Stage.Replied or Stage.Posted;
    public bool Acknowledged => saved.GetBoolean("response_acknowledged");
    public bool ActionPosted => Current == Stage.Posted;
    public bool RequiresPrivateAudience => IsActive && saved.GetBoolean("response_private_audience");
    public bool HasRoomEffect => ActionPosted || saved.GetBoolean("response_room_effect");
    public bool Started => Owns(startedId);
    public bool NeedsRecoveryReminder => Owns(recoveredId);
    public string ActiveId => IsActive ? ResponseId : "";

    public bool Owns(string id) => id.Length > 0 && IsActive && id == ResponseId;

    public bool Restore(IEnumerable<JsonObject> pending, bool blocked)
    {
        if (!IsActive) return false;
        if (!pending.Any(message => IsResponseInput(message, ResponseId))) recoveredId = ResponseId;
        if (!blocked) return false;

        // Older saves could hold the room while Copilot was itself waiting for characters.
        if (!HasQueued) saved["queued_response_id"] = ResponseId;
        saved.Remove("awaiting_status");
        return true;
    }

    public void Accept(string id, bool blocked)
    {
        if (blocked || HasQueued) saved["queued_response_id"] = id;
        if (!blocked) Activate(id);
    }

    public bool Promote(bool greetingPending)
    {
        if (greetingPending || Current != Stage.Queued) return false;
        Activate(QueuedId);
        return true;
    }

    public bool TryStart(IEnumerable<JsonObject> inputs, out bool clearedQueue)
    {
        clearedQueue = false;
        var id = ActiveId;
        if (id.Length == 0 || startedId == id || id != recoveredId && !inputs.Any(input => IsResponseInput(input, id))) return false;
        startedId = id;
        recoveredId = "";
        clearedQueue = QueuedId == id && saved.Remove("queued_response_id");
        return true;
    }

    public void Acknowledge()
    {
        if (IsActive) saved["response_acknowledged"] = true;
    }

    public void MarkActionPosted()
    {
        if (Current == Stage.Replied) saved["response_posted"] = true;
    }

    public void MarkRoomEffect()
    {
        if (IsActive) saved["response_room_effect"] = true;
    }

    public bool KeepPrivateAudience()
    {
        if (!IsActive || RequiresPrivateAudience) return false;
        saved["response_private_audience"] = true;
        return true;
    }

    public (string Id, bool Handoff) Finish()
    {
        var result = (ResponseId, Acknowledged);
        saved.Remove("awaiting_status");
        saved.Remove("response_id");
        saved.Remove("queued_response_id");
        saved.Remove("response_acknowledged");
        saved.Remove("response_posted");
        saved.Remove("response_room_effect");
        saved.Remove("response_private_audience");
        startedId = "";
        recoveredId = "";
        return result;
    }

    private void Activate(string id)
    {
        var carryRoomEffect = (IsActive || ResponseId == id) &&
            (saved.GetBoolean("response_posted") || saved.GetBoolean("response_room_effect"));
        if (ResponseId != id) saved.Remove("response_private_audience");
        saved["awaiting_status"] = true;
        saved["response_id"] = id;
        saved.Remove("response_acknowledged");
        saved.Remove("response_posted");
        if (carryRoomEffect) saved["response_room_effect"] = true;
        else saved.Remove("response_room_effect");
    }

    private static bool IsResponseInput(JsonObject input, string id) =>
        input.GetString("_copilot_response_id") is { Length: > 0 } response ? response == id :
            input.GetString("content").Contains($"\nCurrent responseId: {id}. Reply promptly with updateCopilotStatus", StringComparison.Ordinal) ||
            input.GetString("content").Contains($"\nCurrent response_id: {id}. Reply promptly with update_copilot_status", StringComparison.Ordinal);
}
