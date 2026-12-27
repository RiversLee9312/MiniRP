using System.Text.Json.Nodes;
using MiniRP.Desktop;
using static MiniRP.Core.Tests.ExtensionTestFixtures;

namespace MiniRP.Core.Tests;

[TestClass]
public sealed class FlowOverflowTests
{
    private static JsonObject HookSource() => new() { ["type"] = "hook", ["href"] = "minirp://hooks/test.fixture/source" };

    private static JsonNode? Sample(int index) => (index % 4) switch
    {
        0 => JsonValue.Create(index),
        1 => JsonValue.Create("v" + index),
        2 => JsonValue.Create(index % 8 == 2),
        _ => new JsonObject { ["value"] = index }
    };

    private static JsonArray ReadRequest(int flow, int reader, string mode) => new(new JsonObject
    {
        ["id"] = flow, ["reader"] = reader, ["mode"] = mode, ["source"] = HookSource()
    });

    private static void AssertSingleValue(JsonArray batch, int id, JsonNode? expected)
    {
        var reply = (JsonObject)batch.Single()!;
        Assert.AreEqual(id, reply.GetInt32("flow"));
        Assert.IsTrue(reply.GetBoolean("present"));
        Assert.IsFalse(reply.ContainsKey("gap"));
        Assert.IsFalse(reply.GetBoolean("needsResync"));
        Assert.AreEqual(expected!.GetValueKind(), reply["value"]!.GetValueKind());
        Assert.IsTrue(JsonNode.DeepEquals(expected, reply["value"]));
    }

    [TestMethod]
    public async Task SharedOverflowKeepsBufferedPrefixTypesAndSurfacesExplicitGap()
    {
        var topic = new FlowTopic();
        using var state = topic.Open("state", () => { }, _ => { });
        using var next = topic.Open("next", () => { }, _ => { });
        using var slow = topic.Open("shared", () => { }, _ => { });
        using var fast = topic.Open("shared", () => { }, _ => { });

        var expected = Enumerable.Range(0, 70).Select(Sample).ToArray();
        for (var index = 0; index < expected.Length; index++)
        {
            topic.Emit(expected[index], null);
            Assert.IsTrue(fast.Read(out var fastValue, out var fastGap));
            Assert.IsNull(fastGap);
            Assert.IsTrue(JsonNode.DeepEquals(expected[index], fastValue!.Value));
            if (expected[index] is JsonValue value && value.TryGetValue<int>(out _))
                Assert.AreEqual(System.Text.Json.JsonValueKind.Number, fastValue.Value!.GetValueKind());
            else if (expected[index] is JsonValue text && text.TryGetValue<string>(out _))
                Assert.AreEqual(System.Text.Json.JsonValueKind.String, fastValue.Value!.GetValueKind());
        }
        Assert.IsFalse(fast.Read(out _));
        Assert.IsFalse(fast.Completed);

        for (var index = 0; index < FlowTopic.SharedCapacity; index++)
        {
            Assert.IsTrue(slow.Read(out var value, out var gap));
            Assert.IsNull(gap);
            Assert.AreEqual(expected[index]!.GetValueKind(), value!.Value!.GetValueKind());
            Assert.IsTrue(JsonNode.DeepEquals(expected[index], value.Value));
        }
        Assert.IsTrue(slow.Read(out var missing, out var overrun));
        Assert.IsNull(missing);
        Assert.IsNotNull(overrun);
        Assert.AreEqual(6, overrun.Skipped);
        Assert.IsTrue(slow.Completed);
        Assert.IsFalse(slow.Read(out _));

        // StateFlow still coalesces to the latest value, and next() remains
        // a one-shot read of the first value offered after it opened.
        Assert.IsTrue(state.Read(out var latest));
        Assert.IsTrue(JsonNode.DeepEquals(expected[^1], latest!.Value));
        Assert.IsFalse(state.Read(out _));
        Assert.IsTrue(next.Read(out var oneShot));
        Assert.IsTrue(JsonNode.DeepEquals(expected[0], oneShot!.Value));
        Assert.IsFalse(next.Read(out _));

        var repeated = new JsonObject { ["value"] = 999 };
        topic.Emit(expected[^1], null);
        Assert.IsFalse(state.Read(out _));
        topic.Emit(repeated, null);
        Assert.IsTrue(state.Read(out var changed));
        Assert.IsTrue(JsonNode.DeepEquals(repeated, changed!.Value));
        Assert.IsFalse(state.Read(out _));
    }

    [TestMethod]
    public async Task FlowSessionReportsGapMetadataWithoutReplacingValueTypes()
    {
        var topic = new FlowTopic();
        using var session = new FlowSession(_ => new(topic, _ => { }));
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var expected = Enumerable.Range(0, 70).Select(Sample).ToArray();
        var initial = await session.Register(ReadRequest(1, 1, "shared"));
        Assert.IsEmpty(initial);
        foreach (var value in expected) topic.Emit(value, null);
        await session.Drain(initial, deadline.Token);
        AssertSingleValue(initial, 1, expected[0]);

        for (var index = 1; index < FlowTopic.SharedCapacity; index++)
        {
            var batch = await session.Register(ReadRequest(index + 2, 1, "shared"));
            await session.Drain(batch, deadline.Token);
            AssertSingleValue(batch, index + 2, expected[index]);
        }

        var gapBatch = await session.Register(ReadRequest(100, 1, "shared"));
        await session.Drain(gapBatch, deadline.Token);
        var gapReply = (JsonObject)gapBatch.Single()!;
        Assert.AreEqual(100, gapReply.GetInt32("flow"));
        Assert.IsFalse(gapReply.GetBoolean("present"));
        Assert.IsTrue(gapReply.GetBoolean("needsResync"));
        Assert.AreEqual(6, gapReply.GetObject("gap").GetInt32("skipped"));
        Assert.IsFalse(gapReply.ContainsKey("value"));
        Assert.IsFalse(gapReply.ContainsKey("error"));

        // The cursor closed on the gap. Reopening the same reader id starts a
        // new listener and does not replay or silently consume the missed tail.
        var reopened = await session.Register(ReadRequest(101, 1, "shared"));
        Assert.IsEmpty(reopened);
        var fresh = JsonValue.Create("fresh");
        topic.Emit(fresh, null);
        await session.Drain(reopened, deadline.Token);
        var freshReply = (JsonObject)reopened.Single()!;
        Assert.AreEqual(101, freshReply.GetInt32("flow"));
        Assert.IsTrue(JsonNode.DeepEquals(fresh, freshReply["value"]));
        Assert.IsFalse(freshReply.ContainsKey("gap"));
    }

    [TestMethod]
    public async Task RevokedSharedReadClosesWithoutLeakingBufferedOrGapMetadataAndReopensCleanly()
    {
        var topic = new FlowTopic();
        var allowed = true;
        using var session = new FlowSession(_ => new(topic, _ =>
        {
            if (!allowed) throw new UnauthorizedAccessException("Read grant revoked.");
        }));
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var pending = await session.Register(ReadRequest(1, 1, "shared"));
        Assert.IsEmpty(pending);
        foreach (var value in Enumerable.Range(0, 70)) topic.Emit(Sample(value), null);

        allowed = false;
        await session.Drain(pending, deadline.Token);
        var denied = (JsonObject)pending.Single()!;
        Assert.AreEqual(1, denied.GetInt32("flow"));
        Assert.AreEqual("Read grant revoked.", denied.GetString("error"));
        Assert.IsFalse(denied.ContainsKey("value"));
        Assert.IsFalse(denied.ContainsKey("gap"));
        Assert.IsFalse(denied.GetBoolean("needsResync"));

        allowed = true;
        var reopened = await session.Register(ReadRequest(2, 1, "shared"));
        Assert.IsEmpty(reopened);
        var fresh = new JsonObject { ["line"] = "fresh" };
        topic.Emit(fresh, null);
        await session.Drain(reopened, deadline.Token);
        var reply = (JsonObject)reopened.Single()!;
        Assert.AreEqual(2, reply.GetInt32("flow"));
        Assert.IsTrue(JsonNode.DeepEquals(fresh, reply["value"]));
        Assert.IsFalse(reply.ContainsKey("gap"));
        Assert.IsFalse(reply.GetBoolean("needsResync"));

        topic.Retire();
        var retired = await session.Register(ReadRequest(3, 1, "shared"));
        await session.Drain(retired, deadline.Token);
        var error = (JsonObject)retired.Single()!;
        Assert.AreEqual(3, error.GetInt32("flow"));
        StringAssert.Contains(error.GetString("error"), "unloaded");
    }
}
