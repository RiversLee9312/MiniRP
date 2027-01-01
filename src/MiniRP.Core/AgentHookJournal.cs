using System.Text.Json.Nodes;

namespace MiniRP.Core;

internal sealed partial class AgentHookJournal(object packageGate, Func<PluginPackage[]> packages,
    Func<PluginPackage, string> settingsPath, Action<PluginPackage, string> requireScope, Func<PluginPackage, string, bool> available)
{
    // The publisher's signed storage retains events while subscribed sessions are closed.
    internal event Action<string, string>? AgentHookPublished;

    internal void WakeLocalFlows(string preset, string url = "") => AgentHookPublished?.Invoke(preset, url);
    // Reading an Asset grant and changing plugin scope both use PackageGate.
    // Keep the journal and grant check under that same lock.
    private readonly Dictionary<string, HashSet<(string Preset, string Url)>> hookSources = new();
    private readonly string flowConnection = WorkspaceIds.New();

    // Do not write a journal for every model delta or plugin event when nobody is listening.
    private HashSet<(string Preset, string Url)> Sources(PluginPackage owner)
    {
        if (hookSources.TryGetValue(owner.StorageKey, out var known)) return known;
        var sources = new HashSet<(string, string)>();
        if (File.Exists(settingsPath(owner)))
        {
            using var db = MemoryDb.ReadOnly(settingsPath(owner));
            if (db.Query("SELECT name FROM sqlite_master WHERE name='hook_subscribers'").Count != 0)
                foreach (var row in db.Query("SELECT DISTINCT preset,url FROM hook_subscribers"))
                    sources.Add((row["preset"], row["url"]));
        }
        // Restoring subscriptions can make publish the first call into a legacy journal.
        if (sources.Count != 0)
        {
            using var log = new MemoryDb(settingsPath(owner));
            EnsureHookJournal(log);
        }
        return hookSources[owner.StorageKey] = sources;
    }

    // Persist scope changes and retire affected subscriptions in one SQLite commit.
    // A restored session may contain an old cursor even after the original unsubscribed.
    internal void SavePolicy(PluginPackage owner, MemoryDb db, string key, string value, PluginScope? allowed,
        Action? committed = null)
    {
        lock (packageGate)
        {
            db.UpdateInternal(key, _ =>
            {
                if (db.Query("SELECT name FROM sqlite_master WHERE name IN ('hook_events','hook_subscribers')").Count == 0)
                    return value;
                EnsureTables(db);
                foreach (var row in db.Query("SELECT preset FROM hook_subscribers UNION SELECT preset FROM hook_events UNION SELECT preset FROM hook_current UNION SELECT preset FROM hook_values"))
                {
                    var preset = row["preset"];
                    if (allowed?.Allows(preset) == true) continue;
                    db.Execute("DELETE FROM hook_subscribers WHERE preset=?", preset);
                    db.Execute("DELETE FROM hook_events WHERE preset=?", preset);
                    db.Execute("DELETE FROM hook_current WHERE preset=?", preset);
                    db.Execute("DELETE FROM hook_values WHERE preset=?", preset);
                    db.Execute("INSERT OR REPLACE INTO hook_revocations(preset,grant_id) VALUES(?,?)", preset, WorkspaceIds.New());
                }
                return value;
            });
            committed?.Invoke();
            hookSources.Remove(owner.StorageKey);
        }
    }

    private static string Grant(MemoryDb db, string preset) =>
        db.Query("SELECT grant_id FROM hook_revocations WHERE preset=?", preset).FirstOrDefault()?["grant_id"] ?? "";

    private static void EnsureTables(MemoryDb log)
    {
        log.Execute("CREATE TABLE IF NOT EXISTS hook_revocations(preset TEXT PRIMARY KEY, grant_id TEXT NOT NULL)");
        log.Execute("CREATE TABLE IF NOT EXISTS hook_events(seq INTEGER PRIMARY KEY, preset TEXT NOT NULL, url TEXT NOT NULL, payload TEXT NOT NULL, delivery TEXT)");
        log.Execute("CREATE TABLE IF NOT EXISTS hook_values(delivery TEXT PRIMARY KEY, preset TEXT NOT NULL, url TEXT NOT NULL, contract TEXT NOT NULL, payload TEXT NOT NULL)");
        log.Execute("CREATE TABLE IF NOT EXISTS hook_subscribers(preset TEXT, url TEXT, session TEXT, PRIMARY KEY(preset,url,session))");
        log.Execute("CREATE TABLE IF NOT EXISTS hook_current(preset TEXT, url TEXT, contract TEXT NOT NULL, payload TEXT NOT NULL, delivery TEXT NOT NULL, PRIMARY KEY(preset,url))");
        log.Execute("CREATE INDEX IF NOT EXISTS hook_source ON hook_events(preset,url,seq)");
        log.Execute("CREATE INDEX IF NOT EXISTS hook_value_source ON hook_values(preset,url,delivery)");
    }

    private static void EnsureHookJournal(MemoryDb log)
    {
        EnsureTables(log);
        bool HasColumn(string name) => log.Query("SELECT name FROM pragma_table_info('hook_events') WHERE name=?", name).Count != 0;
        if (HasColumn("delivery") && HasColumn("contract") && HasColumn("connection")) return;
        log.Execute("BEGIN IMMEDIATE");
        try
        {
            if (!HasColumn("delivery")) log.Execute("ALTER TABLE hook_events ADD COLUMN delivery TEXT");
            if (!HasColumn("contract")) log.Execute("ALTER TABLE hook_events ADD COLUMN contract TEXT");
            if (!HasColumn("connection")) log.Execute("ALTER TABLE hook_events ADD COLUMN connection TEXT");
            log.Execute("COMMIT");
        }
        catch
        {
            log.Execute("ROLLBACK");
            throw;
        }
    }

    private static bool CanSubscribe(AgentSession session, PluginPackage owner, PluginActions.Address address)
    {
        var skill = PluginSkillExports.Hook(owner, address, "codemode");
        if (skill is null || !PluginRpc.AllowsAgent(skill.GetObject("access"), session.Template.Role, owner, session.CreatorGroup())) return false;
        var id = PluginSkillExports.Url(owner, skill.GetString("name"));
        return session.HasHookSkill(AgentSkill.Binding(id, owner.StorageKey));
    }

    public void Publish(PluginPackage owner, PluginActions.Address source, string preset, JsonObject payload,
        FlowOrigin origin, string? deliveryId = null)
    {
        bool watched;
        lock (packageGate)
        {
            if (!available(owner, preset)) return;
            watched = Sources(owner).Contains((preset, source.Url));
            using var db = new MemoryDb(settingsPath(owner));
            EnsureHookJournal(db);
            var delivery = deliveryId ?? WorkspaceIds.New();
            var content = payload.ToJsonString();
            db.Atomic(() =>
            {
                db.Execute("INSERT OR REPLACE INTO hook_current VALUES(?,?,?,?,?)", preset, source.Url, origin.Contract, content, delivery);
                // Delivery IDs remain unique even when SQLite reuses a journal sequence.
                if (watched)
                    db.Execute("INSERT INTO hook_events(preset,url,payload,delivery,contract,connection) VALUES(?,?,?,?,?,?)",
                        preset, source.Url, content, delivery, origin.Contract, flowConnection);
            });
        }
        if (watched) AgentHookPublished?.Invoke(preset, source.Url);
    }

    private static PluginAsset[] ChangeAssets(PluginPackage owner, string url) => owner.Assets?.Values
        .Where(asset => asset.Listenable && PluginActions.Parse(asset.ChangeEvent).Url == url).ToArray() ?? [];

    private static bool CanWatch(AgentSession session, PluginPackage owner, PluginAsset asset)
    {
        try { return session.Assets?.CanObserve(PluginRuntime.AssetUrl(owner, asset.Id)) == true; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException) { return false; }
    }

    internal void ReadAgentHooks(AgentSession session, string preset) => ReadSubscribedFlows(session, preset);
}
