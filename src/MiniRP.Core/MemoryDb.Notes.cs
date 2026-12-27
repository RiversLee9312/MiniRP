using System.Text;
using System.Text.Json.Nodes;

namespace MiniRP.Core;

public sealed partial class MemoryDb
{
    // The host's diagnostic view is limited to user notes. Internal keys, private
    // history and execution journals never cross this boundary.
    internal JsonObject InspectNote(string operation, JsonObject args)
    {
        var key = args.GetString("key");
        if (key.StartsWith('_')) throw new UnauthorizedAccessException("Choose a public memory key.");
        var library = SessionMemoryLibrary.IsActive(this);
        if (!library && Writable && (operation == "db_list" || operation is "db_read" or "db_write" or "db_delete"))
        {
            SessionMemoryLibrary.Ensure(this);
            library = SessionMemoryLibrary.IsActive(this);
        }
        if (operation == "db_list")
        {
            var options = args.DeepClone().AsObject();
            options["notes_only"] = true;
            return library ? SessionMemoryLibrary.ListNotes(this, options) : ListEntries(options);
        }
        ValidateKey(key, false);
        if (operation == "db_read")
            return library ? SessionMemoryLibrary.ReadNote(this, key, args) : ReadEntry(key, args);
        if (operation == "db_write")
        {
            if (args["content"] is not JsonValue value || !value.TryGetValue<string>(out var content))
                throw ToolArguments.Invalid("content", "a string");
            var revision = ExpectedRevision(args);
            return library ? SessionMemoryLibrary.WriteNote(this, key, content, revision) : Write(key, content, revision);
        }
        if (operation == "db_delete")
        {
            var revision = ExpectedRevision(args);
            return library ? SessionMemoryLibrary.DeleteNote(this, key, revision) : DeleteEntry(key, revision);
        }
        throw new InvalidOperationException("Unsupported memory operation.");
    }

    private static int? ExpectedRevision(JsonObject args)
    {
        if (!args.ContainsKey("expected_revision")) return null;
        if (!int.TryParse(args["expected_revision"]?.ToJsonString(), out var revision) || revision < 0)
            throw ToolArguments.Invalid("expected_revision", "a nonnegative 32-bit integer");
        return revision;
    }

    internal JsonObject ListEntries(JsonObject args)
    {
        var prefix = args.GetString("prefix");
        if (SessionMemoryLibrary.IsActive(this) && !prefix.StartsWith('_'))
            return SessionMemoryLibrary.ListNotes(this, args);
        var limit = Math.Clamp(args.GetInt32("limit", 30), 1, 200);
        var rows = new JsonArray();
        var result = Query("SELECT key,revision,length(content) AS chars,substr(content,1,220) AS snippet FROM entries WHERE substr(key,1,?)=? AND key>? AND (?=0 OR substr(key,1,1)<>'_') ORDER BY key LIMIT ?", prefix.EnumerateRunes().Count(), prefix, args.GetString("after"), args.GetBoolean("notes_only") ? 1 : 0, limit + 1);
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

    internal JsonObject ReadEntry(string key, JsonObject args)
    {
        if (SessionMemoryLibrary.IsActive(this) && SessionMemoryLibrary.IsPublicNoteKey(key))
            return SessionMemoryLibrary.ReadNote(this, key, args);
        var row = Query("SELECT content,revision FROM entries WHERE key=?", key).FirstOrDefault() ?? throw new InvalidOperationException("entry not found");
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

    internal JsonObject SearchIndex(JsonObject args)
    {
        var prefix = args.GetString("prefix");
        if (SessionMemoryLibrary.IsActive(this) && !prefix.StartsWith('_'))
            return SessionMemoryLibrary.SearchNotes(this, args);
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

        var notesOnly = args.GetBoolean("notes_only");
        var useFts = CanSearchIndex(prefix, notesOnly) && query.EnumerateRunes().Count() >= 3;
        var expression = (scope == "keys" ? "key : " : scope == "content" ? "content : " : "") + "\"" + query.Replace("\"", "\"\"") + "\"";
        var condition = useFts ? "key IN (SELECT key FROM entry_search WHERE entry_search MATCH ?)" : scope switch
        {
            "keys" => "instr(lower(key),lower(?))>0",
            "content" => "instr(lower(content),lower(?))>0",
            _ => "instr(lower(key||char(10)||content),lower(?))>0"
        };
        var offset = Math.Max(0, args.GetInt32("offset"));
        var order = args.GetBoolean("newest_first") ? "updated_at DESC, key DESC" : "key";
        var result = Query("SELECT key,revision,substr(content,max(1,instr(lower(content),lower(?))-60),220) AS snippet FROM entries WHERE " + condition + " AND substr(key,1,?)=? AND (?=0 OR substr(key,1,1)<>'_') ORDER BY " + order + " LIMIT ? OFFSET ?", query, useFts ? expression : query, prefix.EnumerateRunes().Count(), prefix, notesOnly ? 1 : 0, limit + 1, offset);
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
