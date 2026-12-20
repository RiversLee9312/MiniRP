using System.Text.Json.Nodes;

namespace MiniRP.Core.Tests;

// Only substitutes the platform transport in Core unit tests. Native
// persistence, journaling and directory behavior have separate real tests.
internal sealed class LayerFsProtocolFixture(string root)
{
    private readonly Dictionary<string, AgentContainer.LayerReference> runs = new(StringComparer.Ordinal);
    internal int LegacyImports { get; private set; }
    internal int Captures { get; private set; }

    internal bool Handle(HostPort port, JsonObject request)
    {
        var kind = request.GetString("kind");
        if (kind == "container_run")
        {
            runs[request.GetString("run")] = AgentContainer.LayerReference.Read(request);
            return false;
        }
        JsonObject result;
        if (kind == "layerfs_store")
        {
            var operation = request.GetString("operation");
            if (operation == "ensure") result = new();
            else if (operation == "project-init")
                result = new AgentContainer.LayerReference(request.GetString("project"), request.GetString("branch"),
                    "32" + new string('a', 64), new string('b', 64)).Write();
            else if (operation == "snapshot-commit")
            {
                var disk = Path.Combine(root, "container-runs", request.GetString("legacy_run"), "legacy.raw");
                using var file = File.OpenRead(disk);
                Assert.AreEqual(17, file.ReadByte());
                ++LegacyImports;
                result = (AgentContainer.LayerReference.Read(request) with
                    { Revision = "12" + new string('c', 64), Tree = new string('d', 64) }).Write();
            }
            else if (operation is "branch-fork" or "inspect") result = AgentContainer.LayerReference.Read(request).Write();
            else throw new AssertFailedException("Unexpected LayerFS operation: " + operation);
        }
        else if (kind == "container_opened")
        {
            var reference = runs[request.GetString("run")];
            result = new() { ["reference"] = reference.Write(), ["requested"] = reference.Write() };
        }
        else if (kind == "container_checkpoint")
        {
            ++Captures;
            result = AgentContainer.LayerReference.Read(request).Write();
        }
        else if (kind == "container_published") result = new();
        else return false;
        port.Reply(new() { ["id"] = request.GetString("id"), ["result"] = result });
        return true;
    }
}
