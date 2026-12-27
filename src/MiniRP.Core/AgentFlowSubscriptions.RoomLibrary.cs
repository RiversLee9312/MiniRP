using System.Text.Json;
using System.Text.Json.Nodes;

namespace MiniRP.Core;

internal sealed partial class AgentHookJournal
{
    private static Registration? DecodeRoomLibrary(string key, JsonObject cursor)
    {
        if (cursor["source"] is not JsonObject source || source.GetString("type") != "roomLibrary" ||
            !WorkspaceIds.IsValid(source.GetString("room")) || !WorkspaceIds.IsValid(cursor.GetString("preset")) ||
            !WorkspaceIds.IsValid(cursor.GetString("owner")) || !WorkspaceIds.IsValid(cursor.GetString("epoch")) ||
            cursor["sequence"] is not JsonValue count || !count.TryGetValue<long>(out var sequence) || sequence < 0 ||
            cursor.GetString("mode") != "shared") return null;
        var view = source.GetString("view") switch
        {
            "world" => RoomLibraryView.World,
            "facts" => RoomLibraryView.Facts,
            "knowledge" => RoomLibraryView.Knowledge,
            "research" => RoomLibraryView.Research,
            "chats" => RoomLibraryView.Chats,
            _ => (RoomLibraryView?)null
        };
        if (view is null || source.Count != (view == RoomLibraryView.Chats ? 5 : 4)) return null;
        var chat = view == RoomLibraryView.Chats;
        var scope = source.GetString("observation");
        if (chat && (scope.Length != 64 || !scope.All(char.IsAsciiHexDigit))) return null;
        var href = AssetUrlValue.Read(source["asset"]);
        var observation = new RoomLibrarySource(source.GetString("room"), view.Value, chat ? scope : null, chat ? cursor.GetString("epoch") : null);
        var origin = FlowOrigin.RoomChanges(cursor.GetString("owner"), observation, href);
        return cursor.GetString("contract") == origin.Contract ? new(key, cursor, "", href, RoomLibrary: observation) : null;
    }

    private static string? AuthorizedRoomLibrary(AgentSession session, Registration entry, string sessionId)
    {
        if (entry.RoomLibrary is not { } source || session.HookRoom is not { } workspace ||
            !WorkspaceIds.IsValid(sessionId) || HarnessExecution.Agent(sessionId, session.Name).Subject != entry.Owner ||
            workspace.PresetId != entry.Preset || session.HookPreset() != entry.Preset || workspace.ChatId != source.Room ||
            !session.HasHookSkill(AgentLibrary.Name)) return null;
        if (!File.Exists(workspace.ChatRoot + ".library") &&
            !(source.View is RoomLibraryView.Knowledge or RoomLibraryView.Facts && File.Exists(KnowledgeLibrary.Location(workspace.ChatRoot))))
            return null;
        if (source.View == RoomLibraryView.Research)
            return entry.AssetHref is { } researchHref && ResearchAssets.IsLibraryUrl(researchHref) &&
                session.Assets?.ResearchObservation == source ? workspace.ChatRoot : null;
        if (source.View != RoomLibraryView.Chats && (source.View == RoomLibraryView.World ? session.Template.Role != "env" || !session.HasHookSkill("WorldState") :
            !RoomFacts.CanAccess(workspace, session.Template.Role)))
            return null;
        if (source.View == RoomLibraryView.Knowledge)
            return entry.AssetHref == KnowledgeLibrary.LibraryUrl(entry.Preset) &&
                KnowledgeLibrary.CanAccess(session.Template.Role, false, preset: false) &&
                File.Exists(KnowledgeLibrary.Location(workspace.ChatRoot)) ? workspace.ChatRoot : null;
        if (entry.AssetHref is not { } href || !href.StartsWith(AgentLibraryBridge.LocatorPrefix, StringComparison.Ordinal)) return null;
        var id = href[AgentLibraryBridge.LocatorPrefix.Length..];
        if (id.Length != 64 || !id.All(char.IsAsciiHexDigit) || session.Db.Get(AgentSession.LibraryLocators + id) is not { } saved)
            return null;
        try
        {
            if (JsonNode.Parse(saved) is not JsonObject locator || locator.GetString("kind") != RoomLibrary.ViewName(source.View) ||
                (locator.ContainsKey("room") && locator.GetString("room") != source.Room)) return null;
            if (source.View == RoomLibraryView.Chats)
            {
                if (source.Observation is not { } observationId || locator.GetString("observation") != observationId || locator.GetString("room") != source.Room ||
                    RoomLibrary.ReadChatObservation(workspace.ChatRoot, observationId) is not { } observation ||
                    observation.Feed.Epoch != source.Epoch) return null;
                var scope = observation.Scope;
                var role = session.Template.Role;
                var allowed = scope.Audience switch
                {
                    ChatAudience.Single => role is "chat" or "env" or "copilot",
                    ChatAudience.Environment or ChatAudience.Management => role == "env",
                    ChatAudience.Character => role == "chat" && session.HookParticipant == scope.Member,
                    ChatAudience.Player => role == "copilot" && session.HookParticipant == scope.Member,
                    _ => false
                };
                if (!allowed || !session.HasHookSkill(scope.Audience == ChatAudience.Management ? "EnsembleManagement" : "EnsembleChats")) return null;
            }
            return workspace.ChatRoot;
        }
        catch (JsonException) { return null; }
    }

    private static FlowReceipt SubscribeRoomLibrary(AgentSession session, string preset, FlowOrigin origin, string mode, string sessionId)
    {
        if (origin.RoomLibrary is not { } source || origin.AssetHref is not { } href ||
            origin != FlowOrigin.RoomChanges(origin.Owner, source, href) || mode != "shared")
            throw new UnauthorizedAccessException("Expected a room Library's SharedFlow.");
        var cursor = new JsonObject
        {
            ["version"] = 4, ["owner"] = origin.Owner, ["preset"] = preset, ["mode"] = mode, ["contract"] = origin.Contract,
            ["source"] = new JsonObject
            {
                ["type"] = "roomLibrary", ["room"] = source.Room, ["view"] = RoomLibrary.ViewName(source.View),
                ["asset"] = AssetUrlValue.Write(href)
            }
        };
        if (source.Observation is { } observation) cursor.GetObject("source")["observation"] = observation;
        var registration = new Registration(Subscriptions + WorkspaceIds.New(), cursor, "", href, RoomLibrary: source);
        var path = AuthorizedRoomLibrary(session, registration, sessionId) ??
            throw new UnauthorizedAccessException("The room Library is unavailable.");
        var feed = ReadRoomFeed(path, source) ?? throw new UnauthorizedAccessException("The room Library observation expired.");
        var entries = Registrations(session.Db).ToArray();
        var existing = entries.FirstOrDefault(entry => entry.RoomLibrary == source && entry.Preset == preset &&
            entry.Owner == origin.Owner && entry.AssetHref == href && entry.Cursor.GetString("epoch") == feed.Epoch);
        if (existing is not null) return new(existing.Id);
        RequireSubscriptionCapacity(session.Db, entries);
        cursor["epoch"] = WorkspaceIds.Require(feed.Epoch);
        cursor["sequence"] = feed.Latest;
        session.Db.WriteInternal((registration.Key, cursor.ToJsonString()));
        ReadRoomLibraryChanges(session, registration, sessionId);
        session.Inbox?.SignalInput();
        return new(registration.Id);
    }

    private static bool CanDeliverRoomLibrary(AgentSession session, Registration entry, string sessionId) =>
        entry.RoomLibrary is { } source && AuthorizedRoomLibrary(session, entry, sessionId) is { } path &&
        ReadRoomFeed(path, source)?.Epoch == entry.Cursor.GetString("epoch");

    private static LibraryChangeFeed? ReadRoomFeed(string path, RoomLibrarySource source) => source.View switch
    {
        RoomLibraryView.Chats => RoomLibrary.ReadChatObservation(path, source.Observation!)?.Feed,
        RoomLibraryView.Research when File.Exists(Path.Combine(path, SearchCache.FileName)) =>
            SearchCache.ReadObservation(Path.Combine(path, SearchCache.FileName)),
        _ => RoomLibrary.ReadChanges(path, source.View)
    };

    private static bool ReadRoomLibraryChanges(AgentSession session, Registration entry, string sessionId)
    {
        if (entry.RoomLibrary is not { } source || AuthorizedRoomLibrary(session, entry, sessionId) is not { } path) return false;
        return ReadRoomFeed(path, source) is { } feed && AdvanceObservedLibrary(session, entry, feed);
    }

    private static bool AdvanceObservedLibrary(AgentSession session, Registration entry, LibraryChangeFeed feed)
    {
        var valid = false;
        session.Db.UpdateInternal(entry.Key, saved =>
        {
            if (saved is null || DecodeRegistration(entry.Key, saved) is not { } current ||
                current.PresetLibrary != entry.PresetLibrary || current.RoomLibrary != entry.RoomLibrary ||
                current.AssetHref != entry.AssetHref || current.Owner != entry.Owner || current.Preset != entry.Preset)
                return null;
            valid = true;
            var epoch = current.Cursor.GetString("epoch");
            var delivered = current.Cursor["sequence"]!.GetValue<long>();
            if (epoch == feed.Epoch && delivered == feed.Latest) return null;
            var gap = ObservedGap(epoch, delivered, feed);
            if (gap is not null)
            {
                QueueLibraryGap(session.Db, current, feed, gap);
                current.Cursor["epoch"] = feed.Epoch;
                current.Cursor["sequence"] = feed.Latest;
                return current.Cursor.ToJsonString();
            }
            foreach (var change in feed.Events.Where(change => change.Sequence > delivered))
                QueueLibraryChange(session.Db, current, current.AssetHref!, change.Revision);
            current.Cursor["epoch"] = feed.Epoch;
            current.Cursor["sequence"] = feed.Latest;
            return current.Cursor.ToJsonString();
        });
        return valid;
    }

    internal static string? ObservedGap(string deliveredEpoch, long delivered, LibraryChangeFeed feed)
    {
        if (deliveredEpoch != feed.Epoch) return "epoch";
        if (feed.Latest < delivered) return "discontinuity";
        if (feed.Latest == delivered) return null;
        long? previous = delivered;
        foreach (var change in feed.Events)
        {
            if (change.Sequence <= delivered) continue;
            if (previous is { } expected && (expected == long.MaxValue || change.Sequence != expected + 1))
                return feed.Events[0].Sequence > delivered + 1 ? "retention" : "discontinuity";
            previous = change.Sequence;
        }
        return previous == feed.Latest ? null : "discontinuity";
    }

    private static void QueueLibraryGap(MemoryDb db, Registration entry, LibraryChangeFeed feed, string reason)
    {
        var href = entry.AssetHref ?? throw new InvalidDataException("A Library subscription needs its source URL.");
        var source = LibraryReference(href);
        var notificationId = $"flow-{entry.Id}-gap-{entry.Cursor.GetString("epoch")}-" +
            $"{entry.Cursor["sequence"]!.GetValue<long>()}-{feed.Epoch}-{feed.Latest}";
        var metadata = FlowDelivery(entry, notificationId, source, FlowSessionId(db), FlowCategory(entry), href: href);
        metadata["needsResync"] = true;
        metadata["reason"] = reason;
        var locator = FlowLocator(notificationId, source, entry.Mode, kind: "gap");
        locator["needsResync"] = true;
        locator["reason"] = reason;
        SessionNotifications.Store(db, notificationId, new JsonObject
        {
            ["role"] = "user", ["_harness_hidden"] = true, ["_notification_type"] = "flow",
            ["_flow_subscription"] = entry.Id,
            ["_flow_delivery"] = metadata,
            ["content"] = FlowPrefix + locator.ToJsonString()
        }, entry.Key);
    }

    private static void QueueLibraryChange(MemoryDb db, Registration entry, string href, string revision)
    {
        var notificationId = $"flow-{entry.Id}-{revision}";
        var source = LibraryReference(href);
        var metadata = FlowDelivery(entry, notificationId, source, FlowSessionId(db), FlowCategory(entry),
            delivery: revision, revision: revision, href: href);
        var value = PluginRuntime.LibraryChange(href, revision);
        var notification = new JsonObject
        {
            ["role"] = "user", ["_harness_hidden"] = true, ["_notification_type"] = "flow", ["_flow_subscription"] = entry.Id,
            ["_flow_delivery"] = metadata,
            ["content"] = FlowPrefix + new JsonObject
            {
                ["id"] = notificationId,
                ["source"] = source.DeepClone(),
                ["revision"] = revision,
                ["kind"] = "invalidate",
                ["value"] = value.DeepClone()
            }.ToJsonString()
        };
        if (href == AgentSessionLibrary.HistoryUrl) notification[HistoryNotification] = true;
        SessionNotifications.Store(db, notificationId, notification, entry.Key);
    }
}
