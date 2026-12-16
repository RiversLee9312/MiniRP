using System.Text.Json.Nodes;

namespace MiniRP.Core;

public sealed partial class Engine
{
    private void ReadConversationDetails(JsonObject command)
    {
        JsonObject reply;
        try { reply = DescribeConversation(command); }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException or IOException or
            UnauthorizedAccessException or System.Text.Json.JsonException or InvalidDataException or KeyNotFoundException)
        {
            reply = new() { ["error"] = "unavailable" };
        }
        reply["kind"] = "conversation_details";
        reply["request"] = command.GetString("request");
        events.Enqueue(reply);
    }

    private JsonObject DescribeConversation(JsonObject command)
    {
        if (command.GetString("agent") == "model-help")
            return modelHelp.Describe(WorkspaceIds.Require(command.GetString("run")));
        var workspace = Workspace;
        var preset = WorkspaceIds.Require(command.GetString("preset"));
        var room = command.GetString("room");
        var agent = command.GetString("agent");
        var subagent = agent is "search" or "browser" or "search/browser";
        var owner = subagent ? command.GetString("owner") : agent;
        if (owner.Length == 0 && subagent) owner = "chat";
        var scene = command.GetString("conversation");
        var participant = command.GetString("participant");
        var run = command.GetString("run");
        var target = command.GetString("block");
        var presetScope = owner is "preset" or "plugin";
        bool Current() => ReferenceEquals(workspace, Workspace) && preset == workspace.PresetId &&
            (presetScope || room.Length > 0 && room == workspace.ChatId);
        var details = new ConversationDetails();
        string? database = null;
        var role = agent switch { "browser" or "search/browser" => "fetch", "member" or "ensemble" or "archive" or "room" => "chat", _ => agent };
        lock (presetScope ? presetTraceGate : workspace.RoomGate)
        {
            if (!Current()) throw new InvalidOperationException();
            IEnumerable<JsonObject> source;
            if (presetScope)
            {
                if (presetConversation is not { } editor || editor.PresetId != preset) throw new InvalidOperationException();
                source = editor.Blocks.OfType<JsonObject>();
                if (owner == "plugin")
                {
                    if (run.Length == 0) throw new ArgumentException();
                    source = source.Where(block => block.GetString("plugin_run") == run);
                }
                else
                {
                    source = source.Where(block => block.GetString("plugin_run").Length == 0);
                    if (!subagent) database = editor.Database;
                }
            }
            else if (owner == "copilot")
            {
                source = workspace.RoomInfo.GetObject("_copilot").GetArray("trace").OfType<JsonObject>();
                if (!subagent || agent == "search")
                    database = SessionFiles.Conversation(workspace.ChatRoot, subagent ? "copilot-search" : "copilot");
            }
            else if (owner is "chat" or "env")
            {
                source = workspace.StoredBlocks.OfType<JsonObject>().Where(block =>
                {
                    var actor = block.GetString("parent_agent", block.GetString("agent"));
                    return owner == "env" ? actor is "env" or "EnvAgent" : actor is not ("env" or "EnvAgent") && !PresetConversation.IsPreset(block);
                });
                if (!subagent || agent == "search" && owner == "chat") database = SessionFiles.Conversation(workspace.ChatRoot, role);
            }
            else
            {
                var hub = ensemble ?? throw new InvalidOperationException();
                switch (owner)
                {
                    case "room": source = hub.RoomHistory(); break;
                    case "archive": source = hub.ArchivedBlocks(scene).OfType<JsonObject>(); break;
                    case "ensemble": source = hub.Blocks(scene).OfType<JsonObject>(); break;
                    case "member":
                        _ = hub.Agent(participant);
                        source = hub.MemberHistory(participant).Select(entry => entry.Block);
                        if (!subagent || agent == "search") database = hub.Database(participant, role);
                        break;
                    default: throw new ArgumentException();
                }
            }

            bool Matches(JsonObject block)
            {
                var browser = TranscriptProjection.IsBrowserTrace(block);
                var search = block.GetString("agent") is "search" or "SearchAgent";
                return agent switch
                {
                    "search" => search && !browser,
                    "browser" or "search/browser" => browser &&
                        (block.GetString("parent_agent") is "search" or "SearchAgent") == (agent == "search/browser"),
                    "room" or "archive" or "ensemble" => true,
                    _ => !browser && !search
                };
            }
            details.ReadTranscript(source.Where(Matches), target);
        }
        // SQLite reads may wait on a checkpoint. Never hold a conversation lock across them.
        if (database is not null) details.ReadJournal(database, target.Length > 0);
        if (!Current()) throw new InvalidOperationException();
        return details.Describe(target.Length == 0 ? Volatile.Read(ref routing).For(role) : null);
    }
}
