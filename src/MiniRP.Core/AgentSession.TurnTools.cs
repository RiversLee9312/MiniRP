using System.Text.Json.Nodes;

namespace MiniRP.Core;

public sealed partial class AgentSession
{
    private sealed class TurnTools(
        AgentSession session, AgentRun run, ContextBudget budget, bool checkpointBranch,
        IReadOnlySet<string>? terminalTools, Func<bool>? submitted, Func<bool>? finishAfterTool, InteractiveRun? interaction)
    {
        public bool SentReply { get; private set; }
        public bool HasEnded => SentReply || submitted?.Invoke() == true || finishAfterTool?.Invoke() == true;
        public HostPort Port => session.model.Port;
        public async Task<string> FormatCodeResult(JsonNode? result, CancellationToken ct)
        {
            if (checkpointBranch) return JsonValues.Serialize(result);
            var plain = result is JsonValue scalar && scalar.TryGetValue<string>(out _);
            var text = plain ? JsonValues.GetText(result) : JsonValues.Serialize(result);
            var limit = Math.Clamp(budget.Hard / 8, 128, 7333);
            if (ContextBudget.Text(text) <= limit) return text;

            var preview = CompactionPlan.FitText(text, limit / 2, "");
            var reply = session.bindings.Assets is { } assets && session.profile.Plugins != PluginAccess.None
                ? await assets.Output.Store(text, plain ? "exec-output.txt" : "exec-output.json",
                    plain ? "text/plain" : "application/json", null, ct)
                : new JsonObject { ["instruction"] = "The result was shortened. Use exec to return a smaller selection." };
            if (reply.ContainsKey("asset_url"))
                reply["instruction"] = "Call activate_skill for assets if needed, then use skills.assets.grep inside exec to inspect the saved result.";
            reply["preview"] = preview;
            reply["total_chars"] = text.Length;
            if (result is JsonObject item && item["diagnostic"] is JsonObject diagnostic)
                reply["diagnostic"] = diagnostic.DeepClone();
            if (result.GetObject("verification")["diagnostic"] is JsonObject verification)
                reply["verification_diagnostic"] = verification.DeepClone();
            return JsonValues.Serialize(reply);
        }

        public (PendingTool Tool, JsonObject Journal, CancellationTokenSource Cancellation) Start(
            AgentSkill.Turn enabled, JsonNode? call, string name, string id, bool last,
            Func<string, string, ReplyCheckpoint>? roomPost, CancellationToken lifetime, string? skill = null, string? parent = null)
        {
            var offered = enabled.Offers(name, skill);
            var owner = enabled.OwnerOf(name, skill);
            var cancellation = CancellationTokenSource.CreateLinkedTokenSource(lifetime);
            var journal = run.Start(id, name, cancellation, interaction?.Id, parent);
            void EmitTool(string kind, string phase, string text, bool plain = false)
            {
                if (!offered) return;
                var item = new JsonObject { ["kind"] = kind, ["agent"] = session.Name, ["block"] = session.traceDatabase is null ? id : journal.GetString("id"), ["name"] = name,
                    [phase == ToolPresentation.Arguments ? "arguments" : "text"] = text };
                if (kind == "tool_start" && session.traceDatabase is not null)
                {
                    item[RunTraceJournal.Database] = session.traceDatabase;
                    item[RunTraceJournal.Call] = journal.GetString("id");
                }
                item[ToolTrace.Source] = enabled.TraceSource(name, skill);
                if (phase == ToolPresentation.Result) item[ToolTrace.ResultPlain] = plain;
                if (enabled.Presentation(name, phase, text, plain, skill) is { } presentation)
                {
                    item[ToolPresentation.DisplayKey(phase)] = presentation.Display;
                    item[ToolPresentation.ReferenceKey(phase)] = presentation.Reference;
                }
                session.emit(item);
            }
            Task<ToolCompletion> InvokeTool() =>
                Invoke(enabled, call, name, owner, last, roomPost, cancellation, journal);

            void Report(ToolCompletion result) => EmitTool("tool_end", ToolPresentation.Result, result.Text, result.Plain);
            EmitTool("tool_start", ToolPresentation.Arguments, call.GetObject("function").GetString("arguments"));
            // A synchronous platform adapter must never occupy the session scheduler.
            var work = enabled.UsesSessionState(name, skill) ? AgentRunService.Execute(InvokeTool) : Task.Run(InvokeTool);
            return (new(id, name, work, Report), journal, cancellation);
        }

        private async Task<ToolCompletion> Invoke(AgentSkill.Turn enabled, JsonNode? call, string name, string? owner, bool last,
            Func<string, string, ReplyCheckpoint>? roomPost,
            CancellationTokenSource cancellation, JsonObject journal)
        {
            var token = cancellation.Token;
            try
            {
                JsonNode? result;
                try
                {
                    token.ThrowIfCancellationRequested();
                    var args = ToolDiagnostics.ReadArguments(call.GetObject("function").GetString("arguments", "{}"));
                    if (terminalTools?.Contains(name) == true && !last)
                        throw new ToolFailure("A submission must be the final tool in its batch. No changes submitted.",
                            "submission_order", "execution", "Make any prerequisite calls first. Submit last.");
                    if (HasEnded)
                        throw new ToolFailure("Submission must be the final tool in a batch.",
                            "submission_order", "execution", "Make any prerequisite calls before the submission.");

                    var priorAttachments = AgentMessageAttachments.Current.Value;
                    var priorRoomPost = RoomPost.Value;
                    AgentMessageAttachments.Current.Value = owner == "communications" && name is ("send_message" or "chat_send")
                        ? AgentMessageAttachments.Read(args, session.bindings.Assets) : null;
                    RoomPost.Value = roomPost;
                    try
                    {
                        result = ToolDiagnostics.AnnotateResult(name, owner, name != AgentSkill.Turn.Activate && session.Pacing is { } gate
                            ? await gate.Execute(name, () => enabled.Invoke(name, args, token, owner), token, session.CanRunDuringCopilotResponse, session.RunsWhileRoomPaused)
                            : await enabled.Invoke(name, args, token, owner));
                    }
                    finally
                    {
                        AgentMessageAttachments.Current.Value = priorAttachments;
                        RoomPost.Value = priorRoomPost;
                    }
                }
                catch (Exception error) when (error is not OperationCanceledException || !token.IsCancellationRequested)
                {
                    result = ToolDiagnostics.FromException(name, owner, error);
                }
                if (name == "chat_send" && session.Name == "ChatAgent" && session.Pacing?.IsEnsemble != true &&
                    finishAfterTool is null && submitted is null && result.GetBoolean("sent"))
                    SentReply = true;
                var text = !checkpointBranch && name is not ("db_read" or "history_recall") && result is JsonValue value
                    ? value.ToString() : JsonValues.Serialize(result);
                var plain = result is JsonValue scalar && scalar.TryGetValue<string>(out var rawText) && rawText == text;
                var checkpoint = enabled.UsesSessionState(name, owner) ? interaction?.Stage() : null;
                run.Finish(journal, result is JsonObject diagnostic && diagnostic["diagnostic"] is not null ? "failed" : "completed",
                    text, plain, checkpoint);
                return new(text, plain, result);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                run.Finish(journal, "cancelled", "Tool call cancelled.");
                return new("Tool call cancelled.", true, JsonValues.Error("Tool call cancelled.", "cancelled"));
            }
            catch (Exception error)
            {
                run.Finish(journal, "failed", error.Message);
                throw;
            }
            finally { cancellation.Dispose(); }
        }
    }
}
