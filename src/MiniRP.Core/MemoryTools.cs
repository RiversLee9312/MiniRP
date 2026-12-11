using System.Text;
using System.Text.Json.Nodes;

namespace MiniRP.Core;

internal static class MemoryTools
{
    private static readonly Dictionary<string, JsonObject> Schemas = Tools.Memory()
        .Select(tool => tool.GetObject("function"))
        .ToDictionary(tool => tool.GetString("name"), tool => tool.GetObject("parameters"), StringComparer.Ordinal);

    // MemoryDb holds its connection gate for the entire tool operation, including revision checks.
    public static JsonObject Execute(MemoryDb db, string name, JsonObject args)
    {
        if (Schemas.TryGetValue(name, out var schema)) ToolArguments.Validate(args, schema);
        var key = args.GetString("key");
        return name switch
        {
            "db_list" => List(db, args),
            "db_read" => Read(db, key, args),
            "db_write" => db.Write(key, args.GetString("content"), ExpectedRevision(args)),
            "db_patch" => Patch(db, key, args),
            "db_delete" => db.DeleteEntry(key, ExpectedRevision(args)),
            "db_search" => Search(db, args),
            _ => throw new InvalidOperationException("unknown DB tool")
        };
    }

    private static int? ExpectedRevision(JsonObject args)
    {
        if (!args.ContainsKey("expected_revision")) return null;
        if (!int.TryParse(args["expected_revision"]?.ToJsonString(), out var revision) || revision < 0)
            throw ToolArguments.Invalid("expected_revision", "a nonnegative 32-bit integer");
        return revision;
    }

    private static JsonObject List(MemoryDb db, JsonObject args)
    {
        var limit = Math.Clamp(args.GetInt32("limit", 30), 1, 200);
        var rows = new JsonArray();
        var prefix = args.GetString("prefix");
        var result = db.Query("SELECT key,revision,length(content) AS chars,substr(content,1,220) AS snippet FROM entries WHERE substr(key,1,?)=? AND key>? AND (?=0 OR substr(key,1,1)<>'_') ORDER BY key LIMIT ?", prefix.EnumerateRunes().Count(), prefix, args.GetString("after"), args.GetBoolean("notes_only") ? 1 : 0, limit + 1);
        foreach (var row in result.Take(limit))
        {
            rows.AddNode(new JsonObject { ["key"] = row["key"], ["revision"] = int.Parse(row["revision"]), ["chars"] = int.Parse(row["chars"]), ["snippet"] = row["snippet"] });
        }

        return new()
        {
            ["entries"] = rows,
            ["next_after"] = result.Count > limit ? result[limit - 1]["key"] : null
        };
    }

    private static JsonObject Read(MemoryDb db, string key, JsonObject args)
    {
        var row = db.Query("SELECT content,revision FROM entries WHERE key=?", key).FirstOrDefault() ?? throw new InvalidOperationException("entry not found");
        var body = row["content"];
        var start = Math.Clamp(args.GetInt32("start"), 0, body.Length);
        if (start > 0 && start < body.Length && char.IsLowSurrogate(body[start]) && char.IsHighSurrogate(body[start - 1]))
        {
            start--;
        }

        var end = Math.Min(body.Length, start + Math.Clamp(args.GetInt32("length", 12000), 1, 64000));
        if (end > 0 && end < body.Length && char.IsHighSurrogate(body[end - 1]) && char.IsLowSurrogate(body[end]))
        {
            end++;
        }

        return new()
        {
            ["key"] = key,
            ["revision"] = int.Parse(row["revision"]),
            ["content"] = body[start..end],
            ["total_chars"] = body.Length,
            ["start"] = start,
            ["next_offset"] = end < body.Length ? end : null
        };
    }

    private static JsonObject Patch(MemoryDb db, string key, JsonObject args)
    {
        var expected = ExpectedRevision(args);
        var row = db.Query("SELECT content,revision FROM entries WHERE key=?", key).FirstOrDefault() ?? throw new InvalidOperationException("entry not found");
        var old = args.GetString("old_string");
        if (old.Length == 0 || !row["content"].Contains(old, StringComparison.Ordinal))
        {
            throw new InvalidOperationException("old_string not found");
        }

        if (!args.GetBoolean("replace_all") && row["content"].IndexOf(old, StringComparison.Ordinal) != row["content"].LastIndexOf(old, StringComparison.Ordinal))
        {
            throw new InvalidOperationException("old_string is not unique");
        }

        var revision = int.Parse(row["revision"]);
        if (expected.HasValue && expected != revision)
        {
            throw new InvalidOperationException("revision conflict");
        }

        return db.Write(key, row["content"].Replace(old, args.GetString("new_string"), StringComparison.Ordinal), revision);
    }

    private static JsonObject Search(MemoryDb db, JsonObject args)
    {
        var limit = Math.Clamp(args.GetInt32("limit", 30), 1, 200);
        var rows = new JsonArray();
        var query = args.GetString("query");
        if (query.Length == 0)
        {
            throw new InvalidOperationException("query required");
        }

        var scope = args.GetString("scope", "all");
        if (scope is not ("all" or "keys" or "content"))
        {
            throw new InvalidOperationException("invalid scope");
        }

        var prefix = args.GetString("prefix");
        var notesOnly = args.GetBoolean("notes_only");
        var useFts = db.CanSearchIndex(prefix, notesOnly) && query.EnumerateRunes().Count() >= 3;
        var expression = (scope == "keys" ? "key : " : scope == "content" ? "content : " : "") + "\"" + query.Replace("\"", "\"\"") + "\"";
        var condition = useFts ? "key IN (SELECT key FROM entry_search WHERE entry_search MATCH ?)" : scope switch
        {
            "keys" => "instr(lower(key),lower(?))>0",
            "content" => "instr(lower(content),lower(?))>0",
            _ => "instr(lower(key||char(10)||content),lower(?))>0"
        };
        var offset = Math.Max(0, args.GetInt32("offset"));
        var order = args.GetBoolean("newest_first") ? "updated_at DESC, key DESC" : "key";
        var result = db.Query("SELECT key,revision,substr(content,max(1,instr(lower(content),lower(?))-60),220) AS snippet FROM entries WHERE " + condition + " AND substr(key,1,?)=? AND (?=0 OR substr(key,1,1)<>'_') ORDER BY " + order + " LIMIT ? OFFSET ?", query, useFts ? expression : query, prefix.EnumerateRunes().Count(), prefix, notesOnly ? 1 : 0, limit + 1, offset);
        foreach (var row in result.Take(limit))
        {
            rows.AddNode(new JsonObject { ["key"] = row["key"], ["revision"] = int.Parse(row["revision"]), ["snippet"] = row["snippet"] });
        }

        return new()
        {
            ["matches"] = rows,
            ["next_offset"] = result.Count > limit ? offset + limit : null,
            ["algorithm"] = useFts ? "fts5_trigram" : "literal_scan"
        };
    }
}
