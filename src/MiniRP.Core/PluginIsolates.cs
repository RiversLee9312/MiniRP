using System.Text.Json.Nodes;
using System.Threading.Channels;
using Invocation = MiniRP.Core.PluginRuntime.Invocation;

namespace MiniRP.Core;

internal sealed class PluginIsolates(object packageGate, CancellationToken stopping, HostPort hostPort, Action<JsonObject> emitEvent,
    Func<PluginPackage, bool> isCurrent, Func<Invocation, bool> canDispatch,
    Func<Invocation, CancellationToken, Task<JsonNode?>> invoke, Action<string, string> fault)
{
    private readonly HostPort port = hostPort;
    private readonly Action<JsonObject> emit = emitEvent;
    private readonly Dictionary<string, EventLoop> loops = new(StringComparer.Ordinal);
    private readonly List<Task> retirements = [];
    private CancellationToken Stopping { get; } = stopping;

    private static readonly Lazy<string> Bootstrap = new(() => PluginRuntime.Resource("MiniRP.WebStreams.js") + "\n" + PluginCompiler.ReadBundle("MiniRP.Binary.br") + "\n" + PluginRuntime.Resource("MiniRP.StreamHelpers.js") + "\n" + PluginRuntime.Resource("MiniRP.Binary.js") + "\n" + PluginRuntime.Resource("MiniRP.Expressions.js") + "\n" + PluginRuntime.Resource("MiniRP.Library.js") + "\n" + PluginRuntime.Resource("MiniRP.Flows.js") + "\n" + PluginRuntime.Resource("MiniRP.Patch.js") + "\n" + PluginRuntime.Resource("MiniRP.SkillClient.js") + "\n" + PluginRuntime.Resource("MiniRP.TaskClient.js") + "\n" + PluginRuntime.Resource("MiniRP.PluginBootstrap.js"));
    private static readonly Lazy<string> WebCrypto = new(() => PluginRuntime.Resource("MiniRP.PluginWebCrypto.js"));
    private static readonly Lazy<string> WebCryptoProvider = new(() => PluginRuntime.Resource("MiniRP.PluginWebCryptoProvider.js"));

    internal static JsonObject LoadRequest(string id, string? bootstrap = null) => new()
    {
        ["action"] = "load", ["isolate"] = id, ["bootstrap"] = bootstrap ?? Bootstrap.Value,
        ["web_crypto"] = WebCrypto.Value, ["web_crypto_provider"] = WebCryptoProvider.Value
    };

    public void Retire(PluginPackage[] former, PluginPackage[] installed, Func<string, Task> revokeAssets)
    {
        retirements.RemoveAll(task => task.IsCompletedSuccessfully);
        var live = installed.Select(item => item.Generation).ToHashSet(StringComparer.Ordinal);
        foreach (var package in former.Where(package => !live.Contains(package.Generation)))
        {
            if (loops.Remove(package.Generation, out var loop)) retirements.Add(loop.Stop());
            retirements.Add(revokeAssets(package.Generation));
        }
    }

    public EventLoop? For(PluginPackage package)
    {
        lock (packageGate)
        {
            if (Stopping.IsCancellationRequested || !package.Enabled || !isCurrent(package)) return null;
            if (loops.TryGetValue(package.Generation, out var existing)) return existing;
            var created = new EventLoop(this);
            loops.Add(package.Generation, created);
            created.Start();
            return created;
        }
    }

    public Task Stop()
    {
        lock (packageGate)
        {
            Task[] retired = [.. retirements, .. loops.Values.Select(loop => loop.Stop())];
            loops.Clear();
            return Task.WhenAll(retired);
        }
    }

    internal sealed class PendingEvent(Invocation invocation, CancellationTokenSource cancellation, IDisposable lease) : IDisposable
    {
        internal Invocation Invocation => invocation;
        internal CancellationToken Token => cancellation.Token;

        public void Dispose()
        {
            lease.Dispose();
            cancellation.Dispose();
        }
    }

    private async Task ReadEvents(ChannelReader<PendingEvent> reader, CancellationToken token)
    {
        try
        {
            await foreach (var item in reader.ReadAllAsync(token))
            {
                using var pending = item;
                var invocation = pending.Invocation;
                try
                {
                    if (pending.Token.IsCancellationRequested) continue;
                    if (invocation.Committed is { } committed && !await committed.WaitAsync(pending.Token)) continue;
                    if (!canDispatch(invocation)) continue;
                    using var timeout = CancellationTokenSource.CreateLinkedTokenSource(pending.Token);
                    if (invocation.HookDelivery) timeout.CancelAfter(TimeSpan.FromSeconds(10));
                    await invoke(invocation, timeout.Token);
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested) { break; }
                catch (OperationCanceledException) when (pending.Token.IsCancellationRequested) { }
                catch (OperationCanceledException) { fault(invocation.Package.Id, "Plugin handler was cancelled or timed out."); }
                catch (Exception error) { fault(invocation.Package.Id, error.Message); }
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        finally
        {
            while (reader.TryRead(out var pending)) pending.Dispose();
        }
    }

    internal sealed class Isolate
    {
        private readonly CancellationTokenSource retired = new();
        public string Id { get; }
        public Task Ready { get; }
        public CancellationToken Token { get; }

        public Isolate(string id, Task ready)
        {
            Id = id;
            Ready = ready;
            Token = retired.Token;
        }

        public void Retire()
        {
            retired.Cancel();
            retired.Dispose();
        }
    }

    internal sealed class EventLoop(PluginIsolates owner)
    {
        internal const int Capacity = 128;
        private readonly CancellationTokenSource source = CancellationTokenSource.CreateLinkedTokenSource(owner.Stopping);
        public readonly Channel<PendingEvent> Queue = Channel.CreateBounded<PendingEvent>(new BoundedChannelOptions(Capacity)
        {
            SingleReader = true,
            FullMode = BoundedChannelFullMode.Wait
        });
        public bool HasCapacity(int count) => count >= 0 && Queue.Reader.Count <= Capacity - count;
        public CancellationToken Token { get; private set; }
        private Task worker = Task.CompletedTask;
        private readonly object loadGate = new();
        private Isolate? isolate;
        private bool retiring;

        public void Start()
        {
            Token = source.Token;
            // A long-lived isolate serves unrelated invocations. Only the queued
            // invocation may supply caller identity, never the thread that warmed the isolate.
            using var detached = ExecutionContext.SuppressFlow();
            worker = Task.Run(() => owner.ReadEvents(Queue.Reader, Token));
        }

        public Isolate EnsureIsolate(PluginPackage package)
        {
            lock (loadGate)
            {
                if (retiring) throw new OperationCanceledException(Token);
                if (isolate is { } current)
                {
                    if (!current.Ready.IsFaulted && !current.Ready.IsCanceled) return current;
                    Reset(current);
                }
                var id = JsonValues.NewId();
                return isolate = new(id, LoadIsolate(id, package));
            }
        }


        public bool IsCurrent(Isolate previous)
        {
            lock (loadGate) return isolate == previous;
        }

        public void Reset(Isolate previous)
        {
            lock (loadGate)
            {
                if (isolate != previous) return;
                isolate = null;
                owner.emit(new() { ["kind"] = "plugin_isolate_close", ["isolate"] = previous.Id });
            }
            previous.Retire();
        }

        private async Task LoadIsolate(string id, PluginPackage package)
        {
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(Token);
            deadline.CancelAfter(TimeSpan.FromSeconds(15));
            var request = LoadRequest(id, Bootstrap.Value);
            if (package.Modules is { } sources)
            {
                request["entry"] = package.Manifest.GetString("entry");
                var modules = new JsonObject();
                foreach (var (path, source) in sources) modules[path] = source;
                request["modules"] = modules;
            }
            else request["source"] = package.Source;
            await owner.port.CallHost("plugin_script", request, deadline.Token);
        }

        public async Task Stop()
        {
            Task cancelled;
            lock (loadGate)
            {
                retiring = true;
                Queue.Writer.TryComplete();
                cancelled = source.CancelAsync();
                if (isolate is { } current) Reset(current);
            }
            await cancelled;
            await worker;
            source.Dispose();
        }
    }
}
