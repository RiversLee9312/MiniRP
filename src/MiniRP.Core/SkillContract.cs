using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;
using System.Threading.Channels;

namespace MiniRP.Core;

internal sealed record SkillBlob(byte[] Bytes, string Type);
internal sealed record SkillBuffer(byte[] Bytes);
internal sealed record SkillVoid;
internal sealed record AssetURL(string Value);
internal sealed record PathURL(string Value);
internal sealed record ContainerURL(string Value);
internal sealed record WebURL(string Value);
internal sealed record SkillURL(string Value);

internal enum SkillAccess { Private, Protected, Public }

[AttributeUsage(AttributeTargets.Interface)]
internal sealed class SkillAttribute(string id, string description, SkillAccess access, params string[] agents) : Attribute
{
    public string Id => id;
    public string Description => description;
    public SkillAccess Access => access;
    public string[] Agents => agents;
}

[AttributeUsage(AttributeTargets.Method)]
internal sealed class ActionAttribute(string description) : Attribute
{
    public string Description => description;
    public RoomPacing.Effect Effect { get; set; }
    public bool Terminal { get; set; }
    public bool SessionState { get; set; }
    public bool Communication { get; set; }
    public bool Attachments { get; set; }
    public bool StateFlow { get; set; }
    public bool RegisteredFlow { get; set; }
}

[AttributeUsage(AttributeTargets.Property)]
internal sealed class HookAttribute(string description = "") : Attribute
{
    public string Description => description;
    public string? Permission { get; set; }
}

[AttributeUsage(AttributeTargets.Class, AllowMultiple = true)]
internal sealed class VariantAttribute(Type record, string? discriminator = null, string? literal = null) : Attribute
{
    public Type Record => record;
    public string? Field => discriminator;
    public string? Literal => literal;
}

// The generator emits direct constructors and property reads. No reflection, runtime
// type discovery or serializer metadata is needed in NativeAOT.
internal sealed class SkillValue<T>(string schema, Func<JsonNode, T> read, Func<T, JsonNode> write)
{
    internal JsonObject Schema { get; } = Parse(schema);
    private static JsonObject Parse(string source)
    {
        var value = JsonValues.ParseObject(source);
        PluginRpc.Schema(value, 0, native: true);
        return value;
    }

    internal T Read(JsonNode? value)
    {
        ToolArguments.ValidateResult(value, Schema);
        return read(value!);
    }

    internal JsonNode Write(T value)
    {
        var node = write(value);
        ToolArguments.ValidateResult(node, Schema);
        return node;
    }
}

internal sealed record SkillAction(string Name, JsonObject Definition, SkillBehavior Behavior,
    Func<JsonObject, CancellationToken, Task<JsonNode?>> Execute);

internal sealed record SkillStreamAction(string Name, JsonObject Definition,
    Func<JsonObject, CancellationToken, IAsyncEnumerable<JsonNode>> Execute);

internal sealed class SkillStreamMethod<T, TResult>(string name, string description, SkillValue<T> input, SkillValue<TResult> output,
    bool stateFlow = false, bool registeredFlow = false)
{
    internal JsonObject Definition()
    {
        var tool = Tools.Define(name, description);
        var method = tool.GetObject("function");
        method["kind"] = "stream";
        if (stateFlow) method["flow"] = "state";
        if (stateFlow || registeredFlow) method["source"] = "registered";
        method["parameters"] = input.Schema.DeepClone();
        method["returns"] = output.Schema.DeepClone();
        return tool;
    }

    internal SkillStreamAction Bind(Func<T, CancellationToken, IAsyncEnumerable<TResult>> handler) =>
        new(name, Definition(), (args, token) => Encode(handler, args, token));

    internal TResult ReadItem(JsonNode? item) => output.Read(item);
    internal JsonNode WriteItem(TResult value) => output.Write(value);

    private async IAsyncEnumerable<JsonNode> Encode(Func<T, CancellationToken, IAsyncEnumerable<TResult>> handler, JsonObject args,
        [EnumeratorCancellation] CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        await foreach (var value in handler(input.Read(args), token).WithCancellation(token)) yield return WriteItem(value);
    }

    internal async IAsyncEnumerable<TResult> Call(AgentSkill.Turn turn, string skill, T value, [EnumeratorCancellation] CancellationToken token)
    {
        await foreach (var item in turn.InvokeStream(skill, name, input.Write(value).AsObject(), token).WithCancellation(token))
            yield return output.Read(item);
    }
}

internal sealed class SkillMethod<T, TResult>(string name, string description,
    SkillValue<T> input, SkillValue<TResult> output, SkillBehavior behavior)
{
    internal SkillBehavior Behavior => behavior;

    internal JsonObject Definition(string? guidance = null)
    {
        var tool = Tools.Define(name, guidance ?? description);
        var method = tool.GetObject("function");
        method["parameters"] = input.Schema.DeepClone();
        method["returns"] = output.Schema.DeepClone();
        return tool;
    }

    internal T ReadInput(JsonObject value) => input.Read(value);
    internal JsonNode WriteResult(TResult value) => output.Write(value);

    internal SkillAction BindSync(Func<T, CancellationToken, TResult> handler, bool? terminal = null, string? guidance = null) =>
        new(name, Definition(guidance), behavior with { Terminal = terminal ?? behavior.Terminal },
            (args, token) => Task.FromResult<JsonNode?>(output.Write(handler(input.Read(args), token))));

    internal SkillAction Bind(Func<T, CancellationToken, Task<TResult>> handler) =>
        new(name, Definition(), behavior, async (args, token) => output.Write(await handler(input.Read(args), token)));

    internal async Task<TResult> Call(AgentSkill.Turn turn, string skill, T value, CancellationToken token) =>
        output.Read(await turn.Invoke(name, input.Write(value).AsObject(), token, skill));
}

internal sealed class SkillHook<T>(SkillValue<T> codec, FlowSession.Binding binding, bool publisher)
{
    internal (FlowSession.Binding Binding, JsonObject Schema) Source =>
        publisher ? (binding, codec.Schema) : throw new UnauthorizedAccessException();
    internal void Publish(T value) => Source.Binding.Topic.Emit(codec.Write(value), null);

    internal async IAsyncEnumerable<T> Read([EnumeratorCancellation] CancellationToken cancellation = default)
    {
        var signal = Channel.CreateBounded<bool>(1);
        binding.Admit?.Invoke("shared");
        using var reader = binding.Topic.Open("shared", () => signal.Writer.TryWrite(true), binding.Authorize, binding.Matches);
        while (!reader.Completed && await signal.Reader.WaitToReadAsync(cancellation))
        {
            signal.Reader.TryRead(out _);
            while (reader.Read(out var item, out var gap))
            {
                cancellation.ThrowIfCancellationRequested();
                if (gap is not null) throw FlowTopic.Reader.FlowGapException(gap);
                yield return codec.Read(item!.Value);
            }
        }
    }
}

internal sealed class NativeSkillContract
{
    internal readonly string Id;
    internal string Visibility { get; }
    internal IReadOnlyList<string> AgentRoles { get; }
    private readonly string description;
    private readonly JsonObject access;
    internal static JsonObject OmitAbsent(JsonObject record)
    {
        foreach (var (key, item) in record.ToArray())
            if (item is null) record.Remove(key);
        return record;
    }

    private string Address => PluginSkillExports.EventId(System.Text.Json.JsonNamingPolicy.CamelCase.ConvertName(Id));
    internal string SkillUrl => PluginRuntime.NativeSkillUrl(Id);
    internal JsonObject DescribeHook(string field, string description, JsonObject schema, string? permission = null) => OmitAbsent(new()
    {
        ["name"] = "event:" + field,
        ["description"] = description,
        ["kind"] = "event",
        ["url"] = Url(field),
        ["permission"] = permission,
        ["data"] = schema.DeepClone()
    });

    internal string Url(string field) => $"minirp://hooks/minirp.app/{Address}-{PluginSkillExports.EventId(field)}";

    internal NativeSkillContract(string id, string description, string visibility, params string[] agents)
    {
        if (!SkillNaming.Skill(id)) throw new InvalidDataException("A host Skill requires a PascalCase name.");
        Id = id;
        Visibility = visibility;
        AgentRoles = agents.ToArray();
        this.description = description;
        access = new() { ["plugins"] = new JsonArray(visibility) };
        if (agents.Length > 0) access["agents"] = new JsonArray(agents.Select(s => (JsonNode)JsonValue.Create(s)!).ToArray());
        PluginRpc.ValidateAccess(access);
    }

    internal bool AllowsHostPlugin(PluginPackage caller) => (caller.Signed || caller.BuiltIn) &&
        new PrincipalAccess("host", PrincipalGroup.Host).Allows(Visibility, PrincipalAccess.Plugin(caller));

    internal bool AllowsPlugin(PluginPackage caller, PluginPackage owner) =>
        PluginRpc.AllowsPlugin(access, caller, owner);

    internal AgentSkill Bind(string role, bool required, SkillAction[] handlers,
        Dictionary<string, (FlowSession.Binding Binding, JsonObject Metadata)> hooks,
        Func<string, JsonObject, CancellationToken, Task<AgentLibraryBridge.Resource?>>? dataLibrary = null,
        Action<string, JsonObject>? observe = null, string instructions = "", string important = "", AgentWorkspace? linuxFiles = null,
        SkillStreamAction[]? streams = null, Func<string, FlowSession.Binding>? lifecycleFlow = null,
        Func<CancellationToken, IReadOnlyList<LibraryDiscovery.Entry>>? dataLibraryDirectory = null)
    {
        if (!PluginRpc.AllowsAgent(access, role)) throw new UnauthorizedAccessException("Skill unavailable for this role.");
        var members = handlers.Select(action => action.Name).Concat(streams?.Select(action => action.Name) ?? []).Concat(hooks.Keys).ToArray();
        if (members.Any(name => !SkillNaming.Member(name)) || members.Distinct(StringComparer.Ordinal).Count() != members.Length)
            throw new InvalidDataException("Invalid or conflicting Action and Hook names.");
        var actions = handlers.ToDictionary(action => action.Name, StringComparer.Ordinal);
        var urls = new JsonObject();
        var events = new List<JsonObject>();
        var sources = new Dictionary<string, FlowSession.Binding>(StringComparer.Ordinal);
        foreach (var (field, source) in hooks)
        {
            urls[field] = Url(field);
            sources.Add(Url(field), source.Binding);
            events.Add(source.Metadata);
        }
        return new(Id, description, new JsonArray(handlers.Select(action => (JsonNode)action.Definition).ToArray()),
            (name, args, token) => actions[name].Execute(args, token), Required: required, Instructions: instructions, Important: important)
        {
            DataLibrary = dataLibrary, DataLibraryDirectory = dataLibraryDirectory, ObserveArguments = observe, LinuxFiles = linuxFiles,
            Streams = streams ?? [], LifecycleFlow = lifecycleFlow,
            Behavior = name => actions[name].Behavior,
            PublicUrl = SkillUrl, HookUrls = urls, HookReferences = events,
            Flow = url => sources.TryGetValue(url, out var source) ? source : throw new UnauthorizedAccessException()
        };
    }
}
