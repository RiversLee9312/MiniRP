using System.Text.Json.Nodes;

namespace MiniRP.Core;

internal sealed partial class WorkspaceCatalog : IDisposable
{
    private readonly MemoryDb db;
    private readonly Workspace source;
    private readonly object indexGate = new();

    public WorkspaceCatalog(Workspace workspace)
    {
        source = workspace;
        db = new(Path.Combine(workspace.Root, "catalog-uuid.sqlite"));
        db.Execute("CREATE TABLE IF NOT EXISTS presets(id TEXT PRIMARY KEY,name TEXT NOT NULL)");
        db.Execute("CREATE TABLE IF NOT EXISTS chats(preset TEXT NOT NULL,id TEXT NOT NULL,name TEXT NOT NULL,updated TEXT NOT NULL,PRIMARY KEY(preset,id))");
        db.Execute("CREATE INDEX IF NOT EXISTS chat_order ON chats(preset,updated DESC,id)");
        if (!db.Query("PRAGMA table_info(chats)").Any(column => column["name"] == "avatar"))
            db.Execute("ALTER TABLE chats ADD COLUMN avatar TEXT NOT NULL DEFAULT ''");
        InitializeRetries();
        foreach (var preset in workspace.PresetEntries())
        {
            Preset(preset.GetString("id"), preset.GetString("name"));
        }
    }

    private void LoadLegacy(string preset)
    {
        lock (indexGate)
        {
            if (db.Get("indexed/" + preset) is not null)
            {
                return;
            }
            foreach (var chat in source.ChatEntries(preset))
            {
                db.Execute("INSERT OR IGNORE INTO chats(preset,id,name,updated,avatar) VALUES(?,?,?,?,?)", preset, chat.GetString("id"), chat.GetString("name"), chat.GetString("updated_at"), EncodeAvatar(chat["avatar"]));
            }
            db.Write("indexed/" + preset, "1", internalWrite: true);
        }
    }

    // The connection is shared. Concurrent metadata writes must never become
    // part of an import transaction that can still roll back.
    public void Preset(string id, string name)
    {
        lock (indexGate)
            db.Execute("INSERT INTO presets VALUES(?,?) ON CONFLICT(id) DO UPDATE SET name=excluded.name", id, name);
    }

    public void Chat(string preset, string id, string name, string updated, JsonObject? avatar = null)
    {
        lock (indexGate)
            db.Execute("INSERT INTO chats(preset,id,name,updated,avatar) VALUES(?,?,?,?,?) ON CONFLICT(preset,id) DO UPDATE SET name=excluded.name,updated=excluded.updated,avatar=excluded.avatar",
                preset, id, name, updated, EncodeAvatar(avatar));
    }

    private static string EncodeAvatar(JsonNode? avatar) => avatar is null ? "" : JsonValues.Serialize(avatar);

    public JsonObject? Avatar(string preset, string id)
    {
        LoadLegacy(preset);
        lock (indexGate)
        {
            var value = db.Query("SELECT avatar FROM chats WHERE preset=? AND id=?", preset, id).FirstOrDefault()?["avatar"];
            return value is { Length: > 0 } && RoomLibrary.Exists(Path.Combine(source.Root, "conversations", preset, id + ".json"))
                ? JsonValues.ParseObject(value) : null;
        }
    }

    public void RemoveChat(string preset, string id)
    {
        lock (indexGate)
        {
            db.Execute("DELETE FROM retry_variants WHERE scope=? AND owner=?", preset, id);
            db.Execute("DELETE FROM retry_selection WHERE scope=? AND owner=?", preset, id);
            db.Execute("DELETE FROM retry_lineage WHERE scope=? AND (parent=? OR child=?)", preset, id, id);
            retryCache = null;
            db.Execute("DELETE FROM chats WHERE preset=? AND id=?", preset, id);
        }
    }

    public void RemovePreset(string preset)
    {
        lock (indexGate)
        {
            db.Execute("DELETE FROM retry_variants WHERE scope=? OR (scope='' AND owner=?)", preset, preset);
            db.Execute("DELETE FROM retry_selection WHERE scope=? OR (scope='' AND owner=?)", preset, preset);
            db.Execute("DELETE FROM retry_lineage WHERE scope=? OR (scope='' AND (parent=? OR child=?))", preset, preset, preset);
            retryCache = null;
            db.Execute("DELETE FROM presets WHERE id=?", preset);
            db.Execute("DELETE FROM chats WHERE preset=?", preset);
        }
    }

    public JsonArray Page(string preset, int offset, int limit, PluginScope? scope = null)
    {
        if (preset.Length > 0)
        {
            LoadLegacy(WorkspaceIds.Require(preset));
        }
        var rows = preset.Length > 0
            ? db.Query("SELECT id,name,avatar FROM chats WHERE preset=? ORDER BY updated DESC,id LIMIT ? OFFSET ?", preset, limit, offset)
            : scope is { Mode: "include" or "exclude" }
                ? db.Query("SELECT id,name FROM presets WHERE (id IN (SELECT value FROM json_each(?))) = ? ORDER BY name COLLATE NOCASE,id LIMIT ? OFFSET ?",
                    JsonValues.Serialize(scope.Describe()["presets"]), scope.Mode == "include" ? 1 : 0, limit, offset)
                : db.Query("SELECT id,name FROM presets ORDER BY name COLLATE NOCASE,id LIMIT ? OFFSET ?", limit, offset);
        var result = new JsonArray();
        foreach (var row in rows)
        {
            var item = new JsonObject { ["id"] = row["id"], ["name"] = row["name"] };
            if (scope is null && row.TryGetValue("avatar", out var avatar) && avatar.Length > 0)
                item["avatar"] = JsonValues.ParseObject(avatar);
            result.AddNode(item);
        }
        return result;
    }

    // One retry family may connect several different input points.
    private const string RetryFamilies = """
        edges(parent,child) AS (
            SELECT a.owner,b.owner FROM retry_variants a JOIN retry_variants b ON a.family=b.family AND a.scope=b.scope WHERE a.scope=?
            UNION SELECT parent,child FROM retry_lineage WHERE scope=?
            UNION SELECT child,parent FROM retry_lineage WHERE scope=?
        ), connected(owner,member) AS (
            SELECT DISTINCT parent,parent FROM edges
            UNION
            SELECT connected.owner,edges.child FROM connected JOIN edges ON edges.parent=connected.member
        ), families AS (SELECT owner,MIN(member) AS family FROM connected GROUP BY owner),
        visits AS (SELECT families.owner,MAX(retry_variants.rowid) AS retry_order,MAX(retry_selection.opened) AS opened
            FROM families LEFT JOIN retry_variants ON retry_variants.owner=families.owner AND retry_variants.scope=?
            LEFT JOIN retry_selection ON retry_selection.owner=families.owner AND retry_selection.scope=? GROUP BY families.owner)
        """;

    internal JsonArray SidebarPage(string preset, int offset, int limit, string selected)
    {
        if (preset.Length > 0) LoadLegacy(WorkspaceIds.Require(preset));
        lock (indexGate)
        {
            var rooms = preset.Length > 0;
            var entries = rooms
                ? "SELECT id,name,updated FROM chats WHERE preset=?"
                : "SELECT id,name,'' AS updated FROM presets WHERE ?=''";
            var order = rooms ? "latest DESC,id" : "name COLLATE NOCASE,id";
            var rows = db.Query($"""
                WITH RECURSIVE entries AS ({entries}), {RetryFamilies},
                ranked AS (
                    SELECT id,name,MAX(updated) OVER (PARTITION BY COALESCE(family,id)) AS latest,
                    ROW_NUMBER() OVER (PARTITION BY COALESCE(family,id)
                        ORDER BY (id=?) DESC,visits.opened DESC,visits.retry_order DESC,updated DESC,id) AS rank
                    FROM entries LEFT JOIN families ON entries.id=families.owner LEFT JOIN visits ON entries.id=visits.owner
                )
                SELECT id,name FROM ranked WHERE rank=1 ORDER BY {order} LIMIT ? OFFSET ?
                """, preset, preset, preset, preset, preset, preset, selected, limit, offset);
            return new JsonArray(rows.Select(row => (JsonNode?)new JsonObject
            {
                ["id"] = row["id"], ["name"] = row["name"]
            }).ToArray());
        }
    }

    internal JsonArray SidebarMatches(string preset, IEnumerable<JsonObject> matches, string selected)
    {
        lock (indexGate)
        {
            var families = db.Query($"WITH RECURSIVE {RetryFamilies} SELECT families.owner,family,COALESCE(opened,'') AS opened,COALESCE(retry_order,0) AS retry_order FROM families JOIN visits ON visits.owner=families.owner", preset, preset, preset, preset, preset)
                .ToDictionary(row => row["owner"], StringComparer.Ordinal);
            var groups = matches.GroupBy(item => families.GetValueOrDefault(item.GetString("id"))?.GetValueOrDefault("family") ?? item.GetString("id"))
                .OrderByDescending(group => group.Max(item => item.GetString("updated_at")), StringComparer.Ordinal);
            return new JsonArray(groups.Select(group => (JsonNode?)group
                .OrderByDescending(item => item.GetString("id") == selected)
                .ThenByDescending(item => families.GetValueOrDefault(item.GetString("id"))?.GetValueOrDefault("opened"), StringComparer.Ordinal)
                .ThenByDescending(item => long.TryParse(families.GetValueOrDefault(item.GetString("id"))?.GetValueOrDefault("retry_order"), out var order) ? order : 0)
                .ThenByDescending(item => item.GetString("updated_at"), StringComparer.Ordinal)
                .ThenBy(item => item.GetString("id"), StringComparer.Ordinal).First()).ToArray());
        }
    }

    public void Dispose() => db.Dispose();
}
