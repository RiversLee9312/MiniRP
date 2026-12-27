using System.Numerics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json.Nodes;

namespace MiniRP.Core;

internal sealed partial class LibraryDb
{
    internal void CreateIndex(string store, string name, JsonObject options)
    {
        Require(store, true, true);
        if (!HasStore(store) || name.Length is 0 or > 200 || options.GetString("keyPath").Length == 0)
            throw new ArgumentException("Expected an object store, index name and key path.");
        if (options.ContainsKey("dimensions") && options.GetInt32("dimensions") is < 1 or > 65536)
            throw new ArgumentException("Invalid vector dimensions.");
        ExecuteAtomically(() =>
        {
            // Index b-trees spill medium-sized vectors to an overflow page per row.
            // Switch to a table b-tree only when adding a vector index. This runs
            // in the same versionchange transaction as the index and its backfill.
            if (options.ContainsKey("dimensions") &&
                db.Query("SELECT 1 FROM pragma_table_list WHERE schema='main' AND name='terms' AND wr=1").Count != 0)
            {
                db.Execute("ALTER TABLE terms RENAME TO old_terms");
                db.Execute(TermsSchema);
                db.Execute("INSERT INTO terms SELECT store,name,term,key,original FROM old_terms");
                db.Execute("DROP TABLE old_terms");
                db.Execute(TermsByRecord);
            }
            db.Execute("INSERT INTO indexes VALUES(?,?,?)", store, name, JsonValues.Serialize(options));
            foreach (var row in db.Query("SELECT key,value FROM records WHERE store=?", store))
                Index(store, row["key"], JsonNode.Parse(row["value"]), name, options);
        });
    }

    internal void DeleteIndex(string store, string name)
    {
        Require(store, true, true);
        ExecuteAtomically(() =>
        {
            db.Execute("DELETE FROM terms WHERE store=? AND name=?", store, name);
            db.Execute("DELETE FROM indexes WHERE store=? AND name=?", store, name);
        });
    }

    private void Index(string store, string key, JsonNode? value, string name, JsonObject options)
    {
        var indexed = Field(value, options.GetString("keyPath"));
        if (indexed is null) return;
        if (options.GetInt32("dimensions") is > 0 and var dimensions)
        {
            var vector = NormalizeVector(indexed, dimensions);
            db.Execute("INSERT INTO terms VALUES(?,?,?,?,?)", store, name, "", key, vector);
            return;
        }
        IEnumerable<JsonNode?> items = options.GetBoolean("multiEntry") && indexed is JsonArray list ? list : new[] { indexed };
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in items)
        {
            var term = Key(item);
            if (!seen.Add(term)) continue;
            if (options.GetBoolean("unique") && db.Query(
                "SELECT 1 FROM terms WHERE store=? AND name=? AND term=? LIMIT 1", store, name, term).Count > 0)
                throw new InvalidOperationException("Duplicate unique index key.");
            db.Execute("INSERT INTO terms VALUES(?,?,?,?,?)", store, name, term, key, JsonValues.Serialize(item));
        }
    }

    private static float[] NormalizeVector(JsonNode? input, int dimensions)
    {
        if (input is not JsonArray values || values.Count != dimensions) throw new ArgumentException("Vector size mismatch.");
        var vector = new float[dimensions];
        double norm = 0;
        for (var i = 0; i < dimensions; i++)
        {
            if (values[i] is not JsonValue value || value.GetValueKind() != System.Text.Json.JsonValueKind.Number ||
                !(value.TryGetValue<float>(out var f) || float.TryParse(value.ToString(), System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture, out f)) || !float.IsFinite(f))
                throw new ArgumentException("Invalid vector component.");
            norm += (double)f * f;
            vector[i] = f;
        }
        if (norm == 0) throw new ArgumentException("A zero vector has no cosine similarity.");
        var scale = 1 / Math.Sqrt(norm);
        for (var i = 0; i < dimensions; i++) vector[i] = (float)(vector[i] * scale);
        return vector;
    }

    private static double Dot(ReadOnlySpan<float> a, ReadOnlySpan<float> b)
    {
        var i = 0;
        double score = 0;
        if (Vector.IsHardwareAccelerated && a.Length >= Vector<float>.Count)
        {
            var sum = Vector<double>.Zero;
            for (; i <= a.Length - Vector<float>.Count; i += Vector<float>.Count)
            {
                Vector.Widen(new Vector<float>(a[i..]), out var al, out var ah);
                Vector.Widen(new Vector<float>(b[i..]), out var bl, out var bh);
                sum += al * bl + ah * bh;
            }
            score = Vector.Sum(sum);
        }
        for (; i < a.Length; i++) score += (double)a[i] * b[i];
        return score;
    }

    internal JsonArray Nearest(string store, string index, JsonNode? input, int limit, CancellationToken ct)
    {
        Require(store);
        RequireIndexKeyReadable(store, index);
        RequireInlineKeyReadable(store);
        var spec = IndexOptions(store, index);
        var dimensions = spec.GetInt32("dimensions");
        if (dimensions is < 1 or > 65536) throw new ArgumentException("Expected a vector index.");
        var vector = NormalizeVector(input, dimensions);
        var best = new PriorityQueue<string, double>();
        limit = Math.Clamp(limit, 1, 1000);
        db.ScanBinary("SELECT key,original FROM terms WHERE store=? AND name=? AND term='' ORDER BY key",
            (key, bytes, binary) =>
            {
                // Existing Libraries may contain base64 text alongside newly indexed BLOBs.
                if (!binary) bytes = Convert.FromBase64String(Encoding.UTF8.GetString(bytes));
                if (bytes.Length != dimensions * sizeof(float)) throw new InvalidDataException("Damaged vector index.");
                var score = Dot(vector, MemoryMarshal.Cast<byte, float>(bytes));
                if (!double.IsFinite(score)) throw new InvalidDataException("Invalid vector score.");
                if (best.Count == limit && best.TryPeek(out _, out var minimum) && score <= minimum) return;
                best.Enqueue(Encoding.UTF8.GetString(key), score);
                if (best.Count > limit) best.Dequeue();
            }, ct, store, index);
        var rows = new JsonArray();
        while (best.TryDequeue(out var key, out var score))
        {
            ct.ThrowIfCancellationRequested();
            var row = db.Query("SELECT original,value FROM records WHERE store=? AND key=?", store, key).Single();
            rows.Insert(0, new JsonObject { ["key"] = JsonNode.Parse(row["original"]),
                ["value"] = MaskValue(store, JsonNode.Parse(row["value"])), ["score"] = score });
        }
        return rows;
    }

    private JsonObject IndexOptions(string store, string index)
    {
        var row = db.Query("SELECT options FROM indexes WHERE store=? AND name=?", store, index).SingleOrDefault()
            ?? throw new ArgumentException("Unknown index.");
        return JsonValues.ParseObject(row["options"]);
    }

    internal JsonArray Scan(string store, JsonObject options, bool count = false, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        Require(store);
        var index = options.GetString("index");
        var indexed = index.Length > 0;
        var query = Fold(options.GetString("query"));
        var keysOnly = options.GetBoolean("keysOnly");
        var term = indexed ? "t.term" : "r.key";
        var key = indexed ? "t.original" : "r.original";
        var direction = options.GetString("direction", "next") switch
        {
            "next" => " ASC",
            "prev" => " DESC",
            _ => throw new ArgumentException("Expected a next or prev cursor.")
        };
        var storePolicy = policy is null ? null : RequirePolicyAccess(store, false);
        if (indexed) RequireIndexKeyReadable(store, index);
        RequireInlineKeyReadable(store);
        if (storePolicy is not null && query.Length > 0 && storePolicy.HidesFields(policyRole!))
            return ScanFiltered(store, options, count, indexed, index, query, direction, keysOnly, ct);
        // The shared JS get/getKey API uses a one-row scan to distinguish missing
        // records from stored null values. Session views can answer that lookup
        // directly, without copying every note or history key into the sort table.
        if (session is not null && !indexed && !keysOnly && options["only"] is { } exact &&
            options.All(pair => pair.Key is "only" or "index" or "direction" or "limit"))
        {
            _ = Key(exact);
            var value = MaskValue(store, session.Read(store, exact));
            if (count) return new JsonArray(JsonValue.Create(value is null ? 0L : 1L));
            if (value is null) return [];
            return new JsonArray(new JsonObject { ["key"] = exact.DeepClone(),
                ["primaryKey"] = exact.DeepClone(), ["value"] = value });
        }
        var sql = count ? "SELECT count(*) AS total" : keysOnly
            ? $"SELECT {key} AS term,r.original"
            : $"SELECT {key} AS term,r.original,r.value";
        sql += " FROM records r";
        var parameters = new List<object?>();
        if (indexed)
        {
            if (IndexOptions(store, index).GetInt32("dimensions") != 0) throw new ArgumentException("Use nearest on a vector index.");
            sql += " JOIN terms t ON t.store=r.store AND t.key=r.key AND t.name=?";
            parameters.Add(index);
        }
        if (query.Length > 0) sql += " JOIN fulltext ON fulltext.rowid=r.id";
        sql += " WHERE r.store=?";
        parameters.Add(store);
        if (query.Length > 0)
        {
            if (query.EnumerateRunes().Count() >= 3)
            {
                sql += " AND fulltext MATCH ?";
                parameters.Add("\"" + query.Replace("\"", "\"\"") + "\"");
            }
            else
            {
                sql += " AND instr(fulltext.body,?)>0";
                parameters.Add(query);
            }
        }
        foreach (var bound in new[] { "only", "lower", "upper" })
        {
            if (!options.TryGetPropertyValue(bound, out var b)) continue;
            var op = bound == "only" ? "=" : (bound == "lower" ? ">" : "<") + (options.GetBoolean(bound + "Open") ? "" : "=");
            sql += $" AND {term}{op}?";
            parameters.Add(Key(b));
        }
        if (options.ContainsKey("afterKey") || options.ContainsKey("afterPrimaryKey"))
        {
            if (count || options["afterKey"] is not { } after || options["afterPrimaryKey"] is not { } primary)
                throw new ArgumentException("A cursor continuation requires both keys.");
            var op = direction == " DESC" ? "<" : ">";
            var encoded = Key(after);
            var record = Key(primary);
            // Match the index (store,name,term,key) directly. Using the equivalent
            // joined r.key makes SQLite sort duplicate terms in a temporary tree.
            if (!indexed || options.ContainsKey("only"))
            {
                if (encoded != (indexed ? Key(options["only"]) : record))
                    throw new ArgumentException("Cursor continuation does not match its range.");
                sql += indexed ? $" AND t.key{op}?" : $" AND r.key{op}?";
                parameters.Add(record);
            }
            else
            {
                sql += $" AND (t.term,t.key){op}(?,?)";
                parameters.Add(encoded);
                parameters.Add(record);
            }
        }
        session?.PrepareScan(store, query.Length != 0,
            id => db.Execute("INSERT INTO records(store,key,original,value) VALUES(?,?,?,'')", store, Key(id), JsonValues.Serialize(JsonValue.Create(id))),
            (id, value) => IndexText(store, Key(id), value), ct);
        if (count) return new JsonArray(JsonValue.Create(long.Parse(db.Query(ct, sql, parameters.ToArray()).Single()["total"])));
        sql += indexed ? $" ORDER BY t.term{direction},t.key{direction} LIMIT ?" : $" ORDER BY r.key{direction} LIMIT ?";
        parameters.Add(Math.Clamp(options.GetInt32("limit", 100), 1, 1000));
        var offset = options.GetInt32("offset");
        if (offset > 0)
        {
            sql += " OFFSET ?";
            parameters.Add(offset);
        }
        var result = new JsonArray();
        foreach (var row in db.Query(ct, sql, parameters.ToArray()))
        {
            ct.ThrowIfCancellationRequested();
            var primaryKey = JsonNode.Parse(row["original"])!;
            var item = new JsonObject { ["key"] = JsonNode.Parse(row["term"]), ["primaryKey"] = primaryKey };
            if (!keysOnly)
                item["value"] = MaskValue(store, session is null ? JsonNode.Parse(row["value"]) : session.Read(store, primaryKey));
            result.AddNode(item);
        }
        return result;
    }

    // Full-text postings mix every string field. Roles that cannot read some
    // field must not query or count matches from hidden text, so search their
    // masked projection in key order instead of joining the shared fulltext table.
    private JsonArray ScanFiltered(string store, JsonObject options, bool count, bool indexed, string index,
        string query, string direction, bool keysOnly, CancellationToken ct)
    {
        var term = indexed ? "t.term" : "r.key";
        var key = indexed ? "t.original" : "r.original";
        var sql = $"SELECT {key} AS term,r.original,r.value";
        sql += " FROM records r";
        var parameters = new List<object?>();
        if (indexed)
        {
            if (IndexOptions(store, index).GetInt32("dimensions") != 0) throw new ArgumentException("Use nearest on a vector index.");
            sql += " JOIN terms t ON t.store=r.store AND t.key=r.key AND t.name=?";
            parameters.Add(index);
        }
        sql += " WHERE r.store=?";
        parameters.Add(store);
        foreach (var bound in new[] { "only", "lower", "upper" })
        {
            if (!options.TryGetPropertyValue(bound, out var b)) continue;
            var op = bound == "only" ? "=" : (bound == "lower" ? ">" : "<") + (options.GetBoolean(bound + "Open") ? "" : "=");
            sql += $" AND {term}{op}?";
            parameters.Add(Key(b));
        }
        if (options.ContainsKey("afterKey") || options.ContainsKey("afterPrimaryKey"))
        {
            if (count || options["afterKey"] is not { } after || options["afterPrimaryKey"] is not { } primary)
                throw new ArgumentException("A cursor continuation requires both keys.");
            var op = direction == " DESC" ? "<" : ">";
            var encoded = Key(after);
            var record = Key(primary);
            if (!indexed || options.ContainsKey("only"))
            {
                if (encoded != (indexed ? Key(options["only"]) : record))
                    throw new ArgumentException("Cursor continuation does not match its range.");
                sql += indexed ? $" AND t.key{op}?" : $" AND r.key{op}?";
                parameters.Add(record);
            }
            else
            {
                sql += $" AND (t.term,t.key){op}(?,?)";
                parameters.Add(encoded);
                parameters.Add(record);
            }
        }
        if (!count)
            sql += indexed ? $" ORDER BY t.term{direction},t.key{direction}" : $" ORDER BY r.key{direction}";
        if (session is not null)
            session.PrepareScan(store, false,
                id => db.Execute("INSERT INTO records(store,key,original,value) VALUES(?,?,?,'')", store, Key(id), JsonValues.Serialize(JsonValue.Create(id))),
                (_, _) => { }, ct);
        var result = new JsonArray();
        long total = 0;
        var offset = count ? 0 : Math.Max(0, options.GetInt32("offset"));
        var limit = Math.Clamp(options.GetInt32("limit", 100), 1, 1000);
        var skipped = 0;
        foreach (var row in db.Query(ct, sql, parameters.ToArray()))
        {
            ct.ThrowIfCancellationRequested();
            var primaryKey = JsonNode.Parse(row["original"])!;
            var value = MaskValue(store, session is not null ? session.Read(store, primaryKey) :
                row["value"] is { Length: > 0 } ? JsonNode.Parse(row["value"]) : null);
            var body = new StringBuilder();
            Text(value, body);
            if (!Fold(body.ToString()).Contains(query, StringComparison.Ordinal)) continue;
            if (count) { total++; continue; }
            if (skipped < offset) { skipped++; continue; }
            var item = new JsonObject { ["key"] = JsonNode.Parse(row["term"]), ["primaryKey"] = primaryKey };
            if (!keysOnly) item["value"] = value;
            result.AddNode(item);
            if (result.Count >= limit) break;
        }
        return count ? new JsonArray(JsonValue.Create(total)) : result;
    }
}
