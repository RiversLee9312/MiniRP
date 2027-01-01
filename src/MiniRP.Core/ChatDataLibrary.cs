using System.Text.Json;
using System.Text.Json.Nodes;

namespace MiniRP.Core;

// Projects only the chats and history already visible through the owning Skill.
internal enum ChatProjection { Directory, Chats, Participation, History, Create, Remove, SetMembers }

internal static class ChatDataLibrary
{
    internal static Task<AgentLibraryBridge.Resource?> Open(string kind, JsonObject scope, bool manage,
        object gate, Func<ChatProjection, JsonObject, CancellationToken, JsonNode?> invoke, CancellationToken ct,
        bool includeParticipation = true, Action<ChatProjection, JsonObject>? validateMutation = null, Func<string, int>? historyStart = null,
        Func<string>? defaultChat = null, string? roomPath = null, ChatAudience? audience = null, string member = "",
        Workspace? workspace = null, Action<string?>? chatsChanged = null)
    {
        if (kind != "chats") return Task.FromResult<AgentLibraryBridge.Resource?>(null);
        var view = "";
        if (scope.ContainsKey("view"))
        {
            view = scope.GetString("view");
            scope = (JsonObject)scope.DeepClone();
            scope.Remove("view");
            if (view is "directory" or "manage")
            {
                if (scope.Count != 0) throw new ArgumentException("This chats view does not accept filters.");
                if (manage != (view == "manage")) return Task.FromResult<AgentLibraryBridge.Resource?>(null);
            }
            else if (view == "history" && !manage)
            {
                if (scope.ContainsKey("history") || scope.ContainsKey("chat") == scope.ContainsKey("current"))
                    throw new ArgumentException("Choose one authorized Chat UUID or set current to true.");
                if (scope.TryGetPropertyValue("query", out var query) && (query is not JsonValue text || !text.TryGetValue<string>(out _)) ||
                    scope.TryGetPropertyValue("before", out var before) && (before is not JsonValue start || !start.TryGetValue<int>(out _)) ||
                    scope.TryGetPropertyValue("limit", out var limit) && (limit is not JsonValue count || !count.TryGetValue<int>(out _)))
                    throw new ArgumentException("Supply a text query and integer paging bounds.");
                if (scope.Remove("current", out var current))
                {
                    if (current is not JsonValue flag || !flag.TryGetValue<bool>(out var useCurrent) || !useCurrent)
                        throw new ArgumentException("Set current to true to select the current Chat.");
                    lock (gate) scope["chat"] = CurrentChat(ct);
                }
                WorkspaceIds.Require(scope.GetString("chat"));
                scope["history"] = true;
            }
            else if (view == "history") return Task.FromResult<AgentLibraryBridge.Resource?>(null);
            else throw new ArgumentException("Choose a chats view listed by Storage.listLibraries().");
        }
        if (scope.Any(pair => pair.Key is not ("chat" or "query" or "before" or "limit" or "history"))) throw new ArgumentException("Invalid chats Library scope.");
        if (manage && scope.Count != 0) return Task.FromResult<AgentLibraryBridge.Resource?>(null);
        // Pin implicit history reads to the selected chat for the lifetime of this handle.
        if (scope.GetBoolean("history") && !scope.ContainsKey("chat"))
        {
            scope = (JsonObject)scope.DeepClone();
            lock (gate) scope["chat"] = CurrentChat(ct);
        }
        if (IsManagedRoom(roomPath, workspace))
            return OpenManaged(scope, view, manage, gate, includeParticipation, historyStart, defaultChat, roomPath!, audience, member, workspace, invoke, ct, chatsChanged);
        return Task.FromResult(OpenProjection(scope, manage, gate, invoke, ct, includeParticipation, validateMutation,
            historyStart, roomPath, audience, member, view));

        string CurrentChat(CancellationToken token)
        {
            if (defaultChat is not null) return defaultChat();
            return (invoke(ChatProjection.Chats, new(), token) as JsonArray)?.OfType<JsonObject>()
                .SingleOrDefault(item => item.GetBoolean("current"))?.GetString("id")
                ?? throw new UnauthorizedAccessException("Choose a Chat UUID from the directory.");
        }
    }

    private static bool IsManagedRoom(string? roomPath, Workspace? workspace)
    {
        if (roomPath is null || !WorkspaceIds.IsValid(Path.GetFileName(roomPath))) return false;
        if (ChatsLibrary.Exists(roomPath)) return true;
        if (workspace is not null && workspace.Chat.TryGetPropertyValue("ensemble", out var ensemble) && ensemble is JsonObject)
            return true;
        var roomJson = roomPath + ".json";
        if (!RoomLibrary.Exists(roomJson)) return false;
        return RoomLibrary.Read(roomJson, headerOnly: true).TryGetPropertyValue("ensemble", out var legacy) && legacy is not null;
    }

    private static JsonObject View(string name) => new()
    {
        ["type"] = "object", ["additionalProperties"] = false, ["required"] = new JsonArray("view"),
        ["properties"] = new JsonObject { ["view"] = new JsonObject { ["type"] = "string", ["const"] = name } }
    };

    internal static IReadOnlyList<LibraryDiscovery.Entry> Describe(bool manage, string roomPath, bool hasCurrent = false)
    {
        var watch = WorkspaceIds.IsValid(Path.GetFileName(roomPath));
        if (manage)
            return [new("chats", "Chat management", new() { ["view"] = "manage" }, Write: true, Watch: watch)];
        return [
            new("chats", "Chat directory", new() { ["view"] = "directory" }, Watch: watch),
            new("chats", "Chat history", HistoryScope(hasCurrent), Watch: watch, Query: true)
        ];
    }

    private static JsonObject HistoryScope(bool hasCurrent)
    {
        var options = new JsonArray();
        void AddHistory(string argument, JsonObject type)
        {
            var schema = View("history");
            schema.GetArray("required").AddNode(JsonValue.Create(argument));
            var properties = schema.GetObject("properties");
            properties[argument] = type;
            properties["query"] = new JsonObject { ["type"] = "string" };
            properties["before"] = new JsonObject { ["type"] = "integer" };
            properties["limit"] = new JsonObject { ["type"] = "integer" };
            options.AddNode(schema);
        }
        AddHistory("chat", new() { ["type"] = "string", ["description"] = "Choose an authorized Chat UUID from the directory." });
        if (hasCurrent) AddHistory("current", new() { ["type"] = "boolean", ["const"] = true });
        return new() { ["type"] = "object", ["oneOf"] = options };
    }

    private static JsonObject Locator(JsonObject scope, string view)
    {
        var locator = (JsonObject)scope.DeepClone();
        if (view.Length > 0)
        {
            locator["view"] = view;
            locator.Remove("history");
        }
        return locator;
    }

    private static AgentLibraryBridge.Resource AddObservation(AgentLibraryBridge.Resource resource, string roomPath,
        ChatAudience audience, string member, string chat, object gate)
    {
        var room = Path.GetFileName(roomPath);
        var observed = new RoomChatScope(audience, member, chat);
        var id = observed.Id;
        return resource with
        {
            RoomObservation = new(room, RoomLibraryView.Chats, id),
            ObservationPath = RoomLibrary.ChatObservationPath(roomPath, id),
            PublishesChanges = true,
            PrepareWatch = () =>
            {
                lock (gate)
                {
                    resource.Authorize?.Invoke(false);
                    var epoch = RoomLibrary.RegisterChatObservation(roomPath, observed);
                    return (epoch, () =>
                    {
                        if (RoomLibrary.ReadChatObservation(roomPath, id)?.Feed.Epoch != epoch)
                            throw new UnauthorizedAccessException("This chat observation has expired.");
                    });
                }
            }
        };
    }

    private static Task<AgentLibraryBridge.Resource?> OpenManaged(JsonObject scope, string view, bool manage, object gate,
        bool includeParticipation, Func<string, int>? historyStart, Func<string>? defaultChat, string roomPath,
        ChatAudience? audience, string member, Workspace? workspace,
        Func<ChatProjection, JsonObject, CancellationToken, JsonNode?> invoke, CancellationToken ct, Action<string?>? chatsChanged)
    {
        var roomId = Path.GetFileName(roomPath);
        var library = workspace is not null ? new ChatsLibrary(workspace) : new ChatsLibrary(roomPath, roomId);
        lock (gate) library.EnsureMigrated(ct);
        if (!File.Exists(library.FilePath))
        {
            // No ensemble existed when this was opened (a brand new room has not
            // saved yet). Fall back to the in-memory projection until first save.
            return Task.FromResult<AgentLibraryBridge.Resource?>(null);
        }
        if (manage)
        {
            var managedLocator = Locator(scope, view);
            void Authorize(bool write)
            {
                _ = write;
                if (!File.Exists(library.FilePath)) throw new UnauthorizedAccessException("The Room is unavailable.");
            }
            var root = ChatsLibrary.ReadRecordFile(library.FilePath, out _);
            var state = root.GetObject("state");
            var managedResource = new AgentLibraryBridge.Resource([], Authorize,
                ReadOnlyPath: library.FilePath,
                DirectWrite: true,
                ConfigureWritable: db =>
                {
                    if (workspace is not null) ChatsLibrary.ConfigureManagementCommit(db, workspace, chatsChanged);
                    else ChatsLibrary.ConfigureManagementCommit(db, roomPath, roomId, chatsChanged);
                },
                LockPath: library.FilePath,
                LocatorScope: managedLocator,
                AccessBinding: new("room", roomId),
                Policy: ChatsLibrary.PolicyFor(state),
                Role: ChatsLibrary.EnvRole);
            return Task.FromResult<AgentLibraryBridge.Resource?>(AddObservation(
                managedResource, roomPath, audience ?? ChatAudience.Management, member, "", gate));
        }
        var modeAudience = audience ?? ChatAudience.Single;
        var chat = scope.GetString("chat");
        var historyRequested = scope.GetBoolean("history") || chat.Length > 0;
        JsonObject original;
        string current = "";
        lock (gate)
        {
            var room = library.ReadRoomForView(roomId, out _, out _, historyRequested ? chat : null);
            current = defaultChat?.Invoke() ?? CurrentFromMemory(invoke, ct);
            var projection = new RoomChatProjection(room, roomId, modeAudience, member, current);
            original = new JsonObject();
            original["chats"] = projection.Read(ChatProjection.Chats, new(), ct)!.DeepClone();
            if (includeParticipation) original["participation"] = projection.Read(ChatProjection.Participation, new(), ct)!.DeepClone();
            if (historyRequested)
            {
                var history = (JsonObject)scope.DeepClone();
                history.Remove("history");
                original["history"] = projection.Read(ChatProjection.History, history, ct)!.DeepClone();
            }
        }
        var originalChats = original.GetArray("chats").OfType<JsonObject>()
            .Select(item => item.GetString("id")).ToHashSet(StringComparer.Ordinal);
        var boundary = historyRequested && chat.Length > 0 ? Boundary(library, chat, modeAudience, member) : null;
        void AuthorizeRead(bool write)
        {
            if (write) throw new UnauthorizedAccessException("This chats Library is read-only.");
            lock (gate)
            {
                var currentRoom = library.ReadRoomForView(roomId, out _, out _, null);
                var projection = new RoomChatProjection(currentRoom, roomId, modeAudience, member, current);
                var visible = (projection.Read(ChatProjection.Chats, new(), CancellationToken.None) as JsonArray)?
                    .OfType<JsonObject>().Select(item => item.GetString("id")).ToHashSet(StringComparer.Ordinal);
                if (visible is null || originalChats.Any(id => !visible.Contains(id)))
                    throw new UnauthorizedAccessException("Chat access changed. Open a fresh Library.");
                if (boundary is not null && boundary != Boundary(library, chat, modeAudience, member))
                    throw new UnauthorizedAccessException("Chat access changed. Open a fresh Library.");
                if (historyRequested && !original.ContainsKey("history"))
                    throw new UnauthorizedAccessException("Chat access changed. Open a fresh Library.");
            }
        }
        var viewLocator = Locator(scope, view);
        var snapshot = (JsonObject)original.DeepClone();
        var viewResource = new AgentLibraryBridge.Resource([], AuthorizeRead,
            DirectWrite: false,
            Connect: () => LibraryDb.Projection(ChatsLibrary.Store, false, db => db.Put(ChatsLibrary.Store, ChatsLibrary.RootKey, snapshot)),
            LockPath: Path.Combine(roomPath, "chats-library"),
            LocatorScope: viewLocator,
            AccessBinding: historyRequested && chat.Length > 0 ? new("chat", chat) : new("room", roomId),
            Policy: ChatsLibrary.ReadViewPolicy,
            Role: ChatsLibrary.ViewRole);
        return Task.FromResult<AgentLibraryBridge.Resource?>(AddObservation(viewResource, roomPath, modeAudience, member,
            historyRequested ? chat : "", gate));
    }

    private static string CurrentFromMemory(Func<ChatProjection, JsonObject, CancellationToken, JsonNode?> invoke, CancellationToken ct)
    {
        try
        {
            if (invoke(ChatProjection.Chats, new(), ct) is JsonArray chats)
                return chats.OfType<JsonObject>().FirstOrDefault(item => item.GetBoolean("current"))?.GetString("id") ?? "";
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException) { }
        return "";
    }

    private static string? Boundary(ChatsLibrary library, string chat, ChatAudience audience, string member)
    {
        if (audience is not (ChatAudience.Character or ChatAudience.Player)) return null;
        var room = library.ReadRoomForView(library.RoomId, out _, out _, null);
        var selected = room.GetObject("ensemble").GetArray("chats").OfType<JsonObject>()
            .FirstOrDefault(item => item.GetString("id") == chat);
        if (selected is null) return null;
        if (audience == ChatAudience.Character)
            return selected.GetObject("members").GetInt32(member).ToString(System.Globalization.CultureInfo.InvariantCulture);
        // Player/Copilot can read only a present, non-private membership.
        var group = room.GetObject("ensemble").GetArray("groups").OfType<JsonObject>()
            .FirstOrDefault(item => item.GetString("id") == selected.GetString("group"));
        var present = group is null || !group.GetBoolean("singleThreaded") ||
            room.GetObject("ensemble").GetObject("presence").GetObject(selected.GetString("group")).GetString(member) == chat;
        return selected.GetString("group") != EnsembleConversation.PrivateGroup &&
            selected.GetObject("members").ContainsKey(member) && present ? "visible" : "";
    }

    // Legacy projection path retained for ordinary single-chat Rooms and
    // compatibility with callers that do not have a persisted ensemble.
    private static AgentLibraryBridge.Resource? OpenProjection(JsonObject scope, bool manage, object gate,
        Func<ChatProjection, JsonObject, CancellationToken, JsonNode?> invoke, CancellationToken ct,
        bool includeParticipation, Action<ChatProjection, JsonObject>? validateMutation, Func<string, int>? historyStart,
        string? roomPath, ChatAudience? audience, string member, string view)
    {
        JsonObject Snapshot(CancellationToken token)
        {
            var root = new JsonObject();
            if (manage) root["directory"] = invoke(ChatProjection.Directory, new(), token);
            else
            {
                root["chats"] = invoke(ChatProjection.Chats, new(), token);
                if (includeParticipation) root["participation"] = invoke(ChatProjection.Participation, new(), token);
                if (scope.GetBoolean("history") || scope.GetString("chat").Length > 0)
                {
                    var history = (JsonObject)scope.DeepClone(); history.Remove("history");
                    root["history"] = invoke(ChatProjection.History, history, token);
                }
            }
            return root;
        }
        JsonObject original;
        var chat = scope.GetString("chat");
        int? boundary;
        lock (gate)
        {
            original = Snapshot(ct);
            boundary = original.ContainsKey("history") ? historyStart?.Invoke(chat) : null;
        }
        void Authorize(bool write)
        {
            if (write && !manage) throw new UnauthorizedAccessException("This chats Library is read-only.");
            // Recheck access without invalidating a reader when new messages arrive.
            lock (gate)
            {
                if (manage) return;
                var chats = invoke(ChatProjection.Chats, new(), CancellationToken.None) as JsonArray
                    ?? throw new UnauthorizedAccessException("Chat access changed.");
                var visible = chats.OfType<JsonObject>().Select(item => item.GetString("id")).ToHashSet(StringComparer.Ordinal);
                if (original.GetArray("chats").Any(item => !visible.Contains(item.GetString("id"))) ||
                    boundary.HasValue && boundary != historyStart!(chat))
                    throw new UnauthorizedAccessException("Chat access changed. Open a fresh Library.");
            }
        }
        Task<JsonObject> Apply(JsonObject updated, bool dryRun, CancellationToken token)
        {
            var before = original.GetObject("directory"); var after = updated.GetObject("directory");
            var normalized = (JsonObject)updated.DeepClone(); normalized.GetObject("directory")["chats"] = before.GetArray("chats").DeepClone();
            if (!JsonNode.DeepEquals(normalized, original)) throw new UnauthorizedAccessException("Only chat membership may be edited.");
            var oldChats = before.GetArray("chats").OfType<JsonObject>().ToDictionary(item => item.GetString("id"), StringComparer.Ordinal);
            if (after["chats"] is not JsonArray rows || rows.Any(row => row is not JsonObject))
                throw new ArgumentException("Expected a list of chats.");
            var newChats = rows.Cast<JsonObject>().ToArray();
            if (newChats.Select(item => item.GetString("id")).Distinct(StringComparer.Ordinal).Count() != newChats.Length)
                throw new ArgumentException("Chat IDs must be unique.");
            if (newChats.Any(item => item.GetString("id").Length > 0 && !oldChats.ContainsKey(item.GetString("id"))))
                throw new ArgumentException("Do not assign a new chat ID.");
            var removed = oldChats.Keys.Except(newChats.Select(item => item.GetString("id")), StringComparer.Ordinal).ToArray();
            var added = newChats.Where(item => item.GetString("id").Length == 0).ToArray();
            var changed = newChats.Where(item => item.GetString("id").Length > 0 && !JsonNode.DeepEquals(item, oldChats[item.GetString("id")])).ToArray();
            if (removed.Length + added.Length + changed.Length != 1) throw new ArgumentException("Change one chat per transaction.");
            ChatProjection operation; JsonObject args;
            if (removed.Length == 1) { operation = ChatProjection.Remove; args = new() { ["chat"] = removed[0] }; }
            else if (added.Length == 1)
            {
                var item = added[0];
                if (item.Any(pair => pair.Key is not ("id" or "name" or "group" or "members"))) throw new ArgumentException("Invalid new chat fields.");
                operation = ChatProjection.Create; args = (JsonObject)item.DeepClone(); args.Remove("id");
            }
            else
            {
                var item = changed[0]; var prior = oldChats[item.GetString("id")];
                var check = (JsonObject)item.DeepClone(); check["members"] = prior.GetArray("members").DeepClone();
                if (!JsonNode.DeepEquals(check, prior)) throw new UnauthorizedAccessException("Only members may change on an existing chat.");
                operation = ChatProjection.SetMembers; args = new() { ["chat"] = item.GetString("id"), ["members"] = item.GetArray("members").DeepClone() };
            }
            lock (gate)
            {
                token.ThrowIfCancellationRequested();
                if (!JsonNode.DeepEquals(original, Snapshot(token))) throw new InvalidOperationException("Chats changed. Open a fresh Library.");
                (validateMutation ?? throw new UnauthorizedAccessException("Chat management is unavailable."))(operation, args);
                if (!dryRun)
                {
                    _ = invoke(operation, args, token);
                    original = Snapshot(token);
                }
                return Task.FromResult(original);
            }
        }

        var locator = Locator(scope, view);
        var resource = AgentLibraryBridge.Document("chats", original, manage ? Apply : null, Authorize) with
        {
            LocatorScope = locator,
            LockPath = roomPath is null ? null : Path.Combine(roomPath, "chats-library"),
            AccessBinding = roomPath is null ? null : original.ContainsKey("history") && chat.Length > 0
                ? new("chat", chat) : new("room", Path.GetFileName(roomPath))
        };
        if (roomPath is not null && audience is { } role && WorkspaceIds.IsValid(Path.GetFileName(roomPath)))
            resource = AddObservation(resource, roomPath, role, member, original.ContainsKey("history") ? chat : "", gate);
        return resource;
    }
}
