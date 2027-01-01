using System.Text.Json.Nodes;

namespace MiniRP.Core;

internal static partial class CodeMode
{
    private static readonly Lazy<string> Interpreter = new(() => PluginCompiler.ReadBundle("MiniRP.PsychoScript.br"));
    private static readonly Lazy<string> Bootstrap = new(() => "const __minirpPatchSource = " +
        JsonValues.Serialize(JsonValue.Create(PluginRuntime.Resource("MiniRP.GuestStreams.js") + "\n" + PluginRuntime.Resource("MiniRP.StreamHelpers.js") + "\n" + PluginRuntime.Resource("MiniRP.Binary.js") + "\n" + PluginRuntime.Resource("MiniRP.Patch.js") + "\n" +
            PluginRuntime.Resource("MiniRP.SkillClient.js"))) + ";\n" +
        "const __minirpLibrarySource = " + JsonValues.Serialize(JsonValue.Create(PluginRuntime.Resource("MiniRP.Expressions.js") + "\n" + PluginRuntime.Resource("MiniRP.Library.js"))) + ";\n" +
        "const __minirpTaskSource = " + JsonValues.Serialize(JsonValue.Create(PluginRuntime.Resource("MiniRP.TaskClient.js"))) + ";\n" +
        PluginRuntime.Resource("MiniRP.CodeModeBootstrap.js"));
    private static readonly Lazy<(CodeModeBundle Payload, string Fingerprint)> FixedBundle = new(() =>
    {
        var bundle = CodeModeBundle.Read(LoadRequest(""));
        return (bundle, ContentHash.Hex(bundle.FingerprintInput()));
    });

    private static string Catalog(JsonObject skills, bool live) =>
        JsonValues.Serialize(skills) + (live ? "|live" : "|static");

    private static JsonObject? ReadSnapshot(string? previous)
    {
        if (previous is null) return null;
        JsonObject state;
        try { state = JsonValues.ParseObject(previous); }
        catch (Exception error) when (error is System.Text.Json.JsonException or InvalidOperationException)
        {
            throw new ToolFailure("This Code Mode snapshot cannot be opened.", "invalid_snapshot", "execution",
                "Use reset to clear this Agent's Code Mode environment.");
        }
        if (state.GetInt32("environmentVersion") != EnvironmentVersion)
            throw new ToolFailure("This Agent's Code Mode environment uses an incompatible API.", "invalid_snapshot", "execution",
                "Call reset, then inspect committed data before continuing. Do not replay completed actions.");
        return state;
    }

    private static JsonObject LoadRequest(string isolate)
    {
        var load = PluginIsolates.LoadRequest(isolate, Interpreter.Value);
        load["source"] = Bootstrap.Value;
        return load;
    }

    private static async Task SendLoad(HostPort port, string isolate, Func<JsonObject, Task<JsonObject>> send, bool runVm)
    {
        var started = LabTrace.Begin();
        if (!runVm || !port.SupportsCodeModeBundleCache)
        {
            var request = LoadRequest(isolate);
            LabTrace.Record("core.load_prepare", started);
            await send(request);
            return;
        }

        var (bundle, fingerprint) = FixedBundle.Value;
        JsonObject Request(bool full)
        {
            var request = new JsonObject { ["action"] = "load", ["isolate"] = isolate, [CodeModeBundle.Key] = fingerprint };
            if (full) bundle.Write(request);
            return request;
        }

        var compact = port.CodeModeBundleCached;
        var load = Request(!compact);
        LabTrace.Record("core.load_prepare", started);
        LabTrace.Record(compact ? "core.bundle_load_reference" : "core.bundle_load_full", LabTrace.Begin());
        var reply = await send(load);
        if (compact && reply.GetBoolean("bundle_missing"))
        {
            // A cache miss has not admitted the load or created a Context.
            // Retry only the trusted loading step with its full fixed payload.
            LabTrace.Record("core.bundle_load_miss", LabTrace.Begin());
            reply = await send(Request(full: true));
        }
        if (!reply.GetBoolean("bundle_cached"))
            throw new InvalidOperationException("The host did not acknowledge the Code Mode bundle.");
        port.MarkCodeModeBundleCached();
    }
}
