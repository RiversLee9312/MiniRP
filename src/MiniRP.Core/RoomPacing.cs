using System.Globalization;
using System.Text.Json.Nodes;

namespace MiniRP.Core;

internal sealed class RoomPacing
{
    private readonly Workspace world;
    private readonly RoomNetworkRecovery network;

    public RoomPacing(Workspace world)
    {
        this.world = world;
        network = new(world.RoomGate, Changed);
    }

    internal static bool IsDetailed(JsonObject status) => status.GetString("status_style") is "detailed" or "full";

    internal enum Effect { None, Story, Post, Question, Status, Resume }

    public const int DefaultReadingSpeed = 16;
    private TaskCompletionSource changed = NewSignal();
    private long revealUntil;
    private readonly Dictionary<string, (string Chat, long Started, int Duration, bool PacesPosts)> reveals = new(StringComparer.Ordinal);
    private string watched = "";
    private bool active;
    private Action<bool>? pauseObserver;
    private Timer? readingTimer;
    private bool reportedPause;
    private bool ensembleReadingAnimation = true;

    internal JsonObject? EnvironmentQuestion => world.RoomInfo["_room_question"] as JsonObject;
    internal JsonObject? Question => EnvironmentQuestion ??
        (world.CopilotEnabled ? world.RoomInfo["_copilot"]?["question"] as JsonObject : null);
    private bool ResponsePending => world.CopilotEnabled && CopilotResponse.BlocksRoom(world.RoomInfo["_copilot"]);
    internal bool PlayerPaused => world.RoomInfo.GetBoolean("_paused_by_player");
    internal bool IsEnsemble => world.Mode == "ensemble";

    internal void RequirePlayerInput()
    {
        if (PlayerPaused) throw new InterfaceError("core_error_room_paused", "Resume the room before sending another message.");
    }

    internal void SetPlayerPaused(bool paused)
    {
        lock (world.RoomGate)
        {
            if (paused == PlayerPaused) return;
            if (paused) world.RoomInfo["_paused_by_player"] = true;
            else world.RoomInfo.Remove("_paused_by_player");
            world.Save();
            Changed();
        }
    }
    private long RemainingResponseReading => ReadingAnimationEnabled && world.CopilotEnabled
        ? (world.RoomInfo["_copilot"]?["status_read_until_ms"]?.GetValue<long>() ?? 0) - DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
        : 0;
    internal bool IsPaused
    {
        get { lock (world.RoomGate) return Paused(copilotResponse: false) || network.PausesRoom; }
    }
    internal int ReadingSpeed { get; set; } = DefaultReadingSpeed;
    internal bool ReadingAnimationEnabled => !IsEnsemble || Volatile.Read(ref ensembleReadingAnimation);

    internal bool ConfigureReading(int speed, bool enabled)
    {
        lock (world.RoomGate)
        {
            ReadingSpeed = speed;
            if (ensembleReadingAnimation == enabled) return false;
            Volatile.Write(ref ensembleReadingAnimation, enabled);
            if (!IsEnsemble) return false;
            if (!enabled)
            {
                reveals.Clear();
                revealUntil = 0;
                ClearQuestionTiming(EnvironmentQuestion);
                if (world.RoomInfo["_copilot"] is JsonObject status)
                {
                    status.Remove("status_reveal_ms");
                    status.Remove("status_read_until_ms");
                    ClearQuestionTiming(status["question"] as JsonObject);
                }
            }
            Changed();
            return true;
        }
    }

    private static void ClearQuestionTiming(JsonObject? question)
    {
        if (question is null) return;
        question.Remove("reveal_ms");
        question.Remove("_reveal_started_ms");
        foreach (var option in question.GetArray("options").OfType<JsonObject>())
        {
            option.Remove("label_reveal_ms");
            option.Remove("description_reveal_ms");
        }
    }

    internal void Activate()
    {
        lock (world.RoomGate) active = true;
    }

    internal void ObservePause(Action<bool> observer, bool lastReportedPause = false)
    {
        lock (world.RoomGate)
        {
            readingTimer?.Dispose();
            reportedPause = lastReportedPause;
            pauseObserver = observer;
            readingTimer = new Timer(_ => { lock (world.RoomGate) PublishPause(); });
            PublishPause();
        }
    }

    internal void StopObserving()
    {
        lock (world.RoomGate)
        {
            pauseObserver = null;
            network.StopObserving();
            readingTimer?.Dispose();
            readingTimer = null;
        }
    }

    internal RoomNetworkRecovery Network => network;
    internal bool IsNetworkRecovering => network.IsActive;
    internal void ObserveNetwork(bool ensemble, Action<string> observer) => network.Observe(ensemble, observer);
    internal void RetryNetwork() => network.Retry();

    private void PublishPause()
    {
        if (pauseObserver is null) return;
        var remaining = PauseRemaining(copilotResponse: false);
        readingTimer?.Change(remaining > 0 ? remaining : Timeout.Infinite, Timeout.Infinite);
        var paused = remaining != 0;
        if (reportedPause == paused) return;
        pauseObserver(paused);
        reportedPause = paused;
    }

    private static TaskCompletionSource NewSignal() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    internal void Changed()
    {
        lock (world.RoomGate)
        {
            changed.TrySetResult();
            changed = NewSignal();
            PublishPause();
        }
    }

    internal void Watch(string conversation)
    {
        lock (world.RoomGate)
        {
            if (watched == conversation) return;
            watched = conversation;
            revealUntil = reveals.Values.Where(reveal => reveal.Chat == conversation && reveal.PacesPosts)
                .Select(reveal => reveal.Started + reveal.Duration).DefaultIfEmpty().Max();
            Changed();
        }
    }

    internal int Reveal(string chat, string text, string block = "", bool pacePosts = true)
    {
        lock (world.RoomGate)
        {
            if (text.Length == 0 || !ReadingAnimationEnabled) return 0;
            var milliseconds = RevealDuration(text);
            var now = Environment.TickCount64;
            foreach (var expired in reveals.Where(entry => entry.Value.Started + entry.Value.Duration <= now).Select(entry => entry.Key).ToArray())
                reveals.Remove(expired);
            if (block.Length > 0) reveals[block] = (chat, now, milliseconds, pacePosts);
            if (pacePosts && chat.Length > 0 && chat == watched)
            {
                revealUntil = now + milliseconds;
                Changed();
            }
            return milliseconds;
        }
    }

    internal JsonObject AnimateMessage(JsonObject block)
    {
        lock (world.RoomGate)
        {
            if (ReadingAnimationEnabled && reveals.TryGetValue(block.GetString("id"), out var reveal) &&
                Environment.TickCount64 - reveal.Started is var elapsed && elapsed < reveal.Duration)
            {
                block["reveal_ms"] = reveal.Duration;
                block["reveal_elapsed_ms"] = elapsed;
            }
            return block;
        }
    }

    internal int RevealDuration(string text) => text.Length == 0 || !ReadingAnimationEnabled ? 0 :
        Math.Max(180, (int)(1000L * new StringInfo(text).LengthInTextElements / ReadingSpeed));

    internal Task WaitForRoom(CancellationToken token, bool copilotResponse = false, bool environment = false,
        Action? onReleased = null) => Wait(token, copilotResponse, environment, onReleased: onReleased);

    internal async Task WaitUntilPaused(CancellationToken token)
    {
        while (true)
        {
            Task signal;
            lock (world.RoomGate)
            {
                token.ThrowIfCancellationRequested();
                if (Paused(copilotResponse: false) || network.PausesRoom) return;
                signal = changed.Task;
            }
            await signal.WaitAsync(token);
        }
    }

    private bool Paused(bool copilotResponse) => PauseRemaining(copilotResponse) != 0;

    private long PauseRemaining(bool copilotResponse)
    {
        if (PlayerPaused || Question is not null || !copilotResponse && ResponsePending) return Timeout.Infinite;
        return copilotResponse ? 0 : Math.Max(0, RemainingResponseReading);
    }

    private long WaitRemaining(bool copilotResponse, bool environment, Effect effect)
    {
        if (!active) return 0;
        if (network.PausesRoom) return Timeout.Infinite;
        var remaining = environment ? 0 : PauseRemaining(copilotResponse);
        if (remaining != 0) return remaining;
        if (copilotResponse && (effect == Effect.Question || effect is (Effect.Story or Effect.Post) && !ResponsePending) &&
            (remaining = RemainingResponseReading) > 0) return remaining;
        // Each update waits for the preceding text to appear. The reading grace period still paces the room.
        if (ReadingAnimationEnabled && effect == Effect.Status && world.RoomInfo["_copilot"] is JsonObject status && IsDetailed(status))
        {
            var started = status["status_started_ms"]?.GetValue<long>() ?? 0;
            return Math.Max(0, started + status.GetInt32("status_reveal_ms") - DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        }
        // Showing a message only paces the next public post. Other work can continue.
        return ReadingAnimationEnabled && effect == Effect.Post ? Math.Max(0, revealUntil - Environment.TickCount64) : 0;
    }

    private async Task Wait(CancellationToken token, bool copilotResponse, bool environment, Effect effect = Effect.None,
        Action? onReleased = null)
    {
        while (true)
        {
            Task signal;
            long remaining;
            lock (world.RoomGate)
            {
                token.ThrowIfCancellationRequested();
                remaining = WaitRemaining(copilotResponse, environment, effect);
                if (remaining == 0)
                {
                    onReleased?.Invoke();
                    return;
                }
                signal = changed.Task;
            }
            try
            {
                await signal.WaitAsync(remaining == Timeout.Infinite ? Timeout.InfiniteTimeSpan :
                    TimeSpan.FromMilliseconds(remaining), token);
            }
            catch (TimeoutException) { }
        }
    }

    internal async Task<T> Execute<T>(Effect effect, Func<Task<T>> action, CancellationToken token, bool copilotResponse = false,
        bool environment = false)
    {
        while (true)
        {
            await Wait(token, copilotResponse, environment, effect);
            if (effect == Effect.None)
                return await action();
            Task<T> result;
            lock (world.RoomGate)
            {
                token.ThrowIfCancellationRequested();
                // Committing a room change and starting its next pause or reveal share this final check.
                if (WaitRemaining(copilotResponse, environment, effect) != 0) continue;
                result = action();
            }
            return await result;
        }
    }

    internal JsonObject CreateQuestion(RoomDecision args, string conversation)
    {
        var text = args.Question.Trim();
        var options = args.Options;
        if (text.Length is 0 or > 600 || options.Length is < 2 or > 5)
            throw new ArgumentException("Provide a question of up to 600 characters with two to five choices.");
        var choices = new JsonArray();
        var labels = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var option in options)
        {
            var label = option.Label.Trim();
            var description = option.Description?.Trim() ?? "";
            if (label.Length is 0 or > 160 || description.Length > 400 || !labels.Add(label))
                throw new ArgumentException("Provide distinct short choice labels and optional descriptions.");
            var choice = new JsonObject { ["label"] = label, ["description"] = description };
            if (IsEnsemble && ReadingAnimationEnabled)
            {
                choice["label_reveal_ms"] = RevealDuration(label);
                choice["description_reveal_ms"] = RevealDuration(description);
            }
            choices.AddNode(choice);
        }
        text = QuestionPrompt(text, choices);
        var question = new JsonObject { ["id"] = WorkspaceIds.New(), ["question"] = text,
            ["options"] = choices, ["conversation"] = conversation };
        if (IsEnsemble && ReadingAnimationEnabled)
        {
            question["reveal_ms"] = RevealDuration(text);
            question["_reveal_started_ms"] = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        }
        return question;
    }

    // Some models also put a numbered copy of the choices at the end of the prompt.
    // Require a complete, ordered match so a list of clues in the question survives.
    private static string QuestionPrompt(string text, JsonArray options)
    {
        if (options.Count is < 2 or > 5 || !text.Contains('\n')) return text;
        var lines = text.ReplaceLineEndings("\n").Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        var first = lines.Length - options.Count;
        if (first < 1) return text;
        var start = char.ToUpperInvariant(lines[first][0]);
        if (start is not ('A' or '1' or 'Ａ' or '１')) return text;
        var matches = 0;
        for (var i = 0; i < options.Count; i++)
        {
            var line = lines[first + i];
            var label = options[i].GetString("label").Trim();
            var marker = start + i;
            if (line.Length < 3 || char.ToUpperInvariant(line[0]) != marker || !".．、:：)）".Contains(line[1]))
                return text;
            var body = line[2..].TrimStart();
            var indexed = label.Length > 1 && char.ToUpperInvariant(label[0]) == marker &&
                (char.IsWhiteSpace(label[1]) || ".．、:：)）".Contains(label[1]));
            if (indexed) label = label[2..].TrimStart();
            if (label.Length == 0 || body.Length == 0) return text;
            if (body.StartsWith(label, StringComparison.OrdinalIgnoreCase)) matches++;
            else if (!indexed) return text;
            else if (label.Length >= 2 && Enumerable.Range(0, label.Length - 1).Any(j =>
                label[j] is >= '\u3400' and <= '\u9fff' && body.AsSpan().Contains(label.AsSpan(j, 2), StringComparison.Ordinal)))
                matches++;
        }
        // Numbered labels may paraphrase a choice, but numbering alone isn't evidence.
        if (matches * 2 <= options.Count) return text;
        var cut = text.Length;
        for (var i = lines.Length - 1; i >= first; i--)
            cut = text.LastIndexOf(lines[i], cut - 1, StringComparison.Ordinal);
        return text[..cut].TrimEnd();
    }

    internal static JsonObject? PresentQuestion(JsonObject? question)
    {
        if (question?.DeepClone() is not JsonObject visible) return null;
        // Old saves retain the original question and answer IDs.
        var original = visible.GetString("question");
        var prompt = QuestionPrompt(original, visible.GetArray("options"));
        if (prompt != original)
        {
            visible["question"] = prompt;
            var duration = visible.GetInt32("reveal_ms");
            if (duration > 0)
                visible["reveal_ms"] = Math.Max(180, (int)((long)duration * prompt.Length / original.Length));
        }
        if (visible.Remove("_reveal_started_ms", out var started) && started is not null)
            visible["reveal_elapsed_ms"] = Math.Max(0, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - started.GetValue<long>());
        return visible;
    }

    internal static string ReadAnswer(JsonObject input, JsonObject? question)
    {
        if (!input.ContainsKey("option")) return input.GetString("text").Trim();
        var options = question.GetArray("options");
        var index = input.GetInt32("option", -1);
        if (index < 0 || index >= options.Count) throw new ArgumentException("Choose an option from this question.");
        return options[index].GetString("label");
    }

    internal const string QuestionGuidance = " Write only the situation and question in question. Put all choices exclusively in options. Do not list them in the prompt or add A/B/C or numeric prefixes to labels.";
    internal static JsonObject Tool(string guidance) =>
        RoomDecisionsSkill.MethodAskQuestion.Definition(guidance + QuestionGuidance);
}
