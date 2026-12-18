using System.Text.Json.Nodes;

namespace MiniRP.Core;

internal sealed partial class AgentHookJournal
{
    private static string PresetViewName(PresetLibraryView view) => view switch
    {
        PresetLibraryView.Knowledge => "knowledge",
        PresetLibraryView.Research => "research",
        _ => throw new ArgumentOutOfRangeException(nameof(view))
    };

    private static Registration? DecodePresetLibrary(string key, JsonObject cursor)
    {
        if (cursor["source"] is not JsonObject { Count: 3 } source || source.GetString("type") != "presetLibrary" ||
            !WorkspaceIds.IsValid(cursor.GetString("preset")) || !WorkspaceIds.IsValid(cursor.GetString("owner")) ||
            !WorkspaceIds.IsValid(cursor.GetString("epoch")) || cursor.GetString("mode") != "shared" ||
            cursor["sequence"] is not JsonValue count || !count.TryGetValue<long>(out var sequence) || sequence < 0)
            return null;
        var view = source.GetString("view") switch
        {
            "knowledge" => PresetLibraryView.Knowledge,
            "research" => PresetLibraryView.Research,
            _ => (PresetLibraryView?)null
        };
        if (view is null) return null;
        var href = AssetUrlValue.Read(source["asset"]);
        var origin = FlowOrigin.PresetChanges(cursor.GetString("owner"), view.Value, href);
        return cursor.GetString("contract") == origin.Contract
            ? new(key, cursor, "", href, PresetLibrary: view) : null;
    }

    private static LibraryChangeFeed? AuthorizedPresetLibrary(AgentSession session, Registration entry, string sessionId)
    {
        if (entry.PresetLibrary is not { } view || entry.AssetHref is not { } href ||
            !WorkspaceIds.IsValid(sessionId) || HarnessExecution.Agent(sessionId, session.Name).Subject != entry.Owner ||
            session.HookPreset() != entry.Preset || !session.HasHookSkill(AgentLibrary.Name)) return null;
        return session.Assets?.ReadPresetObservation(view, href);
    }

    private static FlowReceipt SubscribePresetLibrary(AgentSession session, string preset, FlowOrigin origin, string mode, string sessionId)
    {
        if (origin.PresetLibrary is not { } view || origin.AssetHref is not { } href ||
            origin != FlowOrigin.PresetChanges(origin.Owner, view, href) || mode != "shared")
            throw new UnauthorizedAccessException("Expected a preset Library's SharedFlow.");
        var cursor = new JsonObject
        {
            ["version"] = 5, ["owner"] = origin.Owner, ["preset"] = preset, ["mode"] = mode, ["contract"] = origin.Contract,
            ["source"] = new JsonObject
            {
                ["type"] = "presetLibrary", ["view"] = PresetViewName(view), ["asset"] = AssetUrlValue.Write(href)
            }
        };
        var registration = new Registration(Subscriptions + WorkspaceIds.New(), cursor, "", href, PresetLibrary: view);
        var feed = AuthorizedPresetLibrary(session, registration, sessionId) ??
            throw new UnauthorizedAccessException("The preset Library is unavailable.");
        var entries = Registrations(session.Db).ToArray();
        var existing = entries.FirstOrDefault(entry => entry.PresetLibrary == view && entry.Preset == preset &&
            entry.Owner == origin.Owner && entry.AssetHref == href && entry.Cursor.GetString("epoch") == feed.Epoch);
        if (existing is not null) return new(existing.Id);
        RequireSubscriptionCapacity(session.Db, entries);
        cursor["epoch"] = feed.Epoch;
        cursor["sequence"] = feed.Latest;
        session.Db.WriteInternal((registration.Key, cursor.ToJsonString()));
        ReadPresetLibraryChanges(session, registration, sessionId);
        session.Inbox?.SignalInput();
        return new(registration.Id);
    }

    private static bool CanDeliverPresetLibrary(AgentSession session, Registration entry, string sessionId) =>
        AuthorizedPresetLibrary(session, entry, sessionId) is { } feed && feed.Epoch == entry.Cursor.GetString("epoch");

    private static bool ReadPresetLibraryChanges(AgentSession session, Registration entry, string sessionId)
    {
        return AuthorizedPresetLibrary(session, entry, sessionId) is { } feed &&
            AdvanceObservedLibrary(session, entry, feed);
    }
}
