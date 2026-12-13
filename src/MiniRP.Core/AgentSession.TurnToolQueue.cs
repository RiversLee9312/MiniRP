using System.Collections.Concurrent;
using System.Text.Json.Nodes;

namespace MiniRP.Core;

public sealed partial class AgentSession
{
    private sealed class TurnToolQueue(TurnTools tools, AgentRun run, IReadOnlySet<string>? terminalTools,
        Func<TurnInbox?> inbox, JsonArray working, CancellationToken ct) : IDisposable
    {
        private readonly CancellationTokenSource toolLifetime = CancellationTokenSource.CreateLinkedTokenSource(ct);
        private readonly ConcurrentQueue<JsonObject> samples = new();
        private readonly List<PendingTool> pendingTools = [];
        private readonly ConcurrentDictionary<Task<ToolCompletion>, PendingTool> runningTools = new();

        public bool HasPending => pendingTools.Count > 0;

        public void AddSample(JsonObject sample) => samples.Enqueue(sample);

        public Task WaitForPendingOrSteer() => WaitForToolOrSteer(Task.WhenAny(pendingTools.Select(item => item.Work)));

        public async Task RunBatch(AgentSkill.Turn enabled, JsonArray calls,
            Func<string, string, string, int, Func<string, string, ReplyCheckpoint>?> roomPost, Action beforeOfferedTool)
        {
            for (var index = 0; index < calls.Count; index++)
            {
                var call = calls[index];
                var name = call.GetObject("function").GetString("name");
                var id = call.GetString("id");
                string reply;
                if (name == CodeMode.Name)
                {
                    beforeOfferedTool();
                    var callIndex = index;
                    reply = await RunCode(enabled, call, id, index == calls.Count - 1,
                        child => roomPost(child, name, id, callIndex));
                }
                else if (name == AgentSkill.Turn.Activate && enabled.CanActivateSkills)
                {
                    var activated = await RunTool(enabled, call, name, id, index == calls.Count - 1, null, ct);
                    reply = activated.Text;
                }
                else
                {
                    var error = new ToolFailure("This tool is available only inside exec or is out of scope.",
                        "tool_unavailable", "availability", "Use inspect_skill inside exec to see active Skill functions.");
                    reply = JsonValues.Serialize(ToolDiagnostics.FromException(name, null, error));
                }
                working.AddNode(new JsonObject { ["role"] = "tool", ["tool_call_id"] = id, ["name"] = name, ["content"] = reply });
            }
        }

        private async Task<string> RunCode(AgentSkill.Turn enabled, JsonNode? call, string id, bool finalProgram,
            Func<string, Func<string, string, ReplyCheckpoint>?> roomPost)
        {
            using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(toolLifetime.Token);
            var journal = run.Start(id, CodeMode.Name, lifetime);
            JsonNode? result;
            string reply;
            try
            {
                var args = ToolDiagnostics.ReadArguments(call.GetObject("function").GetString("arguments"));
                if (args["code"] is not JsonValue code || !code.TryGetValue<string>(out var source))
                    throw ToolArguments.Invalid("code", args.ContainsKey("code") ? "string" : null);
                result = await CodeMode.Run(tools.Port, source, enabled.CodeSkills(), Call, lifetime.Token, enabled);
                reply = await tools.FormatCodeResult(result, lifetime.Token);
            }
            catch (OperationCanceledException error)
            {
                run.Finish(journal, "cancelled", "Code Mode execution cancelled.");
                if (toolLifetime.IsCancellationRequested) throw;
                return JsonValues.Serialize(ToolDiagnostics.FromException(CodeMode.Name, null, error));
            }
            catch (Exception error)
            {
                result = ToolDiagnostics.FromException(CodeMode.Name, null, error);
                reply = JsonValues.Serialize(result);
            }
            run.Finish(journal, result is JsonObject diagnostic && diagnostic["diagnostic"] is JsonObject ? "failed" : "completed", reply);
            return reply;

            async Task<JsonNode?> Call(string skill, string name, JsonObject arguments, bool last, CancellationToken token)
            {
                if (!enabled.OffersCodeTool(name, skill))
                    throw new ToolFailure("The tool is unavailable in that skill for this model request.",
                        "tool_unavailable", "availability", "Use inspect_skill to verify the available tool names.");
                token.ThrowIfCancellationRequested();
                enabled.ObserveCodeArguments(name, skill, arguments);
                if (terminalTools?.Contains(name) == true && last && finalProgram)
                    await Task.WhenAll(runningTools.Keys.ToArray()).WaitAsync(token);
                var child = new JsonObject { ["function"] = new JsonObject { ["arguments"] = JsonValues.Serialize(arguments) } };
                var toolResult = await RunTool(enabled, child, name, WorkspaceIds.New(), last && finalProgram, roomPost(name), token, skill, id);
                return JsonValues.Clone(toolResult.Result);
            }
        }

        private async Task<ToolCompletion> RunTool(AgentSkill.Turn enabled, JsonNode? call, string name, string id,
            bool last, Func<string, string, ReplyCheckpoint>? roomPost, CancellationToken token, string? skill = null, string? parent = null)
        {
            token.ThrowIfCancellationRequested();
            var (tool, journal, cancellation) = tools.Start(enabled, call, name, id, last, roomPost, toolLifetime.Token, skill, parent);
            runningTools[tool.Work] = tool;
            using var cancelWithProgram = token.UnsafeRegister(static state =>
            {
                try { ((CancellationTokenSource)state!).Cancel(); }
                catch (ObjectDisposedException) { } // The tool already completed.
            }, cancellation);
            try
            {
                // A service Promise must resolve to its declared type, even when
                // booting the workspace takes longer than the tool receipt window.
                if (name == AgentSkill.Turn.Activate || enabled.IsRpcMethod(skill, name) ||
                    await WaitForToolOrSteer(tool.Work, AgentRun.ToolResponseWindow, token))
                {
                    var result = await tool.Work.WaitAsync(token);
                    await ReportTool(tool);
                    return result;
                }

                // After returning a receipt, the work belongs to the turn and its outbox hook.
                if (!cancelWithProgram.Unregister()) await cancelWithProgram.DisposeAsync();
                token.ThrowIfCancellationRequested();
                lock (pendingTools) pendingTools.Add(tool);
                run.Defer(journal);
                var receipt = new JsonObject { ["status"] = "pending", ["tool_call_id"] = id,
                    ["id"] = journal["id"]!.DeepClone(), ["hook"] = journal["hook"]!.DeepClone() };
                return new(JsonValues.Serialize(receipt), false, receipt);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                // A cancellation racing with detachment must also settle the child before continuing.
                try { await cancellation.CancelAsync(); }
                catch (ObjectDisposedException) { }
                await ReportTool(tool);
                throw;
            }
        }

        private async Task ReportTool(PendingTool tool)
        {
            var result = await tool.Work;
            if (runningTools.TryRemove(tool.Work, out _)) tool.Report(result);
        }
        public async Task DrainCompleted()
        {
            foreach (var pending in pendingTools.Where(item => item.Work.IsCompleted).ToArray())
            {
                pendingTools.Remove(pending);
                await ReportTool(pending);
            }
            if (pendingTools.Count == 0 && !samples.IsEmpty)
            {
                var attachments = new JsonArray();
                while (samples.TryDequeue(out var sample)) attachments.AddNode(sample);
                working.AddNode(new JsonObject { ["role"] = "user", ["_harness_asset"] = true,
                    ["content"] = "Media returned by your tools, in tool call order.", ["attachments"] = attachments });
            }
        }

        private async Task<bool> WaitForToolOrSteer(Task work, TimeSpan? timeout = null, CancellationToken? cancellationToken = null)
        {
            if (work.IsCompleted) return true;
            var wait = inbox() is { } currentInbox ? Task.WhenAny(work, currentInbox.WhenAvailable()) : work;
            try { await wait.WaitAsync(timeout.HasValue ? TimeSpan.FromTicks(Math.Max(0, timeout.Value.Ticks)) : Timeout.InfiniteTimeSpan, cancellationToken ?? ct); }
            catch (TimeoutException) { }
            return work.IsCompleted;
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
