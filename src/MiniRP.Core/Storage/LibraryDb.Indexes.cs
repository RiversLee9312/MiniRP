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
    }

    internal void DeleteIndex(string store, string name)
    {
        Require(store, true, true);
        db.Execute("DELETE FROM terms WHERE store=? AND name=?", store, name);
        db.Execute("DELETE FROM indexes WHERE store=? AND name=?", store, name);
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
            rows.Insert(0, new JsonObject { ["key"] = JsonNode.Parse(row["original"]), ["value"] = JsonNode.Parse(row["value"]), ["score"] = score });
        }
        return rows;
    }

    private JsonObject IndexOptions(string store, string index)
    {
        var row = db.Query("SELECT options FROM indexes WHERE store=? AND name=?", store, index).SingleOrDefault()
            ?? throw new ArgumentException("Unknown index.");
        return JsonValues.ParseObject(row["options"]);
    }

    internal JsonArray Scan(string store, JsonObject options, bool count = false)
    {
        Require(store);
        var index = options.GetString("index");
        var indexed = index.Length > 0;
        var query = Fold(options.GetString("query"));
        var term = indexed ? "t.term" : "r.key";
        var key = indexed ? "t.original" : "r.original";
        var direction = options.GetString("direction") == "prev" ? " DESC" : " ASC";
        var sql = count ? "SELECT count(*) AS total" : $"SELECT {key} AS term,r.original,r.value";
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
            if (options[bound] is not { } b) continue;
            var op = bound == "only" ? "=" : (bound == "lower" ? ">" : "<") + (options.GetBoolean(bound + "Open") ? "" : "=");
            sql += $" AND {term}{op}?";
            parameters.Add(Key(b));
        }
        if (count) return new JsonArray(JsonValue.Create(long.Parse(db.Query(sql, parameters.ToArray()).Single()["total"])));
        sql += $" ORDER BY {term}{direction},r.key{direction} LIMIT ? OFFSET ?";
        parameters.Add(Math.Clamp(options.GetInt32("limit", 100), 1, 1000));
        parameters.Add(Math.Max(0, options.GetInt32("offset")));
        var result = new JsonArray();
        foreach (var row in db.Query(sql, parameters.ToArray()))
            result.AddNode(new JsonObject { ["key"] = JsonNode.Parse(row["term"]), ["primaryKey"] = JsonNode.Parse(row["original"]),
                ["value"] = JsonNode.Parse(row["value"]) });
        return result;
    }
}
