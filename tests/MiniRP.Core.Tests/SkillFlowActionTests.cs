using System.Text.Json.Nodes;

namespace MiniRP.Core.Tests;

internal sealed record FlowProbeRequest(string Mode);
internal sealed record FlowProbeResult(string Value);

[Skill("FlowProbe", "Exercise Flow Action contracts.", SkillAccess.Protected, "chat")]
internal interface IFlowProbe
{
    [Action("Return a state Flow.")]
    Task<StateFlow<FlowProbeResult>> State(FlowProbeRequest input, CancellationToken token);

    [Action("Return a shared Flow.")]
    Task<SharedFlow<FlowProbeResult>> Shared(FlowProbeRequest input, CancellationToken token);
}

[TestClass]
public sealed class SkillFlowActionTests
{
    [TestMethod]
    public void StandardActionReturnsTypedFlowMetadataWithoutRegisteredStreamHacks()
    {
        var state = FlowProbeSkill.MethodState.Definition().GetObject("function");
        Assert.AreEqual("promise", state.GetString("kind"));
        Assert.AreEqual("state", state.GetString("resultFlow"));
        Assert.IsNull(state["flow"]);
        Assert.IsNull(state["source"]);
        var stateSchema = state.GetObject("returns");
        Assert.AreEqual("action-flow", stateSchema.GetString("format"));
        Assert.AreEqual("state", stateSchema.GetString("flow"));
        PluginRpc.Schema(stateSchema, 0, native: true);
        Assert.AreEqual("minirp.api.Hooks.StateFlow<{ \"value\": string }>", CodeMode.TypeOf(stateSchema));
        var stateSignature = CodeMode.ActionSignature(state);
        StringAssert.Contains(stateSignature, "Promise<minirp.api.Hooks.StateFlow<");
        Assert.AreEqual("state", CodeMode.DescribeTool(FlowProbeSkill.MethodState.Definition()).GetString("resultFlow"));
        var shared = FlowProbeSkill.MethodShared.Definition().GetObject("function");
        Assert.AreEqual("promise", shared.GetString("kind"));
        Assert.AreEqual("shared", shared.GetString("resultFlow"));
        Assert.AreEqual("shared", shared.GetObject("returns").GetString("flow"));
        StringAssert.Contains(CodeMode.ActionSignature(shared), "Promise<minirp.api.Hooks.SharedFlow<");
        var handle = new JsonObject { ["type"] = "actionFlow", ["id"] = WorkspaceIds.New() };
        ToolArguments.ValidateResult(handle, stateSchema);
        foreach (var invalid in new JsonNode[]
        {
            JsonValue.Create("not-a-flow")!, new JsonObject { ["type"] = "actionFlow" },
            new JsonObject { ["type"] = "actionFlow", ["id"] = "missing" },
            new JsonObject { ["type"] = "actionFlow", ["id"] = handle.GetString("id"), ["extra"] = true }
        }) Assert.ThrowsExactly<ToolFailure>(() => ToolArguments.ValidateResult(invalid, stateSchema));
    }

    [TestMethod]
    public async Task FlowSessionBindsActionFlowsToTheCreatingExecution()
    {
        var topic = new FlowTopic();
        using var session = new FlowSession(_ => throw new AssertFailedException());
        var id = session.Export(topic, "state");
        var handle = new JsonObject { ["type"] = "actionFlow", ["id"] = id };
        JsonArray Read(int flow, int reader, int request) => new(new JsonObject
        {
            ["id"] = request, ["reader"] = reader, ["mode"] = "state", ["source"] = handle.DeepClone()
        });
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var first = await session.Register(Read(0, 1, 1));
        topic.Emit(JsonValue.Create("running"), null);
        await session.Drain(first, timeout.Token);
        Assert.AreEqual("running", first.Single().GetString("value"));
        var second = await session.Register(Read(1, 1, 2));
        topic.Emit(JsonValue.Create("success"), null);
        topic.Complete();
        await session.Drain(second, timeout.Token);
        Assert.AreEqual("success", second.Single().GetString("value"));
        var closed = await session.Register(Read(2, 1, 3));
        await session.Drain(closed, timeout.Token);
        Assert.IsTrue(closed.Single().GetBoolean("closed"));
        using var other = new FlowSession(_ => throw new AssertFailedException());
        var denied = await other.Register(Read(3, 1, 4));
        StringAssert.Contains(denied.Single().GetString("error"), "unavailable");
        Assert.AreSame(other, FlowSession.Current);
    }

    [TestMethod]
    public async Task FlowSessionCleanupRunsAndRestoresAmbientScope()
    {
        var order = new List<string>();
        using (var session = new FlowSession(_ => throw new AssertFailedException()))
        {
            Assert.AreSame(session, FlowSession.Current);
            session.RegisterCleanup(_ => { order.Add("cleanup"); return Task.CompletedTask; });
            var topic = new FlowTopic();
            session.Export(topic, "shared");
            order.Add("body");
        }
        Assert.IsNull(FlowSession.Current);
        CollectionAssert.AreEqual(new[] { "body", "cleanup" }, order);
        await Task.CompletedTask;
    }
}
