using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO.Pipes;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;
using System.Threading.Channels;
using MiniRP.Protocol;

namespace MiniRP.Cli;

/// <summary>The frontend's connection to the process that owns the workspace.</summary>
internal sealed class DesktopBackendProcess : IDesktopBackend, IAsyncDisposable
{
    private readonly Process process;
    private readonly DesktopProcessPipe pipe;
    private readonly Channel<JsonObject[]> events = Channel.CreateBounded<JsonObject[]>(128);
    private readonly ConcurrentDictionary<string, Action<CefInstallProgress>> progress = new();
    private readonly Task output;
    private readonly Task errors;
    public Func<JsonObject, CancellationToken, Task<JsonObject>>? Picker { get; set; }
    public Func<long, Func<Action<CefInstallProgress>, CancellationToken, Task<string>>, CancellationToken, Task<string>>? BrowserSetup { get; set; }

    private DesktopBackendProcess(Process process, DesktopProcessPipe pipe, Task output, Task errors)
    {
        this.process = process;
        this.pipe = pipe;
        this.output = output;
        this.errors = errors;
        pipe.Start(Receive, Observe);
        _ = CompleteEvents();
    }

    internal static async Task<DesktopBackendProcess> Start(string root, string browserData, bool web, CancellationToken token)
    {
        var name = "minirp-" + Guid.NewGuid().ToString("N");
        var server = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        var start = new ProcessStartInfo(Environment.ProcessPath ?? throw new IOException("Could not locate the MiniRP launcher."))
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true
        };
        if (Path.GetFileNameWithoutExtension(start.FileName).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
            start.ArgumentList.Add(Assembly.GetEntryAssembly()!.Location);
        foreach (var argument in new[] { "--desktop-backend", root, name, browserData, web ? "web" : "terminal" })
            start.ArgumentList.Add(argument);

        Process? child = null;
        DesktopBackendProcess? connection = null;
        try
        {
            child = Process.Start(start) ?? throw new IOException("Could not start the desktop backend.");
            var output = Relay(child.StandardOutput, Console.Out);
            var errors = Relay(child.StandardError, Console.Error);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromSeconds(30));
            var connected = server.WaitForConnectionAsync(timeout.Token);
            var exited = child.WaitForExitAsync(timeout.Token);
            if (await Task.WhenAny(connected, exited) == exited && child.HasExited)
            {
                await errors;
                throw new IOException("The desktop backend exited before it connected.");
            }
            await connected;
            connection = new(child, new(server), output, errors);
            await connection.pipe.Call("ready", token: timeout.Token);
            return connection;
        }
        catch
        {
            if (connection is not null) await connection.DisposeAsync();
            else
            {
                server.Dispose();
                if (child is not null)
                {
                    Kill(child);
                    child.Dispose();
                }
            }
            throw;
        }
    }

    public void Send(JsonObject command) => pipe.Call("send", command).GetAwaiter().GetResult();
    public Task<JsonObject> Query(JsonObject command, CancellationToken cancellation) => pipe.Call("query", command, cancellation);

    public byte[] TakeBinary(string transfer) => Convert.FromBase64String(
        pipe.Call("binary", new() { ["transfer"] = transfer }).GetAwaiter().GetResult().GetString("data"));

    public async IAsyncEnumerable<JsonObject[]> Listen([EnumeratorCancellation] CancellationToken cancellation)
    {
        await pipe.Call("subscribe", token: cancellation).ConfigureAwait(false);
        try
        {
            await foreach (var batch in events.Reader.ReadAllAsync(cancellation).ConfigureAwait(false)) yield return batch;
        }
        finally
        {
            try { await pipe.Call("unsubscribe").ConfigureAwait(false); }
            catch (DesktopCommandException) { }
        }
    }

    internal Task<JsonObject> OpenWeb(bool noOpen, bool windowed, JsonObject? ready,
        (string Preset, string Chat, string Conversation) selection, CancellationToken token) =>
        pipe.Call("web", new() { ["no_open"] = noOpen, ["windowed"] = windowed, ["ready"] = ready?.DeepClone(),
            ["preset"] = selection.Preset, ["chat"] = selection.Chat, ["conversation"] = selection.Conversation }, token);

    private async Task CompleteEvents()
    {
        await pipe.Completion.ConfigureAwait(false);
        events.Writer.TryComplete();
    }

    private async Task<JsonObject> Receive(string method, JsonObject message, CancellationToken token)
    {
        if (method == "picker")
            return await (Picker ?? throw new InvalidOperationException("The terminal picker is unavailable."))(message, token).ConfigureAwait(false);
        if (method == "browser_setup")
        {
            var setup = BrowserSetup ?? throw BrowserSetupUi.Deferred();
            var id = message.GetString("install");
            async Task<string> Install(Action<CefInstallProgress> onProgress, CancellationToken cancellation)
            {
                progress[id] = onProgress;
                try
                {
                    var result = await pipe.Call("browser_download", new() { ["install"] = id }, cancellation).ConfigureAwait(false);
                    return result.GetString("path");
                }
                finally { progress.TryRemove(id, out _); }
            }
            return new() { ["path"] = await setup(message["total"]?.GetValue<long>() ?? 0, Install, token).ConfigureAwait(false) };
        }
        throw new InvalidOperationException("The desktop callback is unavailable.");
    }

    private void Observe(JsonObject notice)
    {
        if (notice["events"] is JsonArray batch)
        {
            if (!events.Writer.TryWrite(batch.OfType<JsonObject>().ToArray()))
                events.Writer.TryComplete(new IOException("The terminal event feed fell behind."));
        }
        else if (progress.TryGetValue(notice.GetString("install"), out var update))
            update(new(notice.GetString("phase"), notice["received"]?.GetValue<long>() ?? 0, notice["total"]?.GetValue<long>() ?? 0));
    }

    private static async Task Relay(StreamReader reader, TextWriter writer)
    {
        while (await reader.ReadLineAsync().ConfigureAwait(false) is { } line)
            await writer.WriteLineAsync(line).ConfigureAwait(false);
    }

    private static void Kill(Process process)
    {
        try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
        catch (InvalidOperationException) { }
    }

    public async ValueTask DisposeAsync()
    {
        await pipe.DisposeAsync().ConfigureAwait(false);
        try { await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10)).ConfigureAwait(false); }
        catch (TimeoutException) { Kill(process); }
        finally
        {
            await Task.WhenAll(output, errors).ConfigureAwait(false);
            process.Dispose();
        }
    }
}
