using System.Text.Json.Nodes;

namespace MiniRP.Core;

public sealed partial class Engine
{
    private async Task<JsonNode?> PluginApi(PluginPackage package, JsonObject context, string op, JsonObject args, CancellationToken ct)
    {
        if (op == "waitForCommand")
        {
            var active = commands.Active;
            var blocked = active is not null && context.GetString("_workspace_command") == active.Id;
            return await plugins.WaitForCommand(package, context.GetString("preset"), args, blocked, ct);
        }
        foreach (var name in new[] { "preset", "room", "chat" })
        {
            if (!args.TryGetPropertyValue(name, out var value)) continue;
            if (value is not JsonValue scalar || !scalar.TryGetValue<string>(out var idValue)) WorkspaceIds.Require("");
            else WorkspaceIds.Require(idValue);
        }
        if (PluginRuntime.HarnessActions.TryGetValue(op, out var source))
        {
            PluginRuntime.RequireHostSkill(package, op, source);
            if (args.GetString("action") != PluginRuntime.ResolveHostOperation(op).Method)
                throw new UnauthorizedAccessException("The action does not match the registered operation.");
            if (source == BuiltInSkillIds.PluginDev) return await subagents.Develop(context, args, ct);
            var owner = presetConversation;
            return await subagents.Execute(context, args,
                owner is null ? events.Enqueue : item => Record(item, workerOwner: owner), ct);
        }
        var id = args.GetString("id");
        if (op == "generate")
        {
            var provider = Volatile.Read(ref routing).For("chat") with { MaxOutput = 384, Thinking = false, ReasoningEffort = "" };
            var instructions = args.GetString("system");
            if (instructions.Length > 8192) throw new ArgumentException("Instructions are too long.");
            using var session = agentSessions.OpenForPlugin(package, "plugin-generation", () => provider, context);
            var reply = await session.Run(instructions, RequireText(args), ct, privateInput: true);
            return new JsonObject { ["text"] = reply.GetString("content") };
        }
        if (op == "listPresets")
            return (await catalog).Page("",
                Math.Max(0, args.GetInt32("offset")), Math.Clamp(args.GetInt32("limit", 30), 1, 100), plugins.Scope(package));
        if (op == "getWorldDate")
        {
            var preset = PluginPreset(package, context, args);
            var workspace = new Workspace(Workspace.Root, seedDefaultPreset: false);
            workspace.UsePreset(preset);
            var room = PluginRoom(args, context, preset, workspace.Config.GetString("chat_mode") == "ensemble");
            return await ReadRoomDocument(preset, WorkspaceIds.Require(room),
                (document, _) => WorldCalendar.Snapshot(workspace.Config, document.GetObject("world"), WorldCalendar.Today), ct);
        }
        if (op is "readChat" or "listChats" or "listRooms" or "readRoom")
            return await QueryPluginConversations(op, package, context, args, ct);
        if (op == "readSession") return await ReadPluginSession(package, context, args, id, ct);
        if (op is "createTemporarySession" or "runTemporary" or "closeTemporary")
            return await temporarySessions.Run(package, context, op, args, id, ct);
        return DispatchPluginMutation(package, context, op, args);
    }

    private async Task<JsonNode?> ReadPluginSession(PluginPackage package, JsonObject context, JsonObject args,
        string id, CancellationToken ct)
    {
        var role = args.GetString("agent", context.GetString("agent", "chat"));
        if (!PluginPackage.Agents.Contains(role)) throw new ArgumentException("Unknown session agent.");
        if (role == "temporary") return await temporarySessions.Read(package, args, id, ct);
        var preset = PluginPreset(package, context, args);
        var file = SessionFile(role, preset, args, context);
        if (!File.Exists(file)) return new JsonArray();
        using var db = MemoryDb.ReadOnly(file);
        return db.HasEntriesTable() ? PageMessages(AgentSession.ReadHistory(db), args) : new JsonArray();
    }

    private JsonObject DispatchPluginMutation(PluginPackage package, JsonObject context, string op, JsonObject args)
    {
        if (context.GetBoolean("_private_ensemble_dm"))
            throw new UnauthorizedAccessException("Room mutations are unavailable in the private chat.");
        var agent = op == "setWorldDate" ? "env" : args.GetString("agent", context.GetString("agent", "chat"));
        if (agent is not ("chat" or "env" or "preset"))
            throw new ArgumentException("Choose a conversation agent.");
        var targetPreset = op == "createPreset" ? "" : WorkspaceIds.Require(args.GetString("preset",
            context.GetString("preset")));
        plugins.RequireScope(package, targetPreset);
        var activePreset = Workspace.PresetId == targetPreset;
        var grouped = targetPreset.Length > 0 && IsEnsemblePreset(targetPreset);
        var target = PluginRoom(args, context, targetPreset, grouped);
        if (target.Length > 0) WorkspaceIds.Require(target);
        else if (op is not ("createChat" or "createRoom" or "createPreset"))
            throw new ArgumentException("This operation needs a room or a regular chat.");
        var conversation = grouped ? PluginChat(args, context, targetPreset, target) : "";
        if (grouped && op == "createChat")
            throw new InvalidOperationException("Use createRoom for an ensemble room. EnvAgent creates and assigns the chats inside it.");
        if (op == "createRoom" && !grouped)
            throw new InvalidOperationException("Use createChat for a regular preset.");
        if (grouped && op == "branchChat")
            throw new InvalidOperationException("Branching is available for regular chats.");
        var communicates = agent == "chat" && op is "send" or "insertSystemMessage" or "steer";
        if (communicates)
        {
            if (grouped && conversation.Length == 0 && !(op == "insertSystemMessage" && args.GetString("participant").Length > 0))
                throw new ArgumentException("Choose a chat inside the room.");
            RequirePluginMembership(context, target, conversation, args);
        }
        if (op == "steer")
        {
            if (agent is "chat" or "env")
            {
                var workspace = Workspace;
                lock (workspace.RoomGate)
                {
                    if (!ReferenceEquals(workspace, Workspace) || !activePreset ||
                        !plugins.WhileCurrent(package, targetPreset, () => QueuePluginRoomSteer(
                            package.Id, agent, target, conversation, RequireText(args), args.GetBoolean("system"))))
                        throw new InvalidOperationException("Choose an active room agent to receive the message.");
                }
                return new JsonObject { ["accepted"] = true };
            }
            if (!activePreset || !plugins.WhileCurrent(package, targetPreset, () => InteractiveInbox(agent)?.TryPost(target, agent, new()
                { ["text"] = RequireText(args), ["role"] = args.GetBoolean("system") ? "system" : "user" },
                    agent == "chat" ? conversation : "") == true))
                throw new InvalidOperationException("That conversation is not generating.");
            return new JsonObject { ["accepted"] = true };
        }
        if (op == "insertSystemMessage" && activePreset && (agent != "chat" || ensemble is null) &&
            plugins.WhileCurrent(package, targetPreset, () => InteractiveInbox(agent)?.TryPost(target, agent, new()
            { ["text"] = RequireText(args), ["role"] = "system" }) == true))
            return new JsonObject { ["accepted"] = true };
        if (op == "setWorldDate")
        {
            _ = WorldCalendar.RequireDate(args.GetString("date"));
            if (!activePreset || target != Workspace.ChatId) throw new InvalidOperationException("Choose the active room.");
            WorldCalendar.RequirePluginMode(Workspace.Config);
        }
        // Only copy the domain payload. Never forward client routing, replay
        // mode, hidden input or other engine flags through the plugin boundary.
        var command = new JsonObject();
        (string operation, string[] fields) = op switch
        {
            "send" => ("message", ["text", "role", "stage"]),
            "insertSystemMessage" => ("system_message", ["text", "participant"]),
            "renameChat" or "renameRoom" => (op == "renameChat" && grouped ? "rename_ensemble_chat" : "rename",
                ["name", "_library_expected"]),
            "setWorldDate" => ("set_world_date", ["date", "_library_expected"]),
            "createPreset" => ("create_preset", ["name"]),
            "branchChat" => ("branch", ["block"]),
            "createChat" or "createRoom" => ("select_chat", Array.Empty<string>()),
            "generateTitle" => ("generate_title", Array.Empty<string>()),
            _ => throw new ArgumentException("Unknown workspace operation.")
        };
        foreach (var field in fields)
            if (args.TryGetPropertyValue(field, out var value)) command[field] = value?.DeepClone();
        if (communicates && context.GetBoolean("_ensemble") && context.GetString("participant") is { Length: > 0 } member)
            command["_character_origin"] = new JsonObject { ["_ensemble"] = true, ["room"] = context.GetString("room"), ["participant"] = member };
        command["chat"] = op is "createChat" or "createRoom" or "createPreset" ? "" : target;
        command["conversation"] = conversation;
        command["preset"] = targetPreset;
        command["_plugin"] = package.Id;
        command["agent"] = agent;
        command["action"] = op;
        command["op"] = operation;
        command["request"] = WorkspaceIds.New();
        if (op == "insertSystemMessage") command["_hidden_notice"] = true;
        if (op == "send")
        {
            if (args["attachments"] is JsonArray files)
            {
                var attachments = new JsonArray();
                foreach (var file in files)
                {
                    var attachment = new JsonObject
                    {
                        ["id"] = file.GetString("id"), ["name"] = file.GetString("name"), ["mime"] = file.GetString("mime")
                    };
                    if (file.GetString("type") is { Length: > 0 } type)
                    {
                        attachment["type"] = type;
                        attachment["plugin"] = package.Id;
                    }
                    attachments.AddNode(attachment);
                }
                command["attachments"] = attachments;
            }
            if (command.GetArray("attachments").Count == 0 || args.GetString("text").Length > 0) _ = RequireText(args);
        }
        if (op == "insertSystemMessage") _ = RequireText(args);
        // Mutations can be requested from a tool callback while the workspace queue is occupied.
        plugins.QueueMutation(package, context.GetString("preset"), command, commands);
        return new JsonObject { ["queued"] = true, ["request"] = command.GetString("request") };
    }

    private void VerifySessionLibraryMutation(JsonObject command)
    {
        RequirePreset(command); RequireActiveChat(command);
        var action = command.GetString("action");
        string current;
        lock (Workspace.RoomGate)
        {
            if (action == "setWorldDate")
                current = WorldCalendar.Snapshot(Workspace.Config, Workspace.RoomInfo.GetObject("world"), WorldCalendar.Today).GetString("date");
            else if (action == "renameChat" && ensemble is { } hub)
            {
                lock (hub.SyncRoot)
                {
                    var conversation = command.GetString("conversation");
                    if (hub.PrivateParticipant(conversation).Length > 0) throw new UnauthorizedAccessException("A direct chat is private.");
                    current = hub.Chat(conversation).GetString("name");
                }
            }
            else if (action is "renameChat" or "renameRoom") current = Workspace.RoomInfo.GetString("name");
            else throw new UnauthorizedAccessException("Invalid Library mutation.");
        }
        if (current != command.GetString("_library_expected")) throw new InvalidOperationException("The session changed. Open a fresh Library.");
    }

    private string SessionFile(string role, string preset, JsonObject args, JsonObject context)
    {
        if (role == "preset") return SessionFiles.PresetDatabase(SessionFiles.PresetDirectory(Workspace.Root, preset));
        var grouped = IsEnsemblePreset(preset);
        var room = WorkspaceIds.Require(PluginRoom(args, context, preset, grouped));
        var root = Path.Combine(Workspace.Root, "conversations", preset, room);
        var participant = args.GetString("participant", room == context.GetString("room") && preset == context.GetString("preset")
            ? context.GetString("participant") : "");
        if (role is "chat" or "search")
        {
            if (grouped)
                return participant.Length > 0 ? SessionFiles.Ensemble(root, participant, role)
                    : throw new ArgumentException("Choose a character in this room.");
            if (participant.Length > 0) throw new ArgumentException("A regular conversation has no character sessions.");
        }
        if (role == "fetch")
        {
            var job = args.GetString("id", context.GetString("session"));
            return SessionFiles.Fetch(root, job.StartsWith("fetch-", StringComparison.Ordinal) ? job[6..] : job);
        }
        return SessionFiles.Conversation(root, role);
    }

    private string PluginPreset(PluginPackage package, JsonObject context, JsonObject args)
    {
        var preset = WorkspaceIds.Require(args.GetString("preset", context.GetString("preset")));
        plugins.RequireScope(package, preset);
        return preset;
    }

    private static string RequireText(JsonObject args) => args.GetString("text").Trim() is { Length: > 0 and <= 64000 } text ?
        text : throw new ArgumentException("Provide between 1 and 64,000 characters.");

    private static JsonArray PageMessages(IEnumerable<JsonNode?> messages, JsonObject args) =>
        new(messages.Where(SessionHistory.IsVisible)
            .Skip(Math.Max(0, args.GetInt32("offset"))).Take(Math.Clamp(args.GetInt32("limit", 30), 1, 100))
            .Select(item => (JsonNode?)new JsonObject { ["role"] = item.GetString("role"), ["agent"] = item.GetString("agent"),
                ["participant"] = JsonValues.Clone(item?["participant"]), ["speaker"] = JsonValues.Clone(item?["speaker"]),
                ["text"] = item.GetString("content") is var text ? text[..Math.Min(8192, text.Length)] : "" }).ToArray());

}
