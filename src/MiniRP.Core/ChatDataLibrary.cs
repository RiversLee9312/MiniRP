using System.Text.Json.Nodes;

namespace MiniRP.Core;

// Projects only the chats and history already visible through the owning Skill.
internal enum ChatProjection { Directory, Chats, Participation, History, Create, Remove, SetMembers }

internal static class ChatDataLibrary
{
    internal static Task<AgentLibraryBridge.Resource?> Open(string kind, JsonObject scope, bool manage,
        object gate, Func<ChatProjection, JsonObject, CancellationToken, JsonNode?> invoke, CancellationToken ct,
        bool includeParticipation = true, Action<ChatProjection, JsonObject>? validateMutation = null, Func<string, int>? historyStart = null,
        Func<string>? defaultChat = null, string? roomPath = null, ChatAudience? audience = null, string member = "")
    {
        if (kind != "chats") return Task.FromResult<AgentLibraryBridge.Resource?>(null);
        var view = scope.GetString("view");
        if (scope.ContainsKey("view"))
        {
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
                var visible = chats.Select(item => item.GetString("id")).ToHashSet(StringComparer.Ordinal);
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

        string CurrentChat(CancellationToken token)
        {
            if (defaultChat is not null) return defaultChat();
            return (invoke(ChatProjection.Chats, new(), token) as JsonArray)?.OfType<JsonObject>()
                .SingleOrDefault(item => item.GetBoolean("current"))?.GetString("id")
                ?? throw new UnauthorizedAccessException("Choose a Chat UUID from the directory.");
        }

        var querySchema = new JsonObject { ["type"] = "object" };
        JsonObject View(string name) => new()
        {
            ["type"] = "object", ["additionalProperties"] = false, ["required"] = new JsonArray("view"),
            ["properties"] = new JsonObject { ["view"] = new JsonObject { ["type"] = "string", ["const"] = name } }
        };
        var options = new JsonArray(View(manage ? "manage" : "directory"));
        if (!manage)
        {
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
            if (defaultChat is not null || original.GetArray("chats").Any(item => item.GetBoolean("current")))
                AddHistory("current", new() { ["type"] = "boolean", ["const"] = true });
        }
        querySchema["oneOf"] = options;
        var locator = (JsonObject)scope.DeepClone();
        if (view.Length > 0)
        {
            locator["view"] = view;
            locator.Remove("history");
        }
        var resource = AgentLibraryBridge.Document("chats", original, manage ? Apply : null, Authorize) with
        { LocatorScope = locator, QuerySchema = querySchema, LockPath = roomPath is null ? null : Path.Combine(roomPath, "chats-library") };
        if (roomPath is not null && audience is { } role && WorkspaceIds.IsValid(Path.GetFileName(roomPath)))
        {
            var room = Path.GetFileName(roomPath);
            var observed = new RoomChatScope(role, member, original.ContainsKey("history") ? chat : "");
            var id = observed.Id;
            resource = resource with
            {
                RoomObservation = new(room, RoomLibraryView.Chats, id),
                ObservationPath = RoomLibrary.ChatObservationPath(roomPath, id),
                PublishesChanges = true,
                PrepareWatch = () =>
                {
                    lock (gate)
                    {
                        Authorize(false);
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
        return Task.FromResult<AgentLibraryBridge.Resource?>(resource);
    }
}
