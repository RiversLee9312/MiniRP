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

    internal void ObserveCommits(Action<string> publish)
    {
        if (transaction is not null || !writable || session is not null)
            throw new InvalidOperationException("Observation requires a writable persistent Library connection.");
        if (ReadObservation() is null)
        {
            db.Execute("BEGIN IMMEDIATE");
            try
            {
                db.Execute("CREATE TABLE IF NOT EXISTS library_observation(id INTEGER PRIMARY KEY CHECK(id=1), epoch TEXT NOT NULL, events TEXT NOT NULL)");
                db.Execute("INSERT OR IGNORE INTO library_observation VALUES(1,?,?)", WorkspaceIds.New(), "[]");
                db.Execute("COMMIT");
            }
            catch { db.Execute("ROLLBACK"); throw; }
        }
        observedCommit = publish;
    }

    private long? ChangeCount() => observedCommit is null ? null :
        long.Parse(db.Query("SELECT total_changes() AS changes").Single()["changes"]);

    private string? RecordObservation(Transaction active)
    {
        if (active.StartChanges is not { } start || ChangeCount() == start) return null;
        var feed = ReadObservation() ?? throw new InvalidDataException("Missing Library observation journal.");
        var revision = WorkspaceIds.New();
        db.Execute("UPDATE library_observation SET events=? WHERE id=1", JsonValues.Serialize(feed.Append(revision)));
        return revision;
    }
}
