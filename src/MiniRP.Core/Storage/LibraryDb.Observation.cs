using System.Text.Json.Nodes;

namespace MiniRP.Core;

internal sealed partial class LibraryDb
{
    private Action<string>? observedCommit;

    internal LibraryChangeFeed? ReadObservation()
    {
        if (db.Query("SELECT 1 FROM sqlite_schema WHERE type='table' AND name='library_observation'").Count == 0)
            return null;
        var row = db.Query("SELECT epoch, events FROM library_observation WHERE id=1").Single();
        return LibraryChangeFeed.Read(row["epoch"], JsonNode.Parse(row["events"]));
    }

    internal void ObserveCommits(Action<string> publish, LibraryChangeFeed? initial = null)
    {
        if (transaction is not null || !writable || session is not null)
            throw new InvalidOperationException("Observation requires a writable persistent Library connection.");
        if (ReadObservation() is null)
        {
            db.Execute("BEGIN IMMEDIATE");
            try
            {
                db.Execute("CREATE TABLE IF NOT EXISTS library_observation(id INTEGER PRIMARY KEY CHECK(id=1), epoch TEXT NOT NULL, events TEXT NOT NULL)");
                var events = initial is null ? new JsonArray() : new JsonArray(initial.Events.Select(change => (JsonNode)new JsonObject
                {
                    ["sequence"] = change.Sequence, ["revision"] = change.Revision
                }).ToArray());
                db.Execute("INSERT OR IGNORE INTO library_observation VALUES(1,?,?)", initial?.Epoch ?? WorkspaceIds.New(), JsonValues.Serialize(events));
                db.Execute("COMMIT");
            }
            catch { db.Execute("ROLLBACK"); throw; }
        }
        observedCommit = publish;
    }

    internal void ResetObservation()
    {
        if (!writable || transaction is not null) throw new InvalidOperationException("An inactive writable Library is required.");
        if (ReadObservation() is null) ObserveCommits(_ => { });
        else db.Execute("UPDATE library_observation SET epoch=?, events='[]' WHERE id=1", WorkspaceIds.New());
    }

    private long? ChangeCount() => RawChangeCount() - discardedChanges;

    private string? RecordObservation(Transaction active)
    {
        if (active.StartChanges is not { } start || ChangeCount() == start) return null;
        if (observedCommit is null && committingHook is null) return null;
        var revision = WorkspaceIds.New();
        if (observedCommit is not null)
        {
            var feed = ReadObservation() ?? throw new InvalidDataException("Missing Library observation journal.");
            db.Execute("UPDATE library_observation SET events=? WHERE id=1", JsonValues.Serialize(feed.Append(revision)));
        }
        return revision;
    }
}
