using System.Text.Json.Nodes;

namespace MiniRP.Core;

// A standard Action result may be a live Flow bound to the current execution.
// Only the host-issued handle crosses the guest boundary; readers resolve it
// through the FlowSession that owns this execution.
internal abstract class SkillFlow<T>(FlowTopic topic, Func<T, JsonNode?> encode, string mode)
{
    internal FlowTopic Topic { get; } = topic;
    internal string Mode { get; } = mode;

    internal void Emit(T value, PluginAsset? asset = null, string? revision = null) =>
        Topic.Emit(encode(value), asset, revision);

    internal void Complete() => Topic.Complete();
    internal void Retire() => Topic.Retire();
}

internal sealed class StateFlow<T>(FlowTopic topic, Func<T, JsonNode?> encode)
    : SkillFlow<T>(topic, encode, "state");

internal sealed class SharedFlow<T>(FlowTopic topic, Func<T, JsonNode?> encode)
    : SkillFlow<T>(topic, encode, "shared");

internal sealed class SkillFlowMethod<TInput, TResult>(string name, string description,
    SkillValue<TInput> input, SkillValue<TResult> output, bool state)
{
    internal string Name => name;

    private JsonObject OutputSchema() => new()
    {
        ["type"] = "object", ["format"] = "action-flow",
        ["flow"] = state ? "state" : "shared", ["item"] = output.Schema.DeepClone()
    };

    internal JsonObject Definition()
    {
        var tool = Tools.Define(name, description);
        var method = tool.GetObject("function");
        method["kind"] = "promise";
        method["resultFlow"] = state ? "state" : "shared";
        method["parameters"] = input.Schema.DeepClone();
        method["returns"] = OutputSchema();
        return tool;
    }

    internal StateFlow<TResult> NewStateFlow()
    {
        if (!state) throw new InvalidOperationException("This Action returns a SharedFlow.");
        return new StateFlow<TResult>(new(), value => output.Write(value));
    }

    internal SharedFlow<TResult> NewSharedFlow()
    {
        if (state) throw new InvalidOperationException("This Action returns a StateFlow.");
        return new SharedFlow<TResult>(new(), value => output.Write(value));
    }

    internal SkillAction BindState(Func<TInput, CancellationToken, Task<StateFlow<TResult>>> handler) =>
        new(name, Definition(), SkillBehavior.Data, async (args, token) =>
            Encode(await handler(input.Read(args), token)));

    internal SkillAction BindShared(Func<TInput, CancellationToken, Task<SharedFlow<TResult>>> handler) =>
        new(name, Definition(), SkillBehavior.Data, async (args, token) =>
            Encode(await handler(input.Read(args), token)));

    private JsonNode Encode(SkillFlow<TResult> flow)
    {
        var session = FlowSession.Current ??
            throw new InvalidOperationException("A Flow Action requires an active execution.");
        var id = session.Export(flow.Topic, flow.Mode);
        var handle = new JsonObject { ["type"] = "actionFlow", ["id"] = id };
        ToolArguments.ValidateResult(handle, OutputSchema());
        return handle;
    }
}
