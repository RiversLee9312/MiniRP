using System.Text.Json.Nodes;

namespace MiniRP.Core;

public sealed partial class Engine
{
    private void Record(JsonObject item, JsonArray? destination = null, SessionModelInfo? sessionInfo = null,
        PresetConversation? workerOwner = null)
    {
        displayAssets.Index(Workspace, item, item.GetString("block"), item.GetString("conversation"), workerOwner?.PresetId);
        if (workerOwner is not null || PresetConversation.IsPreset(item))
        {
            lock (presetTraceGate)
            {
                var owner = workerOwner ?? presetConversation!;
                var blocks = workerOwner is null ? trace : owner.WorkerTrace;
                var recorded = TranscriptTrace.Record(item, blocks, owner.Blocks, owner.Journal);
                if (workerOwner is null) Emit(item, sessionInfo);
                else events.Enqueue(ToolTraceEvent(item, owner.PresetId));
                if (!recorded) return;
                if (owner.PresetId == Workspace.PresetId) RecordWebDisplay(item, blocks, "", Workspace);
                if (workerOwner is not null && item.GetString("kind") == "plugin_agent_status" && item.GetString("status") != "running")
                {
                    var run = item.GetString("plugin_run");
                    foreach (var id in owner.WorkerTrace.Keys.Where(id => id == run || id.StartsWith(run + "-", StringComparison.Ordinal)).ToArray())
                        owner.WorkerTrace.Remove(id);
                    owner.Save();
                }
            }
            return;
        }
        lock (Workspace.RoomGate)
        {
            if (destination is null) Workspace.Chat["blocks"] ??= new JsonArray();
            TranscriptTrace.Record(item, trace, destination ?? Workspace.Chat.GetArray("blocks"), Workspace.TraceJournal);
            Emit(item, sessionInfo);
            RecordWebDisplay(item, trace, item.GetString("conversation"), Workspace);
        }
    }

    private PresetConversation LoadPresetConversation(Workspace workspace)
    {
        var preset = workspace.PresetId;
        if (presetTraces.TryGetValue(preset, out var previous) && previous.TryGetTarget(out var existing)) return existing;
        var conversation = new PresetConversation(workspace);
        conversation.Load(workspace);
        presetTraces[preset] = new(conversation);
        return conversation;
    }

    private bool HasPresetTrace()
    {
        lock (presetTraceGate) return presetConversation?.Blocks.Count > 0;
    }

    private void SavePresetTrace()
    {
        lock (presetTraceGate) presetConversation?.Save();
    }

    private void FinishPendingTrace(string message, string role = "")
    {
        lock (Workspace.RoomGate)
        foreach (var block in trace.Values.Where(block => block.GetBoolean("running") &&
            !block.GetBoolean(ToolTrace.ExecutionOwned) &&
            (role.Length == 0 || TraceBelongsTo(block, role))).ToArray())
        {
            Record(new()
            {
                ["kind"] = block.GetBoolean("compaction") ? "context_trace" : "tool_end",
                ["agent"] = block.GetString("agent"),
                ["block"] = block.GetString("id"),
                ["chat"] = JsonValues.Clone(block["chat"]),
                ["conversation"] = JsonValues.Clone(block["conversation"]),
                ["name"] = block.GetString("tool"),
                ["text"] = message
            });
        }
    }

    private static bool TraceBelongsTo(JsonObject block, string role)
    {
        var owner = block.GetString("parent_agent", block.GetString("agent"));
        return role switch
        {
            "chat" => owner is "ChatAgent" or "SearchAgent" or "BrowserAgent",
            "env" => owner == "EnvAgent",
            "preset" => owner == "PresetAgent",
            _ => false
        };
    }

    private void RecordReplyEnd(string role, int turnStart, string answer, string? reply)
    {
        lock (role == "preset" ? presetTraceGate : Workspace.RoomGate)
        {
            var blocks = role == "preset" ? presetConversation!.Blocks : Workspace.Chat.GetArray("blocks");
            if (turnStart < blocks.Count && (reply is null || !blocks.Any(block => block.GetString("id") == reply)))
                RecordReplyEnd(role, blocks, turnStart, answer, reply);
        }
    }

    private void RecordReplyEnd(string role, JsonArray blocks, int turnStart, string answer, string? reply)
    {
        var owner = role switch { "env" => "EnvAgent", "preset" => "PresetAgent", _ => "ChatAgent" };
        var prose = blocks.Skip(turnStart).OfType<JsonObject>()
            .Where(block => block.GetString("agent") == owner && !block.GetBoolean("retrying") && !block.GetBoolean("interrupted") && !TranscriptProjection.IsBrowserTrace(block))
            .Select(block => block.GetString("content"))
            .Where(content => !string.IsNullOrWhiteSpace(content))
            .ToArray();
        var visible = prose.Length switch
        {
            0 => answer,
            1 => prose[0],
            _ => string.Join("\n\n", prose.Select(content => content.Trim('\r', '\n')))
        };
        var retry = blocks.Skip(turnStart).LastOrDefault(block => block.GetString("kind") == "user" &&
            block.GetString("agent") == role && block.GetString("version").Length > 0);
        var end = new JsonObject
        {
            ["id"] = reply ?? JsonValues.NewId(),
            ["kind"] = "reply_end",
            ["agent"] = role,
            ["reply"] = visible,
            ["first_block"] = blocks[turnStart].GetString("id"),
            ["retry_block"] = retry.GetString("id"),
            ["message_index"] = Workspace.Chat.GetArray("messages").Count,
            ["version"] = role == "preset" ? PresetConversation.Capture(Workspace, sessions[role]) :
                ConversationVersions.Capture(Workspace, sessions)
        };
        Workspace.StampMessage(end);
        blocks.AddNode(end);
        var visibleEnd = (JsonObject)end.DeepClone();
        ProjectRetries(Workspace, visibleEnd, "");
        Emit(visibleEnd);
    }

    private void PreviewSteer(string agent, JsonObject message, string conversation = "") => events.Enqueue(new()
    {
        ["kind"] = "steer_queued", ["chat"] = Workspace.ChatId, ["preset"] = Workspace.PresetId,
        ["conversation"] = conversation,
        ["item"] = new JsonObject
        {
            ["id"] = message.GetString(TurnInbox.QueuedBlockId), ["kind"] = message.GetString("role", "user"),
            ["agent"] = agent, ["content"] = message.GetString("text"),
            ["attachments"] = message.GetArray("attachments").DeepClone(),
            ["interjection"] = message.GetString("role", "user") == "user"
        }
    });

    private void RecordInput(string agent, string input, string role, JsonArray attachments, bool checkpoint,
        JsonObject? openUiAction = null, bool consumeDraft = false, string? blockId = null, bool interjection = false, string? speaker = null, bool paused = false,
        Action<JsonObject, JsonObject>? beforePublish = null, Action<string>? onReplayInput = null)
    {
        lock (Workspace.RoomGate)
        {
            Workspace.Chat["messages"] ??= new JsonArray();
            Workspace.Chat["blocks"] ??= new JsonArray();
            var messages = Workspace.Chat.GetArray("messages");
            var block = new JsonObject { ["id"] = blockId ?? JsonValues.NewId(), ["kind"] = role, ["agent"] = agent, ["content"] = input };
            if (checkpoint)
            {
                block["version"] = agent == "preset" ? PresetConversation.Capture(Workspace, sessions[agent], paused) :
                    ConversationVersions.Capture(Workspace, sessions, paused: paused);
                block["message_index"] = messages.Count;
            }
            Workspace.StampMessage(block);
            var message = new JsonObject { ["role"] = role, ["agent"] = agent, ["content"] = input };
            if (speaker is not null)
            {
                block["speaker"] = speaker;
                message["speaker"] = speaker;
                message["id"] = block.GetString("id");
                message["sent_at_ms"] = block["sent_at_ms"]!.DeepClone();
            }
            AgentMessageAttachments.Attach(block);
            block.Remove("_shared_assets");
            AgentMessageAttachments.Attach(message);
            if (interjection)
            {
                block["interjection"] = true;
                message["interjection"] = true;
            }
            if (openUiAction is not null) block["open_ui_action"] = openUiAction.DeepClone();
            if (attachments.Count > 0)
            {
                block["attachments"] = attachments.DeepClone();
                message["attachments"] = attachments.DeepClone();
            }
            beforePublish?.Invoke(block, message);
            if (agent == "preset")
            {
                lock (presetTraceGate)
                {
                    presetConversation!.Blocks.AddNode(block);
                    presetConversation.Save();
                    if (consumeDraft) presetConversation.ConsumeDraft();
                }
            }
            else
            {
                if (consumeDraft && Workspace.Chat["draft"].GetString("agent", "chat") == agent) Workspace.Chat.Remove("draft");
                messages.AddNode(message);
                Workspace.Chat.GetArray("blocks").AddNode(block);
                Workspace.Save();
            }
            if (checkpoint) onReplayInput?.Invoke(block.GetString("id"));
            var item = new JsonObject { ["kind"] = role, ["agent"] = agent, ["text"] = input, ["block"] = block.GetString("id"),
                ["version"] = block.GetString("version"), ["attachments"] = attachments.DeepClone() };
            AgentMessageAttachments.Attach(item);
            item.Remove("_shared_assets");
            item["sent_at_ms"] = block["sent_at_ms"]!.DeepClone();
            if (speaker is not null) item["speaker"] = speaker;
            if (interjection) item["interjection"] = true;
            ProjectRetries(Workspace, item, "");
            Emit(item);
        }
    }
}
