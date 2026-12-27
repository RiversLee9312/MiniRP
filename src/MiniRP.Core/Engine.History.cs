using System.Text.Json.Nodes;

namespace MiniRP.Core;

public sealed partial class Engine
{
    private bool WebHistory => Volatile.Read(ref routing).Settings.GetBoolean("_web_transcripts");
    private bool AndroidTranscriptPaging => Volatile.Read(ref routing).Settings.GetBoolean("_android_transcripts");
    private bool AndroidHistory => ensemble is null && Workspace.ChatId.Length > 0 && AndroidTranscriptPaging;

    private void RecordWebDisplay(JsonObject item, Dictionary<string, JsonObject> blocks, string conversation, Workspace workspace)
    {
        if ((WebHistory || AndroidHistory) && (item.GetString("kind") == "open_ui_card" || ToolTrace.IsEvent(item)) &&
            blocks.TryGetValue(item.GetString("block"), out var block))
            transcriptProjection.TrackDisplay(block, item.GetString("block"), conversation, workspace);
    }

    private JsonObject ProjectEnsembleTranscript(JsonObject item, EnsembleConversation hub, string conversation)
    {
        lock (hub.SyncRoot)
        lock (presetTraceGate)
            return transcriptProjection.ProjectEnsemble(Workspace, item, hub, conversation, WebHistory);
    }

    private void TranscriptCheckpoint()
    {
        var reply = new JsonObject { ["kind"] = "transcript_checkpoint" };
        var workspace = Workspace;
        try
        {
            if (!WebHistory) return;
            lock (workspace.RoomGate)
            lock (presetTraceGate)
            {
                var history = new JsonObject();
                var panes = new JsonObject();
                void Project(string pane, IList<JsonNode?> source, string conversation = "", bool messagesOnly = false)
                {
                    var blocks = new JsonArray();
                    transcriptProjection.ProjectPane(workspace, pane, source, history, blocks, conversation, preserveRunning: true, messagesOnly: messagesOnly);
                    panes[pane] = blocks;
                }
                if (workspace.ChatId.Length > 0)
                {
                    var blocks = workspace.StoredBlocks;
                    Project("chat", blocks);
                    Project("env", blocks);
                }
                if (presetConversation is { } preset) Project("preset", preset.Blocks);
                var selected = activeEnsembleChat;
                if (selected.Length > 0 && ensemble is { } room)
                    Project("ensemble", room.Blocks(selected), selected, messagesOnly: true);
                reply["preset"] = workspace.PresetId;
                reply["chat"] = workspace.ChatId;
                reply["conversation"] = selected;
                reply["panes"] = panes;
                reply["history"] = history;
                if (ensemble is { } group)
                {
                    reply["activity"] = Volatile.Read(ref roomActivity)?.Snapshot() ?? new JsonArray();
                    reply["private_in_story"] = true;
                    if (selected.Length > 0 && group.PrivateParticipant(selected) is { Length: > 0 } participant)
                        reply["private_participant"] = participant;
                }
            }
        }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            reply["error"] = error.Message;
        }
        finally { events.Enqueue(reply); }
    }

    private void TranscriptPage(JsonObject command)
    {
        var reply = new JsonObject { ["kind"] = "transcript_page", ["request"] = command.GetString("request") };
        try
        {
            var web = WebHistory;
            var android = command.GetString("agent") == "preset" ? AndroidTranscriptPaging : AndroidHistory;
            if (!web && !android) throw new InvalidOperationException("Transcript history is unavailable.");
            transcriptProjection.ReadPage(command, reply, presetTraceGate, android: !web);
        }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            reply["error"] = error.Message;
        }
        events.Enqueue(reply);
    }

    private void ReadPresetActivity(JsonObject command)
    {
        var reply = new JsonObject { ["kind"] = "preset_activity", ["request"] = command.GetString("request") };
        try
        {
            var preset = WorkspaceIds.Require(command.GetString("preset"));
            var run = command.GetString("run");
            lock (presetTraceGate)
            {
                var workspace = Workspace;
                if (!WebHistory || workspace.PresetId != preset || presetConversation is not { } owner || owner.PresetId != preset)
                    throw new InvalidOperationException("The displayed preset has changed.");
                transcriptProjection.ReadPresetActivity(workspace, owner.Blocks, run, command, reply);
                if (!ReferenceEquals(workspace, Workspace))
                    throw new InvalidOperationException("The displayed preset has changed.");
            }
        }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            reply["error"] = error.Message;
        }
        events.Enqueue(reply);
    }

    private void ReadEnsembleArchive(JsonObject command)
    {
        var reply = new JsonObject { ["kind"] = "ensemble_archive", ["request"] = command.GetString("request") };
        try
        {
            var preset = WorkspaceIds.Require(command.GetString("preset"));
            var room = WorkspaceIds.Require(command.GetString("room"));
            var workspace = Workspace;
            var hub = ensemble;
            lock (workspace.RoomGate)
            {
                if (!ReferenceEquals(workspace, Workspace) || !ReferenceEquals(hub, ensemble) ||
                    workspace.PresetId != preset || workspace.ChatId != room || hub is null)
                    throw new InvalidOperationException("The room has changed.");
                transcriptProjection.ReadArchive(workspace, hub, command, reply);
            }
        }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            reply["error"] = error.Message;
        }
        events.Enqueue(reply);
    }
}
