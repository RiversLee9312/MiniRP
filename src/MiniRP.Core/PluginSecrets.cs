using System.Text.Json.Nodes;
using MiniRP.Protocol;

namespace MiniRP.Core;

internal static partial class PluginSecrets
{
    internal static Task<JsonObject> ReadResearchKey(HostPort port, string provider, CancellationToken ct) =>
        Call(port, PluginSecretNames.Base, "get", provider, null, ct);

    private static Task<JsonObject> Call(HostPort port, string owner, string operation, string key, string? value,
        CancellationToken ct)
    {
        var request = new JsonObject { ["owner"] = owner, ["operation"] = operation, ["key"] = key };
        if (operation == "set") request["value"] = value;
        return port.CallHost("plugin_secret", request, ct, TimeSpan.FromSeconds(10));
    }
}
