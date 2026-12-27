using System.Text.Json.Nodes;

namespace MiniRP.Core;

internal sealed partial class WorldStateSkill
{
    private Task<AgentLibraryBridge.Resource?> DataLibrary(string kind, JsonObject scope, CancellationToken ct)
    {
        if (kind == "facts") return Task.FromResult<AgentLibraryBridge.Resource?>(FactsLibrary(scope, ct));
        if (kind != "world") return Task.FromResult<AgentLibraryBridge.Resource?>(null);
        if (scope.Count != 0) throw new ArgumentException("World Library is limited to the current room.");
        var preset = world.PresetId; var room = world.ChatId;
        void Authorize(bool write)
        {
            _ = write;
            if (world.PresetId != preset || world.ChatId != room) throw new InvalidOperationException("The room changed.");
        }
        var rules = updateTitle is null ? null : new WorldTitleRules(updateTitle, allowManualReplacement);
        var role = rules?.Role ?? WorldLibrary.LockedRole;
        var library = new WorldLibrary(world);
        library.EnsureMigrated(ct);
        Authorize(false);
        var observation = RoomLibrary.Observation(world.ChatRoot, RoomLibraryView.World);
        return Task.FromResult<AgentLibraryBridge.Resource?>(new(
            [], Authorize,
            ReadOnlyPath: library.FilePath,
            DirectWrite: true,
            ConfigureWritable: db => WorldLibrary.ObserveAgentCommits(db, world, rules),
            LockPath: library.FilePath,
            ObservationPath: observation,
            PublishesChanges: true,
            RoomObservation: new(room, RoomLibraryView.World),
            Policy: WorldLibrary.Policy,
            Role: role));
    }
}
