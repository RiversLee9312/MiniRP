using System.Text.Json.Nodes;

namespace MiniRP.Core;

internal sealed partial class WorldStateSkill
{
    internal AgentLibraryBridge.Resource FactsLibrary(JsonObject scope, CancellationToken ct, string role = "env")
    {
        if (scope.Count != 0) throw new ArgumentException("Facts are limited to the current room.");
        var preset = world.PresetId;
        var room = world.ChatId;
        void Authorize(bool write)
        {
            if (world.PresetId != preset || world.ChatId != room || !RoomFacts.CanAccess(world, role, write))
                throw new UnauthorizedAccessException("World facts are unavailable.");
        }
        Authorize(false);
        var facts = new RoomFacts(world);
        facts.EnsureMigrated(ct);
        return new([], Authorize, ReadOnlyPath: facts.LibraryPath, DirectWrite: role == "env",
            Validate: (method, args) =>
            {
                if (method == "begin" && args.GetString("mode") == "versionchange" ||
                    method is "createStore" or "deleteStore" or "createIndex" or "deleteIndex" or "clear")
                    throw new UnauthorizedAccessException("The facts schema is managed by the host.");
                if (method is not ("put" or "add" or "delete")) return;
                if (args.GetString("store") != RoomFacts.Store) throw new UnauthorizedAccessException("Choose the facts store.");
                WorkspaceIds.Require(JsonValues.GetText(args["key"]));
                if (method is "put" or "add")
                {
                    var value = args["value"] as JsonObject ?? throw new ArgumentException("Expected a fact record.");
                    var normalized = RoomFacts.Normalize(value);
                    value.Clear();
                    foreach (var (key, field) in normalized) value[key] = JsonValues.Clone(field);
                }
            }, ConfigureWritable: facts.ObserveLibrary,
            ObservationPath: RoomLibrary.Observation(world.ChatRoot, RoomLibraryView.Facts),
            PublishesChanges: true, RoomObservation: new(room, RoomLibraryView.Facts));
    }
}
