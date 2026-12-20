namespace MiniRP.Core;

internal sealed partial class WorkspaceCatalog
{
    // A copied transcript cannot introduce links to another room.
    internal readonly record struct RetryPoint(string Scope, string Owner, string Agent, string Scene, string Block);
    internal readonly record struct RetryLineage(string Parent, string Child);
    private sealed record RetryCache(string Scope, string Owner, Dictionary<RetryPoint, string[]> Links);
    private RetryCache? retryCache;

    private void InitializeRetries()
    {
        db.Execute("CREATE TABLE IF NOT EXISTS retry_variants(scope TEXT NOT NULL,owner TEXT NOT NULL,agent TEXT NOT NULL,scene TEXT NOT NULL,block TEXT NOT NULL,family TEXT NOT NULL,PRIMARY KEY(scope,owner,agent,scene,block))");
        db.Execute("CREATE UNIQUE INDEX IF NOT EXISTS retry_family ON retry_variants(family,owner)");
        db.Execute("CREATE TABLE IF NOT EXISTS retry_selection(scope TEXT NOT NULL,owner TEXT NOT NULL,opened TEXT NOT NULL,PRIMARY KEY(scope,owner))");
        db.Execute("CREATE TABLE IF NOT EXISTS retry_lineage(scope TEXT NOT NULL,parent TEXT NOT NULL,child TEXT NOT NULL,PRIMARY KEY(scope,child))");
        db.Execute("CREATE INDEX IF NOT EXISTS retry_lineage_parent ON retry_lineage(scope,parent)");
    }

    // Register the directory relationship before publishing a replay fork. The
    // message-level family is linked later, only after replay input is accepted.
    internal void RegisterRetryBranch(string scope, string parent, string child)
    {
        lock (indexGate)
        {
            db.Execute("INSERT INTO retry_lineage VALUES(?,?,?)", scope, WorkspaceIds.Require(parent), WorkspaceIds.Require(child));
            MarkRetryOpened(scope, child);
        }
    }

    internal void LinkRetry(RetryPoint sourcePoint, string owner, string block)
    {
        lock (indexGate)
        {
            var (scope, parent, agent, scene, input) = sourcePoint;
            var family = db.Query("SELECT family FROM retry_variants WHERE scope=? AND owner=? AND agent=? AND scene=? AND block=?",
                scope, parent, agent, scene, input).FirstOrDefault()?["family"] ?? WorkspaceIds.New();
            db.Execute("INSERT OR IGNORE INTO retry_variants VALUES(?,?,?,?,?,?),(?,?,?,?,?,?)",
                scope, parent, agent, scene, input, family, scope, owner, agent, scene, block, family);
            MarkRetryOpened(scope, owner);
            retryCache = null;
        }
    }

    internal void MarkRetryOpened(string scope, string owner)
    {
        lock (indexGate)
            db.Execute("""
                INSERT INTO retry_selection(scope,owner,opened)
                SELECT ?,?,? WHERE EXISTS(SELECT 1 FROM retry_variants WHERE scope=? AND owner=?)
                    OR EXISTS(SELECT 1 FROM retry_lineage WHERE scope=? AND (parent=? OR child=?))
                ON CONFLICT(scope,owner) DO UPDATE SET opened=excluded.opened
                """, scope, owner, DateTimeOffset.UtcNow.ToString("O"), scope, owner, scope, owner, owner);
    }

    internal List<RetryPoint[]> ExportRetries(string preset)
    {
        lock (indexGate)
            return db.Query("SELECT family,owner,agent,scene,block FROM retry_variants WHERE scope=? ORDER BY rowid",
                    WorkspaceIds.Require(preset))
                .GroupBy(row => row["family"])
                .Select(group => group.Select(row => new RetryPoint(preset, row["owner"], row["agent"], row["scene"], row["block"])).ToArray())
                .Where(group => group.Length > 1).ToList();
    }

    internal List<RetryLineage> ExportRetryLineage(string preset)
    {
        lock (indexGate)
            return db.Query("SELECT parent,child FROM retry_lineage WHERE scope=? ORDER BY rowid", WorkspaceIds.Require(preset))
                .Select(row => new RetryLineage(row["parent"], row["child"])).ToList();
    }

    // The authoritative catalog records same-name replay inheritance. Some
    // historical archives include the message family without its lineage row.
    internal static bool IsRetryFork(string root, string preset, string parent, string child, string block)
    {
        if (!WorkspaceIds.IsValid(parent) || !WorkspaceIds.IsValid(child)) return false;
        var path = Path.Combine(root, "catalog-uuid.sqlite");
        if (!File.Exists(path)) return false;
        try
        {
            using var db = MemoryDb.ReadOnly(path);
            var tables = db.Query("SELECT name FROM sqlite_master WHERE type='table' AND name IN ('retry_lineage','retry_variants')")
                .Select(row => row["name"]).ToHashSet(StringComparer.Ordinal);
            if (tables.Contains("retry_lineage") && db.Query("SELECT 1 FROM retry_lineage WHERE scope=? AND parent=? AND child=?",
                    preset, parent, child).Count != 0) return true;
            return block.Length > 0 && tables.Contains("retry_variants") && db.Query("""
                SELECT 1 FROM retry_variants a JOIN retry_variants b ON a.scope=b.scope AND a.family=b.family
                    AND a.agent=b.agent AND a.scene=b.scene
                WHERE a.scope=? AND a.owner=? AND a.block=? AND b.owner=? LIMIT 1
                """, preset, parent, block, child).Count != 0;
        }
        catch (Exception error) when (PresetLibrary.IsUnreadable(error)) { return false; }
    }

    internal bool ImportRetries(List<RetryPoint[]> groups, HashSet<string> newRooms, Func<bool> commit, CancellationToken ct,
        string? preset = null, IReadOnlyList<RetryLineage>? lineage = null)
    {
        // Only rows whose files were moved by this exact import may acquire links.
        // Never reuse an archive-supplied family ID or merge into an existing family.
        lock (indexGate)
        {
            db.Execute("BEGIN IMMEDIATE");
            try
            {
                if (lineage is not null)
                    foreach (var edge in lineage)
                    {
                        ct.ThrowIfCancellationRequested();
                        if (newRooms.Contains(edge.Parent) && newRooms.Contains(edge.Child))
                            db.Execute("INSERT INTO retry_lineage VALUES(?,?,?)", WorkspaceIds.Require(preset!), edge.Parent, edge.Child);
                    }
                foreach (var group in groups)
                {
                    var members = group.Where(point => newRooms.Contains(point.Owner)).ToArray();
                    if (members.Length < 2) continue;
                    var family = WorkspaceIds.New();
                    foreach (var point in members)
                    {
                        ct.ThrowIfCancellationRequested();
                        db.Execute("INSERT INTO retry_variants VALUES(?,?,?,?,?,?)",
                            point.Scope, point.Owner, point.Agent, point.Scene, point.Block, family);
                    }
                }
                var result = commit();
                db.Execute("COMMIT");
                retryCache = null;
                return result;
            }
            catch { db.Execute("ROLLBACK"); throw; }
        }
    }

    internal string[] Variants(RetryPoint point)
    {
        lock (indexGate)
        {
            if (retryCache is null || retryCache.Scope != point.Scope || retryCache.Owner != point.Owner)
            {
                var rows = db.Query("SELECT a.agent,a.scene,a.block,b.owner FROM retry_variants a JOIN retry_variants b ON b.family=a.family AND b.scope=a.scope AND b.agent=a.agent AND b.scene=a.scene WHERE a.scope=? AND a.owner=? ORDER BY b.rowid",
                    point.Scope, point.Owner);
                retryCache = new(point.Scope, point.Owner, rows.GroupBy(row =>
                    new RetryPoint(point.Scope, point.Owner, row["agent"], row["scene"], row["block"]))
                    .ToDictionary(group => group.Key, group => group.Select(row => row["owner"]).ToArray()));
            }
            return retryCache.Links.TryGetValue(point, out var variants) ? variants : [];
        }
    }
}
