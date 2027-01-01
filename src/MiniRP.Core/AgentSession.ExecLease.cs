using System.Collections.Concurrent;
using System.Text.Json.Nodes;

namespace MiniRP.Core;

public sealed partial class AgentSession
{
    internal enum ExecJobStatus { Completed, Failed, Cancelled }

    internal sealed record ExecJobResult(ExecJobStatus Status, string Reply, JsonNode? Result,
        bool Plain, Exception? Error);

    private ExecLease? execLeaseField;

    internal ExecLease Exec
    {
        get
        {
            lock (this)
                return execLeaseField ??= new ExecLease(this);
        }
    }

    private ExecLease EnsureExecLease() => Exec;

    internal void WarmExecVm(HostPort port, AgentSkill.Turn skills, CancellationToken ct)
    {
        if (!port.SupportsRunVm || !port.SupportsRunVmPreparation) return;
        EnsureExecLease().TryWarm(port, skills, ct);
    }

    internal void ReleaseExecVmIfIdle() => execLeaseField?.ReleaseVmIfIdle();
    internal Task ResetExecState(CancellationToken ct) => EnsureExecLease().ResetAsync(ct);

    /// <summary>
    /// Serializes ordinary execs and snapshot resets for one session. Accepted
    /// exec jobs stay registered with the Outbox and own their resources after
    /// the foreground wait returns or the old turn ends.
    /// </summary>
    internal sealed class ExecLease
    {
        private const int MaxBlocksPerSegment = 64;

        private readonly AgentSession session;
        private readonly object gate = new();
        private readonly SemaphoreSlim lane = new(1, 1);
        private enum Retention { KeepForTurn, CloseWhenIdle }
        private sealed record VmSlot(HostPort Port, CodeMode.RunVm Instance);
        private VmSlot? vm;
        private Retention retention;
        private int reservations;

        internal ExecLease(AgentSession session) => this.session = session;

        // All changes to the cached VM, including the initial warm reservation,
        // happen under gate. No warm work is awaited on this path.
        private CodeMode.RunVm GetVmLocked(HostPort port)
        {
            if (vm is not null && vm.Port != port)
            {
                vm.Instance.Close();
                vm = null;
            }
            return (vm ??= new(port, new(port))).Instance;
        }

        internal void TryWarm(HostPort port, AgentSkill.Turn skills, CancellationToken ct)
        {
            lock (gate)
            {
                retention = Retention.KeepForTurn;
                if (reservations == 0) GetVmLocked(port).TryWarm(session.Db, skills, ct);
            }
        }

        // Ending a turn may race the final detached job. Record the release
        // request here instead of sampling session.ActiveRun after the fact.
        internal void ReleaseVmIfIdle()
        {
            CodeMode.RunVm? closing;
            lock (gate)
            {
                retention = Retention.CloseWhenIdle;
                closing = TakeIdleVmLocked();
            }
            closing?.Close();
        }

        private CodeMode.RunVm? TakeIdleVmLocked()
        {
            if (reservations != 0 || retention != Retention.CloseWhenIdle) return null;
            var closing = vm?.Instance;
            vm = null;
            return closing;
        }

        private void ReleaseReservation()
        {
            CodeMode.RunVm? closing;
            lock (gate)
            {
                reservations--;
                closing = TakeIdleVmLocked();
            }
            closing?.Close();
        }

        internal async Task ResetAsync(CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            lock (gate) reservations++;
            try
            {
                await lane.WaitAsync(ct).ConfigureAwait(false);
                try
                {
                    CodeMode.RunVm? target;
                    lock (gate) target = vm?.Instance;
                    session.Db.WriteInternal((CodeMode.SessionKey, null));
                    if (target is not null) await target.Reset().ConfigureAwait(false);
                }
                finally { lane.Release(); }
            }
            finally { ReleaseReservation(); }
        }

        internal ExecOutputPage ReadOutput(string execId, long cursor = 0, int maxBlocks = 1024) =>
            ExecOutputStore.ReadRange(session.Db, execId, cursor, maxBlocks);

        internal ExecJob Accept(AgentRun run, HostPort port, HarnessExecution execution, string toolCallId,
            CancellationToken foreground,
            Func<ExecJob, CodeMode.RunVm?, CancellationToken, Task<ExecJobResult>> execute,
            Action<AgentRun.TerminalStatus> finishTrace)
        {
            var id = WorkspaceIds.New();
            ExecOutputStore.Ensure(session.Db, id);
            var output = new ExecOutput(id, session.Db);
            var metadata = new JsonObject
            {
                ["execution"] = execution.Id,
                ["tool_call_id"] = toolCallId,
                ["parent_tool_call_id"] = toolCallId,
                ["phase"] = "queued",
                ["execLease"] = true
            };
            var handle = AgentOutbox.Begin(session.Db, id, AgentOutbox.SourceExec, run.Execution.Subject,
                run.SessionId, CodeMode.Name, null, metadata, default);
            lock (gate)
            {
                retention = Retention.KeepForTurn;
                reservations++;
            }
            return new ExecJob(handle, output, foreground, async job =>
            {
                var status = AgentRun.TerminalStatus.Failed;
                try
                {
                    var result = await RunJobAsync(job, port, execute).ConfigureAwait(false);
                    status = result.Status switch
                    {
                        ExecJobStatus.Completed => AgentRun.TerminalStatus.Completed,
                        ExecJobStatus.Cancelled => AgentRun.TerminalStatus.Cancelled,
                        _ => AgentRun.TerminalStatus.Failed
                    };
                    return result;
                }
                catch (OperationCanceledException)
                {
                    status = AgentRun.TerminalStatus.Cancelled;
                    throw;
                }
                finally { finishTrace(status); }
            });
        }

        private async Task<ExecJobResult> RunJobAsync(ExecJob job, HostPort port,
            Func<ExecJob, CodeMode.RunVm?, CancellationToken, Task<ExecJobResult>> execute)
        {
            var token = job.Cancellation.Token;
            var acquired = false;
            ExecJobResult? result = null;
            try
            {
                try
                {
                    await lane.WaitAsync(token).ConfigureAwait(false);
                    acquired = true;
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                    result = CancelledBeforeStart(job);
                    return CompleteOutbox(job, result);
                }
                job.MarkStarted();
                try { AgentOutbox.SetPhase(session.Db, job.Id, job.Owner, job.SessionId, "running"); }
                catch (Exception error) when (error is not OutOfMemoryException) { }
                CodeMode.RunVm? targetVm = null;
                if (port.SupportsRunVm)
                    lock (gate) targetVm = GetVmLocked(port);
                try
                {
                    result = await execute(job, targetVm, token).ConfigureAwait(false);
                }
                catch (OperationCanceledException error) when (token.IsCancellationRequested)
                {
                    result = EnsureCancelled(job, error);
                }
                catch (Exception error)
                {
                    result = UnexpectedFailure(job, error);
                }
                var storageFailure = job.FailureOverride ?? job.Output.PersistenceFailure;
                if (storageFailure is not null)
                    result = StorageFailure(job, storageFailure);
                else if (result.Status == ExecJobStatus.Cancelled && !job.Output.IsCompleted)
                    job.Output.MarkCancelled();
                if (!job.Output.IsCompleted) CompleteOutput(job, result);
                return CompleteOutbox(job, result);
            }
            catch (Exception error)
            {
                result ??= UnexpectedFailure(job, error);
                if (!job.Output.IsCompleted) CompleteOutput(job, result);
                return CompleteOutbox(job, result);
            }
            finally
            {
                // A queued job owns a reservation even if cancellation wins
                // before it acquires the lane. Only its permit is conditional.
                if (acquired) lane.Release();
                try { job.Release(); }
                finally { ReleaseReservation(); }
            }
        }

        private static ExecJobResult EnsureCancelled(ExecJob job, Exception error)
        {
            if (!job.Output.IsCompleted) job.Output.MarkCancelled();
            return new(ExecJobStatus.Cancelled, "", null, false, error);
        }

        private static ExecJobResult StorageFailure(ExecJob job, Exception error)
        {
            var failure = new ToolFailure("Exec output could not be stored: " + error.Message,
                "output_storage_failed", "execution", "Check session storage or reduce the output size before retrying.");
            var diagnostic = ToolDiagnostics.FromException(CodeMode.Name, null, failure);
            var reply = JsonValues.Serialize(diagnostic);
            if (!job.Output.IsCompleted)
            {
                try { job.Output.AppendError(failure.Message, failure.Code); }
                catch (Exception append) when (append is not OutOfMemoryException) { }
            }
            return new(ExecJobStatus.Failed, reply, diagnostic, false, error);
        }

        private static ExecJobResult CancelledBeforeStart(ExecJob job) =>
            EnsureCancelled(job, new OperationCanceledException("Execution cancelled."));

        private static ExecJobResult UnexpectedFailure(ExecJob job, Exception error)
        {
            var diagnostic = ToolDiagnostics.FromException(CodeMode.Name, null, error);
            var reply = JsonValues.Serialize(diagnostic);
            if (!job.Output.IsCompleted)
            {
                try { job.Output.AppendError(error.Message, diagnostic.GetString("code")); }
                catch (Exception append) when (append is not OutOfMemoryException) { }
            }
            return new(ExecJobStatus.Failed, reply, diagnostic, false, error);
        }

        private static void CompleteOutput(ExecJob job, ExecJobResult result)
        {
            try
            {
                if (result.Status == ExecJobStatus.Completed)
                    job.Output.AppendResult(result.Result, result.Result is null);
                else if (result.Status == ExecJobStatus.Cancelled)
                    job.Output.MarkCancelled();
                else
                    job.Output.AppendError(result.Reply, "execution_failed");
            }
            catch (Exception error) when (error is not OutOfMemoryException) { }
        }

        private ExecJobResult CompleteOutbox(ExecJob job, ExecJobResult result)
        {
            var notified = false;
            lock (job.DeliveryGate)
            {
                if ((job.FailureOverride ?? job.Output.PersistenceFailure) is { } failure)
                    result = StorageFailure(job, failure);
                var status = result.Status switch
                {
                    ExecJobStatus.Completed => "finished",
                    ExecJobStatus.Failed => "failed",
                    _ => "cancelled"
                };
                var text = result.Status == ExecJobStatus.Cancelled ? "Execution cancelled." : result.Reply;
                var plain = result.Status == ExecJobStatus.Completed && result.Plain;
                IReadOnlyList<(string Key, string? Content)>? terminalEntries = null;
                if (job.Detached)
                {
                    try { terminalEntries = ExecOutputStore.TerminalEntries(session.Db, job.Id, status); }
                    catch (Exception error) when (error is not OutOfMemoryException)
                    {
                        result = StorageFailure(job, error);
                        status = "failed";
                        text = result.Reply;
                        plain = false;
                        try { terminalEntries = ExecOutputStore.TerminalEntries(session.Db, job.Id, status); }
                        catch (Exception fallbackError) when (fallbackError is not OutOfMemoryException)
                        {
                            terminalEntries = ExecOutputStore.FallbackTerminalEntries(session.Db, job.Id, status,
                                fallbackError.Message);
                        }
                    }
                }
                try
                {
                    // Detached exec terminal delivery is the single outer-status
                    // exec_output notification committed with this Outbox record;
                    // subagents keep their existing minimal Outbox notice.
                    notified = AgentOutbox.Complete(session.Db, job.Id, job.Owner, job.SessionId, status, text, plain,
                        notify: job.Detached, execTerminalEntries: terminalEntries).Notified;
                }
                catch (Exception error) when (error is not OutOfMemoryException) { }
                finally { job.CompleteDelivery(); }
            }
            if (notified) session.ExecNotificationQueued?.Invoke();
            return result;
        }

        /// <summary>
        /// Starts one delivery pump for output blocks committed after the
        /// foreground returned its prefix. Each segment has immutable range IDs
        /// so retrying a notification never reruns the script or duplicates blocks.
        /// </summary>
        internal void StartOutputDelivery(ExecJob job, long cursor)
        {
            if (job.TryStartDelivery()) _ = Task.Run(() => DeliverOutputAsync(job, cursor));
        }

        private async Task DeliverOutputAsync(ExecJob job, long cursor)
        {
            try
            {
                while (true)
                {
                    if (job.TerminalDelivered) return;
                    var page = await job.Output.ReadAsync(cursor, MaxBlocksPerSegment, CancellationToken.None)
                        .ConfigureAwait(false);
                    if (page.Blocks.Count == 0)
                    {
                        if (page.Finished) break;
                        continue;
                    }
                    // A caught err is ordinary output. Only the last block
                    // of a completed page can be the terminal err or result.
                    var count = page.Blocks.Count;
                    if (page.Finished && page.Blocks[^1].GetString("type") is ExecOutput.ResultKind or ExecOutput.ErrorKind)
                        count--;
                    if (count > 0)
                    {
                        lock (job.DeliveryGate)
                        {
                            if (job.TerminalDelivered) return;
                            var next = cursor + count;
                            ExecOutputStore.Publish(session.Db, job.Id, cursor, next);
                            cursor = next;
                        }
                        session.ExecNotificationQueued?.Invoke();
                    }
                    // The terminal block (or an empty terminal cancellation) is
                    // delivered atomically with the authoritative Outbox record.
                    if (page.Finished) break;
                }
            }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                job.FailOverride(error);
                try { await job.Cancellation.CancelAsync().ConfigureAwait(false); }
                catch (ObjectDisposedException) { }
            }
        }
    }

    internal sealed class ExecJob
    {
        // Whether the job acquired the execution lane is independent of how
        // the foreground receipt and subsequent output are being delivered.
        private enum Delivery { Foreground, Detached, Pumping, ForegroundDone, BackgroundDone }

        private readonly OutboxTaskHandle handle;
        private CancellationTokenRegistration foreground;
        private volatile Delivery delivery;

        internal ExecJob(OutboxTaskHandle handle, ExecOutput output, CancellationToken token,
            Func<ExecJob, Task<ExecJobResult>> execute)
        {
            this.handle = handle;
            Output = output;
            if (token.CanBeCanceled)
                foreground = token.Register(static state => ((ExecJob)state!).ForegroundCancelled(), this);
            Work = Task.Run(() => execute(this));
        }

        internal string Id => handle.TaskId;
        internal ExecOutput Output { get; }
        internal CancellationTokenSource Cancellation => handle.Cancellation;
        internal string Owner => handle.Owner;
        internal string SessionId => handle.Session;
        internal Task<ExecJobResult> Work { get; }
        internal readonly object DeliveryGate = new();
        internal bool TerminalDelivered => delivery is Delivery.ForegroundDone or Delivery.BackgroundDone;
        internal bool Detached => delivery is Delivery.Detached or Delivery.Pumping or Delivery.BackgroundDone;
        private volatile bool started;
        internal bool Started => started;
        internal void MarkStarted() => started = true;

        internal bool TryStartDelivery()
        {
            lock (DeliveryGate)
            {
                if (delivery != Delivery.Detached) return false;
                delivery = Delivery.Pumping;
                return true;
            }
        }

        internal void CompleteDelivery()
        {
            lock (DeliveryGate)
                delivery = Detached ? Delivery.BackgroundDone : Delivery.ForegroundDone;
        }

        private void ForegroundCancelled()
        {
            lock (DeliveryGate)
            {
                if (delivery != Delivery.Foreground) return;
                try { _ = Cancellation.CancelAsync(); }
                catch (ObjectDisposedException) { }
            }
        }

        internal void ClearForeground()
        {
            CancellationTokenRegistration registration;
            lock (DeliveryGate)
            {
                registration = foreground;
                foreground = default;
            }
            registration.Unregister();
        }

        internal void Detach()
        {
            lock (DeliveryGate)
            {
                if (delivery != Delivery.Foreground) return;
                delivery = Delivery.Detached;
            }
            ClearForeground();
        }

        private Exception? failureOverride;

        internal void FailOverride(Exception error) =>
            Interlocked.CompareExchange(ref failureOverride, error, null);

        internal Exception? FailureOverride
        {
            get
            {
                var error = Volatile.Read(ref failureOverride);
                if (error is null && Output.PersistenceFailure is { } persisted)
                    return persisted;
                return error;
            }
        }

        internal void Release()
        {
            ClearForeground();
            handle.Dispose();
        }
    }
}
