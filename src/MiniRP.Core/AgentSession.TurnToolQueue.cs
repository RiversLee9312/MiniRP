using System.Collections.Concurrent;
using System.Text.Json.Nodes;

namespace MiniRP.Core;

public sealed partial class AgentSession
{
    internal sealed class BatchReads
    {
        private readonly ConcurrentDictionary<string, Lazy<Task<JsonNode?>>> pending = new(StringComparer.Ordinal);

        internal void Clear() => pending.Clear();

        internal async Task<JsonNode?> Read(string key, Func<Task<JsonNode?>> operation, bool retain, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            while (true)
            {
                var candidate = new Lazy<Task<JsonNode?>>(operation);
                var entry = pending.GetOrAdd(key, candidate);
                var pair = KeyValuePair.Create(key, entry);
                var keep = false;
                try
                {
                    var task = entry.Value;
                    // A completion can race the continuation that removes it.
                    if (!retain && entry != candidate && task.IsCompleted) continue;
                    var value = await task.WaitAsync(token);
                    keep = retain;
                    return JsonValues.Clone(value);
                }
                finally
                {
                    // Do not remove a replacement installed after a write or cancellation.
                    if (!keep) pending.TryRemove(pair);
                }
            }
        }
    }

    private sealed class TurnToolQueue(TurnTools tools, AgentRun run,
        JsonArray working, CancellationToken ct, AgentSession session,
        Func<AgentSkill.Turn> execAuthority) : IDisposable
    {
        private readonly CancellationTokenSource toolLifetime = CancellationTokenSource.CreateLinkedTokenSource(ct);
        private readonly ConcurrentQueue<JsonObject> samples = new();
        private readonly ConcurrentDictionary<Task<ToolCompletion>, PendingTool> runningTools = new();

        private readonly BatchReads reads = new();


        public void AddSample(JsonObject sample) => samples.Enqueue(sample);


        public async Task RunBatch(AgentSkill.Turn enabled, JsonArray calls,
            Func<string, string, int, Func<string, string, ReplyCheckpoint>?> roomPost, Action beforeOfferedTool)
        {
            reads.Clear();
            // A same-batch control call must not wait behind a queued ordinary
            // script. Start control calls that follow an ordinary exec once each
            // earlier ordinary call has been accepted into the Outbox; their
            // replies still join the working history in tool-call order.
            var prelaunched = new Dictionary<int, Task<string>>();
            var acceptedSignals = new Dictionary<int, TaskCompletionSource>();
            var earlierOrdinary = new List<int>();
            var controlStarted = new HashSet<int>();
            for (var index = 0; index < calls.Count; index++)
            {
                var call = calls[index];
                var name = call.GetObject("function").GetString("name");
                if (!enabled.AllowsBackgroundExec || name != CodeMode.Name) continue;
                var control = CodeMode.IsControlCall(call);
                if (!control)
                {
                    earlierOrdinary.Add(index);
                    acceptedSignals[index] = new(TaskCreationOptions.RunContinuationsAsynchronously);
                    continue;
                }
                if (earlierOrdinary.Count == 0) continue;
                var gates = earlierOrdinary.Select(item => (Task)acceptedSignals[item].Task).ToArray();
                var callIndex = index;
                var callId = call.GetString("id");
                var finalCall = index == calls.Count - 1;
                prelaunched[index] = AfterAcceptance(gates, () =>
                {
                    beforeOfferedTool();
                    return RunCode(enabled, call, callId, finalCall, () => roomPost(name, callId, callIndex));
                });
                controlStarted.Add(index);
            }
            for (var index = 0; index < calls.Count; index++)
            {
                var call = calls[index];
                var name = call.GetObject("function").GetString("name");
                var id = call.GetString("id");
                string reply;
                if (name == CodeMode.Name)
                {
                    var callIndex = index;
                    if (prelaunched.Remove(index, out var pending))
                        reply = await pending;
                    else
                    {
                        if (!controlStarted.Contains(index)) beforeOfferedTool();
                        var work = RunCode(enabled, call, id, index == calls.Count - 1,
                            () => roomPost(name, id, callIndex));
                        if (acceptedSignals.TryGetValue(index, out var accepted))
                            accepted.TrySetResult();
                        reply = await work;
                    }
                }
                else if (name == CodeMode.Reset)
                {
                    ct.ThrowIfCancellationRequested();
                    using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    var journal = run.Start(id, name, cancellation);
                    var finish = tools.ObserveNative(CodeMode.Skill, name, journal.GetString("id"));
                    var status = AgentRun.TerminalStatus.Failed;
                    try
                    {
                        var arguments = ToolDiagnostics.ReadArguments(call.GetObject("function").GetString("arguments"), allowNull: false);
                        ToolArguments.Validate(arguments, CodeMode.ResetDefinition().GetObject("function").GetObject("parameters"));
                        await session.ResetExecState(cancellation.Token);
                        reply = """{"reset":true}""";
                        run.Finish(journal, AgentRun.TerminalStatus.Completed, reply);
                        status = AgentRun.TerminalStatus.Completed;
                    }
                    catch (ToolFailure error)
                    {
                        reply = JsonValues.Serialize(ToolDiagnostics.FromException(name, null, error));
                        run.Finish(journal, AgentRun.TerminalStatus.Failed, reply);
                    }
                    catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
                    {
                        status = AgentRun.TerminalStatus.Cancelled;
                        run.Finish(journal, status, "Code Mode reset cancelled.");
                        throw;
                    }
                    catch (Exception error)
                    {
                        run.Finish(journal, AgentRun.TerminalStatus.Failed, error.Message);
                        throw;
                    }
                    finally { finish(status); }
                }
                else if (name == AgentSkill.Turn.Activate && enabled.CanActivateSkills)
                {
                    var activated = await RunTool(enabled, call, name, id, index == calls.Count - 1, null, ct);
                    reply = activated.Text;
                }
                else
                {
                    var error = new ToolFailure("This tool is available only inside exec or is out of scope.",
                        "tool_unavailable", "availability", "Use return await api.Skills.listActive() in exec and check the exec catalog.");
                    reply = JsonValues.Serialize(ToolDiagnostics.FromException(name, null, error));
                }
                working.AddNode(new JsonObject { ["role"] = "tool", ["tool_call_id"] = id, ["name"] = name, ["content"] = reply });
            }
        }

        private static async Task<string> AfterAcceptance(Task[] gates, Func<Task<string>> run)
        {
            await Task.WhenAll(gates);
            return await run();
        }

        private async Task<string> RunCode(AgentSkill.Turn enabled, JsonNode? call, string id, bool finalProgram,
            Func<Func<string, string, ReplyCheckpoint>?> roomPost)
        {
            using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(toolLifetime.Token);
            var execution = run.Execution.CreateChild();
            var journal = run.Start(id, CodeMode.Name, lifetime, execution: execution);
            var finish = tools.ObserveNative(CodeMode.Skill, CodeMode.Name, journal.GetString("id"));
            var accepted = false;
            var token = lifetime.Token;
            try
            {
                token.ThrowIfCancellationRequested();
                var args = ToolDiagnostics.ReadArguments(call.GetObject("function").GetString("arguments"));
                if (args["code"] is not JsonValue code || !code.TryGetValue<string>(out var source))
                    throw ToolArguments.Invalid("code", args.ContainsKey("code") ? "string" : null);
                if (args.ContainsKey("mode") && args.GetString("mode") != CodeMode.ControlMode)
                    throw ToolArguments.Invalid("mode", CodeMode.ControlMode);
                var control = args.GetString("mode") == CodeMode.ControlMode;
                var timeout = CodeMode.ReadTimeout(args);
                if (control)
                {
                    if (!enabled.AllowsBackgroundExec)
                        throw new ToolFailure("Control mode is unavailable in a checkpoint.",
                            "tool_unavailable", "availability", "Use exec to read session memory.");
                    return await RunControl(source, execution, journal, id, token, finish);
                }
                var job = session.Exec.Accept(run, tools.Port, execution, id, token,
                    (accepted, vm, _) => new ExecInvocation(tools, enabled, accepted, finalProgram,
                        roomPost, id, execAuthority, run).ExecuteAsync(source, execution, vm), finish);
                accepted = true;
                // The checkpoint owns a temporary snapshot and cannot consume Outbox receipts.
                // Keep its reads attached to the turn's cancellation until their results settle.
                if (!enabled.AllowsBackgroundExec)
                    return FinishForeground(job, await job.Work, journal, token);
                return await WaitExec(job, journal, token, timeout);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                run.Finish(journal, AgentRun.TerminalStatus.Cancelled, "Code Mode execution cancelled.");
                if (!accepted) finish(AgentRun.TerminalStatus.Cancelled);
                throw;
            }
            catch (Exception error)
            {
                var result = ToolDiagnostics.FromException(CodeMode.Name, null, error);
                var reply = JsonValues.Serialize(result);
                run.Finish(journal, AgentRun.TerminalStatus.Failed, reply);
                if (!accepted) finish(AgentRun.TerminalStatus.Failed);
                return reply;
            }
        }

        private async Task<string> WaitExec(ExecJob job, JsonObject journal, CancellationToken token, TimeSpan timeout)
        {
            var delay = Task.Delay(timeout, CancellationToken.None);
            var cancelled = Task.Delay(Timeout.Infinite, token);
            var first = await Task.WhenAny(job.Work, delay, cancelled).ConfigureAwait(false);
            if (first == job.Work || job.Work.IsCompleted)
                return FinishForeground(job, await job.Work, journal, token);
            if (token.IsCancellationRequested)
            {
                // Foreground cancellation settles the accepted execution and its
                // VM before the tool call returns, matching ordinary exec.
                try { await job.Work.ConfigureAwait(false); }
                catch (Exception error) when (error is not OutOfMemoryException) { }
                if (toolLifetime.IsCancellationRequested) token.ThrowIfCancellationRequested();
                return FinishForeground(job, await job.Work, journal, token);
            }
            var completedConcurrently = false;
            JsonObject? projected = null;
            long cursor = 0;
            Exception? storageError = null;
            lock (job.DeliveryGate)
            {
                if (job.TerminalDelivered)
                {
                    completedConcurrently = true;
                }
                else
                {
                    var page = job.Output.Read(0, int.MaxValue);
                    if (page.Blocks.Any(block => block.GetString("type") is ExecOutput.ResultKind or ExecOutput.ErrorKind))
                    {
                        completedConcurrently = true;
                    }
                    else
                    {
                        job.Detach();
                        try
                        {
                            AgentOutbox.SetDetached(session.Db, job.Id, job.Owner, job.SessionId);
                            var blocks = new List<JsonObject>();
                            var characters = 0;
                            foreach (var block in page.Blocks)
                            {
                                var length = JsonValues.Serialize(block).Length;
                                if (blocks.Count > 0 && characters + length > 4096) break;
                                blocks.Add(block);
                                characters += length;
                                cursor++;
                            }
                            projected = ExecOutputProjector.Project(session.Db, job.Id, 0, blocks, cursor, false);
                            ExecOutputStore.SetDelivered(session.Db, job.Id, cursor);
                        }
                        catch (Exception error) when (error is not OutOfMemoryException)
                        {
                            job.FailOverride(error);
                            try { _ = job.Cancellation.CancelAsync(); }
                            catch (ObjectDisposedException) { }
                            storageError = error;
                        }
                    }
                }
            }
            if (completedConcurrently)
                return FinishForeground(job, await job.Work, journal, token);
            if (storageError is not null)
            {
                try { await job.Work.ConfigureAwait(false); }
                catch (Exception waitError) when (waitError is not OutOfMemoryException) { }
                var failure = new ToolFailure("Exec output could not be stored: " + storageError.Message,
                    "output_storage_failed", "execution", "Check session storage or reduce the output size before retrying.");
                var failureReply = JsonValues.Serialize(ToolDiagnostics.FromException(CodeMode.Name, null, failure));
                run.Finish(journal, AgentRun.TerminalStatus.Failed, failureReply);
                return failureReply;
            }
            session.Exec.StartOutputDelivery(job, cursor);
            var receipt = (JsonObject)projected!.DeepClone();
            receipt["status"] = "running";
            receipt["id"] = job.Id;
            receipt["timed_out"] = true;
            receipt["phase"] = job.Started ? "running" : "queued";
            // Receipt cursors stay prefix-end compatible with earlier exec
            // consumers; range boundaries retain the same projected segment.
            receipt["cursor"] = cursor;
            receipt["next_cursor"] = cursor;
            receipt["message"] = "The exec was accepted and is still running in the background. Inspect or control it with api.Outbox.getTask({id}) and task.controller.cancel(); ValueTask watch/readHistory are available on the task.";
            var reply = JsonValues.Serialize(receipt);
            run.Finish(journal, AgentRun.TerminalStatus.Completed, reply);
            return reply;
        }

        private string FinishForeground(ExecJob job, ExecJobResult result, JsonObject journal, CancellationToken token)
        {
            job.ClearForeground();
            if (result.Status == ExecJobStatus.Cancelled)
            {
                run.Finish(journal, AgentRun.TerminalStatus.Cancelled, "Code Mode execution cancelled.");
                if (toolLifetime.IsCancellationRequested) throw new OperationCanceledException(token);
                var error = result.Error ?? new OperationCanceledException("Execution cancelled.");
                return JsonValues.Serialize(ToolDiagnostics.FromException(CodeMode.Name, null, error));
            }
            run.Finish(journal, result.Status == ExecJobStatus.Failed
                ? AgentRun.TerminalStatus.Failed : AgentRun.TerminalStatus.Completed, result.Reply);
            return result.Reply;
        }

        private async Task<string> RunControl(string source, HarnessExecution execution, JsonObject journal,
            string outerCallId, CancellationToken token, Action<AgentRun.TerminalStatus> finish)
        {
            var failed = false;
            JsonNode? result;
            string reply;
            try
            {
                var controlTurn = new AgentSkill.Turn([run.Outbox()]);
                var skills = CodeMode.ControlSkills(controlTurn.CodeSkills());
                var rawTransport = OutboxSkill.Transport(run, session, controlMode: true);
                SkillTaskTransport transport = async (operation, arguments, ct) =>
                {
                    if (!OutboxSkill.IsControlTransport(operation))
                        throw new ToolFailure("Control mode does not expose taskCall controller dispatch.",
                            "tool_unavailable", "availability", "Control mode only lists, reads, observes or cancels tasks.");
                    var traceCall = new JsonObject
                    {
                        ["function"] = new JsonObject
                        {
                            ["arguments"] = JsonValues.Serialize(OutboxSkill.TraceArguments(operation, arguments))
                        }
                    };
                    var completed = await RunTool(controlTurn, traceCall, operation, WorkspaceIds.New(), false, null,
                        ct, OutboxSkill.Name, outerCallId, inner => rawTransport(operation, arguments, inner),
                        result => OutboxSkill.TraceText(operation, result));
                    return completed.Unwrap();
                };
                using var scope = execution.Enter(token);
                result = await CodeMode.Run(tools.Port, source, skills,
                    async (skill, name, arguments, last, ct) =>
                    {
                        if (skill != OutboxSkill.Name)
                            throw new ToolFailure("Control mode only exposes Outbox.",
                                "tool_unavailable", "availability", "Use mode:\"control\" only to inspect, observe or cancel Outbox work.");
                        if (OutboxSkill.IsTransport(name))
                            return await transport(name, arguments, ct);
                        if (name is not (OutboxSkill.ListTasksName or OutboxSkill.GetTaskName))
                            throw new ToolFailure("Control mode only exposes Outbox.listTasks and Outbox.getTask.",
                                "tool_unavailable", "availability", "Use mode:\"control\" only to inspect, observe or cancel Outbox work.");
                        var call = new JsonObject { ["function"] = new JsonObject
                            { ["arguments"] = JsonValues.Serialize(OutboxSkill.TraceArguments(name, arguments)) } };
                        var completed = await RunTool(controlTurn, call, name, WorkspaceIds.New(), false, null, ct,
                            OutboxSkill.Name, outerCallId, inner => controlTurn.Invoke(name, arguments, inner, OutboxSkill.Name),
                            result => OutboxSkill.TraceText(name, result));
                        return completed.Unwrap();
                    }, token, active: null, database: null, onFailure: () => failed = true, execution: execution, runVm: null,
                     output: new ExecOutput(WorkspaceIds.New()), taskTransport: transport,
                     taskLookup: (id, ct) => OutboxSkill.Invoke(run, session, OutboxSkill.GetTaskName,
                         new() { ["id"] = id }, controlMode: true, ct));
                reply = await tools.FormatCodeResult(result, token);
            }
            catch (OperationCanceledException error)
            {
                if (toolLifetime.IsCancellationRequested) throw;
                run.Finish(journal, AgentRun.TerminalStatus.Cancelled, "Code Mode execution cancelled.");
                finish(AgentRun.TerminalStatus.Cancelled);
                return JsonValues.Serialize(ToolDiagnostics.FromException(CodeMode.Name, null, error));
            }
            catch (Exception error)
            {
                failed = true;
                result = ToolDiagnostics.FromException(CodeMode.Name, null, error);
                reply = JsonValues.Serialize(result);
            }
            var status = failed ? AgentRun.TerminalStatus.Failed : AgentRun.TerminalStatus.Completed;
            run.Finish(journal, status, reply);
            finish(status);
            return reply;
        }

        private async Task<ToolCompletion> RunTool(AgentSkill.Turn enabled, JsonNode? call, string name, string id,
            bool last, Func<string, string, ReplyCheckpoint>? roomPost, CancellationToken token, string? skill = null, string? parent = null,
            Func<CancellationToken, Task<JsonNode?>>? native = null, Func<JsonNode?, string>? traceResult = null)
        {
            token.ThrowIfCancellationRequested();
            var (tool, _, cancellation) = tools.Start(enabled, call, name, id, last, roomPost, toolLifetime.Token, skill, parent, native, traceResult);
            runningTools[tool.Work] = tool;
            using var cancelWithProgram = token.UnsafeRegister(static state =>
            {
                try { ((CancellationTokenSource)state!).Cancel(); }
                catch (ObjectDisposedException) { } // The tool already completed.
            }, cancellation);
            try
            {
                var result = await tool.Work.WaitAsync(token);
                await ReportTool(tool);
                return result;
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                // Settle the child before returning cancellation to the caller.
                try { await cancellation.CancelAsync(); }
                catch (ObjectDisposedException) { }
                await ReportTool(tool);
                throw;
            }
        }

        private async Task ReportTool(PendingTool tool)
        {
            ToolCompletion result;
            try { result = await tool.Work; }
            catch (OperationCanceledException)
            {
                result = new("Tool call cancelled.", true, JsonValues.Error("Tool call cancelled.", "cancelled"), true);
            }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                var detail = ToolDiagnostics.FromException(tool.Name, null, error);
                result = new(JsonValues.Serialize(detail), false, detail, true);
            }
            if (runningTools.TryRemove(tool.Work, out _)) tool.Report(result);
        }
        public void AppendSamples()
        {
            if (!samples.IsEmpty)
            {
                var attachments = new JsonArray();
                while (samples.TryDequeue(out var sample)) attachments.AddNode(sample);
                working.AddNode(new JsonObject { ["role"] = "user", ["_harness_asset"] = true,
                    ["content"] = "Media returned by your tools, in tool call order.", ["attachments"] = attachments });
            }
        }

        public async Task CancelRunning()
        {
            if (runningTools.Count == 0) return;
            await toolLifetime.CancelAsync();
            foreach (var tool in runningTools.Values.ToArray())
            {
                try { await ReportTool(tool); }
                catch (Exception) when (tool.Work.IsFaulted || tool.Work.IsCanceled)
                {
                    // The Outbox already contains the failure or cancellation.
                }
            }
        }

        public void Dispose() => toolLifetime.Dispose();
    }
}
