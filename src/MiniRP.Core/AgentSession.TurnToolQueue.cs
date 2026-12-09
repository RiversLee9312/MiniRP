using System.Collections.Concurrent;
using System.Diagnostics;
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
        private readonly Dictionary<Task<ToolCompletion>, PendingTool> runningTools = [];

        public bool HasPending => pendingTools.Count > 0;

        public void AddSample(JsonObject sample) => samples.Enqueue(sample);

        public Task WaitForPendingOrSteer() => WaitForToolOrSteer(Task.WhenAny(pendingTools.Select(item => item.Work)));

        public async Task RunBatch(AgentSkill.Turn enabled, JsonArray calls, Func<string, string, int, Func<string, string, ReplyCheckpoint>?> roomPost,
            Action beforeOfferedTool)
        {
            var batch = new List<(PendingTool Tool, JsonObject Record)>();
            var responseWindow = Stopwatch.StartNew();
            for (var callIndex = 0; callIndex < calls.Count; callIndex++)
            {
                var call = calls[callIndex];
                var name = call.GetObject("function").GetString("name");
                var id = call.GetString("id");
                var last = callIndex == calls.Count - 1;
                var checkpoint = roomPost(name, id, callIndex);
                var prerequisites = last && terminalTools?.Contains(name) == true ? batch.Select(item => item.Tool.Work).ToArray() : [];
                if (enabled.Offers(name)) beforeOfferedTool();
                var (tool, journal) = tools.Start(enabled, call, name, id, last, prerequisites, checkpoint, toolLifetime.Token);
                var work = tool.Work;
                runningTools.Add(work, tool);
                batch.Add((tool, journal));
            }
            foreach (var (tool, journal) in batch)
            {
                var (id, name, work, _) = tool;
                string reply;
                if (await WaitForToolOrSteer(work, AgentRun.ToolResponseWindow - responseWindow.Elapsed))
                {
                    var result = await work;
                    await ReportTool(tool);
                    reply = result.Text;
                }
                else
                {
                    pendingTools.Add(tool);
                    run.Defer(journal);
                    reply = new JsonObject { ["status"] = "pending", ["tool_call_id"] = id,
                        ["id"] = journal["id"]!.DeepClone(), ["hook"] = journal["hook"]!.DeepClone() }.ToJsonString();
                }
                working.AddNode(new JsonObject { ["role"] = "tool", ["tool_call_id"] = id, ["name"] = name, ["content"] = reply });
            }
        }

        private async Task ReportTool(PendingTool tool)
        {
            var result = await tool.Work;
            if (runningTools.Remove(tool.Work)) tool.Report(result);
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

        private async Task<bool> WaitForToolOrSteer(Task work, TimeSpan? timeout = null)
        {
            if (work.IsCompleted) return true;
            var wait = inbox() is { } currentInbox ? Task.WhenAny(work, currentInbox.WhenAvailable()) : work;
            try { await wait.WaitAsync(timeout.HasValue ? TimeSpan.FromTicks(Math.Max(0, timeout.Value.Ticks)) : Timeout.InfiniteTimeSpan, ct); }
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
