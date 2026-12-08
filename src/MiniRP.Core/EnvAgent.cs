using System.Text.Json.Nodes;
namespace MiniRP.Core;

public sealed class EnvAgent(Workspace world, AgentSession session, PageSource? web = null,
    Func<string, bool, CancellationToken, Task<JsonNode?>>? updateTitle = null)
{
    public async Task<string> Run(string input, bool advanceRequested, CancellationToken ct, JsonArray? attachments = null,
        string inputRole = "user", bool allowSilence = false, bool privateInput = false, string? inputId = null)
    {
        var interaction = InteractiveRun.For(session);
        var checkpoint = interaction?.ReadStage();
        var initial = checkpoint?["initial"] as JsonObject ?? world.State;
        var state = (JsonObject)(checkpoint?["staged"] as JsonObject ?? initial).DeepClone();
        if (interaction is not null)
            interaction.CaptureStage = () => new() { ["initial"] = initial.DeepClone(), ["staged"] = state.DeepClone() };
        var tools = new JsonArray(
            Tools.Define("inspect_world", "Inspect the phase and room calendar. Look up established facts with search_library."),
            Tools.Define("set_phase", "Set current world state.", new()
            {
                ["phase"] = Tools.String()
            }, "phase"),
            Tools.Define("set_date", "Manually set the room date when explicitly requested. Use YYYY-MM-DD. In real date mode this override lasts until the next local day.", new()
            {
                ["date"] = Tools.String()
            }, "date"));
        if (updateTitle is not null)
            tools.AddNode(Tools.Define("set_room_title",
                "Set the current room's concise display title in the user's language. Set replace_manual only when the user explicitly asks to rename or regenerate a manually chosen title.",
                new() { ["title"] = Tools.String(), ["replace_manual"] = Tools.Boolean() }, "title"));
        if (session.Assets is null)
            foreach (var tool in RoomFacts.CompatibilityTools()) tools.AddNode(tool);
        if (!world.AgenticSearch)
        {
            tools.AddNode(Tools.Define("set_chat_search_guidance", "Replace session-local ChatAgent search guidance for this world. Use an empty string to clear it.", new()
            {
                ["guidance"] = Tools.String()
            }, "guidance"));
        }
        Task<JsonNode?> Apply(string name, JsonObject a, CancellationToken token)
        {
            string Required(string key) => string.IsNullOrWhiteSpace(a.GetString(key)) ? throw new ArgumentException(key + " required") : a.GetString(key);
            if (name == "inspect_world")
            {
                return Task.FromResult<JsonNode?>(new JsonObject
                {
                    ["phase"] = state.GetString("phase"),
                    ["sim_date"] = WorldCalendar.Render(WorldCalendar.Date(world.Config, state, WorldCalendar.Today)),
                    ["date_mode"] = WorldCalendar.Mode(world.Config),
                    ["title"] = world.Chat.GetString("name"),
                    ["facts_library"] = RoomFacts.Library
                });
            }
            if (name == "set_room_title" && updateTitle is not null)
                return updateTitle(Required("title"), a.GetBoolean("replace_manual"), token);

            if (name == "set_chat_search_guidance" && !world.AgenticSearch)
            {
                state["chat_search_guidance"] = a.GetString("guidance");
                return Task.FromResult<JsonNode?>(new JsonObject { ["staged"] = true });
            }

            if (session.Assets is null && name is ("add_fact" or "replace_fact" or "remove_fact"))
            {
                if (!PluginRuntime.CanUseCoreLibrary(RoomFacts.Key, "env", write: true))
                    throw new UnauthorizedAccessException("World facts are read-only for this Agent.");
                return Task.FromResult<JsonNode?>(new RoomFacts(state).LegacyEdit(name, a));
            }
            else if (name == "set_phase")
            {
                state["phase"] = Required("phase");
            }
            else if (name == "set_date")
            {
                var date = WorldCalendar.RequireDate(a.GetString("date"));
                WorldCalendar.Set(world.Config, state, date, WorldCalendar.Today);
                return Task.FromResult<JsonNode?>(new JsonObject { ["staged"] = true, ["date"] = WorldCalendar.Render(date) });
            }
            else
            {
                throw new ArgumentException("unknown tool");
            }

            return Task.FromResult<JsonNode?>(new JsonObject { ["staged"] = true });
        }
        var system = "You are EnvAgent, managing story and established facts. Use search_library to look up facts in the World facts library. Write changes that happened during play there with write_library_entry; reuse the entry Asset URL for corrections. Put lasting reference material that belongs to the preset in Preset knowledge. World rules constrain you. Speculation in chat is not established fact. Room fact, phase and date edits are staged and committed on successful completion. Explain actual changes concisely in the user's language. " +
            "Decide whether to advance the story using the current request, conversation, established facts, and stage policy. Advance only when they support a concrete next step, and only as far as they support. Leave the phase unchanged for questions and corrections unless they establish that an advancement condition has been met. " +
            (advanceRequested ? "The caller has asked you to consider advancing the story this turn. " : "") +
            "The room calendar follows the real date or advances through a plugin. Use set_date only for an explicit date change, including during story advancement.\n" +
            world.WorldText + "\nStage policy:\n" + JsonValues.Serialize(world.Config["stage"]);
        if (updateTitle is not null)
            system += "\nYou own this room's display title. Use set_room_title when a title is requested, when play establishes a topic for an untitled room, or when an automatic title is no longer accurate. Keep it concise and grounded in the story or conversation. A title request alone never advances the story. Preserve user-chosen titles unless the user requests a new one.";
        if (world.Mode == "ensemble")
            system += "\nManage public group chats with ensemble-management. Inspect existing chats and members first. " +
                "Create a chat when the story needs a new group, change its members when who can participate changes, " +
                "and archive a chat when it should leave the active story. Membership and chat changes take effect when the tool succeeds. " +
                "Characters choose where to post within their memberships. You receive their messages and presence changes through your inbox. " +
                "Use send_message to give a character a private instruction or reply only when useful.";
        if (world.EnvironmentChatIdentity is { Length: > 0 } identity)
            system += "\nUse chat_send when a visible announcement is useful. The preset supplies this display identity: " +
                JsonValues.Serialize(JsonValue.Create(identity)) + ". Keep private coordination in send_message.";
        if (!world.AgenticSearch)
        {
            system += "\nChatAgent handles search directly. When changes affect search, use set_chat_search_guidance to explain how ChatAgent should apply current canon, interpret real sources, use simulated pages, and keep caches consistent. Preserve unrelated guidance and the preset's base prompt.";
        }
        var reference = world.Mode == "ensemble" ? null : "Conversation reference:\n" + session.ToolText(JsonValue.Create(world.Conversation));
        var research = web is not null && session.Assets is not null ? new SearchTurn("direct", "", world, session) : null;
        Task<JsonObject> Ask() => session.Run(system + "\n" + world.AgentPrompt("env"), input,
            new AgentSkill("world-state", "Inspect and edit the staged world state.", tools, Apply, Required: true) { UsesSessionState = true }, ct,
            attachments: attachments, inputRole: inputRole, reference: reference, privateInput: privateInput, inputId: inputId);
        var assets = session.Assets;
        if (assets is not null) assets.StagedFacts = state;
        JsonObject answer;
        try { answer = research is null ? await Ask() : await SearchAgent.InResearch(session, research, web!, Ask); }
        finally { if (assets is not null) assets.StagedFacts = null; }
        ct.ThrowIfCancellationRequested();
        if (!allowSilence && string.IsNullOrWhiteSpace(answer.GetString("content")))
        {
            throw new IOException("Empty response. Changes not saved.");
        }

        if (!JsonNode.DeepEquals(initial, state) || research?.Changed == true)
        {
            lock (world.RoomGate)
            {
                // A room character may have committed research while the world turn was running.
                var current = InteractiveRun.Merge(world.State, initial, state);
                research?.MergeInto(current);
                world.Commit(current);
            }
        }
        return answer.GetString("content");
    }
}
