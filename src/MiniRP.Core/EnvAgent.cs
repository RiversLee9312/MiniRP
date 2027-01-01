using System.Text.Json.Nodes;

namespace MiniRP.Core;

public sealed class EnvAgent(Workspace world, AgentSession session, PageSource? web = null,
    Func<string, bool, CancellationToken, Task<JsonNode?>>? updateTitle = null,
    Func<bool>? allowManualReplacement = null)
{
    public async Task<string> Run(string input, bool advanceRequested, CancellationToken ct, JsonArray? attachments = null,
        string inputRole = "user", bool allowSilence = false, bool privateInput = false, string? inputId = null)
    {
        lock (world.RoomGate)
        {
            if (LegacyTurnEdits.Read(session, world.State) is { } migrated)
            {
                world.Commit(migrated);
                LegacyTurnEdits.PreserveOriginal(session);
            }
        }
        var skill = new WorldStateSkill(world, updateTitle, allowManualReplacement).Create();
        var system = Instructions(advanceRequested);
        var reference = world.Mode == "ensemble" ? null : "Conversation reference:\n" + session.ToolText(JsonValue.Create(world.Conversation));
        var search = world.SearchEnabled && web is not null && session.Assets is not null
            ? new SearchTurn("direct", "", world, session) : null;
        Task<JsonObject> Ask() => session.Run(system, input,
            skill, ct,
            attachments: attachments, inputRole: inputRole, reference: reference, privateInput: privateInput, inputId: inputId);
        var answer = search is null ? await Ask() : await SearchTurn.InContext(session, search, web!, Ask);
        ct.ThrowIfCancellationRequested();
        if (!allowSilence && string.IsNullOrWhiteSpace(answer.GetString("content")))
            throw new IOException("The model finished without a visible reply.");
        if (search?.Changed == true) search.Commit(world);
        return answer.GetString("content");
    }
    private string Instructions(bool advanceRequested)
    {
        var system = "You are EnvAgent, managing story and established knowledge. Use Storage.getLibraryAssetURL('knowledge', {context:'room'}) and Library.read for the room's knowledge Library in store entries. For room state use kind world, store world, key root. Use Library.modify for edits and call finish() to commit. Prefer await using for Library scopes. Preserve stable record IDs for corrections. The room knowledge Library started from the preset seed and is independent for this room; keep lasting room facts and reference material there. World rules constrain you. Speculation in chat is not established fact. Each successful world edit persists immediately, even if the reply is interrupted. Explain actual changes concisely in the user's language. " +
            "When updating the room title: " + ConversationTitle.Brevity + " " +
            "Decide whether to advance the story using the current request, conversation, established facts, and stage policy. Advance only when they support a concrete next step, and only as far as they support. Leave the phase unchanged for questions and corrections unless they establish that an advancement condition has been met. " +
            (advanceRequested ? "The caller has asked you to consider advancing the story this turn. " : "") +
            "The room calendar follows the real date or advances through a plugin. Update the world Library sim_date only for an explicit date change, including during story advancement.\n" +
            world.WorldText + "\nStage policy:\n" + JsonValues.Serialize(world.Config["stage"]);
        if (updateTitle is not null)
            system += "\nYou own this room's display title. Update the world Library title when a title is requested, when play establishes a topic for an untitled room, or when an automatic title is no longer accurate. Keep it concise and grounded in the story or conversation. Write a topic phrase without copying a message as the title. A conversation update or title request alone never advances the story or requires a visible reply. Preserve user-chosen titles unless the user explicitly requests a new one.";
        if (world.Mode == "ensemble")
            system += "\nManage public group chats through the chats Library. Inspect existing chats and members first. " +
                "Create a chat when the story needs a new group, change its members when who can participate changes, " +
                "and archive a chat when it should leave the active story. Membership and chat changes take effect when the transaction succeeds. " +
                "Characters choose where to post within their memberships. You receive their messages and presence changes through your inbox. " +
                "Use sendMessage to give a character a private instruction or reply only when useful.";
        if (world.EnvironmentChatIdentity is { Length: > 0 } identity)
            system += "\nUse chatSend when a visible announcement is useful. The preset supplies this display identity: " +
                JsonValues.Serialize(JsonValue.Create(identity)) + ". Keep private coordination in sendMessage.";
        return system + "\n" + world.AgentPrompt("env");
    }
}
