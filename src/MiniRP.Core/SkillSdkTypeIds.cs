namespace MiniRP.Core;

// Stable IDs for SDK types used by the wire and generated Skill documentation.
internal static class SkillSdkTypeIds
{
    internal const string AssetChangedEvent = "minirp.api.Assets.AssetChangedEvent";
    internal const string TypedURL = "minirp.api.CodeMode.TypedURL";
    internal const string UUID = "minirp.api.CodeMode.UUID";
    internal const string Json = "minirp.api.CodeMode.Json";
    internal const string JsonObject = "minirp.api.CodeMode.JsonObject";
    internal const string Task = "minirp.api.CodeMode.Task";
    internal const string ValueTask = "minirp.api.CodeMode.ValueTask";
    internal const string TaskController = "minirp.api.CodeMode.TaskController";
    internal const string StateFlow = "minirp.api.Hooks.StateFlow";
    internal const string SharedFlow = "minirp.api.Hooks.SharedFlow";
    internal const string HookField = "minirp.api.Hooks.HookField";
    internal static string Symbol(string id) => id[(id.LastIndexOf('.') + 1)..];
}
