namespace MiniRP.Core;

internal sealed partial class WorkspaceCatalog
{
    // A copied transcript cannot introduce links to another room.
    internal readonly record struct RetryPoint(string Scope, string Owner, string Agent, string Scene, string Block);
    private sealed record RetryCache(string Scope, string Owner, Dictionary<RetryPoint, string[]> Links);
    private RetryCache? retryCache;

    private void InitializeRetries()
    {
        db.Execute("CREATE TABLE IF NOT EXISTS retry_variants(scope TEXT NOT NULL,owner TEXT NOT NULL,agent TEXT NOT NULL,scene TEXT NOT NULL,block TEXT NOT NULL,family TEXT NOT NULL,PRIMARY KEY(scope,owner,agent,scene,block))");
        db.Execute("CREATE UNIQUE INDEX IF NOT EXISTS retry_family ON retry_variants(family,owner)");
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
            retryCache = null;
        }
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

    internal bool ImportRetries(List<RetryPoint[]> groups, HashSet<string> newRooms, Func<bool> commit, CancellationToken ct)
    {
        // Only rows whose files were moved by this exact import may acquire links.
        // Never reuse an archive-supplied family ID or merge into an existing family.
        lock (indexGate)
        {
            db.Execute("BEGIN IMMEDIATE");
            try
            {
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
