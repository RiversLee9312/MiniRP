using System.Text.Json.Nodes;

namespace MiniRP.Core;

public sealed partial class AgentSession
{
    private async Task<JsonObject> RunTurnCore(string system, JsonObject messageInput, IReadOnlyList<AgentSkill> taskSkills,
        CancellationToken ct, Func<bool>? submitted,
        string? historyInput, Func<string?>? historySubmission, string? reference,
        bool checkpointBranch, Func<bool>? finishAfterTool, bool taskSkillsOnly, string? inputId, InteractiveRun? interaction)
    {
        var locale = bindings.Locale();
        string? instructionRevision = null;
        if (!checkpointBranch)
        {
            string? character = null;
            if (AssignedTemplate is not null) (Template, character) = await AssignedTemplate(ct);
            var guidance = FormatTemplate?.Invoke(Template.Instructions) ?? Template.Instructions;
            if (system.Contains(TemplateSlot, StringComparison.Ordinal))
                system = system.Replace(TemplateSlot, guidance, StringComparison.Ordinal);
            else if (guidance.Length > 0 && !system.Contains(guidance, StringComparison.Ordinal))
                system += "\n" + guidance;
            if (character is not null)
            {
                instructionRevision = ContextUsage.Fingerprint(JsonValues.Serialize(new JsonArray(Template.Url, Template.Instructions, character)));
                system += "\n" + (FormatTemplate?.Invoke(character) ?? character);
            }
        }
        if (profile.LanguageGuidance is { } languageGuidance)
            system += "\n" + languageGuidance(locale);
        var context = new TurnContext(this, messageInput, inputId, interaction, locale, reference, checkpointBranch,
            historyInput, historySubmission, ct);
        var run = ActiveRun!;
        var tools = new TurnTools(this, run, context.Budget, checkpointBranch, submitted, finishAfterTool, interaction);
        var execAuthority = new Func<AgentSkill.Turn>(() =>
            CurrentAuthorizedExecTurn(run, !checkpointBranch));
        using var toolQueue = new TurnToolQueue(tools, run, context.Working, ct, this, execAuthority);
        AgentSkill.Turn? previousSkills = null;
        var retry = new TurnNetworkRetry(context.Model.Port);

        try
        {
            await context.DescribeInput();
            var finishingCheckpoint = false;
            while (true)
            {
                ct.ThrowIfCancellationRequested();
                if (!retry.Recovering && Pacing is { } pacing)
                    await pacing.WaitForRoom(ct, CanRunDuringCopilotResponse, RunsWhileRoomPaused, actorRole: PacingRole,
                        actorSession: PacingSessionId);
                toolQueue.AppendSamples();
                var firstRequest = previousSkills is null;
                var enabled = checkpointBranch
                    ? CheckpointSkills(locale)
                    : new AgentSkill.Turn(TurnSkills(context, run, taskSkills, taskSkillsOnly, toolQueue.AddSample),
                        previousSkills?.SavedActivations ?? context.ActiveSkills, locale,
                        openUiInstructions: taskSkillsOnly ? "" : bindings.OpenUi(),
                        skillActivated: skill => emit(new()
                        {
                            ["kind"] = "skill_activated", ["agent"] = Name,
                            ["skill"] = SkillUrl.Write(skill.Value)
                        }));
                run.CurrentSkills = enabled;
                await context.DrainSteers();
                previousSkills = enabled;
                var definitions = enabled.ModelDefinitions();
                var (messages, estimatedInput) = await context.PreparePrompt(system, enabled, definitions, firstRequest, instructionRevision);

                var modelWait = LabTrace.Begin();
                var receive = context.ReceiveReply(messages, enabled, definitions, estimatedInput,
                    recovering: retry.Recovering);
                if (!receive.IsCompleted && definitions.Any(definition =>
                    definition.GetObject("function").GetString("name") == CodeMode.Name))
                    WarmExecVm(context.Model.Port, enabled, ct);
                var (message, networkError) = await receive;
                LabTrace.Record("core.model_wait", modelWait);
                if (networkError is not null)
                {
                    // An unfinished model response has no executed tools. Replay from the same
                    // inputs and completed tool results, retaining this turn across manual retry.
                    if (await retry.TryAgain(checkpointBranch ? null : Pacing?.Network, ct)) continue;
                    if (!checkpointBranch && profile.Name == "TemporaryAgent")
                        await context.Commit(definitions, enabled.SavedActivations);
                    throw networkError;
                }
                if (message is null) continue;
                retry.Succeeded();
                if (Pacing is { } continuation) await continuation.WaitForRoom(ct, CanRunDuringCopilotResponse, RunsWhileRoomPaused,
                    actorRole: PacingRole, actorSession: PacingSessionId);
                context.MarkInterruptionsProcessed();
                // A tool may publish the reply itself. Only reject blank model finals
                // for interactive conversations that require a visible answer.
                var needsReply = profile.Name == "PresetAgent" ||
                    profile.Name == "ChatAgent" && interaction is not null && Pacing?.IsEnsemble != true;
                if (needsReply && message.GetArray("tool_calls").Count == 0 &&
                    string.IsNullOrWhiteSpace(message.GetString("content")))
                    throw new InvalidOperationException("The model finished without a visible reply.");
                context.AcceptReply(message);
                var calls = message.GetArray("tool_calls");
                if (checkpointBranch)
                {
                    if (calls.Count == 0) return message;
                    if (finishingCheckpoint) throw IncompleteCheckpoint();
                }
                if (calls.Count == 0)
                {
                    if (submitted is not null && !submitted())
                    {
                        context.RequestSubmission();
                        continue;
                    }
                    if (context.AcceptSteersBeforeFinish()) continue;
                    await context.Commit(definitions, enabled.SavedActivations, message);
                    return message;
                }
                context.BeginBatch(run);
                var firstResult = context.Working.Count;
                await toolQueue.RunBatch(enabled, calls, (modelTool, id, index) => context.RoomPostCheckpoint(message, modelTool, id, index),
                    () => context.MeasureSessionInfo(definitions));
                if (checkpointBranch)
                    finishingCheckpoint = context.FitCheckpointBatch(definitions, firstResult);
                context.CompleteBatch(enabled.SavedActivations);
                toolQueue.AppendSamples();
                if (submitted?.Invoke() == true || finishAfterTool?.Invoke() == true || tools.SentReply)
                {
                    await context.Commit(definitions, enabled.SavedActivations, message);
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
        yield return run.Outbox();
        if (!taskSkillsOnly && profile.Memory)
            yield return SessionLibrary(false);
        foreach (var skill in taskSkills) yield return skill;
        if (taskSkillsOnly) yield break;
        foreach (var extra in bindings.Skills(context.Model.SelectedProvider, addSample, context.Locale, context.Descriptions))
            yield return extra;
    }
}
