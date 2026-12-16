using System.Text.Json.Nodes;

namespace MiniRP.Core;

public sealed partial class AgentSession
{
    private async Task<(JsonObject? Message, ModelEvents.Interrupted? NetworkError)> ReceiveModelReply(
        ModelClient turnModel, JsonArray messages, AgentSkill.Turn enabled, bool requireComplete, bool retryingNetwork,
        IEnumerable<JsonObject> interruptions, Action onContent, Action<string> savePartial, Action<string> cancelledReply,
        int estimatedInput, int promptTokens, Action<int> inputUsage, CancellationToken ct)
    {
                var block = JsonValues.NewId();
                var metrics = new ModelRequestMetrics(turnModel.SelectedProvider, estimatedInput);
                var outcome = "failed";
                enabled.Broadcast("turn.started", new() { ["name"] = "turn.started", ["block"] = block });
                emit(new()
                {
                    ["kind"] = "turn_start",
                    ["agent"] = Name,
                    ["block"] = block
                });
                JsonObject? message = null;
                var generation = Inbox?.BeginGeneration(ct);
                var partial = new System.Text.StringBuilder();
                var displayedProse = enabled.IsActive("interactive-ui") ? new System.Text.StringBuilder() : null;
                var display = new Dictionary<string, System.Text.StringBuilder>(StringComparer.Ordinal);
                var retrying = false;
                var cancelled = false;
                ModelEvents.Interrupted? networkError = null;
                void MarkVisibleText(string text)
                {
                    if (string.IsNullOrWhiteSpace(text)) return;
                    metrics.VisibleText(text);
                    ActiveRun?.MarkVisibleText();
                }
                void EmitDisplay(JsonObject item)
                {
                    var id = item.GetString("block");
                    if (item.GetString("kind") is "turn_end" or "open_ui_end")
                    {
                        if (retrying) item["retrying"] = true;
                        if (display.Remove(id, out var text)) AddPublishedAssets(item, text.ToString());
                    }
                    else
                    {
                        if (!display.TryGetValue(id, out var text))
                        {
                            if (id != block) item["_request_block"] = block;
                            display[id] = text = new();
                        }
                        text.Append(item.GetString("text"));
                        if (item.GetString("type") == "content")
                        {
                            displayedProse?.Append(item.GetString("text"));
                            MarkVisibleText(item.GetString("text"));
                        }
                    }
                    emit(item);
                }
                var openUiStream = displayedProse is null ? null : new OpenUiStream(Name, block, EmitDisplay);
                try
                {
                    var requestToken = generation?.Token ?? ct;
                    Action? starting = ModelRequestStarting is { } observer ? () => observer(interruptions) : null;
                    if (!retryingNetwork && Pacing is { } beforeModel)
                        await beforeModel.WaitForRoom(requestToken, CanRunDuringCopilotResponse, RunsWhileRoomPaused, starting);
                    else
                    {
                        requestToken.ThrowIfCancellationRequested();
                        starting?.Invoke();
                    }
                    message = await Complete(turnModel, messages, enabled, (type, value) =>
                    {
                        if (type == "content")
                        {
                            if (value.Length > 0) onContent();
                            partial.Append(value);
                            if (openUiStream is not null)
                            {
                                openUiStream.Append(value);
                                return;
                            }
                            MarkVisibleText(value);
                        }
                        else if (type == "reasoning") metrics.Reasoning(value);
                        emit(new() { ["kind"] = "delta", ["agent"] = Name, ["block"] = block, ["type"] = type, ["text"] = value });
                    }, metrics, promptTokens, requestToken, requireComplete);
                    outcome = "completed";
                    if (metrics.Usage.Input is > 0 and var tokens) inputUsage(tokens);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    outcome = "cancelled";
                    cancelled = true;
                    throw;
                }
                catch (OperationCanceledException) when (generation?.IsCancellationRequested == true)
                {
                    outcome = "steered";
                    if (partial.Length > 0) savePartial(partial.ToString());
                }
                catch (ModelEvents.Interrupted error)
                {
                    outcome = "network_error";
                    metrics.HttpStatus = (error.InnerException as HostPort.HttpError)?.Status;
                    retrying = error.ResponseStarted;
                    networkError = error;
                }
                catch (HostPort.HttpError error)
                {
                    metrics.HttpStatus = error.Status;
                    throw;
                }
                finally
                {
                    Inbox?.EndGeneration();
                    enabled.Broadcast("turn.finished", new() { ["name"] = "turn.finished", ["block"] = block, ["interrupted"] = message is null });
                    openUiStream?.Finish(message is null);
                    var end = new JsonObject { ["kind"] = "turn_end", ["agent"] = Name, ["block"] = block, ["interrupted"] = message is null };
                    var measurement = metrics.Describe(outcome);
                    ActiveRun?.RecordModelRequest(block, measurement);
                    end["metrics"] = measurement;
                    if (retrying) end["retrying"] = true;
                    if (openUiStream is null) AddPublishedAssets(end, partial.ToString());
                    emit(end);
                    if (cancelled) cancelledReply((displayedProse ?? partial).ToString());
                }
        return (message, networkError);
    }
}
