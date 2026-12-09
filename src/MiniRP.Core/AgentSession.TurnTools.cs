using System.Text.Json.Nodes;

namespace MiniRP.Core;

public sealed partial class AgentSession
{
    private sealed class TurnTools(
        AgentSession session, AgentRun run, ContextBudget budget, bool checkpointBranch,
        IReadOnlySet<string>? terminalTools, Func<bool>? submitted, Func<bool>? finishAfterTool, InteractiveRun? interaction)
    {
        public bool SentReply { get; private set; }

        public (PendingTool Tool, JsonObject Journal) Start(AgentSkill.Turn enabled, JsonNode? call, string name, string id, bool last,
            Task<ToolCompletion>[] prerequisites, Func<string, string, ReplyCheckpoint>? roomPost, CancellationToken lifetime)
        {
            var offered = enabled.Offers(name);
            var owner = enabled.OwnerOf(name);
            var cancellation = CancellationTokenSource.CreateLinkedTokenSource(lifetime);
            var journal = run.Start(id, name, cancellation, interaction?.Id);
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
                item[ToolTrace.Source] = enabled.TraceSource(name);
                if (phase == ToolPresentation.Result) item[ToolTrace.ResultPlain] = plain;
                if (enabled.Presentation(name, phase, text, plain) is { } presentation)
                {
                    item[ToolPresentation.DisplayKey(phase)] = presentation.Display;
                    item[ToolPresentation.ReferenceKey(phase)] = presentation.Reference;
                }
                session.emit(item);
            }
            Task<ToolCompletion> InvokeTool() =>
                Invoke(enabled, call, name, owner, last, prerequisites, roomPost, cancellation, journal);

            void Report(ToolCompletion result) => EmitTool("tool_end", ToolPresentation.Result, result.Text, result.Plain);
            EmitTool("tool_start", ToolPresentation.Arguments, call.GetObject("function").GetString("arguments"));
            // A synchronous platform adapter must never occupy the session scheduler.
            var work = enabled.UsesSessionState(name) ? AgentRunService.Execute(InvokeTool) : Task.Run(InvokeTool);
            return (new(id, name, work, Report), journal);
        }

        private async Task<ToolCompletion> Invoke(AgentSkill.Turn enabled, JsonNode? call, string name, string? owner, bool last,
            Task<ToolCompletion>[] prerequisites, Func<string, string, ReplyCheckpoint>? roomPost,
            CancellationTokenSource cancellation, JsonObject journal)
        {
            var token = cancellation.Token;
            try
            {
                JsonNode? result;
                try
                {
                    if (prerequisites.Length > 0) await Task.WhenAll(prerequisites).WaitAsync(token);
                    token.ThrowIfCancellationRequested();
                    var args = ToolDiagnostics.ReadArguments(call.GetObject("function").GetString("arguments", "{}"));
                    if (checkpointBranch) LimitCheckpointRead(args, budget);
                    if (terminalTools?.Contains(name) == true && !last)
                        throw new ToolFailure("A submission must be the final tool in its batch. No changes submitted.",
                            "submission_order", "execution", "Make any prerequisite calls first. Submit last.");
                    if (submitted?.Invoke() == true || finishAfterTool?.Invoke() == true)
                        throw new ToolFailure("Submission must be the final tool in a batch.",
                            "submission_order", "execution", "Make any prerequisite calls before the submission.");

                    var priorAttachments = AgentMessageAttachments.Current.Value;
                    var priorRoomPost = RoomPost.Value;
                    AgentMessageAttachments.Current.Value = owner == "communications" && name is ("send_message" or "chat_send")
                        ? AgentMessageAttachments.Read(args, session.bindings.Assets) : null;
                    RoomPost.Value = roomPost;
                    try
                    {
                        result = ToolDiagnostics.AnnotateResult(name, owner, session.Pacing is { } gate
                            ? await gate.Execute(name, () => enabled.Invoke(name, args, token), token, session.CanRunDuringCopilotResponse, session.RunsWhileRoomPaused)
                            : await enabled.Invoke(name, args, token));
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
                var text = name is "db_read" or "history_recall" ? JsonValues.Serialize(result) : session.ToolText(result, budget);
                var plain = result is JsonValue scalar && scalar.TryGetValue<string>(out var rawText) && rawText == text;
                var checkpoint = enabled.UsesSessionState(name) ? interaction?.Stage() : null;
                run.Finish(journal, result is JsonObject diagnostic && diagnostic["diagnostic"] is not null ? "failed" : "completed",
                    text, plain, checkpoint);
                return new(text, plain);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                run.Finish(journal, "cancelled", "Tool call cancelled.");
                return new("Tool call cancelled.", true);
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
