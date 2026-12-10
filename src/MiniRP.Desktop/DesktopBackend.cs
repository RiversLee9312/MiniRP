using System.Collections.Concurrent;
using System.Text.Json.Nodes;
using System.Threading.Channels;
using MiniRP.Protocol;

namespace MiniRP.Desktop;

/// <summary>Owns the desktop engine, platform I/O, request correlation and event stream.</summary>
internal sealed class DesktopBackend : IAsyncDisposable
{
    private readonly NativeCore core;
    private readonly PlatformHost platform;
    private readonly CancellationTokenSource shutdown = new();
    private readonly ConcurrentDictionary<string, TaskCompletionSource<JsonObject>> queries = new();
    private readonly Channel<JsonObject[]> events = Channel.CreateBounded<JsonObject[]>(new BoundedChannelOptions(128)
    {
        SingleReader = true, SingleWriter = true
    });
    private Task pump = Task.CompletedTask;

    public DesktopBackend(string root, EnvironmentSettings settings, BrowserHost browser, DesktopSecretStorage secrets)
    {
        core = new(root);
        platform = new(core.Send, core.TakeBinary, core.WriteBinary, browser, root, secrets, settings.ResearchDefault);
        Send(settings.Configure());
        var image = Environment.GetEnvironmentVariable("MINIRP_CONTAINER_IMAGE") ?? Path.Combine(AppContext.BaseDirectory, "container-image");
        if (File.Exists(Path.Combine(image, "ROOM_VM"))) Send(new() { ["op"] = "_container_available" });
        if (File.Exists(AssetCommandHost.Executable("curl"))) Send(new() { ["op"] = "_curl_available" });
        if (File.Exists(AssetCommandHost.Executable("ffmpeg")) && File.Exists(AssetCommandHost.Executable("ffprobe")))
            Send(new() { ["op"] = "_ffmpeg_available" });
    }

    public void SetInteractions(Func<JsonObject, CancellationToken, Task<JsonObject>>? picker,
        Func<JsonObject, CancellationToken, Task<JsonObject>>? openUi)
    {
        platform.Picker = picker;
        platform.OpenUi = openUi;
    }

    public void Send(JsonObject command) => core.Send(command);

    public byte[] TakeBinary(string transfer) => core.TakeBinary(transfer);

    public async Task<JsonObject> Query(JsonObject command, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        var operation = command.GetString("op");
        var id = (operation is "asset_open" or "display_asset_open" or "preset_background_open" or "preset_avatar_open" or "asset_pull"
            ? "asset:" : "query:") + Guid.NewGuid().ToString("N");
        var completion = new TaskCompletionSource<JsonObject>(TaskCreationOptions.RunContinuationsAsynchronously);
        queries[id] = completion;
        try
        {
            var request = (JsonObject)command.DeepClone();
            request["request"] = id;
            Send(request);
            using var registration = cancellation.Register(() => completion.TrySetCanceled(cancellation));
            var result = await completion.Task;
            if (result.GetString("kind") == "cancelled") throw new OperationCanceledException();
            if (result.GetString("kind") is "error" or "models_error" || result.GetString("error").Length > 0)
                throw new DesktopCommandException(result);
            return result;
        }
        finally { queries.TryRemove(id, out _); }
    }

    public IAsyncEnumerable<JsonObject[]> Listen(CancellationToken cancellation)
    {
        // Start polling once WebSession has installed its platform callbacks.
        pump = Task.Run(Pump);
        return events.Reader.ReadAllAsync(cancellation);
    }

    private async Task Pump()
    {
        try
        {
            while (!shutdown.IsCancellationRequested)
            {
                Poll();
                await Task.Delay(24, shutdown.Token);
            }
        }
        catch (OperationCanceledException) when (shutdown.IsCancellationRequested) { }
    }

    private void Poll()
    {
        var output = new List<JsonObject>();
        foreach (var item in core.Poll().OfType<JsonObject>())
            if (!platform.Handle(item) && !CompleteQuery(item)) output.Add(item);
        if (output.Count > 0 && !events.Writer.TryWrite(output.ToArray())) events.Writer.TryComplete();
    }

    private bool CompleteQuery(JsonObject item)
    {
        var id = item.GetString("request");
        var kind = item.GetString("kind");
        if (id.StartsWith("asset:", StringComparison.Ordinal))
        {
            if (queries.TryGetValue(id, out var asset) && asset.TrySetResult(item)) return true;
            if (item["result"] is JsonObject reply)
            {
                if (reply.GetString("handle") is { Length: > 0 } handle)
                    Send(new() { ["op"] = "asset_close", ["handle"] = handle });
                if (reply.GetString("transfer") is { Length: > 0 } transfer) core.DiscardBinary(transfer);
            }
            return true;
        }

        var query = id.StartsWith("query:", StringComparison.Ordinal);
        if (query && kind is not ("models_loading" or "busy") && queries.TryGetValue(id, out var pending))
        {
            // WebSession also consumes room and turn acknowledgements via the event stream.
            var delivered = pending.TrySetResult((JsonObject)item.DeepClone());
            if (kind == "error" && delivered) return true;
        }
        // A turn may fail after its submission query returned message_accepted.
        return query && kind is ("chat_search" or "transcript_page" or "preset_activity" or "ensemble_archive" or
            "ensemble_member_trace" or "ensemble_presence_updated" or "memory" or "models" or "models_error" or
            "model_effort_levels" or "plugin_page" or "plugin");
    }

    public async ValueTask DisposeAsync()
    {
        shutdown.Cancel();
        try { await pump; }
        finally
        {
            events.Writer.TryComplete();
            foreach (var item in queries.Values) item.TrySetCanceled();
            try { await platform.DisposeAsync(); }
            finally
            {
                core.Dispose();
                shutdown.Dispose();
            }
        }
    }
}
