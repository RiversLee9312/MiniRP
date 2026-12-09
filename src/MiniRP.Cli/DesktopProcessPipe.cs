using System.Collections.Concurrent;
using System.Text;
using System.Text.Json.Nodes;
using MiniRP.Protocol;

namespace MiniRP.Cli;

// The launcher creates a private pipe. Requests and callbacks use the same connection.
internal sealed class DesktopProcessPipe(Stream stream) : IAsyncDisposable
{
    private readonly StreamReader input = new(stream, new UTF8Encoding(false), leaveOpen: true);
    private readonly StreamWriter output = new(stream, new UTF8Encoding(false), leaveOpen: true) { AutoFlush = true };
    private readonly SemaphoreSlim writing = new(1);
    private readonly CancellationTokenSource disconnected = new();
    private readonly ConcurrentDictionary<string, TaskCompletionSource<JsonObject>> replies = new();
    private readonly ConcurrentDictionary<string, Incoming> incoming = new();
    private long next;

    private sealed class Incoming(CancellationTokenSource cancellation)
    {
        public CancellationTokenSource Cancellation { get; } = cancellation;
        public Task Finished { get; set; } = Task.CompletedTask;
    }

    public Task Completion { get; private set; } = Task.CompletedTask;

    public void Start(Func<string, JsonObject, CancellationToken, Task<JsonObject>> dispatch, Action<JsonObject>? notice = null) =>
        Completion = Read(dispatch, notice);

    public async Task<JsonObject> Call(string method, JsonObject? arguments = null, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if (disconnected.IsCancellationRequested) throw ConnectionClosed();
        var id = Interlocked.Increment(ref next).ToString(System.Globalization.CultureInfo.InvariantCulture);
        var reply = new TaskCompletionSource<JsonObject>(TaskCreationOptions.RunContinuationsAsynchronously);
        replies[id] = reply;
        try
        {
            await Write(new() { ["type"] = "call", ["id"] = id, ["method"] = method,
                ["arguments"] = arguments?.DeepClone() }, disconnected.Token).ConfigureAwait(false);
            var message = await reply.Task.WaitAsync(token).ConfigureAwait(false);
            if (message.GetBoolean("cancelled")) throw new OperationCanceledException();
            if (message.GetBoolean("browser_deferred")) throw BrowserSetupUi.Deferred();
            if (message["error"] is JsonObject error) throw new DesktopCommandException(error);
            return message.GetObject("result");
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            try { await Write(new() { ["type"] = "cancel", ["id"] = id }, disconnected.Token).ConfigureAwait(false); }
            catch (Exception error) when (error is IOException or OperationCanceledException or ObjectDisposedException) { }
            throw;
        }
        catch (Exception error) when (error is IOException and not BrowserSetupDeferredException or ObjectDisposedException ||
            error is OperationCanceledException && disconnected.IsCancellationRequested)
        {
            throw ConnectionClosed();
        }
        finally { replies.TryRemove(id, out _); }
    }

    public Task Notify(JsonObject message, CancellationToken token) =>
        Write(new() { ["type"] = "notice", ["message"] = message }, token);

    private async Task Read(Func<string, JsonObject, CancellationToken, Task<JsonObject>> dispatch, Action<JsonObject>? notice)
    {
        try
        {
            while (await input.ReadLineAsync(disconnected.Token).ConfigureAwait(false) is { } line)
            {
                var message = JsonValues.ParseObject(line);
                var id = message.GetString("id");
                switch (message.GetString("type"))
                {
                    case "call":
                        var call = new Incoming(CancellationTokenSource.CreateLinkedTokenSource(disconnected.Token));
                        if (!incoming.TryAdd(id, call)) { call.Cancellation.Dispose(); break; }
                        call.Finished = Reply(id, call, message, dispatch);
                        break;
                    case "cancel":
                        if (incoming.TryGetValue(id, out var active))
                            try { await active.Cancellation.CancelAsync().ConfigureAwait(false); }
                            catch (ObjectDisposedException) { }
                        break;
                    case "reply":
                        if (replies.TryGetValue(id, out var response)) response.TrySetResult(message);
                        break;
                    case "notice": notice?.Invoke(message.GetObject("message")); break;
                }
            }
        }
        catch (Exception error) when (error is IOException or System.Text.Json.JsonException or OperationCanceledException or ObjectDisposedException) { }
        finally
        {
            await disconnected.CancelAsync().ConfigureAwait(false);
            foreach (var response in replies.Values) response.TrySetException(ConnectionClosed());
        }
    }

    private async Task Reply(string id, Incoming call, JsonObject message,
        Func<string, JsonObject, CancellationToken, Task<JsonObject>> dispatch)
    {
        var reply = new JsonObject { ["type"] = "reply", ["id"] = id };
        try
        {
            try { reply["result"] = await dispatch(message.GetString("method"), message.GetObject("arguments"), call.Cancellation.Token).ConfigureAwait(false); }
            catch (OperationCanceledException) { reply["cancelled"] = true; }
            catch (BrowserSetupDeferredException) { reply["browser_deferred"] = true; }
            catch (DesktopCommandException error) { reply["error"] = error.Error.DeepClone(); }
            catch (Exception error) { reply["error"] = JsonValues.Error(error.Message); }
            await Write(reply, disconnected.Token).ConfigureAwait(false);
        }
        catch (Exception error) when (error is IOException or OperationCanceledException or ObjectDisposedException) { }
        finally
        {
            incoming.TryRemove(id, out _);
            call.Cancellation.Dispose();
        }
    }

    private async Task Write(JsonObject message, CancellationToken token)
    {
        await writing.WaitAsync(token).ConfigureAwait(false);
        try { await output.WriteLineAsync(JsonValues.Serialize(message).AsMemory(), disconnected.Token).ConfigureAwait(false); }
        finally { writing.Release(); }
    }

    private static DesktopCommandException ConnectionClosed() => new(JsonValues.Error("The desktop backend disconnected."));

    public async ValueTask DisposeAsync()
    {
        await disconnected.CancelAsync().ConfigureAwait(false);
        stream.Dispose();
        await Completion.ConfigureAwait(false);
        await Task.WhenAll(incoming.Values.Select(request => request.Finished)).ConfigureAwait(false);
        input.Dispose();
        disconnected.Dispose();
    }
}
