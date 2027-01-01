using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace MiniRP.Core;

internal sealed partial class LibraryDb
{
    private static JsonNode? Field(JsonNode? record, string path)
    {
        foreach (var field in path.Split('.')) record = (record as JsonObject)?[field];
        return record;
    }

    // A logical edit must still address the scanned row, including array-valued inline keys.
    internal static void RequireInlineKey(JsonNode? value, string keyPath, JsonNode primaryKey)
    {
        if (!JsonNode.DeepEquals(Field(value, keyPath), primaryKey))
            throw new UnauthorizedAccessException("Cannot edit an inline primary key.");
    }

    private static string Key(JsonNode? key)
    {
        if (key is JsonArray array) return "A" + string.Concat(array.Select(item => Key(item) + "!"));
        if (key is JsonObject address && address["type"] is JsonValue discriminator &&
            discriminator.TryGetValue<string>(out var kind) && SkillUrlValue.IsKind(kind))
        {
            var href = SkillUrlValue.Read(address, kind);
            return "U" + Convert.ToHexString(Encoding.BigEndianUnicode.GetBytes(kind + "\0" + href));
        }
        if (key?.GetValueKind() == JsonValueKind.String)
            return "S" + Convert.ToHexString(Encoding.BigEndianUnicode.GetBytes(key.GetValue<string>()));
        if (key?.GetValueKind() == JsonValueKind.Number && double.TryParse(key.ToString(),
            System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var number) && double.IsFinite(number))
        {
            var bits = BitConverter.DoubleToUInt64Bits(number == 0 ? 0 : number);
            return "0" + (number < 0 ? ~bits : bits ^ (1UL << 63)).ToString("X16");
        }
        throw new ArgumentException("A key must be a finite number, string, URL object or array of keys.");
    }

    internal JsonNode? Get(string store, JsonNode key)
    {
        Require(store);
        RequireInlineKeyReadable(store);
        var original = ReadStored(store, Key(key), key, out var exists);
        return exists && TryProjectDeclaredRow(store, StoreOptions(store), key, original, out var value) ? value : null;
    }

    internal JsonNode Put(string store, JsonNode? key, JsonNode? value, bool add = false, CancellationToken ct = default)
    {
        Require(store, true);
        var metadata = db.Query("SELECT options,next_key FROM stores WHERE name=?", store).SingleOrDefault()
            ?? throw new ArgumentException("Missing object store.");
        var options = JsonValues.ParseObject(metadata["options"]);
        var path = options.GetString("keyPath");
        var generated = long.Parse(metadata["next_key"]);
        var storePolicy = policy is null ? null : RequirePolicyAccess(store, write: true);
        if (storePolicy is not null)
        {
            value = value?.DeepClone();
            if (path.Length > 0) RequireKeyPathReadable(store, path);
        }
        if (path.Length > 0)
        {
            if (key is not null) throw new ArgumentException("Inline keys come from the stored value.");
            key = Field(value, path);
        }
        long? nextKey = null;
        var generatedInlineKey = false;
        if (options.GetBoolean("autoIncrement"))
        {
            if (key is null)
            {
                key = JsonValue.Create(generated);
                if (path.Length > 0)
                {
                    if (path.Contains('.') || value is not JsonObject) throw new ArgumentException("Expected a simple key path.");
                    value = value.DeepClone();
                    value[path] = generated;
                    generatedInlineKey = true;
                }
            }
            if (key!.GetValueKind() == JsonValueKind.Number && long.TryParse(key.ToString(), out var n) && n >= generated)
                nextKey = checked(n + 1);
        }
        RequirePolicyKey(storePolicy, key);
        var ordered = Key(key);
        var exists = false;
        var hasRules = !trusted && (options.ContainsKey("access") || FieldsHaveRules(options));
        var existing = !add && (storePolicy is not null || hasRules) ? ReadStored(store, ordered, key, out exists) : null;
        if (storePolicy is not null)
        {
            var generatedField = generatedInlineKey && path.Length > 0 ? TopField(path) : null;
            value = ApplyPolicyWrite(storePolicy, store, value, existing, add, generatedField, key);
        }
        if (hasRules) value = RequireDeclaredWrite(store, options, exists ? "update" : "insert", key!, existing, value?.DeepClone(), ct);
        ValidateFields(options, value, allowMissing: transaction is Transaction.Schema);
        var encoded = JsonValues.Serialize(value);
        ExecuteAtomically(() =>
        {
            if (nextKey is { } next) db.Execute("UPDATE stores SET next_key=? WHERE name=?", next, store);
            if (!add) RemoveRecord(store, ordered);
            db.Execute("INSERT INTO records(store,key,original,value) VALUES(?,?,?,?)", store, ordered, JsonValues.Serialize(key), encoded);
            if (!options.GetBoolean("skipFullText")) IndexText(store, ordered, value);
            foreach (var index in db.Query("SELECT name,options FROM indexes WHERE store=?", store))
                Index(store, ordered, value, index["name"], JsonValues.ParseObject(index["options"]));
            session?.Track(store, key, value, add, deleting: false);
        });
        return key!.DeepClone();
    }

    private void IndexText(string store, string ordered, JsonNode? value)
    {
        var body = new StringBuilder();
        Text(value, body);
        if (body.Length > 0)
            db.Execute("INSERT INTO fulltext(rowid,body) SELECT id,? FROM records WHERE store=? AND key=?", Fold(body.ToString()), store, ordered);
    }

    internal void Delete(string store, JsonNode key, CancellationToken ct = default)
    {
        Require(store, true);
        RequireInlineKeyReadable(store);
        var storePolicy = policy is null ? null : RequirePolicyAccess(store, write: true);
        RequirePolicyKey(storePolicy, key);
        var ordered = Key(key);
        var options = StoreOptions(store);
        if (storePolicy is not null || !trusted && options.ContainsKey("access"))
        {
            var existing = ReadStored(store, ordered, key, out var exists);
            if (exists)
            {
                if (storePolicy is not null) RequireDeletable(storePolicy, existing);
                RequireDeclaredTableOperation(store, options, "remove", key, existing, null, ct);
            }
        }
        ExecuteAtomically(() =>
        {
            RemoveRecord(store, ordered);
            session?.Track(store, key, null, add: false, deleting: true);
        });
    }

    private void RemoveRecord(string store, string encoded)
    {
        db.Execute("DELETE FROM fulltext WHERE rowid IN (SELECT id FROM records WHERE store=? AND key=?)", store, encoded);
        db.Execute("DELETE FROM terms WHERE store=? AND key=?", store, encoded);
        db.Execute("DELETE FROM records WHERE store=? AND key=?", store, encoded);
    }

    private static string Fold(string s) => s.Normalize(NormalizationForm.FormKC).ToLowerInvariant();
    private static void Text(JsonNode? node, StringBuilder buffer)
    {
        switch (node)
        {
            case JsonObject obj when obj.ContainsKey("$minirpBinary"): break;
            case JsonObject obj:
                foreach (var pair in obj) Text(pair.Value, buffer);
                break;
            case JsonArray items:
                foreach (var item in items) Text(item, buffer);
                break;
            case JsonValue value when value.GetValueKind() == JsonValueKind.String:
                buffer.AppendLine(value.GetValue<string>());
                break;
        }
    }
}
