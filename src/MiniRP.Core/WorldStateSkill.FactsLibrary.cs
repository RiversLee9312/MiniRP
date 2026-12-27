using System.Text.Json.Nodes;

namespace MiniRP.Core;

internal sealed partial class WorldStateSkill
{
    internal AgentLibraryBridge.Resource FactsLibrary(JsonObject scope, CancellationToken ct, string role = "env")
    {
        if (scope.Count != 0) throw new ArgumentException("Knowledge is limited to the current room.");
        var preset = world.PresetId;
        var room = world.ChatId;
        void Authorize(bool write)
        {
            if (world.PresetId != preset || world.ChatId != room ||
                !KnowledgeLibrary.CanAccess(role, write, preset: false))
                throw new UnauthorizedAccessException("World facts are unavailable.");
        }
        Authorize(false);
        var library = new KnowledgeLibrary(world);
        library.EnsureMigrated(ct);
        Authorize(false);
        var observation = RoomLibrary.Observation(world.ChatRoot, RoomLibraryView.Facts);
        return new([], Authorize, ReadOnlyPath: library.FilePath,
            DirectWrite: KnowledgeLibrary.CanAccess(role, write: true, preset: false),
            ConfigureWritable: library.ObserveLibrary,
            LockPath: library.FilePath,
            ObservationPath: observation,
            PublishesChanges: true,
            RoomObservation: new(room, RoomLibraryView.Facts),
            Policy: KnowledgeLibrary.RoomPolicy, Role: role);
    }
}
