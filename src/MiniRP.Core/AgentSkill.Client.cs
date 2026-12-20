using System.Text.Json.Nodes;

namespace MiniRP.Core;

public sealed partial class AgentSkill
{
    private IReadOnlyList<JsonObject> LocalMethods { get; init; } = [];

    private IEnumerable<JsonObject> ClientMethods => IsLibrary
        ? PluginRuntime.LibraryReflectionMethods(Embed is not null)
        : Name == AgentAssetStorage.SkillId && FileAssets is not null
            ? PluginRuntime.AgentHostMethods("Assets", "openRead", "openWrite", "open", "write", "watch")
            : LocalMethods;

    private static IEnumerable<AgentSkill> CoreClientSkills(bool writable)
    {
        static AgentSkill Local(string name, string description, IEnumerable<JsonObject> methods) =>
            new(name, description, new(), (_, _, _) => throw new InvalidOperationException("Use the Skill client."), Required: true)
            {
                PublicUrl = PluginRuntime.NativeSkillUrl(name), ActionUrl = PluginRuntime.HostServiceUrl(name), LocalMethods = methods.ToArray()
            };

        yield return Local("Harness", "Inspect the current execution and immediate caller.", PluginRuntime.AgentHostMethods("Harness"));
        yield return Local("Actions", "Open the service Stub of an authorized active Skill.", PluginRuntime.AgentHostMethods("Actions", "stub"));
        yield return Local("Hooks", "Consume authorized state and shared Flows.", PluginRuntime.AgentHostMethods("Hooks", "stateFlow", "sharedFlow"));
        yield return Local("Storage", "Locate authorized storage and Libraries.", PluginRuntime.AgentHostMethods("Storage")
            .Where(method => writable || method.GetString("name") != "getContainer"));
        if (writable) yield return Local("ContainerFS", "Manage authorized paths and Asset handles.", PluginRuntime.AgentHostMethods("ContainerFS"));
        yield return Local("Text", "Encode and decode bounded byte arrays.", PluginRuntime.AgentHostMethods("Text", "encode", "decode"));
        yield return Local("Ripgrep", "Search targeted text first by pattern, context and match offset. Read full bytes using Assets.openRead only when needed.",
            PluginRuntime.AgentHostMethods("Ripgrep", "search", "replace").Select(method =>
            {
                if (writable || method.GetString("name") != "replace") return method;
                return PluginRuntime.AgentHostMethods("CheckpointRipgrep", "replace").Single();
            }));
    }
}
