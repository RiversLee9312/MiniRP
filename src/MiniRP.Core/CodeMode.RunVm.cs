using System.Text.Json.Nodes;

namespace MiniRP.Core;

internal static partial class CodeMode
{
    internal sealed class RunVm(HostPort port)
    {
        // A speculative Context holds a real V8Runtime until a tool consumes it
        // or the Run ends. Limit these additional runtimes without making model
        // requests wait for a slot.
        private static readonly SemaphoreSlim warmSlots = new(2, 2);
        private sealed record WarmResult(string Run, string? Previous, string Catalog);
        private sealed record WarmAddress(string Isolate, string Context, long Epoch, string Run);
        internal abstract record Preparation
        {
            internal sealed record Cold : Preparation;
            internal sealed record Reserved(string Run) : Preparation;
            internal sealed record Reuse : Preparation;
        }

        // The isolate can survive a context reset. A running context cannot
        // be reused until both the durable snapshot and the VM commit succeed.
        internal sealed record SavedContext(string Snapshot, string Catalog);
        private abstract record Context;
        private sealed record Unallocated : Context;
        private sealed record EmptyIsolate : Context;
        private sealed record Warming(WarmJob Job) : Context;
        private sealed record Executing : Context;
        private sealed record Reusable(SavedContext Saved) : Context;
        private sealed record Staged(string Run, SavedContext Next) : Context;
        private sealed record Committing : Context;
        private sealed record Resetting : Context;

        private sealed class WarmJob(CancellationTokenSource cancellation, Task<WarmResult?> completion) : IDisposable
        {
            internal Task<WarmResult?> Completion { get; } = completion;

            internal void Cancel()
            {
                try { cancellation.Cancel(); }
                catch (AggregateException) { }
            }

            // Called only after the worker completes, even when the Run did not
            // execute a tool and has already returned its reply.
            public void Dispose()
            {
                cancellation.Dispose();
                warmSlots.Release();
            }
        }

        private Context state = new Unallocated();
        private string isolate = WorkspaceIds.New();
        private string context = "";
        private long epoch;

        internal string Isolate => isolate;

        internal void TryWarm(MemoryDb database, AgentSkill.Turn active, CancellationToken token)
        {
            if (state is not (Unallocated or EmptyIsolate) || token.IsCancellationRequested ||
                !warmSlots.Wait(0)) return;

            CancellationTokenSource? cancellation = null;
            try
            {
                var skills = active.CodeSkills();
                var catalog = Catalog(skills, true);
                MarkLoading();
                // Reserve the guest's cell identity for the potential first
                // exec. Its actual HarnessExecution is created only on dispatch.
                var address = new WarmAddress(isolate, context, epoch, WorkspaceIds.New());
                cancellation = CancellationTokenSource.CreateLinkedTokenSource(token, port.Lifetime);
                var warmToken = cancellation.Token;
                Task<WarmResult?> Schedule() =>
                    Task.Run(() => Warm(database, address, skills, catalog, warmToken));
                Task<WarmResult?> completion;
                if (ExecutionContext.IsFlowSuppressed()) completion = Schedule();
                else
                {
                    using var suppressed = ExecutionContext.SuppressFlow();
                    completion = Schedule();
                }
                state = new Warming(new(cancellation, completion));
            }
            catch (Exception)
            {
                cancellation?.Dispose();
                // Warming is optional. The ordinary tool path will initialize a
                // fresh Context, and a tool-free Run can still complete normally.
                warmSlots.Release();
                LabTrace.Record("core.run_vm_prewarm_failed", LabTrace.Begin());
            }
        }

        private async Task<WarmResult?> Warm(MemoryDb database, WarmAddress address, JsonObject skills,
            string catalog, CancellationToken token)
        {
            var started = LabTrace.Begin();
            try
            {
                token.ThrowIfCancellationRequested();
                var previous = database.Get(SessionKey);
                var state = ReadSnapshot(previous);
                token.ThrowIfCancellationRequested();
                await SendLoad(port, address.Isolate, Send, runVm: true);

                var payload = new JsonObject
                {
                    ["skills"] = skills.DeepClone(), ["liveSkills"] = true, ["persist"] = true
                };
                if (state is not null) payload["previous"] = state;
                var reply = await Send(new() { ["action"] = "prepare", ["payload"] = JsonValues.Serialize(payload) });
                return reply.GetBoolean("prepared") ? new(address.Run, previous, catalog) : null;
            }
            catch (Exception)
            {
                LabTrace.Record("core.run_vm_prewarm_failed", LabTrace.Begin());
                return null;
            }
            finally { LabTrace.Record("core.run_vm_prewarm", started); }

            async Task<JsonObject> Send(JsonObject request)
            {
                // Use the captured address rather than mutable RunVm state. A
                // retiring Run/Context cannot redirect a delayed warm request.
                request["isolate"] = address.Isolate;
                request["run"] = address.Run;
                request["run_vm"] = true;
                request["run_vm_context"] = address.Context;
                request["run_vm_epoch"] = address.Epoch;
                var sent = LabTrace.Begin();
                if (sent != 0) request["lab_enqueued_us"] = sent;
                try { return await port.CallHost("plugin_script", request, token, TimeSpan.FromSeconds(30)); }
                finally { LabTrace.Record("core.run_vm_prewarm_" + request.GetString("action"), sent); }
            }
        }

        internal async Task<Preparation> Prepare(string? previous, string catalog, CancellationToken token)
        {
            if (state is Reusable { Saved: var ready } && previous == ready.Snapshot && catalog == ready.Catalog)
            {
                state = new Executing();
                LabTrace.Record("core.run_vm_hit", LabTrace.Begin());
                return new Preparation.Reuse();
            }
            if (state is Warming warming)
            {
                var job = warming.Job;
                var waited = LabTrace.Begin();
                WarmResult? prepared;
                try { prepared = await job.Completion.WaitAsync(token); }
                finally { LabTrace.Record("core.run_vm_prewarm_wait", waited); }
                if (!ReferenceEquals(state, warming)) throw new OperationCanceledException("The prepared context was retired.");
                state = new Executing();
                job.Dispose();
                if (prepared is not null && prepared.Previous == previous && prepared.Catalog == catalog)
                {
                    LabTrace.Record("core.run_vm_prewarm_hit", LabTrace.Begin());
                    return new Preparation.Reserved(prepared.Run);
                }
            }
            await Reset();
            LabTrace.Record("core.run_vm_cold", LabTrace.Begin());
            return new Preparation.Cold();
        }

        internal void MarkLoading()
        {
            context = WorkspaceIds.New();
            epoch++;
            state = new Executing();
            LabTrace.Record("core.run_vm_load", LabTrace.Begin());
        }

        internal void Address(JsonObject request)
        {
            request["run_vm"] = true;
            request["run_vm_context"] = context;
            request["run_vm_epoch"] = epoch;
        }

        internal void StageCommit(string run, SavedContext saved)
        {
            if (state is not Executing) throw new InvalidOperationException("No Code Mode execution to commit.");
            state = new Staged(run, saved);
        }

        internal async Task CommitStaged()
        {
            if (state is not Staged commit) return;
            var committing = new Committing();
            state = committing;
            try
            {
                var started = LabTrace.Begin();
                await Request("commit", commit.Run);
                if (ReferenceEquals(state, committing)) state = new Reusable(commit.Next);
                LabTrace.Record("core.run_vm_commit", started);
            }
            catch (Exception error) when (error is IOException or InvalidOperationException or OperationCanceledException)
            {
                // Persistence already succeeded. A lost commit only invalidates
                // the optimization; it must never replay or fail the durable exec.
                if (ReferenceEquals(state, committing)) await Reset();
            }
        }

        internal async Task Reset()
        {
            if (state is Unallocated or EmptyIsolate or Resetting) return;
            var former = state;
            var resetting = new Resetting();
            state = resetting;
            if (former is Warming { Job: var job })
            {
                job.Cancel();
                try { await job.Completion; }
                finally { job.Dispose(); }
                if (!ReferenceEquals(state, resetting)) return;
            }
            var started = LabTrace.Begin();
            try
            {
                await Request("reset_context", WorkspaceIds.New());
                if (ReferenceEquals(state, resetting)) state = new EmptyIsolate();
            }
            catch (Exception error) when (error is IOException or InvalidOperationException or OperationCanceledException)
            {
                // An unacknowledged reset makes the entire isolate suspect.
                if (!ReferenceEquals(state, resetting)) return;
                Close();
                isolate = WorkspaceIds.New();
            }
            finally { LabTrace.Record("core.run_vm_reset", started); }
        }

        internal void Close()
        {
            if (state is Unallocated) return;
            var former = state;
            state = new Unallocated();
            if (former is Warming { Job: var job })
            {
                job.Cancel();
                // Do not delay a completed text-only turn. Close after the last
                // possible warm send so a late load cannot resurrect this ID.
                _ = CloseWarm(job, isolate);
                return;
            }
            port.CloseScriptIsolate(isolate);
            LabTrace.Record("core.run_vm_close", LabTrace.Begin());
        }

        private async Task CloseWarm(WarmJob job, string retiredIsolate)
        {
            try
            {
                await job.Completion;
                port.CloseScriptIsolate(retiredIsolate);
                LabTrace.Record("core.run_vm_close", LabTrace.Begin());
            }
            catch (Exception) { }
            finally { job.Dispose(); }
        }

        private Task<JsonObject> Request(string action, string run)
        {
            var request = new JsonObject { ["action"] = action, ["isolate"] = isolate, ["run"] = run };
            Address(request);
            return port.CallHost("plugin_script", request, CancellationToken.None, TimeSpan.FromSeconds(30));
        }
    }
}
