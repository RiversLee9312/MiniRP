using System.Text.Json.Nodes;

namespace MiniRP.Core;

public sealed partial class AgentSession
{
    // Owns the working history until the turn commits or restores its last durable checkpoint.
    private sealed class TurnContext
    {
        private readonly AgentSession session;
        private readonly JsonObject messageInput;
        private readonly JsonObject request;
        private readonly string input;
        private readonly string inputRole;
        private readonly string? historyInput;
        private readonly Func<string?>? historySubmission;
        private readonly string? reference;
        private readonly string referenceId;
        private readonly bool checkpointBranch;
        private readonly InteractiveRun? interaction;
        private readonly CancellationToken ct;
        private readonly SessionInstructions instructions;
        private readonly TurnMessages messagesInTurn;
        private HashSet<JsonObject> committed;
        private string summary;
        private bool summaryCommitted = true;
        private bool historyCommitted;
        private bool inputProcessed;
        private int acceptedCheckpoint;
        private int describedSteers;
        private (JsonArray Messages, JsonArray Tools, int Tokens)? measuredPrompt;

        public TurnContext(AgentSession session, JsonObject messageInput, string? inputId, InteractiveRun? interaction,
            string locale, string? reference, bool checkpointBranch, string? historyInput, Func<string?>? historySubmission,
            CancellationToken ct)
        {
            this.session = session;
            this.messageInput = messageInput;
            this.historyInput = historyInput;
            this.historySubmission = historySubmission;
            this.reference = reference;
            this.checkpointBranch = checkpointBranch;
            this.interaction = interaction;
            this.ct = ct;
            Locale = locale;
            input = messageInput.GetString("content");
            inputRole = messageInput.GetString("role");
            Working = (JsonArray)session.history.DeepClone();
            committed = Working.OfType<JsonObject>().ToHashSet<JsonObject>(ReferenceEqualityComparer.Instance);
            summary = session.Summary;
            Model = session.model.Bind(session.model.SelectedProvider);
            Descriptions = session.bindings.DescribeMedia?.Invoke(Model.SelectedProvider, Locale);
            session.sessionInfo = null;
            Budget = new ContextBudget(Model.SelectedProvider, session.profile.DeferCheckpoint);
            instructions = new SessionInstructions(session.instructionState);
            messagesInTurn = new TurnMessages(session, Working, messageInput, inputId, interaction, checkpointBranch, ct);
            Working.AddNode(messageInput);
            if (session.bindings.Assets is { } turnAssets)
                foreach (var entry in Working.OfType<JsonObject>()) turnAssets.RegisterMessage(entry, ct);
            request = messageInput;
            // Some providers require a user message to request a completion even after a system event.
            if (inputRole == "system")
            {
                request = new() { ["role"] = "user", ["content"] = SystemEventContinue,
                    ["_harness_hidden"] = true };
                Working.AddNode(request);
            }
            referenceId = reference is null ? "" : JsonValues.NewId();
            if (reference is not null) request["_harness_reference"] = referenceId;
        }

        public JsonArray Working { get; }
        public ModelClient Model { get; }
        public ContextBudget Budget { get; }
        public string Locale { get; }
        public MediaDescriptions? Descriptions { get; }
        public IEnumerable<string> ActiveSkills => instructions.ActiveSkills;

        public async Task DescribeInput()
        {
            if (Descriptions is not null && session.bindings.Assets is { } assets)
                await Descriptions.DescribeMessage(messageInput, assets, ct);
        }

        public async Task DrainSteers()
        {
            messagesInTurn.AppendSteers();
            if (Descriptions is not null && session.bindings.Assets is { } steerAssets)
                while (describedSteers < messagesInTurn.Interruptions.Count)
                    await Descriptions.DescribeMessage(messagesInTurn.Interruptions[describedSteers++].Input, steerAssets, ct);
        }

        public void MarkInterruptionsProcessed()
        {
            inputProcessed = true;
            messagesInTurn.MarkInterruptionsProcessed();
        }

        private bool InputCoveredByCheckpoint => inputProcessed && !Working.Contains(messageInput);

        private IEnumerable<JsonObject> PendingCompactionInput()
        {
            if (!inputProcessed)
            {
                yield return messageInput;
                if (!ReferenceEquals(request, messageInput)) yield return request;
            }
            foreach (var interruption in messagesInTurn.CompactionProtection()) yield return interruption;
        }

        public bool AcceptSteersBeforeFinish() => messagesInTurn.AppendSteers() || session.Inbox?.TryFinish() == false;

        public void RequestSubmission() =>
            Working.AddNode(new JsonObject { ["role"] = "user", ["content"] = SessionHistory.RetrySubmission, ["_harness_hidden"] = true });

        public void AcceptReply(JsonObject message)
        {
            if (interaction is not null) message[InteractiveRun.MessageKey] = interaction.Id;
            if (session.Inbox?.HideReplies == true) message["_harness_hidden"] = true;
            Working.AddNode(message);
            messagesInTurn.RememberReply(message.GetString("content"));
        }

        public async Task<(JsonArray Messages, int EstimatedInput)> PreparePrompt(string system, AgentSkill.Turn enabled,
            JsonArray definitions, bool firstRequest, string? instructionRevision)
        {
            if (firstRequest && instructionRevision is not null && instructionRevision != instructions.Revision)
                FoldInstructionFrames();
            if (!checkpointBranch && instructions.Update(system, enabled, definitions, instructionRevision) is { } update)
            {
                if (firstRequest) Working.Insert(Working.IndexOf(messageInput), update);
                else Working.AddNode(update);
            }
            var messages = Prompt(Working, summary);
            var estimatedInput = EstimatePreparedPrompt(messages, definitions);
            var used = session.usage.Forecast(Model, messages, definitions, estimatedInput);
            JsonArray? promptBeforeFrameFold = null;
            if (!checkpointBranch && Working.Any(SessionInstructions.IsFrame) &&
                used >= (Budget.Background ? Budget.Soft : Budget.Hard))
            {
                promptBeforeFrameFold = messages;
                FoldInstructionFrames();
                instructions.Update(system, enabled, definitions, instructionRevision);
                messages = Prompt(Working, summary);
                used = estimatedInput = Model.EstimateInput(messages, definitions);
            }
            UpdateSessionInfo(used);
            if (checkpointBranch)
            {
                if (estimatedInput > Budget.Capacity) throw IncompleteCheckpoint();
            }
            else if (await Compact(definitions, initialTokens: used, promptBeforeFrameFold: promptBeforeFrameFold) is { } compacted && compacted != summary)
            {
                summary = compacted;
                messages = Prompt(Working, summary);
                estimatedInput = Model.EstimateInput(messages, definitions);
            }
            return (messages, estimatedInput);
        }

        private void FoldInstructionFrames()
        {
            // These are generated configuration frames, not conversation messages.
            for (var i = Working.Count - 1; i >= 0; i--)
                if (SessionInstructions.IsFrame(Working[i])) Working.RemoveAt(i);
            instructions.Reset();
            session.usage.Invalidate();
        }

        public bool FitCheckpointBatch(JsonArray definitions, int firstResult)
        {
            int Measure() => Model.EstimateInput(Prompt(Working, summary), definitions);
            var target = Budget.Capacity - CheckpointReserve(Budget);
            if (Measure() <= target) return false;

            var results = Working.Skip(firstResult).OfType<JsonObject>().Where(message => message.GetString("role") == "tool")
                .Select(message => (Message: message, Text: message.GetString("content"))).ToArray();
            Working.AddNode(new JsonObject { ["role"] = "user", ["content"] = FinishCheckpoint, ["_harness_hidden"] = true });
            if (results.Length == 0 || Measure() <= target) return true;

            foreach (var (message, _) in results) message["content"] = "";
            var available = Math.Max(0, target - Measure());
            const string excerpt = "\n[Result shortened to fit the checkpoint window.]\n";
            // Keep small responses in full and distribute the remaining room among the larger ones.
            var remaining = results.Length;
            foreach (var (message, text) in results.OrderBy(result => ContextBudget.Text(result.Text)))
            {
                var share = available / remaining--;
                var preview = ContextBudget.Text(text) <= share ? text :
                    share > ContextBudget.Text(excerpt) + 4 ? CompactionPlan.FitText(text, share, excerpt) : "";
                message["content"] = preview;
                available = Math.Max(0, available - ContextBudget.Text(preview));
            }
            return true;
        }

        public Task<(JsonObject? Message, ModelEvents.Interrupted? NetworkError)> ReceiveReply(JsonArray messages, AgentSkill.Turn enabled,
            JsonArray definitions, int estimatedInput, bool recovering) =>
            session.ReceiveModelReply(Model, messages, enabled, checkpointBranch,
                recovering, messagesInTurn.Interruptions.Select(interruption => interruption.Original),
                messagesInTurn.MarkInterruptionsProcessed,
                text => AcceptReply(new() { ["role"] = "assistant", ["content"] = text }),
                messagesInTurn.RememberReply, estimatedInput, session.sessionInfo?.UsedTokens ?? estimatedInput, tokens =>
                {
                    session.usage.Observe(Model, messages, definitions, estimatedInput, tokens);
                    UpdateSessionInfo(tokens);
                }, ct);

        public void BeginBatch(AgentRun run)
        {
            if (checkpointBranch) return;
            run.BeginBatch(Working, summary, instructions.State, messagesInTurn.Deliveries());
            acceptedCheckpoint = messagesInTurn.Accepted.Count;
        }

        public void CompleteBatch(IEnumerable<string> activeSkills)
        {
            if (checkpointBranch) return;
            instructions.RememberActiveSkills(activeSkills);
            // Keep a detached checkpoint so that a later partial turn cannot mutate it.
            session.history = (JsonArray)Working.DeepClone();
            session.Summary = summary;
            session.instructionState = (JsonObject)instructions.State.DeepClone();
            session.Save(session.history, session.Summary, session.instructionState, messagesInTurn.Deliveries(), Locale,
                completeBatch: true, inputCoveredByCheckpoint: InputCoveredByCheckpoint);
            committed = Working.OfType<JsonObject>().ToHashSet<JsonObject>(ReferenceEqualityComparer.Instance);
        }

        public void Recover()
        {
            if (checkpointBranch || historyCommitted) return;
            session.RecoverToolBatch(AgentRun.Calls);
            var retained = (JsonArray)session.history.DeepClone();
            foreach (var item in messagesInTurn.Accepted.Skip(acceptedCheckpoint).Where(messagesInTurn.Processed))
            {
                var copy = (JsonObject)item.DeepClone();
                if (copy.GetString("role") == "assistant") copy[InterruptedReplyKey] = true;
                retained.AddNode(copy);
            }
            session.Save(retained, session.Summary, session.instructionState, messagesInTurn.Deliveries(), Locale);
            session.history = retained;
            RecordAccepted();
        }

        private void UpdateSessionInfo(int tokens)
        {
            var provider = Model.SelectedProvider;
            session.sessionInfo = new(provider.Model, provider.Id, provider.ContextWindow, tokens);
        }
        public void MeasureSessionInfo(JsonArray definitions)
        {
            var messages = Prompt(Working, summary);
            var estimate = EstimatePreparedPrompt(messages, definitions);
            // This prompt belongs only to the measurement. The next dispatch
            // still builds its current catalog and history, then compares them.
            measuredPrompt = messages.All(message => message.GetArray("attachments").Count == 0) ?
                (messages, (JsonArray)definitions.DeepClone(), estimate) : null;
            UpdateSessionInfo(session.usage.Forecast(Model, messages, definitions, estimate));
        }

        private int EstimatePreparedPrompt(JsonArray messages, JsonArray definitions)
        {
            if (measuredPrompt is { } measured && JsonNode.DeepEquals(messages, measured.Messages) &&
                JsonNode.DeepEquals(definitions, measured.Tools))
            {
                LabTrace.Record("core.prompt_estimate_hit", LabTrace.Begin());
                return measured.Tokens;
            }
            return Model.EstimateInput(messages, definitions);
        }
        private void RecordAccepted()
        {
            var historyTriggered = messagesInTurn.RespondingToHistoryChange;
            foreach (var item in messagesInTurn.Accepted)
            {
                if (item.GetBoolean("_harness_hidden") || !messagesInTurn.Processed(item)) continue;
                var original = ReferenceEquals(item, messageInput) ? historyInput ?? input : null;
                var role = item.GetString("role");
                session.RecordTranscript(role, MessageAttachments.Text(item, original), !historyTriggered || role != "assistant");
            }
        }
        public async Task Commit(JsonArray definitions, IEnumerable<string> activeSkills, JsonObject? response = null)
        {
            ct.ThrowIfCancellationRequested();
            MeasureSessionInfo(definitions);
            instructions.RememberActiveSkills(activeSkills);
            var recoverableAnswer = response is not null && (session.Name != "PresetAgent" || !string.IsNullOrWhiteSpace(response.GetString("content")));
            session.Save(Working, summary, instructions.State, messagesInTurn.Deliveries(), Locale,
                finalResponse: recoverableAnswer ? interaction?.Final(response!) : null,
                inputCoveredByCheckpoint: InputCoveredByCheckpoint);
            historyCommitted = true;
            session.history = Working;
            session.Summary = summary;
            session.instructionState = instructions.State;
            RecordAccepted();
            if (response is not null && session.Inbox?.HideReplies != true && historySubmission?.Invoke() is { } submission)
            {
                session.RecordTranscript("assistant", submission, !messagesInTurn.RespondingToHistoryChange);
            }
            if (response is not null && session.profile.FollowUp) await Compact(definitions, prepareOnly: true);
        }
        private JsonArray Prompt(JsonArray records, string checkpoint) =>
            BuildTurnPrompt(records, ContextCheckpoint.ValidateSavedIndex(checkpoint, session.Db), instructions.Base,
                session.profile.Memory, reference, referenceId, inputRole);

        private Task<string> Compact(JsonArray definitions, bool prepareOnly = false, int? initialTokens = null,
            JsonArray? promptBeforeFrameFold = null)
        {
            int Measure(JsonArray records, string checkpoint, bool useProviderUsage)
            {
                var messages = Prompt(records, checkpoint);
                var estimate = Model.EstimateInput(messages, definitions);
                return useProviderUsage ? session.usage.Forecast(Model, messages, definitions, estimate) : estimate;
            }
            void Applied(string checkpoint, bool committedOnly)
            {
                session.usage.Invalidate();
                UpdateSessionInfo(Measure(Working, checkpoint, useProviderUsage: false));
                summaryCommitted &= committedOnly;
                if (!summaryCommitted) return;
                // A failed or cancelled current turn must not roll a valid compaction
                // of earlier committed messages back to the already oversized history.
                var retained = new JsonArray(Working.OfType<JsonObject>().Where(committed.Contains)
                    .Select(message => message.DeepClone()).ToArray());
                var savedInstructions = (JsonObject)instructions.State.DeepClone();
                session.Save(retained, checkpoint, savedInstructions, inputCoveredByCheckpoint: InputCoveredByCheckpoint);
                session.history = retained;
                session.Summary = checkpoint;
                session.instructionState = savedInstructions;
            }
            var baseline = summary;
            return session.compactor.Compact(Model, Working, summary, instructions.Base, Budget, Measure, PendingCompactionInput(),
                committed.Contains, Applied, (records, checkpoint) =>
                    promptBeforeFrameFold is not null && checkpoint == baseline ? promptBeforeFrameFold : Prompt(records, checkpoint),
                (prompt, reasoning, token) => session.ForkCheckpoint(Model, prompt, Locale, reasoning, token),
                ct, prepareOnly, initialTokens);
        }

        public Func<string, string, ReplyCheckpoint>? RoomPostCheckpoint(JsonObject message, string modelTool, string id, int callIndex)
        {
            if (session.profile.Name != "ChatAgent" || session.Pacing?.IsEnsemble != true || checkpointBranch)
                return null;

            // A visible post can be versioned before this tool batch commits. Preserve
            // this request and its processed deliveries through the posted reply.
            var prefix = (JsonArray)Working.DeepClone();
            var capturedCalls = prefix[Working.IndexOf(message)].GetArray("tool_calls");
            while (capturedCalls.Count > callIndex + 1) capturedCalls.RemoveAt(capturedCalls.Count - 1);
            var processed = messagesInTurn.Deliveries().ToArray();
            var capturedSummary = summary;
            var capturedInstructions = (JsonObject)instructions.State.DeepClone();
            var coveredInput = InputCoveredByCheckpoint;
            return (scene, block) => new(session.Db.Path, database =>
            {
                var historyAtReply = (JsonArray)prefix.DeepClone();
                var receipt = new JsonObject { ["sent"] = true, ["chat"] = scene, ["id"] = block };
                historyAtReply.AddNode(new JsonObject { ["role"] = "tool", ["tool_call_id"] = id,
                    ["name"] = modelTool, ["content"] = JsonValues.Serialize(receipt) });
                session.Save(historyAtReply, capturedSummary, capturedInstructions, processed, Locale, target: database,
                    inputCoveredByCheckpoint: coveredInput);
                database.WriteInternal((RoomReplyCheckpointKey, block));
            });
        }

    }
}
