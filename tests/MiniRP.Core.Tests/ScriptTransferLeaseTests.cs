using System.Text;
using System.Text.Json.Nodes;
using MiniRP.Core;

namespace MiniRP.Core.Tests;

[TestClass]
public sealed class ScriptTransferLeaseTests
{
    [TestMethod]
    [DataRow("timeout")]
    [DataRow("cancelled")]
    public async Task LateChunkFrameForCancelledCallIsIdempotentAndCleansStaging(string mode)
    {
        var staging = Path.Combine(Path.GetTempPath(), "minirp-transfer-lease-" + Guid.NewGuid().ToString("N"));
        var port = new HostPort(_ => { });
        using var channel = new ScriptValueChannel(port, staging);
        string? staleUpload = null;
        var cancelled = new CancellationTokenSource();
        var invalidProtocol = 0;
        async Task<JsonObject> Call(JsonObject request, CancellationToken token)
        {
            if (request.GetString("action") != "chunk")
                return new JsonObject { ["__minirpStream"] = true };
            staleUpload = request.GetString("upload");
            if (mode == "timeout")
                throw new HostPort.PlatformError("plugin_script", "Platform request plugin_script timed out.", timedOut: true);
            cancelled.Cancel();
            await Task.Yield();
            throw new OperationCanceledException(token);
        }
        try
        {
            await channel.Send(new JsonObject
            {
                ["action"] = "start",
                ["payloadValue"] = new JsonObject { ["data"] = new string('x', 40_000) }
            }, Call, () => invalidProtocol++, cancelled.Token);
            Assert.Fail("The cancelled frame unexpectedly completed.");
        }
        catch (Exception error) when (mode == "timeout")
        {
            Assert.IsInstanceOfType<HostPort.PlatformError>(error);
            Assert.IsTrue(((HostPort.PlatformError)error).TimedOut);
        }
        catch (OperationCanceledException) when (mode == "cancelled") { }
        Assert.AreEqual(0, invalidProtocol);
        Assert.IsNotNull(staleUpload);
        Assert.IsFalse(Directory.Exists(staging) && Directory.EnumerateFileSystemEntries(staging).Any(),
            "Cancelled transfer staging was not cleaned.");

        var late = Encoding.UTF8.GetBytes("late chunk");
        port.WriteBinary(staleUpload!, late);
        port.WriteBinary(staleUpload!, late);
        Assert.IsNull(port.TakeBinary(staleUpload!));
        Assert.ThrowsExactly<InvalidOperationException>(() => port.WriteBinary(staleUpload!, []));
        Assert.ThrowsExactly<InvalidOperationException>(() => port.WriteBinary(staleUpload!, new byte[HostPort.ChunkBytes + 1]));
        Assert.ThrowsExactly<InvalidOperationException>(() => port.WriteBinary("not-a-transfer", late));

        var completed = port.ReserveBinary();
        port.WriteBinary(completed, late);
        CollectionAssert.AreEqual(late, port.TakeBinary(completed));
        Assert.ThrowsExactly<InvalidOperationException>(() => port.WriteBinary(completed, late));

        string? freshUpload = null;
        var (reply, chunk) = await channel.Send(new JsonObject { ["action"] = "start", ["payload"] = """{"ok":true}""" },
            async (request, _) =>
            {
                if (request.GetString("action") != "chunk")
                    return new JsonObject { ["__minirpStream"] = true };
                freshUpload = request.GetString("upload");
                port.WriteBinary(freshUpload!, Encoding.UTF8.GetBytes("""{"done":true}"""));
                await Task.Yield();
                return new JsonObject { ["chunk"] = true, ["chunkDone"] = true };
            }, () => invalidProtocol++, default);
        Assert.AreEqual(0, invalidProtocol);
        Assert.IsNull(chunk);
        Assert.AreNotEqual(staleUpload, freshUpload);
        Assert.AreNotEqual(completed, freshUpload);
        Assert.IsTrue(reply.GetBoolean("done"));
        Assert.IsFalse(Directory.Exists(staging) && Directory.EnumerateFileSystemEntries(staging).Any(),
            "Completed transfer staging was not cleaned.");
    }
}
