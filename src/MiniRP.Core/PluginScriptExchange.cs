using System.Text.Json.Nodes;

namespace MiniRP.Core;

/// <summary>Owns the platform run and any bounded value transfers staged for its messages.</summary>
internal sealed class PluginScriptExchange(HostPort port, PluginIsolates.EventLoop loop, PluginIsolates.Isolate isolate,
    string stagingDirectory) : IAsyncDisposable
{
    private enum Phase { Created, Submitted, Completed }

    private readonly string run = JsonValues.NewId();
    private readonly ScriptValueChannel channel = new(port, stagingDirectory);
    private Phase phase;

    public void RequireCurrent()
    {
        if (!loop.IsCurrent(isolate)) throw new IOException("Plugin isolate was retired.");
    }

    public string StageBinary(byte[] bytes) => channel.StageBinary(bytes);

    public async Task<(JsonObject Reply, byte[]? Chunk)> Send(JsonObject request, CancellationToken token)
    {
        return await channel.Send(request, async (message, ct) =>
        {
            RequireCurrent();
            message["run"] = run;
            message["isolate"] = isolate.Id;
            try
            {
                phase = Phase.Submitted;
                return await port.CallHost("plugin_script", message, ct);
            }
            catch (Exception error) when (error is IOException or OperationCanceledException)
            {
                loop.Reset(isolate);
                throw;
            }
        }, () => loop.Reset(isolate), token);
    }

    public void Complete() => phase = Phase.Completed;

    public async ValueTask DisposeAsync()
    {
        channel.Dispose();
        if (phase == Phase.Created || !loop.IsCurrent(isolate) || loop.Token.IsCancellationRequested) return;

        using var cleanup = CancellationTokenSource.CreateLinkedTokenSource(loop.Token, isolate.Token);
        cleanup.CancelAfter(TimeSpan.FromSeconds(5));
        try
        {
            await port.CallHost("plugin_script", new()
            {
                ["run"] = run, ["isolate"] = isolate.Id, ["action"] = "finish",
                ["abort"] = phase != Phase.Completed
            }, cleanup.Token);
        }
        catch (Exception error) when (error is IOException or OperationCanceledException) { loop.Reset(isolate); }
    }
}
