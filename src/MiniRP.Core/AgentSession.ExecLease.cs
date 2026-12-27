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
        private CodeMode.RunVm? vm;
        private HostPort? vmPort;
        private int active;
        private bool vmBusy;

        internal ExecLease(AgentSession session) => this.session = session;

        internal void TryWarm(HostPort port, AgentSkill.Turn skills, CancellationToken ct)
        {
            CodeMode.RunVm target;
            lock (gate)
            {
                if (active != 0 || vmBusy) return;
                if (vm is not null && vmPort != port)
                {
                    vm.Close();
                    vm = null;
                }
                vm ??= new CodeMode.RunVm(port);
                vmPort = port;
                target = vm;
            }
            target.TryWarm(session.Db, skills, ct);
        }

        internal void ReleaseVmIfIdle()
        {
            CodeMode.RunVm? closing = null;
            lock (gate)
            {
                if (active != 0 || vmBusy || vm is null) return;
                closing = vm;
                vm = null;
                vmPort = null;
            }
            closing.Close();
        }

        private async Task CloseVmWhenIdleAsync()
        {
            CodeMode.RunVm? closing = null;
            await lane.WaitAsync().ConfigureAwait(false);
            try
            {
                lock (gate)
                {
                    if (active != 0 || vmBusy || vm is null) return;
                    closing = vm;
                    vm = null;
                    vmPort = null;
                }
            }
            finally { lane.Release(); }
            closing?.Close();
        }

        internal async Task ResetAsync(CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            await lane.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                CodeMode.RunVm? target;
                lock (gate)
                {
                    vmBusy = true;
                    target = vm;
                }
                try
                {
                    session.Db.WriteInternal((CodeMode.SessionKey, null));
                    if (target is not null) await target.Reset().ConfigureAwait(false);
                }
                finally
                {
                    lock (gate) vmBusy = false;
                }
            }
            finally { lane.Release(); }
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
            var cancellation = new CancellationTokenSource();
            var job = new ExecJob(id, output, cancellation, run.Execution.Subject, run.SessionId);
            var metadata = new JsonObject
            {
                ["execution"] = execution.Id,
                ["tool_call_id"] = toolCallId,
                ["parent_tool_call_id"] = toolCallId,
                ["phase"] = "queued",
                ["execLease"] = true
            };
            try
            {
                job.Handle = AgentOutbox.Begin(session.Db, id, AgentOutbox.SourceExec, job.Owner, job.SessionId,
                    CodeMode.Name, null, metadata, default, cancellation);
            }
            catch
            {
                cancellation.Dispose();
                throw;
            }
            lock (gate) active++;
            job.AttachForeground(foreground);
            job.Work = Task.Run(async () =>
            {
                var status = AgentRun.TerminalStatus.Failed;
                try
                {
                    var result = await RunJobAsync(job, port, execution, execute).ConfigureAwait(false);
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
            return job;
        }

        private async Task<ExecJobResult> RunJobAsync(ExecJob job, HostPort port, HarnessExecution execution,
            Func<ExecJob, CodeMode.RunVm?, CancellationToken, Task<ExecJobResult>> execute)
        {
            var token = job.Cancellation.Token;
            var acquired = false;
            var busy = false;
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
                lock (gate)
                {
                    busy = true;
                    vmBusy = true;
                    if (port.SupportsRunVm)
                    {
                        if (vm is not null && vmPort != port)
                        {
                            vm.Close();
                            vm = null;
                        }
                        vm ??= new CodeMode.RunVm(port);
                        vmPort = port;
                        targetVm = vm;
                    }
                }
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
                if (busy) lock (gate) vmBusy = false;
                if (acquired)
                {
                    lock (gate) active--;
                    lane.Release();
                }
                job.Release();
                job.Handle?.Dispose();
                if (job.Detached)
                {
                    bool close;
                    lock (gate) close = active == 0 && !vmBusy && vm is not null;
                    if (close && session.ActiveRun is null)
                        _ = CloseVmWhenIdleAsync();
                }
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
                finally { job.TerminalDelivered = true; }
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
            if (Interlocked.Exchange(ref job.DeliveryStarted, 1) != 0) return;
            if (job.TerminalDelivered) return;
            _ = Task.Run(() => DeliverOutputAsync(job, cursor));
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
                    var terminalIndex = -1;
                    for (var index = 0; index < page.Blocks.Count; index++)
                    {
                        if (page.Blocks[index].GetString("type") is not (ExecOutput.ResultKind or ExecOutput.ErrorKind))
                            continue;
                        terminalIndex = index;
                        break;
                    }
                    var count = terminalIndex >= 0 ? terminalIndex : page.Blocks.Count;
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
                    if (terminalIndex >= 0 || page.Finished) break;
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
        private readonly object gate = new();
        private CancellationTokenRegistration foreground;
        private int detached;
        private int started;

        internal ExecJob(string id, ExecOutput output, CancellationTokenSource cancellation, string owner, string sessionId)
        {
            Id = id;
            Output = output;
            Cancellation = cancellation;
            Owner = owner;
            SessionId = sessionId;
        }

        internal string Id { get; }
        internal ExecOutput Output { get; }
        internal CancellationTokenSource Cancellation { get; }
        internal string Owner { get; }
        internal string SessionId { get; }
        internal OutboxTaskHandle? Handle { get; set; }
        internal Task<ExecJobResult> Work { get; set; } = Task.FromResult<ExecJobResult>(null!);
        internal int DeliveryStarted;
        internal readonly object DeliveryGate = new();
        internal bool TerminalDelivered;
        internal bool Detached => Volatile.Read(ref detached) != 0;
        internal bool Started => Volatile.Read(ref started) != 0;

        internal void MarkStarted() => Volatile.Write(ref started, 1);

        internal void AttachForeground(CancellationToken token)
        {
            if (!token.CanBeCanceled) return;
            var registration = token.Register(static state => ((ExecJob)state!).ForegroundCancelled(), this);
            lock (gate) foreground = registration;
        }

        private void ForegroundCancelled()
        {
            lock (gate)
            {
                if (detached != 0) return;
            }
            try { _ = Cancellation.CancelAsync(); }
            catch (ObjectDisposedException) { }
        }

        internal void ClearForeground()
        {
            CancellationTokenRegistration registration;
            lock (gate)
            {
                registration = foreground;
                foreground = default;
            }
            registration.Unregister();
        }

        internal void Detach()
        {
            var changed = false;
            lock (gate)
            {
                if (detached == 0)
                {
                    detached = 1;
                    changed = true;
                }
            }
            if (changed) ClearForeground();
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
            try { Cancellation.Dispose(); }
            catch (ObjectDisposedException) { }
        }
    }
}
