using System.Text.Json.Nodes;

namespace MiniRP.Core;

/// <summary>Owns the platform run and any binary transfers staged for its next message.</summary>
internal sealed class PluginScriptExchange(HostPort port, PluginIsolates.EventLoop loop, PluginIsolates.Isolate isolate, bool binary)
    : IAsyncDisposable
{
    private enum Phase { Created, Submitted, Completed }

    private readonly string run = JsonValues.NewId();
    private readonly List<string> transfers = [];
    private Phase phase;

    public void RequireCurrent()
    {
        if (!loop.IsCurrent(isolate)) throw new IOException("Plugin isolate was retired.");
    }

    public string StageBinary(byte[] bytes)
    {
        var transfer = port.StageBinary(bytes);
        transfers.Add(transfer);
        return transfer;
    }

    public async Task<(JsonObject Reply, byte[]? Chunk)> Send(JsonObject request, CancellationToken token)
    {
        var upload = port.ReserveBinary();
        request["run"] = run;
        request["isolate"] = isolate.Id;
        request["upload"] = upload;
        JsonObject reply;
        byte[]? chunk;
        try
        {
            phase = Phase.Submitted;
            reply = await port.CallHost("plugin_script", request, token);
        }
        catch (Exception error) when (error is IOException or OperationCanceledException)
        {
            loop.Reset(isolate);
            throw;
        }
        finally
        {
            chunk = port.TakeBinary(upload);
            ReleaseTransfers();
        }
        return (reply, chunk);
    }

    public void Complete() => phase = Phase.Completed;

    public async ValueTask DisposeAsync()
    {
        ReleaseTransfers();
        if (phase == Phase.Created || !loop.IsCurrent(isolate) || loop.Token.IsCancellationRequested) return;

        using var cleanup = CancellationTokenSource.CreateLinkedTokenSource(loop.Token, isolate.Token);
        cleanup.CancelAfter(TimeSpan.FromSeconds(5));
        try
        {
            await port.CallHost("plugin_script", new()
            {
                ["run"] = run, ["isolate"] = isolate.Id, ["action"] = "finish",
                ["abort"] = binary && phase != Phase.Completed
            }, cleanup.Token);
        }
        catch (Exception error) when (error is IOException or OperationCanceledException) { loop.Reset(isolate); }
    }

    private void ReleaseTransfers()
    {
        foreach (var transfer in transfers) port.TakeBinary(transfer);
        transfers.Clear();
    }
}
