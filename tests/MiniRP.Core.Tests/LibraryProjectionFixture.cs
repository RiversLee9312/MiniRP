using System.Text.Json.Nodes;

namespace MiniRP.Core.Tests;

// Simulate a versioned owner around an isolated SQLite database. The tests
// inspect the published bytes independently of the bridge's live connection.
internal static class LibraryProjectionFixture
{
    internal static void EditKnowledge(PresetKnowledge knowledge, Action<LibraryDb> edit)
    {
        using var db = knowledge.OpenLibrary(true);
        db.Begin(["entries"], "readwrite");
        edit(db);
        db.Commit();
    }

    internal static AgentLibraryBridge.Resource Open(Func<byte[]> read, Action<byte[]>? publish, Action<bool>? authorize = null)
    {
        var snapshot = read().ToArray();
        if (publish is null) return new(snapshot, Authorize: authorize);

        Task Apply(LibraryDb db, bool dryRun, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            authorize?.Invoke(true);
            if (!snapshot.AsSpan().SequenceEqual(read())) throw new IOException("Changed library.");
            if (!dryRun)
            {
                var next = db.Image();
                publish(next);
                snapshot = next.ToArray();
            }
            return Task.CompletedTask;
        }

        return new([], Authorize: authorize, DirectWrite: true, Connect: () => snapshot.Length == 0
            ? new LibraryDb(":memory:", true) : LibraryDb.EditImage(snapshot), PublishProjection: Apply);
    }

    // Produce the same data-only plans used by Selector / Transform in a guest.
    internal static JsonArray Replace(JsonNode value) => new(new JsonObject
    {
        ["op"] = "set", ["field"] = new JsonObject { ["op"] = "value" },
        ["value"] = new JsonObject { ["op"] = "literal", ["value"] = value }
    });

    internal static JsonObject Initialize(string table)
    {
        var request = JsonValues.ParseObject("""
        {"init":true,"schema":{"version":1,"access":{
            "read":{"status":"allowed"},"modify":{"status":"allowed"},
            "upgrade":{"status":"allowed"},"watch":{"status":"allowed"}
        },"tables":{"fixture":{"access":{
            "read":{"status":"allowed"},"insert":{"status":"allowed"},"update":{"status":"allowed"},
            "remove":{"status":"allowed"},"removeAll":{"status":"allowed"},"rows":{"stages":[{"where":[]}]}
        },"fields":{},"indexes":{}}}}}
        """);
        var tables = request.GetObject("schema").GetObject("tables");
        tables[table] = tables["fixture"]!.DeepClone();
        if (table != "fixture") tables.Remove("fixture");
        return request;
    }

    internal static async Task<JsonNode?> Write(AgentLibraryBridge bridge, string method, JsonObject args, CancellationToken ct)
    {
        var plan = new JsonObject { ["url"] = args.GetString("url"), ["scopeId"] = args.GetString("scopeId"),
            ["store"] = args.GetString("store") };
        if (method is "delete" or "clear" or "put")
        {
            if (method == "clear") plan["all"] = true;
            else plan["selector"] = new JsonObject { ["where"] = new JsonArray(new JsonObject
            {
                ["op"] = "eq", ["left"] = new JsonObject { ["op"] = "key" },
                ["right"] = new JsonObject { ["op"] = "literal", ["value"] = args["key"]?.DeepClone() }
            }) };
            plan["steps"] = new JsonArray(method == "put"
                ? new JsonObject { ["op"] = "set", ["field"] = new JsonObject { ["op"] = "value" },
                    ["value"] = new JsonObject { ["op"] = "literal", ["value"] = args["value"]?.DeepClone() } }
                : new JsonObject { ["op"] = "delete" });
            var changed = await bridge.Call("apply", plan, ct);
            if (method != "put" || changed!.GetValue<int>() != 0) return changed;
            plan.Remove("selector");
        }
        plan["steps"] = new JsonArray(new JsonObject { ["op"] = "insert",
            ["key"] = args["key"]?.DeepClone(), ["value"] = args["value"]?.DeepClone() });
        return await bridge.Call("apply", plan, ct);
    }

    internal static JsonObject KeyEquals(JsonNode key) => new()
    {
        ["op"] = "eq", ["left"] = new JsonObject { ["op"] = "key" },
        ["right"] = new JsonObject { ["op"] = "literal", ["value"] = key.DeepClone() }
    };

    internal static JsonObject Selection(string store, JsonObject? predicate = null, bool includeKeys = false)
    {
        var stage = new JsonObject { ["where"] = predicate is null ? new JsonArray() : new JsonArray(predicate) };
        var plan = new JsonObject { ["store"] = store, ["selector"] = new JsonObject { ["stages"] = new JsonArray(stage) } };
        if (includeKeys)
        {
            plan["projection"] = new JsonObject
            {
                ["key"] = new JsonObject { ["op"] = "key" }, ["value"] = new JsonObject { ["op"] = "value" }
            };
        }
        return plan;
    }

    internal static JsonObject VectorRanking(string store, string field, JsonArray vector, int limit = 1)
    {
        var score = new JsonObject
        {
            ["op"] = "cosineSimilarity", ["left"] = new JsonObject { ["op"] = "field", ["name"] = field },
            ["right"] = new JsonObject { ["op"] = "literal", ["value"] = vector.DeepClone() }
        };
        return new JsonObject
        {
            ["store"] = store,
            ["selector"] = new JsonObject
            {
                ["stages"] = new JsonArray(new JsonObject
                {
                    ["order"] = new JsonArray(new JsonObject { ["field"] = score, ["direction"] = "desc" }),
                    ["limit"] = limit
                })
            },
            ["projection"] = new JsonObject
            {
                ["key"] = new JsonObject { ["op"] = "key" }, ["value"] = new JsonObject { ["op"] = "value" },
                ["score"] = score.DeepClone()
            }
        };
    }

    internal sealed class Invocation(AgentLibraryBridge bridge, string url, CancellationToken token = default)
    {
        private string scope = "";
        private string mode = "";

        internal async Task<JsonNode?> Open(string kind)
        {
            var schema = await bridge.Call("open", new() { ["url"] = url, ["scope"] = kind }, token);
            scope = schema.GetString("scopeId");
            mode = kind;
            return schema;
        }

        internal Task<JsonNode?> Begin(params string[] stores) => Call("begin", new()
        {
            ["stores"] = new JsonArray(stores.Select(store => (JsonNode?)JsonValue.Create(store)).ToArray()), ["mode"] = mode
        });

        internal async Task Start(string kind, params string[] stores)
        {
            await Open(kind);
            await Begin(stores);
        }

        internal Task<JsonNode?> Call(string method, JsonObject? args = null)
        {
            args ??= new();
            args["url"] = url;
            args["scopeId"] = scope;
            if (method is "put" or "add" or "delete" or "clear")
                return Write(bridge, method, args, token);
            return bridge.Call(method, args, token);
        }

        internal async Task<JsonArray> Select(string store, bool includeKeys = false) =>
            (await Call("select", Selection(store, includeKeys: includeKeys)))!.AsArray();

        internal async Task<JsonNode?> ReadOne(string store, JsonNode key) =>
            (await Call("select", Selection(store, KeyEquals(key))))!.AsArray().SingleOrDefault()?.DeepClone();

        internal async Task Finish()
        {
            try { await Call("commit"); }
            finally { await Call("close"); }
        }
    }
}
