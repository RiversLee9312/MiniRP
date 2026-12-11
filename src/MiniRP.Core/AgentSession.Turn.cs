using System.Text.Json.Nodes;

namespace MiniRP.Core;

public sealed partial class AgentSession
{
    private async Task<JsonObject> RunTurnCore(string system, JsonObject messageInput, IReadOnlyList<AgentSkill> taskSkills,
        CancellationToken ct, Func<bool>? submitted, IReadOnlySet<string>? terminalTools,
        string? historyInput, Func<string?>? historySubmission, string? reference,
        bool checkpointBranch, Func<bool>? finishAfterTool, bool taskSkillsOnly, string? inputId, InteractiveRun? interaction)
    {
        if (interaction is { Resuming: true, InputDelivered: true })
        {
            messageInput["role"] = "user";
            messageInput["content"] = "Continue the interrupted task from the conversation and the recorded tool results.";
            messageInput["_harness_hidden"] = true;
            messageInput.Remove("attachments");
            messageInput.Remove("_harness_asset");
        }
        if (interaction is { Resuming: false, Superseded.Length: > 0 }) DropSupersededStage(interaction);
        var locale = bindings.Locale();
        if (!checkpointBranch)
        {
            if (AssignedTemplate is not null) Template = await AssignedTemplate(ct);
            var guidance = FormatTemplate?.Invoke(Template.Instructions) ?? Template.Instructions;
            if (system.Contains(TemplateSlot, StringComparison.Ordinal))
                system = system.Replace(TemplateSlot, guidance, StringComparison.Ordinal);
            else if (AssignedTemplate is not null && guidance.Length > 0 && !system.Contains(guidance, StringComparison.Ordinal))
                system += "\n" + guidance;
        }
        if (profile.LanguageGuidance is { } languageGuidance)
            system += "\n" + languageGuidance(locale);
        var context = new TurnContext(this, messageInput, inputId, interaction, locale, reference, checkpointBranch,
            historyInput, historySubmission, ct);
        var run = ActiveRun!;
        var tools = new TurnTools(this, run, context.Budget, checkpointBranch, terminalTools, submitted, finishAfterTool, interaction);
        using var toolQueue = new TurnToolQueue(tools, run, terminalTools, () => Inbox, context.Working, ct);
        AgentSkill.Turn? previousSkills = null;
        var retry = new TurnNetworkRetry(context.Model.Port);

        try
        {
            await context.DescribeInput();
            var checkpointToolRounds = 0;
            var finishingCheckpoint = false;
            while (true)
            {
                ct.ThrowIfCancellationRequested();
                if (!retry.Recovering && Pacing is { } pacing)
                    await pacing.WaitForRoom(ct, CanRunDuringCopilotResponse, RunsWhileRoomPaused);
                await toolQueue.DrainCompleted();
                await context.DrainSteers();
                var firstRequest = previousSkills is null;
                var enabled = checkpointBranch
                    ? CheckpointSkills(context.MemoryTool, locale)
                    : new AgentSkill.Turn(TurnSkills(context, run, taskSkills, taskSkillsOnly, toolQueue.AddSample),
                        previousSkills?.ActiveNames ?? context.ActiveSkills, locale);
                previousSkills = enabled;
                var definitions = enabled.ModelDefinitions();
                var (messages, estimatedInput) = await context.PreparePrompt(system, enabled, definitions, firstRequest);

                var (message, networkError) = await context.ReceiveReply(messages, enabled, definitions, estimatedInput,
                    recovering: retry.Recovering);
                if (networkError is not null)
                {
                    // An unfinished model response has no executed tools. Replay from the same
                    // inputs and completed tool results, retaining this turn across manual retry.
                    if (await retry.TryAgain(checkpointBranch ? null : Pacing?.Network, ct)) continue;
                    if (!checkpointBranch && profile.Name == "PluginAgent")
                        await context.Commit(definitions, enabled.ActiveNames);
                    throw networkError;
                }
                if (message is null) continue;
                retry.Succeeded();
                if (Pacing is { } continuation) await continuation.WaitForRoom(ct, CanRunDuringCopilotResponse, RunsWhileRoomPaused);
                context.MarkInterruptionsProcessed();
                context.AcceptReply(message);
                var calls = message.GetArray("tool_calls");
                if (checkpointBranch)
                {
                    if (calls.Count == 0) return message;
                    if (finishingCheckpoint) throw IncompleteCheckpoint();
                }
                if (calls.Count == 0)
                {
                    if (toolQueue.HasPending)
                    {
                        await toolQueue.WaitForPendingOrSteer();
                        continue;
                    }
                    if (submitted is not null && !submitted())
                    {
                        context.RequestSubmission();
                        continue;
                    }
                    if (context.AcceptSteersBeforeFinish()) continue;
                    await context.Commit(definitions, enabled.ActiveNames, message);
                    return message;
                }
                context.BeginBatch(run);
                var firstResult = context.Working.Count;
                await toolQueue.RunBatch(enabled, calls, (name, modelTool, id, index) => context.RoomPostCheckpoint(message, name, modelTool, id, index),
                    () => context.MeasureSessionInfo(definitions));
                if (checkpointBranch)
                    finishingCheckpoint = context.FitCheckpointBatch(definitions, firstResult, ++checkpointToolRounds >= CheckpointReadRounds);
                context.CompleteBatch(enabled.ActiveNames);
                await toolQueue.DrainCompleted();
                if (!toolQueue.HasPending && (submitted?.Invoke() == true || finishAfterTool?.Invoke() == true || tools.SentReply))
                {
                    await context.Commit(definitions, enabled.ActiveNames, message);
                    return message;
                }
            }
        }
        finally
        {
            retry.Finish();
            await toolQueue.CancelRunning();
            context.Recover();
        }
    }

    private IEnumerable<AgentSkill> TurnSkills(TurnContext context, AgentRun run, IReadOnlyList<AgentSkill> taskSkills,
        bool taskSkillsOnly, Action<JsonObject> addSample)
    {
        if (!taskSkillsOnly || taskSkills.Count > 0) yield return run.Communications();
        if (!taskSkillsOnly && profile.Memory)
            yield return new("session-memory", "Save durable notes and recall earlier messages.", Tools.Memory(), context.MemoryTool,
                Required: true, Instructions: MemoryInstructions);
        foreach (var skill in taskSkills) yield return skill;
        if (taskSkillsOnly) yield break;
        foreach (var extra in bindings.Skills(context.Model.SelectedProvider, addSample, context.Locale, context.Descriptions, context.AssetWatches))
            yield return extra;
        if (bindings.OpenUi() is { Length: > 0 and <= 60000 } openUi)
            yield return new("interactive-ui",
                "Actively use OpenUI to compose visually clear, well-laid-out replies. Use as many inline surfaces as the answer benefits from, wherever they belong, without waiting for a request for UI.",
                new(), (_, _, _) => throw new InvalidOperationException("This skill renders OpenUI from the response."),
                Instructions: openUi);
    }
}
