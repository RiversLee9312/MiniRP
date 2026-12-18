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
            return bridge.Call(method, args, token);
        }

        internal async Task Finish()
        {
            try { await Call("commit"); }
            finally { await Call("close"); }
        }
    }
}
