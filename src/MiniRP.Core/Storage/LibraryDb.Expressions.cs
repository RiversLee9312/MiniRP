using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace MiniRP.Core;

internal sealed partial class LibraryDb
{
    // Every identifier below is a fixed SQL alias. Even JSON paths and literals
    // are bound parameters. No guest-provided text is interpreted as SQL.
    private sealed class QueryExpressions(MemoryDb connection, CancellationToken ct, string? physicalStore = null, bool strictTypes = false)
    {
        internal List<object?> Parameters { get; } = [];
        private bool? fullText;
        private IndexSpec[]? indexes;

        private sealed record IndexSpec(string Field, string Name, int Dimensions, bool MultiEntry);

        internal string Bind(object? value)
        {
            Parameters.Add(value);
            return "?" + Parameters.Count;
        }

        internal static string CheckFieldName(string name)
        {
            if (name is "" or "constructor" or "prototype" or "__proto__")
                throw new ArgumentException("Invalid field reference.");
            return name;
        }

        internal static string FieldName(JsonObject node) => node["name"] is JsonValue value && value.TryGetValue<string>(out var name)
            ? CheckFieldName(name) : throw new ArgumentException("Invalid field reference.");

        private static JsonNode? Literal(JsonObject term) => term.TryGetPropertyValue("value", out var value)
            ? value : throw new ArgumentException("Undefined query value.");

        private string FieldSql(string name, bool json, string source = "item.value")
        {
            if (!name.Any(c => char.IsControl(c) || c is '"' or '\\'))
                return json ? "(" + source + " -> " + Bind("$.\"" + name + "\"") + ")"
                    : "json_extract(" + source + "," + Bind("$.\"" + name + "\"") + ")";
            var value = json ? "CASE member.type WHEN 'true' THEN 'true' WHEN 'false' THEN 'false' " +
                "WHEN 'array' THEN member.value WHEN 'object' THEN member.value ELSE json_quote(member.value) END" : "member.value";
            return "(SELECT " + value + " FROM json_each(" + source + ") AS member WHERE member.key=" + Bind(name) + " LIMIT 1)";
        }

        internal string JsonExpression(JsonNode? node)
        {
            if (node is not JsonObject term) throw new ArgumentException("Invalid Library expression.");
            return term.GetString("op") switch
            {
                "key" => "item.original",
                "value" => "item.value",
                "field" => FieldSql(FieldName(term), json: true),
                "member" => FieldSql(FieldName(term), json: true, JsonExpression(term["source"])),
                "literal" => Bind(JsonValues.Serialize(Literal(term))),
                "eq" or "ne" or "lt" or "lte" or "gt" or "gte" or "and" or "or" or "not" or
                    "contains" or "startsWith" or "endsWith" or "matchesText" =>
                    "(CASE " + Expression(term) + " WHEN 1 THEN 'true' ELSE 'false' END)",
                _ => "json_quote(" + Expression(term) + ")"
            };
        }

        private string EncodedKey(JsonNode? node)
        {
            if (node is JsonObject term)
            {
                if (term.GetString("op") == "key") return "item.key";
                if (term.GetString("op") == "literal") return Bind(Literal(term) is { } value ? Key(value) : null);
            }
            RegisterQueryFunctions(connection);
            return "minirp_library_key(" + JsonExpression(node) + ")";
        }

        private bool HasFullText() => physicalStore is not null && (fullText ??= !JsonValues.ParseObject(connection.Query(ct,
            "SELECT options FROM stores WHERE name=?", physicalStore).Single()["options"]).GetBoolean("skipFullText"));

        private string TextPredicate(JsonObject term)
        {
            if (term["right"] is not JsonObject right || right.GetString("op") != "literal" ||
                Literal(right) is not JsonValue value || !value.TryGetValue<string>(out var text))
                throw new ArgumentException("Expected a literal text phrase.");
            var phrase = FoldQueryText(text);
            if (phrase.Length == 0) return "0";
            var source = JsonExpression(term["left"]);
            var wholeValue = term["left"].GetString("op") == "value";
            RegisterQueryFunctions(connection);
            var matches = "minirp_library_text(" + source + "," + Bind(phrase) + "," + (wholeValue ? "1)" : "0)");
            // A posting contains all raw fields, and a later stage may have lost the physical row.
            // Use it only as a candidate filter for an unmasked value at the first stage.
            if (!wholeValue || phrase.IndexOfAny(['\n', '\r', '\0']) != -1 ||
                phrase.EnumerateRunes().Count() < 3 || !HasFullText()) return matches;
            return "(CASE WHEN item.id IN (SELECT rowid FROM fulltext WHERE fulltext MATCH " +
                Bind(FtsPhrase(phrase)) + ") OR NOT EXISTS (SELECT 1 FROM fulltext WHERE rowid=item.id) THEN " +
                matches + " ELSE 0 END)";
        }

        private IEnumerable<IndexSpec> FieldIndexes(string field)
        {
            if (physicalStore is null || field.Contains('.')) return [];
            indexes ??= connection.Query(ct, "SELECT name,options FROM indexes WHERE store=? ORDER BY name", physicalStore)
                .Select(row =>
                {
                    var options = JsonValues.ParseObject(row["options"]);
                    return new IndexSpec(options.GetString("keyPath"), row["name"], options.GetInt32("dimensions"), options.GetBoolean("multiEntry"));
                }).ToArray();
            return indexes.Where(index => index.Field == field);
        }

        private string ScalarIndexConstraint(JsonNode? node)
        {
            if (physicalStore is null || node is not JsonObject predicate || predicate.GetString("op") != "eq") return "";
            var field = predicate["left"] as JsonObject;
            var literal = predicate["right"] as JsonObject;
            if (literal.GetString("op") == "field") (field, literal) = (literal, field);
            if (field is null || field.GetString("op") != "field" || literal is null || literal.GetString("op") != "literal" ||
                Literal(literal) is not JsonValue value || value.GetValueKind() is not (JsonValueKind.String or JsonValueKind.Number) ||
                FieldIndexes(FieldName(field)).FirstOrDefault(index => index is { Dimensions: 0, MultiEntry: false }) is not { } index)
                return "";
            // The indexed key is a candidate constraint. Keep the SQL expression as the exact test.
            return " AND item.key IN (SELECT indexed.key FROM terms AS indexed WHERE indexed.store=" + Bind(physicalStore) +
                " AND indexed.name=" + Bind(index.Name) + " AND indexed.term=" + Bind(Key(value)) + ")";
        }

        private string Cosine(JsonObject term)
        {
            RegisterQueryFunctions(connection);
            var left = term["left"];
            if (term["right"] is not JsonObject literal || literal.GetString("op") != "literal")
                return "minirp_library_cosine(" + JsonExpression(left) + "," + JsonExpression(term["right"]) + ",0)";
            var value = Literal(literal);
            if (value is null) return "NULL";
            if (left is JsonObject field && field.GetString("op") == "field" &&
                FieldIndexes(FieldName(field)).FirstOrDefault(index => index.Dimensions > 0) is { } index)
            {
                var vector = NormalizeVector(value, index.Dimensions);
                return "minirp_library_cosine((SELECT indexed.original FROM terms AS indexed " +
                    "WHERE indexed.store=item.store AND indexed.name=" + Bind(index.Name) +
                    " AND indexed.term='' AND indexed.key=item.key)," + Bind(vector) + ",1)";
            }
            return "minirp_library_cosine(" + JsonExpression(left) + "," + Bind(NormalizeVector(value)) + ",0)";
        }

        private string Contains(JsonObject term) =>
            "(SELECT CASE json_type(container) WHEN 'array' THEN EXISTS(SELECT 1 FROM json_each(container) AS member " +
            "WHERE member.value IS json_extract(needle,'$') AND (member.type IS json_type(needle) OR " +
            "(member.type IN ('integer','real') AND json_type(needle) IN ('integer','real')))) " +
            "WHEN 'text' THEN json_type(needle)='text' AND instr(json_extract(container,'$'),json_extract(needle,'$'))>0 ELSE 0 END FROM (SELECT " +
            JsonExpression(term["left"]) + " AS container," + JsonExpression(term["right"]) + " AS needle))";

        private string TypedStringTest(JsonObject term, string op)
        {
            var test = op == "startsWith" ? "instr(text,pattern)=1" : "length(pattern)=0 OR substr(text,-length(pattern))=pattern";
            return "(SELECT CASE WHEN json_type(lhs)='text' AND json_type(rhs)='text' THEN (" + test + ") ELSE 0 END " +
                "FROM (SELECT json_extract(lhs,'$') AS text,json_extract(rhs,'$') AS pattern,lhs,rhs FROM (SELECT " +
                JsonExpression(term["left"]) + " AS lhs," + JsonExpression(term["right"]) + " AS rhs)))";
        }

        private string TypedComparison(JsonObject term, string op, string comparison)
        {
            const string numbers = "json_type(lhs) IN ('integer','real') AND json_type(rhs) IN ('integer','real')";
            const string sameType = "json_type(lhs) IS json_type(rhs)";
            var compatible = op is "eq" or "ne" ? sameType : "json_type(lhs)='text' AND json_type(rhs)='text'";
            return "(SELECT CASE WHEN (" + numbers + ") OR (" + compatible + ") THEN " +
                "json_extract(lhs,'$')" + comparison + "json_extract(rhs,'$') ELSE " + (op == "ne" ? "1" : "0") +
                " END FROM (SELECT " + JsonExpression(term["left"]) + " AS lhs," + JsonExpression(term["right"]) + " AS rhs))";
        }

        internal string PredicateSql(JsonNode? node)
        {
            var term = node?.AsObject() ?? throw new ArgumentException("Invalid Library predicate.");
            return term.GetString("op") switch
            {
                "field" or "member" => "(" + JsonExpression(term) + " IS 'true')",
                "not" => "(NOT COALESCE(" + PredicateSql(term["left"]) + ",0))",
                "and" => "(" + PredicateSql(term["left"]) + " AND " + PredicateSql(term["right"]) + ")",
                "or" => "(" + PredicateSql(term["left"]) + " OR " + PredicateSql(term["right"]) + ")",
                _ => Expression(term)
            };
        }

        internal string Expression(JsonNode? node)
        {
            var sql = new StringBuilder();
            var pending = new Stack<(JsonNode? Node, string? Sql)>();
            pending.Push((node, null));
            while (pending.TryPop(out var part))
            {
                if (part.Sql is { } fragment)
                {
                    sql.Append(fragment);
                    continue;
                }
                if (part.Node is not JsonObject term) throw new ArgumentException("Invalid Library expression.");
                var op = term.GetString("op");
                switch (op)
                {
                    case "key": sql.Append("json_extract(item.original,'$')"); continue;
                    case "value": sql.Append("json_extract(item.value,'$')"); continue;
                    case "literal":
                        sql.Append("json_extract(").Append(Bind(JsonValues.Serialize(Literal(term)))).Append(",'$')");
                        continue;
                    case "field": sql.Append(FieldSql(FieldName(term), json: false)); continue;
                    case "member": sql.Append(FieldSql(FieldName(term), json: false, JsonExpression(term["source"]))); continue;
                    case "matchesText": sql.Append(TextPredicate(term)); continue;
                    case "cosineSimilarity": sql.Append(Cosine(term)); continue;
                    case "contains": sql.Append(Contains(term)); continue;
                    case "startsWith" or "endsWith" when strictTypes: sql.Append(TypedStringTest(term, op)); continue;
                    case "not":
                        sql.Append("(NOT ");
                        pending.Push((null, ")"));
                        pending.Push((term["left"], null));
                        continue;
                }
                var (prefix, between, suffix) = op switch
                {
                    "eq" => ("(", " IS ", ")"), "ne" => ("(", " IS NOT ", ")"),
                    "lt" => ("(", " < ", ")"), "gt" => ("(", " > ", ")"),
                    "lte" => ("(", " <= ", ")"), "gte" => ("(", " >= ", ")"),
                    "or" => ("(", " OR ", ")"), "and" => ("(", " AND ", ")"),
                    "add" => ("(", " + ", ")"), "sub" => ("(", " - ", ")"),
                    "mul" => ("(", " * ", ")"), "div" => ("(1.0 * ", " / ", ")"),
                    "startsWith" => ("(instr(", ",", ") = 1)"),
                    // Bind the right operand once so nested expressions cannot multiply the SQL text.
                    "endsWith" => ("(SELECT length(suffix) = 0 OR substr(", ",-length(suffix)) = suffix FROM (SELECT ", " AS suffix))"),
                    _ => throw new ArgumentException("Unknown Library expression operator.")
                };
                if (op is "eq" or "ne" or "lt" or "gt" or "lte" or "gte")
                {
                    if (term["left"].GetString("op") == "key" || term["right"].GetString("op") == "key")
                    {
                        sql.Append(prefix).Append(EncodedKey(term["left"])).Append(between).Append(EncodedKey(term["right"])).Append(suffix);
                        continue;
                    }
                    if (strictTypes)
                    {
                        sql.Append(TypedComparison(term, op, between));
                        continue;
                    }
                }
                sql.Append(prefix);
                pending.Push((null, suffix));
                pending.Push((term["right"], null));
                pending.Push((null, between));
                pending.Push((term["left"], null));
            }
            return sql.ToString();
        }

        private static bool ReferencesItem(JsonNode? node)
        {
            var pending = new Stack<JsonNode?>();
            pending.Push(node);
            while (pending.TryPop(out var current))
            {
                if (current is not JsonObject term) continue;
                var op = term.GetString("op");
                if (op is "key" or "field" or "value") return true;
                if (op == "literal") continue;
                if (op == "member") pending.Push(term["source"]);
                pending.Push(term["right"]);
                pending.Push(term["left"]);
            }
            return false;
        }

        internal static bool IsPredicate(JsonNode? node)
        {
            var pending = new Stack<JsonNode?>();
            pending.Push(node);
            while (pending.TryPop(out var current))
            {
                if (current is not JsonObject term) return false;
                switch (term.GetString("op"))
                {
                    case "and": case "or":
                        pending.Push(term["right"]);
                        goto case "not";
                    case "not":
                        pending.Push(term["left"]);
                        break;
                    case "field": break;
                    case "member":
                        if (!ReferencesItem(term)) return false;
                        break;
                    case "eq": case "ne": case "lt": case "lte": case "gt": case "gte":
                    case "contains": case "startsWith": case "endsWith": case "matchesText":
                        if (!ReferencesItem(term["left"]) && !ReferencesItem(term["right"])) return false;
                        break;
                    default: return false;
                }
            }
            return true;
        }

        internal static string Conjunction(string[] terms, int start, int count)
        {
            if (count == 1) return terms[start];
            var half = count / 2;
            return "(" + Conjunction(terms, start, half) + " AND " + Conjunction(terms, start + half, count - half) + ")";
        }

        internal string Filter(JsonObject plan, string inputOrder, long offset, long? limit)
        {
            var filters = plan.GetArray("where");
            if (filters.Any(node => !IsPredicate(node)))
                throw new ArgumentException("where must contain predicates that depend on the current item.");
            var sql = filters.Count == 0 ? "" : " AND " + Conjunction(filters.Select(PredicateSql).ToArray(), 0, filters.Count) +
                string.Concat(filters.Select(ScalarIndexConstraint));
            var ordering = plan.GetArray("order").Select(term => term is JsonObject order
                ? (order["field"].GetString("op") == "key" ? "item.key" : Expression(order["field"])) + (order.GetString("direction") switch
                { "asc" => " ASC", "desc" => " DESC", _ => throw new ArgumentException("Invalid order.") })
                : throw new ArgumentException("Invalid order."));
            return sql + " ORDER BY " + string.Join(",", ordering.Append(inputOrder)) +
                " LIMIT " + Bind(limit ?? -1) + " OFFSET " + Bind(offset);
        }
    }

    private sealed record SelectionStage(JsonObject Plan, long Offset, long? Limit)
    {
        internal bool HasPredicates => Plan.GetArray("where").Count > 0;
        internal bool HasOrder => Plan.GetArray("order").Count > 0;
    }

    private static List<SelectionStage> SelectionStages(JsonNode? selector, CancellationToken ct)
    {
        static long? ReadRange(JsonNode? node) => node switch
        {
            null => null,
            JsonValue value when value.GetValueKind() == JsonValueKind.Number &&
                long.TryParse(value.ToString(), out var number) && number >= 0 => number,
            _ => throw new ArgumentException("Invalid Library page.")
        };

        SelectionStage ReadStage(JsonNode? value)
        {
            ct.ThrowIfCancellationRequested();
            if (value is not JsonObject stage || stage["where"] is not (null or JsonArray) ||
                stage["order"] is not (null or JsonArray) || stage.ContainsKey("stages") || stage.ContainsKey("previous"))
                throw new ArgumentException("Invalid Selection stage.");
            return new(stage, ReadRange(stage["offset"]) ?? 0, ReadRange(stage["limit"]));
        }

        if (selector is null) return [ReadStage(new JsonObject())];
        if (selector is not JsonObject plan) throw new ArgumentException("Invalid Selector plan.");
        if (!plan.TryGetPropertyValue("stages", out var items)) return [ReadStage(plan)];
        if (items is not JsonArray { Count: > 0 } stages || plan.Count != 1)
            throw new ArgumentException("Expected a Selection plan with at least one stage.");
        return stages.Select(ReadStage).ToList();
    }

    private static string VisibleInput(QueryExpressions query, IEnumerable<(string Original, string Value, string Key)> source,
        CancellationToken ct)
    {
        var rows = new JsonArray();
        foreach (var row in source)
        {
            ct.ThrowIfCancellationRequested();
            rows.AddNode(new JsonArray(JsonValue.Create(row.Original), JsonValue.Create(row.Value), JsonValue.Create(row.Key)));
        }
        // The ordinal in the preceding result is the tie-breaker for the next stage.
        return "WITH visible AS (SELECT key AS ordinal,json_extract(value,'$[0]') AS original," +
            "json_extract(value,'$[1]') AS value,json_extract(value,'$[2]') AS key FROM json_each(" +
            query.Bind(JsonValues.Serialize(rows)) + ")) ";
    }

    private static IEnumerable<(string Original, string Value, string Key)> VisibleRows(List<Dictionary<string, string>> rows) =>
        rows.Select(row => (row["original"], row["value"], row["key"]));

    private List<Dictionary<string, string>> Matches(string store, List<SelectionStage> stages, CancellationToken ct)
    {
        Require(store);
        RequireInlineKeyReadable(store);
        const string columns = "SELECT item.original,item.value,item.key";
        const string visibleSource = columns + " FROM visible AS item WHERE 1";
        var physical = session is null && PolicyStore(store)?.HidesFields(policyRole!) != true &&
            !RequiresDeclaredRowProjection(StoreOptions(store));
        var query = new QueryExpressions(db, ct, physical ? store : null);
        var first = stages[0];
        // Restrict point lookup to the initial stage. Pushing a later key
        // predicate into an earlier page can admit a record outside that page.
        var exact = first.Plan.GetArray("where").FirstOrDefault(term => term is JsonObject predicate &&
            predicate.GetString("op") == "eq" && predicate["left"].GetString("op") == "key" &&
            predicate["right"].GetString("op") == "literal")?["right"]?["value"];
        string sql;
        string inputOrder;
        if (physical)
        {
            sql = columns + " FROM records AS item WHERE item.store=" + query.Bind(store);
            inputOrder = "item.key";
        }
        else
        {
            // Host-managed views can hide fields or supply virtual values. Never
            // predicate, order or compute from a field outside the caller's view.
            IEnumerable<JsonObject> rows = exact is null ? AllRows(store, ct) :
                Scan(store, new() { ["only"] = exact.DeepClone(), ["limit"] = 1 }, ct: ct).OfType<JsonObject>();
            sql = VisibleInput(query, rows.Select(row => (JsonValues.Serialize(row["primaryKey"]),
                JsonValues.Serialize(row["value"]), Key(row["primaryKey"]))), ct) + visibleSource;
            inputOrder = "item.ordinal";
        }
        var selected = db.Query(ct, sql + query.Filter(first.Plan, inputOrder, first.Offset, first.Limit), query.Parameters.ToArray());
        for (var i = 1; i < stages.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var stage = stages[i];
            if (!stage.HasPredicates && !stage.HasOrder)
            {
                var offset = (int)Math.Min(selected.Count, stage.Offset);
                var length = (int)Math.Min(selected.Count - offset, stage.Limit ?? selected.Count);
                selected.RemoveRange(offset + length, selected.Count - offset - length);
                selected.RemoveRange(0, offset);
                continue;
            }
            query = new QueryExpressions(db, ct);
            sql = VisibleInput(query, VisibleRows(selected), ct) + visibleSource;
            selected = db.Query(ct, sql + query.Filter(stage.Plan, "item.ordinal", stage.Offset, stage.Limit), query.Parameters.ToArray());
        }
        return selected;
    }

    internal JsonArray ReadSelection(JsonObject args, CancellationToken ct)
    {
        var selected = Matches(args.GetString("store"), SelectionStages(args["selector"], ct), ct);
        if (args.TryGetPropertyValue("projection", out var projection))
        {
            if (projection is not JsonObject fields) throw new ArgumentException("Invalid Selection projection.");
            return ProjectSelection(selected, fields, ct);
        }
        var result = new JsonArray();
        foreach (var row in selected)
        {
            ct.ThrowIfCancellationRequested();
            result.AddNode(JsonNode.Parse(row["value"]));
        }
        return result;
    }

    private JsonArray ProjectSelection(List<Dictionary<string, string>> selected, JsonObject fields, CancellationToken ct)
    {
        var result = new JsonArray();
        if (fields.Count == 0)
        {
            foreach (var _ in selected)
            {
                ct.ThrowIfCancellationRequested();
                result.AddNode(new JsonObject());
            }
            return result;
        }
        var query = new QueryExpressions(db, ct);
        var columns = new List<(string Name, string Alias, string Sql)>();
        foreach (var (name, expression) in fields)
        {
            ct.ThrowIfCancellationRequested();
            var alias = "p" + columns.Count;
            columns.Add((QueryExpressions.CheckFieldName(name), alias, query.JsonExpression(expression) + " AS " + alias));
        }
        var sql = VisibleInput(query, VisibleRows(selected), ct) + "SELECT " + string.Join(",", columns.Select(column => column.Sql)) +
            " FROM visible AS item ORDER BY item.ordinal";
        foreach (var row in db.Query(ct, sql, query.Parameters.ToArray()))
        {
            ct.ThrowIfCancellationRequested();
            var item = new JsonObject();
            foreach (var (name, alias, _) in columns)
                item[name] = row[alias].Length == 0 ? null : JsonNode.Parse(row[alias]);
            result.AddNode(item);
        }
        return result;
    }

    internal int ApplySelection(JsonObject args, CancellationToken ct, Action<string, JsonObject>? authorize)
    {
        var store = args.GetString("store");
        Require(store, write: true);
        var steps = args.GetArray("steps");
        if (steps.Count == 0) throw new ArgumentException("Expected a Transform with at least one step.");
        var op = steps[0].GetString("op");
        void Check(string method, JsonNode? key, JsonNode? value)
        {
            if (authorize is null) return;
            var validated = args.DeepClone().AsObject();
            validated["key"] = key?.DeepClone();
            validated["value"] = value?.DeepClone();
            authorize(method, validated);
        }
        if (op == "insert" && steps.Count == 1)
        {
            if (args["selector"] is not null) throw new ArgumentException("Insert directly into a table.");
            var step = steps[0]!;
            Check("add", step["key"], step["value"]);
            Put(store, step["key"], step["value"], add: true, ct: ct);
            return 1;
        }
        if (op == "delete" ? steps.Count != 1 : steps.Any(step => step.GetString("op") != "set"))
            throw new ArgumentException("Invalid Transform.");
        var stages = SelectionStages(args["selector"], ct);
        var all = args.ContainsKey("all") && args.RequireBoolean("all");
        var filtered = stages.Any(stage => stage.HasPredicates);
        if (!all && !filtered)
            throw new ArgumentException("A write requires where or all: true.");
        if (op == "delete" && !filtered)
        {
            authorize?.Invoke("clear", args);
            if (policy is not null && !RequirePolicyAccess(store, true).AllowClear)
                throw new UnauthorizedAccessException("Delete records individually.");
            RequireDeclaredTableOperation(store, StoreOptions(store), "removeAll", null, null, null, ct);
        }
        var keyPath = StoreOptions(store).GetString("keyPath");
        var records = Matches(store, stages, ct);
        foreach (var row in records)
        {
            ct.ThrowIfCancellationRequested();
            var key = JsonNode.Parse(row["original"])!;
            if (op == "delete")
            {
                Check("delete", key, null);
                Delete(store, key, ct);
                continue;
            }
            var value = JsonNode.Parse(row["value"]);
            foreach (var step in steps)
            {
                ct.ThrowIfCancellationRequested();
                var field = step.GetObject("field");
                var expression = step.GetObject("value");
                var replacement = Evaluate(expression, value, key, ct);
                if (field.GetString("op") == "value") value = replacement;
                else if (field.GetString("op") == "field" && value is JsonObject obj)
                    obj[QueryExpressions.FieldName(field)] = replacement;
                else throw new ArgumentException("Expected a writable field.");
            }
            if (keyPath.Length > 0) RequireInlineKey(value, keyPath, key);
            Check("put", key, value);
            Put(store, keyPath.Length == 0 ? key : null, value, ct: ct);
        }
        return records.Count;
    }

    private JsonNode? Evaluate(JsonObject expression, JsonNode? value, JsonNode key, CancellationToken ct)
    {
        var op = expression.GetString("op");
        switch (op)
        {
            case "literal" when expression.ContainsKey("value"): return expression["value"]?.DeepClone();
            case "key": return key.DeepClone();
            case "value": return value?.DeepClone();
            case "field": return (value as JsonObject)?[QueryExpressions.FieldName(expression)]?.DeepClone();
        }
        var query = new QueryExpressions(db, ct);
        var sql = "WITH item(value,original,key) AS (VALUES(" + query.Bind(JsonValues.Serialize(value)) +
            "," + query.Bind(JsonValues.Serialize(key)) + "," + query.Bind(Key(key)) + ")) SELECT " +
            query.JsonExpression(expression) + " AS result FROM item";
        var result = db.Query(ct, sql, query.Parameters.ToArray()).Single()["result"];
        return result.Length == 0 ? null : JsonNode.Parse(result);
    }
}
