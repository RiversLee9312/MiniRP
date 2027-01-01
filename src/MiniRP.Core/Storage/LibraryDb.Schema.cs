using System.Text.Json.Nodes;
using System.Text.Json;

namespace MiniRP.Core;

internal sealed partial class LibraryDb
{
    // Schema changes run under the same write transaction as the caller's data migration.
    internal JsonObject EditSchema(JsonObject request, CancellationToken ct)
    {
        if (request["edits"] is JsonArray edits)
        {
            if (!InvocationUpgrading || transaction is not Transaction.Schema { Original: not null })
                throw new UnauthorizedAccessException("Open Library.upgrade to edit the schema.");
            foreach (var edit in edits)
            {
                ct.ThrowIfCancellationRequested();
                if (edit is not JsonObject change) throw new ArgumentException("Expected a Library schema edit.");
                if (change.Count == 1 && change.TryGetPropertyValue("access", out var access))
                {
                    var rules = ValidateLibraryAccess(access);
                    if (!JsonNode.DeepEquals(ReadLibraryAccess(), rules)) WriteLibraryAccess(rules);
                }
                else if (change["table"] is JsonValue table && table.TryGetValue<string>(out var name) &&
                    (change.Count == 1 || change.Count == 2 && change.ContainsKey("definition")))
                {
                    ValidateTableName(name);
                    if (change.TryGetPropertyValue("definition", out var definition))
                        EditTable(name, definition, true, ct);
                    else if (HasStore(name)) DeleteStore(name);
                }
                else throw new ArgumentException("Expected a Library table or access edit.");
            }
            return new();
        }

        var schema = request.GetObject("schema");
        var initial = request.RequireBoolean("init");
        if (Invocation is not null && (!initial || InvocationUpgrading))
            throw new UnauthorizedAccessException("Use Library.init to initialize the Library.");
        if (initial != (Version == 0)) throw new InvalidOperationException(initial
            ? "This Library has already been initialized." : "Use Library.init on a new Library.");
        if (initial && db.Query(ct, "SELECT 1 WHERE EXISTS (SELECT 1 FROM stores) OR EXISTS (SELECT 1 FROM records) OR EXISTS (SELECT 1 FROM indexes)").Count != 0)
            throw new InvalidOperationException("Library.init requires an empty Library.");
        if (schema["version"] is not JsonValue versionValue || !versionValue.TryGetValue<int>(out var version) ||
            schema["tables"] is not JsonObject tables || schema.Any(p => p.Key is not ("version" or "tables" or "access")) || version <= Version)
            throw new ArgumentException("Supply a new version and the complete table schema.");
        var libraryAccess = Invocation is not null || schema.ContainsKey("access") ? ValidateLibraryAccess(schema["access"]) : null;
        Upgrade(version);
        var existing = StoredSchemaDefinition().GetObject("tables");
        foreach (var (name, _) in existing)
            if (!tables.ContainsKey(name)) DeleteStore(name);
        foreach (var (name, node) in tables)
        {
            ct.ThrowIfCancellationRequested();
            ValidateTableName(name);
            EditTable(name, node, Invocation is not null, ct);
        }
        if (libraryAccess is not null) WriteLibraryAccess(libraryAccess);
        return Schema();
    }

    private JsonObject StoredSchemaDefinition()
    {
        var tables = new JsonObject();
        foreach (var row in db.Query("SELECT name,options FROM stores ORDER BY name"))
        {
            var options = JsonValues.ParseObject(row["options"]);
            options["indexes"] = new JsonObject();
            tables[row["name"]] = options;
        }
        foreach (var row in db.Query("SELECT store,name,options FROM indexes ORDER BY store,name"))
        {
            if (tables[row["store"]]?["indexes"] is not JsonObject indexes)
                throw new InvalidDataException("An index refers to a missing Library table.");
            indexes[row["name"]] = JsonNode.Parse(row["options"]);
        }
        return new() { ["tables"] = tables, ["access"] = ReadLibraryAccess().DeepClone() };
    }

    private static void ValidateTableName(string name)
    {
        if (name is "" or "__proto__" or "prototype" or "constructor" || name.Length > 200 || name.Any(char.IsControl))
            throw new ArgumentException("Invalid Library table name.");
    }

    private void EditTable(string name, JsonNode? node, bool complete, CancellationToken ct)
    {
        if (node is not JsonObject table || table.Any(p => p.Key is not ("fields" or "primaryKey" or "indexes" or "access")) ||
            (complete || table.ContainsKey("fields")) && table["fields"] is not JsonObject ||
            (complete || table.ContainsKey("indexes")) && table["indexes"] is not JsonObject)
            throw new ArgumentException("Invalid table declaration for " + name);
        var key = "";
        if (table.TryGetPropertyValue("primaryKey", out var keyValue) &&
            (keyValue is not JsonValue primaryKey || !primaryKey.TryGetValue(out key) || key.Length == 0))
            throw new ArgumentException("The primary key must name a declared field.");
        var fields = table.GetObject("fields").DeepClone().AsObject();
        var row = db.Query("SELECT options FROM stores WHERE name=?", name).SingleOrDefault();
        var previous = row is null ? null : JsonValues.ParseObject(row["options"]);
        var canKeepUntypedKey = fields.Count == 0 && (!complete || previous.GetString("keyPath") == key &&
            previous.GetObject("fields").Count == 0);
        if (key.Length > 0 && !fields.ContainsKey(key) && !canKeepUntypedKey)
            throw new ArgumentException("The primary key must name a declared field.");
        var indexes = new JsonObject();
        foreach (var (index, declaration) in table.GetObject("indexes"))
            indexes[index] = NormalizeIndex(name, index, declaration, fields, complete);
        foreach (var (field, value) in fields)
        {
            if (value is not JsonObject spec || field.Length == 0 || field.Contains('.') ||
                spec.Any(p => p.Key is not ("type" or "optional" or "unique" or "access" or "constraints")) ||
                spec.GetString("type") is not ("string" or "number" or "boolean" or "integer" or "object" or "array" or "json"))
                throw new ArgumentException("Invalid field " + field);
            QueryExpressions.FieldName(new JsonObject { ["name"] = field });
            var unique = (complete || spec.ContainsKey("unique")) && spec.RequireBoolean("unique");
            var optional = (complete || spec.ContainsKey("optional")) && spec.RequireBoolean("optional");
            if (field == key && (optional || spec.ContainsKey("unique") && !unique))
                throw new ArgumentException("The primary key is required and always unique.");
            spec["unique"] = field == key || unique;
            if (complete || spec.ContainsKey("access")) ValidateFieldAccess(spec["access"]);
            if (complete && !spec.ContainsKey("constraints"))
                throw new ArgumentException("Specify field constraints or null for " + field);
            ValidateFieldConstraints(spec["constraints"]);
            if (unique && field != key)
            {
                var generatedName = "unique:" + field;
                var definition = new JsonObject { ["keyPath"] = field, ["unique"] = true };
                if (indexes.TryGetPropertyValue(generatedName, out var declared) && !JsonNode.DeepEquals(definition, declared))
                    throw new ArgumentException("Index conflicts with the unique field " + field);
                indexes[generatedName] = definition;
            }
        }
        var options = previous?.DeepClone().AsObject() ?? new JsonObject();
        options["fields"] = fields;
        if (complete || table.ContainsKey("access")) options["access"] = ValidateTableAccess(table["access"]).DeepClone();
        if (previous is null)
        {
            if (key.Length > 0) options.Add("keyPath", key);
            else options.Add("autoIncrement", true);
        }
        var previousIndexes = new JsonObject();
        foreach (var index in db.Query("SELECT name,options FROM indexes WHERE store=?", name))
            previousIndexes[index["name"]] = JsonNode.Parse(index["options"]);
        if (previous is not null)
        {
            if (previous.GetString("keyPath") != key)
                throw new ArgumentException("Migrate records to a new table to change their primary key.");
            foreach (var (index, declaration) in previousIndexes)
            {
                ct.ThrowIfCancellationRequested();
                if (!JsonNode.DeepEquals(declaration, indexes[index])) DeleteIndex(name, index);
            }
            if (!JsonNode.DeepEquals(previous, options))
                db.Execute("UPDATE stores SET options=? WHERE name=?", JsonValues.Serialize(options), name);
        }
        else CreateStore(name, options);
        foreach (var (index, declaration) in indexes)
        {
            ct.ThrowIfCancellationRequested();
            if (!JsonNode.DeepEquals(declaration, previousIndexes[index]))
                CreateIndex(name, index, declaration!.AsObject(), ct);
        }
    }

    private static JsonObject NormalizeIndex(string table, string index, JsonNode? declaration, JsonObject fields, bool complete)
    {
        if (string.IsNullOrWhiteSpace(index) || index.Length > 200 || declaration is not JsonObject spec ||
            spec["keyPath"] is not JsonValue path || !path.TryGetValue<string>(out var keyPath) ||
            keyPath.Split('.').Any(string.IsNullOrWhiteSpace) ||
            spec.Any(pair => pair.Key is not ("kind" or "keyPath" or "unique" or "multiEntry" or "dimensions")))
            throw new ArgumentException("Invalid index on " + table);
        var field = keyPath.Split('.', 2)[0];
        if (fields.Count > 0 && !fields.ContainsKey(field))
            throw new ArgumentException("Invalid index field " + field + " on " + table);

        var kind = spec.GetString("kind");
        var vector = spec.ContainsKey("dimensions");
        if ((complete || spec.ContainsKey("kind")) && kind != (vector ? "vector" : "key"))
            throw new ArgumentException("Choose a key or vector index.");
        var unique = (complete && !vector || spec.ContainsKey("unique")) && spec.RequireBoolean("unique");
        var multiEntry = (complete && !vector || spec.ContainsKey("multiEntry")) && spec.RequireBoolean("multiEntry");
        var result = new JsonObject { ["keyPath"] = keyPath };
        if (vector)
        {
            if (spec["dimensions"] is not JsonValue size || size.GetValueKind() != JsonValueKind.Number ||
                !size.TryGetValue<int>(out var dimensions) || dimensions is < 1 or > 65536 || unique || multiEntry ||
                complete && (spec.ContainsKey("unique") || spec.ContainsKey("multiEntry")))
                throw new ArgumentException("A vector index needs 1–65536 dimensions and cannot be unique or multi-entry.");
            result["dimensions"] = dimensions;
        }
        else
        {
            if (unique) result["unique"] = true;
            if (multiEntry) result["multiEntry"] = true;
        }
        return result;
    }

    private void ValidateTables(CancellationToken ct)
    {
        Host(() =>
        {
            foreach (var row in db.Query(ct, "SELECT name,options FROM stores WHERE json_type(options,'$.fields')='object'"))
            {
                var options = JsonValues.ParseObject(row["options"]);
                if (options.GetObject("fields").Count == 0) continue;
                foreach (var record in AllRows(row["name"], ct))
                {
                    ct.ThrowIfCancellationRequested();
                    ValidateFields(options, record["value"], false);
                }
            }
        });
    }

    private void ValidateFields(JsonObject options, JsonNode? value, bool allowMissing)
    {
        if (options["fields"] is not JsonObject { Count: > 0 } fields) return;
        if (value is not JsonObject data || data.Any(p => !fields.ContainsKey(p.Key)))
            throw new ArgumentException("Record fields do not match the Library schema.");
        foreach (var (name, field) in fields)
        {
            if (!data.TryGetPropertyValue(name, out var item))
            {
                if (!allowMissing && !field.GetBoolean("optional")) throw new ArgumentException("Missing field " + name);
                continue;
            }
            var type = field.GetString("type");
            if (type != "json" && !ToolArguments.Matches(item, type)) throw new ArgumentException("Invalid field " + name + ", expected " + type);
            if (field?["constraints"] is { } constraints) CheckFieldConstraints(constraints, item);
        }
    }
}
