using System.Text.Json.Nodes;

namespace MiniRP.Core;

internal sealed partial class AgentContainer
{
    internal const string LayerStorage = "layerfs";
    internal const int LayerCheckpointVersion = 5;
    private const int TreeTransferBytes = 1024 * 1024;

    // The immutable LayerFS history node is a tagged 33-byte identifier.
    // A new empty project starts at its initial Layer, then a changed tree
    // advances the Branch to a Commit. Both are immutable snapshot roots.
    internal static bool IsLayerRevision(string value) => value.Length == 66 &&
        (value.StartsWith("12", StringComparison.Ordinal) || value.StartsWith("32", StringComparison.Ordinal)) &&
        IsHash(value[2..]);

    internal sealed record LayerReference(string Project, string Branch, string Revision, string Tree)
    {
        internal static LayerReference Read(JsonObject value)
        {
            var result = new LayerReference(value.GetString("project"), value.GetString("branch"),
                value.GetString("revision"), value.GetString("tree"));
            if (!WorkspaceIds.IsValid(result.Project) || !WorkspaceIds.IsValid(result.Branch) ||
                !IsLayerRevision(result.Revision) || !IsHash(result.Tree))
                throw new InvalidDataException("Invalid LayerFS workspace reference.");
            return result;
        }

        internal JsonObject Write() => new()
        {
            ["project"] = Project, ["branch"] = Branch,
            ["revision"] = Revision, ["tree"] = Tree
        };
    }

    internal static bool IsLayerCheckpoint(JsonObject state) => state.GetInt32("version") == LayerCheckpointVersion;

    internal static LayerReference LayerState(JsonObject state)
    {
        if (!IsLayerCheckpoint(state) || state.GetString("storage") != LayerStorage ||
            state.GetString("guest_arch") != GuestArchitecture || !IsHash(state.GetString("image")) ||
            state.ContainsKey("chunks") || state.ContainsKey("rollback"))
            throw new InvalidDataException("Invalid LayerFS checkpoint.");
        return LayerReference.Read(state);
    }

    // The original legacy disk state is kept verbatim, including an earlier
    // x86 rollback already present in a version 4 checkpoint.
    internal static JsonObject? OriginalLayerDisk(JsonObject state)
    {
        _ = LayerState(state);
        if (!state.ContainsKey("legacy")) return null;
        if (state["legacy"] is not JsonObject legacy || IsLayerCheckpoint(legacy))
            throw new InvalidDataException("Invalid original workspace disk reference.");
        _ = Layout(legacy);
        return legacy;
    }

    internal static JsonObject LayerCheckpoint(LayerReference reference, string image, JsonObject? previous)
    {
        var state = reference.Write();
        state["version"] = LayerCheckpointVersion;
        state["storage"] = LayerStorage;
        state["guest_arch"] = GuestArchitecture;
        state["image"] = image;
        var legacy = previous is null ? null : IsLayerCheckpoint(previous) ? OriginalLayerDisk(previous) : previous;
        if (legacy is not null) state["legacy"] = legacy.DeepClone();
        _ = OriginalLayerDisk(state);
        return state;
    }

    internal sealed class LayerStore(HostPort port, string preset)
    {
        private async Task<JsonObject> Call(string op, JsonObject arguments, CancellationToken ct)
        {
            arguments["operation"] = op;
            arguments["preset"] = WorkspaceIds.Require(preset);
            return await port.CallHost("layerfs_store", arguments, ct, TimeSpan.FromHours(1));
        }

        internal Task Ensure(CancellationToken ct) => Call("ensure", new(), ct);

        internal Task Archive(string op, string stagingDirectory, string sourcePreset,
            IEnumerable<LayerReference> roots, CancellationToken ct)
        {
            var leaf = Path.GetFileName(stagingDirectory);
            if (!leaf.StartsWith("archive-", StringComparison.Ordinal)) throw new IOException("Invalid workspace archive staging.");
            var entries = new JsonArray(roots.OrderBy(root => root.Project, StringComparer.Ordinal)
                .ThenBy(root => root.Branch, StringComparer.Ordinal).ThenBy(root => root.Revision, StringComparer.Ordinal)
                .Select(root => (JsonNode)root.Write()).ToArray());
            if (entries.Count == 0) throw new IOException("No authorized LayerFS workspace roots.");
            return Call(op, new() { ["archive"] = leaf["archive-".Length..], ["source_preset"] = WorkspaceIds.Require(sourcePreset),
                ["roots"] = entries }, ct);
        }

        internal async Task<LayerReference> Create(string project, string branch, string? migrationRun,
            CancellationToken ct)
        {
            var arguments = new JsonObject { ["project"] = project, ["branch"] = branch };
            if (migrationRun is not null) arguments["legacy_run"] = migrationRun;
            var reference = LayerReference.Read(await Call("project-init", arguments, ct));
            if (reference.Project != project || reference.Branch != branch)
                throw new IOException("LayerFS returned a different workspace project.");
            return reference;
        }

        internal async Task<LayerReference> Fork(LayerReference previous, string branch, CancellationToken ct)
        {
            var arguments = previous.Write();
            arguments["branch"] = branch;
            var reference = LayerReference.Read(await Call("branch-fork", arguments, ct));
            if (reference.Project != previous.Project || reference.Branch != branch ||
                reference.Revision != previous.Revision || reference.Tree != previous.Tree)
                throw new IOException("LayerFS did not fork the requested workspace revision.");
            return reference;
        }

        internal async Task<LayerReference> ImportLegacy(LayerReference previous, string migrationRun, CancellationToken ct)
        {
            var arguments = previous.Write();
            arguments["expected"] = previous.Revision;
            arguments["legacy_run"] = migrationRun;
            var reference = LayerReference.Read(await Call("snapshot-commit", arguments, ct));
            if (reference.Project != previous.Project || reference.Branch != previous.Branch)
                throw new IOException("LayerFS imported a different workspace branch.");
            await Verify(reference, ct);
            return reference;
        }

        internal async Task Verify(LayerReference previous, CancellationToken ct)
        {
            var observed = LayerReference.Read(await Call("inspect", previous.Write(), ct));
            if (observed.Project != previous.Project || observed.Revision != previous.Revision || observed.Tree != previous.Tree)
                throw new IOException("The LayerFS workspace revision could not be verified.");
        }

        internal async Task<LayerReference> Capture(string run, LayerReference previous, CancellationToken ct)
        {
            var arguments = previous.Write();
            arguments["run"] = run;
            arguments["expected"] = previous.Revision;
            arguments["preset"] = WorkspaceIds.Require(preset);
            var reference = LayerReference.Read(await port.CallHost("container_checkpoint", arguments, ct,
                TimeSpan.FromHours(1)));
            if (reference.Project != previous.Project || reference.Branch != previous.Branch)
                throw new IOException("LayerFS committed a different workspace branch.");
            await Verify(reference, ct);
            return reference;
        }
    }
}
