using System.Buffers.Binary;
using System.Text.Json.Nodes;

namespace MiniRP.Core;

internal sealed partial class LibraryDb
{
    private static readonly string[] LibraryOperations = ["read", "modify", "upgrade", "watch"];
    private static readonly string[] TableOperations = ["read", "insert", "update", "remove", "removeAll"];
    private static readonly string[] FieldOperations = ["read", "insert", "update"];

    private static JsonObject AllowedOperations(IEnumerable<string> operations)
    {
        var result = new JsonObject();
        foreach (var operation in operations) result[operation] = new JsonObject { ["status"] = "allowed" };
        return result;
    }

    private static JsonObject AllowLibraryAccess() => AllowedOperations(LibraryOperations);
    private static JsonObject AllowFieldAccess() => AllowedOperations(FieldOperations);
    private static JsonObject AllowTableAccess()
    {
        var result = AllowedOperations(TableOperations);
        result["rows"] = new JsonObject { ["stages"] = new JsonArray(new JsonObject { ["where"] = new JsonArray(), ["order"] = new JsonArray(), ["offset"] = 0 }) };
        return result;
    }

    private JsonObject ReadLibraryAccess()
    {
        if (db.Query("SELECT 1 FROM sqlite_schema WHERE type='table' AND name='library_access'").Count == 0)
            return AllowLibraryAccess();
        var row = db.Query("SELECT rules FROM library_access WHERE id=1").Single();
        return JsonValues.ParseObject(row["rules"]);
    }

    private void WriteLibraryAccess(JsonObject value)
    {
        db.Execute("CREATE TABLE IF NOT EXISTS library_access(id INTEGER PRIMARY KEY CHECK(id=1),rules TEXT NOT NULL)");
        db.Execute("INSERT INTO library_access VALUES(1,?) ON CONFLICT(id) DO UPDATE SET rules=excluded.rules", JsonValues.Serialize(value));
    }

    private JsonObject ValidateLibraryAccess(JsonNode? value) => ValidateAccess(value, LibraryOperations);
    private JsonObject ValidateFieldAccess(JsonNode? value) => ValidateAccess(value, FieldOperations);
    private JsonObject ValidateTableAccess(JsonNode? value) => ValidateAccess(value, TableOperations, hasRows: true);

    private JsonObject ValidateAccess(JsonNode? value, string[] operations, bool hasRows = false)
    {
        if (value is not JsonObject access || access.Count != operations.Length + (hasRows ? 1 : 0))
            throw new ArgumentException("Supply the complete Library access declaration.");
        if (hasRows) ValidateAccessSelector(access["rows"]);
        foreach (var operation in operations)
        {
            if (access[operation] is not JsonObject rule) throw new ArgumentException("Missing access declaration for " + operation + ".");
            switch (rule.GetString("status"))
            {
                case "allowed" when rule.Count == 1:
                case "denied" when rule.Count == 1:
                case "denied" when rule.Count == 2 && rule["reason"] is JsonValue reason && reason.TryGetValue<string>(out _):
                    break;
                case "conditional" when rule.Count == 2:
                    ValidateAccessSelector(rule["condition"]);
                    break;
                default: throw new ArgumentException("Invalid access declaration for " + operation + ".");
            }
        }
        return access;
    }

    private void ValidateFieldConstraints(JsonNode? value)
    {
        if (value is not null) ValidateAccessSelector(value);
    }

    private void CheckFieldConstraints(JsonNode selector, JsonNode? value)
    {
        if (!MatchesAccessSelector(selector, value, null)) throw new ArgumentException("A record value does not satisfy its field constraints.");
    }

    private void ValidateAccessSelector(JsonNode? selector)
    {
        var predicates = AccessPredicates(selector).ToArray();
        if (predicates.Length == 0) return;
        var query = new QueryExpressions(db, default, strictTypes: true);
        foreach (var predicate in predicates) ValidateAccessExpression(predicate);
        var test = QueryExpressions.Conjunction(predicates.Select(query.PredicateSql).ToArray(), 0, predicates.Length);
        // Prepare the same SQL as runtime evaluation against an empty source.
        // This detects unusable rules without evaluating them on invented data.
        db.Query("WITH item(value,original,key) AS (SELECT NULL,NULL,NULL WHERE 0) SELECT 1 FROM item WHERE " + test,
            query.Parameters.ToArray());
    }

    private static void ValidateAccessExpression(JsonNode? expression)
    {
        var pending = new Stack<JsonNode?>();
        pending.Push(expression);
        while (pending.TryPop(out var node))
        {
            if (node is not JsonObject term) throw new ArgumentException("Invalid Library rule expression.");
            switch (term.GetString("op"))
            {
                case "key" or "value" when term.Count == 1: break;
                case "literal" when term.Count == 2 && term.ContainsKey("value"): break;
                case "field" when term.Count == 2:
                    _ = QueryExpressions.FieldName(term);
                    break;
                case "member" when term.Count == 3:
                    _ = QueryExpressions.FieldName(term);
                    pending.Push(term["source"]);
                    break;
                case "not" when term.Count == 2:
                    pending.Push(term["left"]);
                    break;
                case "eq" or "ne" or "lt" or "lte" or "gt" or "gte" or "and" or "or" or
                    "add" or "sub" or "mul" or "div" or "contains" or "startsWith" or "endsWith" or
                    "matchesText" or "cosineSimilarity" when term.Count == 3:
                    pending.Push(term["left"]);
                    pending.Push(term["right"]);
                    break;
                default: throw new ArgumentException("Invalid Library rule expression.");
            }
        }
    }

    private static IEnumerable<JsonNode?> AccessPredicates(JsonNode? selector)
    {
        if (selector is not JsonObject plan || plan["stages"] is not JsonArray { Count: > 0 } || plan.Count != 1)
            throw new ArgumentException("Expected a Selector in a Library rule.");
        foreach (var stage in SelectionStages(selector, default))
        {
            if (stage.Offset != 0 || stage.Limit is not null || stage.HasOrder ||
                stage.Plan.Any(property => property.Key is not ("where" or "order" or "offset")))
                throw new ArgumentException("Library rules use Selector predicates without ordering or paging.");
            foreach (var predicate in stage.Plan.GetArray("where"))
            {
                if (!QueryExpressions.IsPredicate(predicate)) throw new ArgumentException("Expected a predicate in a Library rule.");
                yield return predicate;
            }
        }
    }

    private bool MatchesAccessSelector(JsonNode? selector, JsonNode? context, JsonNode? key, CancellationToken ct = default)
    {
        var predicates = AccessPredicates(selector).ToArray();
        if (predicates.Length == 0) return true;
        var query = new QueryExpressions(db, ct, strictTypes: true);
        var input = "WITH item(value,original,key) AS (VALUES(" + query.Bind(JsonValues.Serialize(context)) + "," +
            query.Bind(JsonValues.Serialize(key)) + "," + query.Bind(key is null ? null : Key(key)) + ")) ";
        var conditions = QueryExpressions.Conjunction(predicates.Select(query.PredicateSql).ToArray(), 0, predicates.Length);
        return db.Query(ct, input + "SELECT 1 AS matched FROM item WHERE " + conditions, query.Parameters.ToArray()).Count != 0;
    }

    private static bool Unrestricted(JsonNode? rule) => rule is JsonObject { Count: 1 } value && value.GetString("status") == "allowed";
    private static bool RuleDenied(JsonNode? rule) => rule.GetString("status") == "denied";

    private bool AllowsDeclared(JsonNode? rule, Func<JsonObject> context, JsonNode? key = null, CancellationToken ct = default) =>
        rule.GetString("status") switch
        {
            "allowed" => Unrestricted(rule),
            "conditional" when rule is JsonObject { Count: 2 } => MatchesAccessSelector(rule["condition"], context(), key, ct),
            _ => false
        };

    private void RequireDeclared(JsonNode? rule, Func<JsonObject> context, JsonNode? key = null, CancellationToken ct = default)
    {
        if (AllowsDeclared(rule, context, key, ct)) return;
        var reason = RuleDenied(rule) ? rule.GetString("reason") : "";
        throw new UnauthorizedAccessException(reason.Length != 0 ? reason : "The Library access rule denied this operation.");
    }

    internal void RequireDeclaredLibraryAction(string operation, LibraryAccessContext? context = null)
    {
        if (trusted) return;
        RequireDeclared(ReadLibraryAccess()[operation], () => (context ?? AccessContext()).Describe("library", operation));
    }

    private LibraryAccessContext AccessContext() => Invocation?.AccessContext ?? LibraryAccessContext.Capture();

    private JsonObject TableContext(string table, string operation, JsonNode? key, JsonNode? before, JsonNode? after,
        string? field = null)
    {
        var result = AccessContext().Describe(field is null ? "table" : "field", operation);
        result["tableName"] = table;
        if (key is not null) result["key"] = key.DeepClone();
        var hasBefore = operation is "read" or "remove" or "update";
        var hasAfter = operation is "insert" or "update";
        if (hasBefore) result["beforeRow"] = before?.DeepClone();
        if (hasAfter) result["afterRow"] = after?.DeepClone();
        if (field is not null)
        {
            result["fieldName"] = field;
            if (hasBefore) result["beforeValue"] = DescribeField(before, field);
            if (hasAfter) result["afterValue"] = DescribeField(after, field);
        }
        return result;
    }

    private static JsonObject DescribeField(JsonNode? record, string field)
    {
        if (record is JsonObject row && row.TryGetPropertyValue(field, out var value))
            return new JsonObject { ["present"] = true, ["value"] = value?.DeepClone() };
        return new JsonObject { ["present"] = false };
    }

    private JsonObject StoreOptions(string table) => JsonValues.ParseObject(db.Query(
        "SELECT options FROM stores WHERE name=?", table).Single()["options"]);

    private bool RequiresDeclaredRowProjection(JsonObject options) => !trusted &&
        (options["access"] is JsonObject access && (!Unrestricted(access["read"]) || !SelectorAllowsAll(access["rows"])) ||
         options.GetObject("fields").Any(pair => pair.Value?["access"] is JsonObject fields && !Unrestricted(fields["read"])));

    private static bool SelectorAllowsAll(JsonNode? selector) =>
        selector is JsonObject { Count: 1 } plan && plan["stages"] is JsonArray { Count: > 0 } stages &&
        stages.All(stage => stage is JsonObject node && node["where"] is (null or JsonArray { Count: 0 }) &&
            node["order"] is (null or JsonArray { Count: 0 }) &&
            (node["offset"] is null || JsonNode.DeepEquals(node["offset"], JsonValue.Create(0))) &&
            node.All(property => property.Key is "where" or "order" or "offset"));

    private bool DeclaredFieldVisible(string table, JsonObject options, string field, JsonNode key, JsonNode? row, CancellationToken ct)
    {
        var access = (options["fields"] as JsonObject)?[field]?["access"];
        return access is null || AllowsDeclared(access["read"], () => TableContext(table, "read", key, row, null, field), key, ct);
    }

    private bool TryProjectDeclaredRow(string table, JsonObject options, JsonNode key, JsonNode? row,
        out JsonNode? projected, CancellationToken ct = default, string? indexField = null)
    {
        projected = null;
        if (!trusted)
        {
            if (options["access"] is JsonObject access &&
                (!AllowsDeclared(access["read"], () => TableContext(table, "read", key, row, null), key, ct) ||
                 !MatchesAccessSelector(access["rows"], row, key, ct))) return false;
            var keyPath = options.GetString("keyPath");
            if (keyPath.Length > 0 && !DeclaredFieldVisible(table, options, TopField(keyPath), key, row, ct) ||
                indexField is not null && !DeclaredFieldVisible(table, options, indexField, key, row, ct)) return false;
            if (row is JsonObject obj && options["fields"] is JsonObject fields)
            {
                var hidden = fields.Where(pair => obj.ContainsKey(pair.Key) && !DeclaredFieldVisible(table, options, pair.Key, key, row, ct)).ToArray();
                if (hidden.Length != 0)
                {
                    var copy = (JsonObject)obj.DeepClone();
                    foreach (var (name, _) in hidden) copy.Remove(name);
                    row = copy;
                }
            }
        }
        projected = MaskValue(table, row);
        return true;
    }

    private void RequireDeclaredTableOperation(string table, JsonObject options, string operation, JsonNode? key,
        JsonNode? before, JsonNode? after, CancellationToken ct = default)
    {
        if (trusted || options["access"] is not JsonObject access) return;
        RequireDeclared(access[operation], () => TableContext(table, operation, key, before, after), key, ct);
        if (operation is ("update" or "remove") && !MatchesAccessSelector(access["rows"], before, key, ct) ||
            operation is ("insert" or "update") && !MatchesAccessSelector(access["rows"], after, key, ct))
            throw new UnauthorizedAccessException("The record is outside this table's access rule.");
    }

    private JsonNode? RequireDeclaredWrite(string table, JsonObject options, string operation, JsonNode key,
        JsonNode? before, JsonNode? after, CancellationToken ct)
    {
        if (!trusted && after is JsonObject proposed && options["fields"] is JsonObject fields)
        {
            var previous = before as JsonObject;
            var suppliedUnreadable = new HashSet<string>(StringComparer.Ordinal);
            foreach (var (name, field) in fields)
            {
                ct.ThrowIfCancellationRequested();
                if (field?["access"] is not JsonObject || previous is null || !previous.TryGetPropertyValue(name, out var oldValue) ||
                    DeclaredFieldVisible(table, options, name, key, before, ct)) continue;
                if (proposed.ContainsKey(name)) suppliedUnreadable.Add(name);
                else proposed[name] = oldValue?.DeepClone();
            }
            foreach (var (name, field) in fields)
            {
                ct.ThrowIfCancellationRequested();
                if (field?["access"] is not JsonObject access) continue;
                var oldPresent = previous?.ContainsKey(name) == true;
                var newPresent = proposed.TryGetPropertyValue(name, out var current);
                var oldValue = previous?[name];
                if (!suppliedUnreadable.Contains(name) && oldPresent == newPresent && JsonNode.DeepEquals(oldValue, current)) continue;
                RequireDeclared(access[operation], () => TableContext(table, operation, key, before, proposed, name), key, ct);
            }
        }
        RequireDeclaredTableOperation(table, options, operation, key, before, after, ct);
        return after;
    }

    private static bool FieldsHaveRules(JsonObject options) => options.GetObject("fields").Any(pair =>
        pair.Value?["access"] is JsonObject access && FieldOperations.Any(operation => !Unrestricted(access[operation])));

    internal bool HasRestrictedAccess(bool write = false)
    {
        var access = ReadLibraryAccess();
        if (!Unrestricted(access["read"]) || !Unrestricted(access["watch"]) ||
            write && (!Unrestricted(access["modify"]) || !Unrestricted(access["upgrade"]))) return true;
        foreach (var row in db.Query("SELECT options FROM stores"))
        {
            var options = JsonValues.ParseObject(row["options"]);
            if (RequiresDeclaredRowProjection(options)) return true;
            if (write && (FieldsHaveRules(options) || options.GetObject("fields").Any(pair =>
                    pair.Value?["constraints"] is { } selector && !SelectorAllowsAll(selector)) ||
                options["access"] is JsonObject table && TableOperations.Any(operation => !Unrestricted(table[operation])))) return true;
        }
        return false;
    }

    internal static void RequireRawAccess(string path, bool write = false)
    {
        if (!IsLibraryFile(path)) return;
        using var library = new LibraryDb(path, false);
        library.RequireRawAccess(write);
    }

    internal static void RequireDeclaredWatch(string path, LibraryAccessContext context)
    {
        if (!IsLibraryFile(path)) return;
        using var library = new LibraryDb(path, false);
        library.RequireDeclaredLibraryAction("watch", context);
    }

    private static bool IsLibraryFile(string path)
    {
        if (!File.Exists(path)) return false;
        using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        Span<byte> header = stackalloc byte[72];
        return input.ReadAtLeast(header, header.Length, throwOnEndOfStream: false) == header.Length && IsLibraryHeader(header);
    }

    internal static bool IsLibraryHeader(ReadOnlySpan<byte> data) => data.Length >= 72 &&
        data[..16].SequenceEqual("SQLite format 3\0"u8) && BinaryPrimitives.ReadInt32BigEndian(data[68..]) == Format;

    internal void RequireRawAccess(bool write = false)
    {
        if (policy is not null || HasRestrictedAccess(write))
            throw new UnauthorizedAccessException("This Library is only available through authorized Library scopes.");
    }
}
