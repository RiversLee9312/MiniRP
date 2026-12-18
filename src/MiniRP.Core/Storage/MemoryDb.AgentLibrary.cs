namespace MiniRP.Core;

public sealed partial class MemoryDb
{
    internal void ApplyAgentNotes(IReadOnlyDictionary<string, AgentSessionLibrary.NoteChange> changes)
    {
        var revision = changes.Values.Any(change => change.Original != change.Content) ? WorkspaceIds.New() : null;
        lock (_gate)
        {
            Execute("BEGIN IMMEDIATE");
            try
            {
                foreach (var (key, change) in changes)
                {
                    if (change.Original == change.Content) continue;
                    ValidateKey(key, false);
                    if (key.StartsWith('_')) throw new UnauthorizedAccessException("Internal entries are unavailable.");
                    var row = Query("SELECT content,revision FROM entries WHERE key=?", key).SingleOrDefault();
                    if ((row is null ? 0 : int.Parse(row["revision"])) != change.Revision ||
                        row?["content"] != change.Original)
                        throw new IOException("A memory entry changed. Reopen the library before editing.");
                    if (change.Content is { } text) Upsert(key, text, change.Revision);
                    else
                    {
                        Execute("DELETE FROM entries WHERE key=?", key);
                        if (_fts) Execute("DELETE FROM entry_search WHERE key=?", key);
                    }
                }
                if (revision is not null) AgentHookJournal.QueueSessionLibraryChanges(this, SessionLibraryView.Memory, revision);
                Execute("COMMIT");
            }
            catch { Execute("ROLLBACK"); throw; }
        }
        if (revision is not null) LibraryChanges.Publish(AgentSessionLibrary.Observation(Path, false), revision);
    }
}
