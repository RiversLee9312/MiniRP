using System.Text.Json.Nodes;

namespace MiniRP.Core;

internal sealed partial class WorldStateSkill
{
    internal AgentLibraryBridge.Resource FactsLibrary(JsonObject scope, CancellationToken ct, string role = "env")
    {
        if (scope.Count != 0) throw new ArgumentException("Facts are limited to the current room.");
        var preset = world.PresetId; var room = world.ChatId;
        void Authorize(bool write)
        {
            if (world.PresetId != preset || world.ChatId != room || !PluginRuntime.CanUseCoreLibrary(RoomFacts.Key, role, write))
                throw new UnauthorizedAccessException("World facts are unavailable.");
        }
        PresetKnowledge.Entry[] Snapshot()
        {
            lock (world.RoomGate)
            {
                Authorize(false);
                return new RoomFacts(world.State).Entries().ToArray();
            }
        }
        ct.ThrowIfCancellationRequested();
        var original = Snapshot();
        static JsonObject Record(PresetKnowledge.Entry entry) =>
            new() { ["title"] = entry.Title, ["category"] = entry.Category, ["body"] = entry.Body };
        void Populate(LibraryDb db)
        {
            foreach (var entry in original)
                db.Put("facts", entry.Url[(RoomFacts.Library.Length + 1)..], Record(entry));
        }
        Task Apply(LibraryDb db, bool dryRun, CancellationToken token)
        {
            db.Begin(["facts"], "readwrite");
            var values = new JsonArray(); var options = new JsonObject { ["limit"] = 1000 };
            while (true)
            {
                var page = db.Scan("facts", options, ct: token);
                foreach (var row in page)
                {
                    var id = WorkspaceIds.Require(JsonValues.GetText(row?["primaryKey"]));
                    var value = row?["value"] as JsonObject ?? throw new ArgumentException("Expected a fact record.");
                    PresetKnowledge.Validate(value);
                    var normalized = new JsonObject { ["title"] = value.GetString("title").Trim(),
                        ["category"] = value.GetString("category", "World facts").Trim(), ["body"] = value.GetString("body").Trim() };
                    if (!dryRun && !JsonNode.DeepEquals(value, normalized)) db.Put("facts", id, normalized);
                    normalized["id"] = id;
                    values.AddNode(normalized);
                }
                if (page.Count < 1000) break;
                options["lower"] = page[^1]!["primaryKey"]!.DeepClone(); options["lowerOpen"] = true;
            }
            db.Commit();
            lock (world.RoomGate)
            {
                token.ThrowIfCancellationRequested(); Authorize(true);
                if (!original.SequenceEqual(Snapshot())) throw new IOException("World facts changed. Reopen the library.");
                if (!dryRun)
                {
                    var state = (JsonObject)world.State.DeepClone(); state["canon"] = values; world.Commit(state);
                    original = Snapshot();
                }
            }
            return Task.CompletedTask;
        }
        return new([], Authorize, DirectWrite: role == "env", Validate: (method, args) =>
        {
            if (method == "begin" && args.GetString("mode") == "versionchange" || method is "createStore" or "deleteStore" or "createIndex" or "deleteIndex" or "clear")
                throw new UnauthorizedAccessException("The facts schema is managed by the host.");
            if (method is "put" or "add" or "delete")
            {
                if (args.GetString("store") != "facts") throw new UnauthorizedAccessException("Choose the facts store.");
                WorkspaceIds.Require(JsonValues.GetText(args["key"]));
                if (method is "put" or "add") PresetKnowledge.Validate(args["value"] as JsonObject ?? throw new ArgumentException("Expected a fact record."));
            }
        }, Connect: () => LibraryDb.Projection("facts", role == "env", Populate),
            PublishProjection: role == "env" ? Apply : null, LockPath: RoomLibrary.Observation(world.ChatRoot, RoomLibraryView.Facts),
            ObservationPath: RoomLibrary.Observation(world.ChatRoot, RoomLibraryView.Facts),
            PublishesChanges: true, RoomObservation: new(room, RoomLibraryView.Facts));
    }
}
