using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;
using System.Threading.Channels;
using MiniRP.Protocol;

namespace MiniRP.Cli;

/// <summary>Owns the desktop engine, platform I/O, request correlation and event stream.</summary>
internal sealed class DesktopBackend : IDesktopBackend, IAsyncDisposable
{
    private readonly NativeCore core;
    private readonly PlatformHost platform;
    private readonly CancellationTokenSource shutdown = new();
    private readonly ConcurrentDictionary<string, TaskCompletionSource<JsonObject>> queries = new();
    private readonly object publication = new();
    private readonly List<Channel<JsonObject[]>> subscribers = [];
    private readonly Task pump;

    public DesktopBackend(string root, EnvironmentSettings settings, BrowserHost browser, DesktopSecretStorage secrets, bool web)
    {
        core = new(root, seedDefaultPreset: false);
        platform = new(core.Send, core.TakeBinary, core.WriteBinary, browser, root, secrets, settings.ResearchDefault);
        Send(settings.Configure(web));
        var image = Environment.GetEnvironmentVariable("MINIRP_CONTAINER_IMAGE") ?? Path.Combine(AppContext.BaseDirectory, "container-image");
        if (File.Exists(Path.Combine(image, "ROOM_VM"))) Send(new() { ["op"] = "_container_available" });
        if (File.Exists(AssetCommandHost.Executable("curl"))) Send(new() { ["op"] = "_curl_available" });
        if (File.Exists(AssetCommandHost.Executable("ffmpeg")) && File.Exists(AssetCommandHost.Executable("ffprobe")))
            Send(new() { ["op"] = "_ffmpeg_available" });
        pump = Task.Run(Pump);
    }

    public void SetInteractions(Func<JsonObject, CancellationToken, Task<JsonObject>>? picker,
        Func<JsonObject, CancellationToken, Task<JsonObject>>? openUi = null)
    {
        platform.Picker = picker;
        platform.OpenUi = openUi;
    }

    public void Send(JsonObject command)
    {
        try { core.Send(command); }
        catch (NativeCoreDispatchException error) { throw new DesktopCommandException(error.Error); }
    }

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

    public async IAsyncEnumerable<JsonObject[]> Listen([EnumeratorCancellation] CancellationToken cancellation)
    {
        var subscriber = Channel.CreateBounded<JsonObject[]>(128);
        lock (publication) subscribers.Add(subscriber);
        try
        {
            await foreach (var batch in subscriber.Reader.ReadAllAsync(cancellation)) yield return batch;
        }
        finally { lock (publication) subscribers.Remove(subscriber); }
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
        lock (publication)
        {
            // Leave events in the engine during the handoff from the terminal to the web session.
            if (subscribers.Count == 0 && queries.IsEmpty) return;
            var output = new List<JsonObject>();
            foreach (var item in core.Poll().OfType<JsonObject>())
                if (!platform.Handle(item) && !CompleteQuery(item)) output.Add(item);
            if (output.Count == 0) return;
            var batch = output.ToArray();
            for (var i = subscribers.Count - 1; i >= 0; i--)
            {
                var listener = subscribers[i];
                // A frontend can retain or project an event without changing another frontend's copy.
                var snapshot = i == 0 ? batch : batch.Select(item => (JsonObject)item.DeepClone()).ToArray();
                if (listener.Writer.TryWrite(snapshot)) continue;
                listener.Writer.TryComplete();
                subscribers.RemoveAt(i);
            }
        }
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
            // Frontends also consume room and turn acknowledgements via the event feed.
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
            lock (publication)
                foreach (var subscriber in subscribers) subscriber.Writer.TryComplete();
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
