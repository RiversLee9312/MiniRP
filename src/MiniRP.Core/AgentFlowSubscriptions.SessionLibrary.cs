using System.Text.Json.Nodes;

namespace MiniRP.Core;

internal sealed partial class AgentHookJournal
{
    private static string SessionLibraryUrl(SessionLibraryView view) => view == SessionLibraryView.Memory
        ? AgentSessionLibrary.MemoryUrl : AgentSessionLibrary.HistoryUrl;

    private static Registration? DecodeSessionLibrary(string key, JsonObject cursor, JsonObject source)
    {
        var href = source.ContainsKey("url") ? AssetUrlValue.Read(source["url"]) : source.GetString("href");
        var view = href switch
        {
            AgentSessionLibrary.MemoryUrl => SessionLibraryView.Memory,
            AgentSessionLibrary.HistoryUrl => SessionLibraryView.History,
            _ => (SessionLibraryView?)null
        };
        if (view is null || !WorkspaceIds.IsValid(cursor.GetString("owner")) ||
            !WorkspaceIds.IsValid(cursor.GetString("preset")) || cursor.GetString("mode") != "shared") return null;
        var origin = FlowOrigin.SessionChanges(cursor.GetString("owner"), view.Value);
        return cursor.GetString("contract") == origin.Contract ? new(key, cursor, origin.Url, SessionLibrary: view) : null;
    }

    private static void MigrateSessionLibraryReference(MemoryDb db, Registration entry)
    {
        if (entry.Cursor.GetObject("source").ContainsKey("url")) return;
        db.UpdateInternal(entry.Key, saved =>
        {
            if (saved is null || DecodeRegistration(entry.Key, saved) is not { SessionLibrary: { } view } current ||
                current.Cursor.GetObject("source").ContainsKey("url")) return null;
            current.Cursor["source"] = LibraryReference(SessionLibraryUrl(view));
            return current.Cursor.ToJsonString();
        });
    }

    private static bool CanReadSessionLibrary(AgentSession session, Registration registration, string sessionId) =>
        WorkspaceIds.IsValid(sessionId) && registration.Preset == session.HookPreset() &&
        session.HasHookSkill(AgentLibrary.Name) && HarnessExecution.Agent(sessionId, session.Name).Subject == registration.Owner &&
        (registration.SessionLibrary == SessionLibraryView.Memory || session.CanReadSessionHistory);

    private static FlowReceipt SubscribeSessionLibrary(AgentSession session, string preset, FlowOrigin source, string mode, string sessionId)
    {
        if (session.Db.Path == ":memory:" || source.SessionLibrary is not { } view ||
            source != FlowOrigin.SessionChanges(source.Owner, view) || mode != "shared")
            throw new UnauthorizedAccessException("Expected a session Library's SharedFlow.");
        var entries = Registrations(session.Db).ToArray();
        var existing = entries.FirstOrDefault(entry => entry.SessionLibrary == view && CanReadSessionLibrary(session, entry, sessionId));
        if (existing is not null) return new(existing.Id);
        RequireSubscriptionCapacity(session.Db, entries);
        var entry = new Registration(Subscriptions + WorkspaceIds.New(), new()
        {
            ["version"] = 3, ["owner"] = source.Owner, ["preset"] = preset,
            ["source"] = LibraryReference(SessionLibraryUrl(view)),
            ["contract"] = source.Contract, ["mode"] = mode
        }, source.Url, SessionLibrary: view);
        if (!CanReadSessionLibrary(session, entry, sessionId)) throw new UnauthorizedAccessException("The Library is unavailable.");
        session.Db.WriteInternal((entry.Key, entry.Cursor.ToJsonString()));
        return new(entry.Id);
    }

    // Records and their Inbox invalidations are written in the same transaction.
    internal static void QueueSessionLibraryChanges(MemoryDb db, SessionLibraryView view, string revision)
    {
        foreach (var entry in Registrations(db).Where(item => item.SessionLibrary == view))
            QueueLibraryChange(db, entry, SessionLibraryUrl(view), revision);
    }

    internal const string HistoryNotification = "_flow_session_history";
}
