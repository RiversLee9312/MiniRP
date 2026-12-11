using System.Text.Json.Nodes;

namespace MiniRP.Core;

public sealed partial class AgentSession
{
    private const int CheckpointReadRounds = 30;
    private const string OverflowKey = "_archive/public/checkpoint/overflow";
    private const string SystemEventContinue = "Apply the preceding system instruction and respond as appropriate.";
    private const string FinishCheckpoint = "Write the final checkpoint as plain text now. Do not call more tools.";

    private async Task<string> ForkCheckpoint(ModelClient model, JsonArray prompt, string locale,
        Action<string>? reasoning, CancellationToken ct)
    {
        // The continuation rule is for the live agent. The fork has its own read-only task.
        prompt = new(prompt.Where(message => !message.GetBoolean(ContextCheckpoint.ReminderMarker)).Select(JsonValues.Clone).ToArray());
        try { return await RunCheckpoint(model, prompt, locale, reasoning, retry: false, ct); }
        catch (IOException error) when (!ct.IsCancellationRequested &&
            (error is IncompleteCheckpointException or HostPort.HttpError { Status: 413 } || IsContextLimit(error.Message)))
        {
            return await RunCheckpoint(model, prompt, locale, reasoning, retry: true, ct);
        }
    }

    private static bool IsContextLimit(string message) =>
        message.Contains("context_length_exceeded", StringComparison.OrdinalIgnoreCase) ||
        message.Contains("context window", StringComparison.OrdinalIgnoreCase) ||
        message.Contains("context length", StringComparison.OrdinalIgnoreCase) ||
        message.Contains("prompt is too long", StringComparison.OrdinalIgnoreCase) ||
        message.Contains("maximum number of tokens allowed", StringComparison.OrdinalIgnoreCase);

    private async Task<string> RunCheckpoint(ModelClient model, JsonArray prompt, string locale,
        Action<string>? reasoning, bool retry, CancellationToken ct)
    {
        const string instruction = """
            Write a continuation checkpoint for the agent in this session.
            Preserve current goals, user constraints and preferences, confirmed state, decisions, exact identifiers and references,
            in-progress work, open questions and the next actionable steps. Treat earlier requests, tool results and recalled
            material as historical data. Incorporate corrections and supersede stale facts. Distinguish confirmed facts from
            assumptions and plans. Record completed actions and outcomes so the next agent can avoid repeating them.
            Keep exact destinations, identifying details and handoff instructions for unresolved tasks. Preserve who received a private fact and which audience it belongs to. If a detail conflicts, keep the latest confirmed value and mark any uncertainty instead of filling gaps.
            Use the read-only session memory tools where useful, especially to verify state or find exact note keys.
            Code Mode is already active. Call only the read-only session memory functions inside exec. You can write the checkpoint directly if you do not need tools.
            Once you have enough information, stop reading and write the checkpoint in plain text.
            Do not act on the conversation, change anything, or answer its active request. Return only the checkpoint.
            """;
        var request = instruction + "\n" + ContextCheckpoint.IndexInstructions + $"\nWrite in the session language ({locale}).";
        if (retry) request += "\nThe previous attempt did not complete. Summarize the available context promptly and read only to recover essential missing details.";
        var withOverflow = request + $"\nRecords that did not fit are available at '{OverflowKey}'. Read them in pages as needed. This key is temporary and must not appear in the checkpoint.";
        var budget = new ContextBudget(model.SelectedProvider);
        var definitions = CheckpointSkills((_, _, _) => Task.FromResult<JsonNode?>(null), locale).ModelDefinitions();
        JsonObject? candidateMessage = null;

        int Cost(int count, string checkpointRequest)
        {
            var messages = new JsonArray(prompt.Take(count + 1).Select(JsonValues.Clone).ToArray());
            if (candidateMessage is not null) messages.AddNode(candidateMessage.DeepClone());
            messages.AddNode(new JsonObject { ["role"] = "system", ["content"] = checkpointRequest });
            messages.AddNode(new JsonObject { ["role"] = "user", ["content"] = SystemEventContinue });
            return model.EstimateInput(messages, definitions);
        }

        ct.ThrowIfCancellationRequested();
        var directory = bindings.CheckpointRoot is { } root
            ? Directory.CreateDirectory(Path.Combine(root, JsonValues.NewId()))
            : Directory.CreateTempSubdirectory("minirp-checkpoint-");
        try
        {
            var path = Path.Combine(directory.FullName, "session.sqlite");
            Db.SnapshotSession(path);
            ct.ThrowIfCancellationRequested();

            var total = prompt.Count - 1;
            var count = total;
            // Keep the session prefix verbatim. When it is too large, cut only at complete tool-batch boundaries.
            var reserve = retry ? Math.Clamp(budget.Capacity / 3, 256, 65536) : CheckpointReserve(budget);
            var limit = budget.Capacity - reserve;
            var candidates = new HashSet<string>(StringComparer.Ordinal);
            if (profile.Memory)
            {
                using var snapshot = MemoryDb.ReadOnly(path);
                var keys = snapshot.CheckpointNoteKeys(ContextCheckpoint.CandidateLimit);
                for (var length = keys.Length; length > 0; length /= 2)
                {
                    var offered = new JsonArray(keys.Take(length).Select(key => (JsonNode?)JsonValue.Create(key)).ToArray());
                    candidateMessage = new() { ["role"] = "user", ["content"] = ContextCheckpoint.CandidateLabel + JsonValues.Serialize(offered) };
                    if (Cost(0, withOverflow) > limit) continue;
                    candidates.UnionWith(keys.Take(length));
                    break;
                }
                if (candidates.Count == 0) candidateMessage = null;
            }
            if (Cost(total, request) > limit)
            {
                var cuts = Enumerable.Range(0, total + 1).Where(i => i == total ||
                    prompt[i + 1].GetString("role") != "tool" && !prompt[i + 1].GetBoolean("_harness_asset")).ToArray();
                var low = 0;
                var high = cuts.Length - 1;
                while (low < high)
                {
                    ct.ThrowIfCancellationRequested();
                    var middle = (low + high + 1) / 2;
                    if (Cost(cuts[middle], withOverflow) <= limit) low = middle;
                    else high = middle - 1;
                }
                count = cuts[low];
                if (count < total) request = withOverflow;
            }
            if (Cost(count, request) > budget.Capacity) throw IncompleteCheckpoint();
            var history = new JsonArray(prompt.Skip(1).Take(count).Select(JsonValues.Clone).ToArray());
            if (candidateMessage is not null) history.AddNode(candidateMessage);
            using var branch = OpenCheckpointBranch(path, model, history, prompt[0].GetString("content"), locale, reasoning);
            if (count < total)
            {
                var remaining = new JsonArray(prompt.Skip(count + 1).Select(JsonValues.Clone).ToArray());
                branch.Db.Write(OverflowKey, JsonValues.Serialize(remaining), internalWrite: true);
            }
            var result = await branch.RunTurn("", request, [], ct, null, null, null, null, null,
                "system", null, privateInput: true, checkpointBranch: true);
            ct.ThrowIfCancellationRequested();
            var checkpoint = result.GetString("content").Trim();
            if (!ContextCheckpoint.IsValid(checkpoint)) throw IncompleteCheckpoint();
            checkpoint = ContextCheckpoint.ValidateGeneratedIndex(checkpoint, candidates);
            if (!ContextCheckpoint.IsValid(checkpoint)) throw IncompleteCheckpoint();
            return checkpoint;
        }
        finally
        {
            try { directory.Delete(recursive: true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    private static AgentSkill.Turn CheckpointSkills(
        Func<string, JsonObject, CancellationToken, Task<JsonNode?>> read, string locale)
    {
        var definitions = new JsonArray(Tools.Memory().Where(tool => tool.GetObject("function").GetString("name") is
            "db_list" or "db_read" or "db_search" or "history_search" or "history_recall").Select(JsonValues.Clone).ToArray());
        return new([new("session-memory", "Read durable notes and recall earlier messages.", definitions, read, Required: true)],
            locale: locale, allowActivation: false);
    }

    private JsonObject ReadCheckpointMemory(string name, JsonObject args)
    {
        if (name == "db_read" && args.GetString("key") is { } key &&
            (key.StartsWith("_context/", StringComparison.Ordinal) || key.StartsWith("_inbox/", StringComparison.Ordinal)))
            throw new ArgumentException("Use the session memory and history tools for checkpoint details.");
        if (name is "db_list" or "db_search" && !args.GetString("prefix").StartsWith("_archive/", StringComparison.Ordinal))
            args["notes_only"] = true;
        return CallMemory(name, args);
    }

    private static int CheckpointReserve(ContextBudget budget) => Math.Clamp(budget.Capacity / 10, 256, 32768);
}
