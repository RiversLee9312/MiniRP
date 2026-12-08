using System.Globalization;
using System.Text.Json.Nodes;

namespace MiniRP.Core;

internal sealed class RoomPacing(Workspace world)
{
    private enum Effect { None, Story, Post, Question }

    public const int DefaultReadingSpeed = 16;
    private TaskCompletionSource changed = NewSignal();
    private long revealUntil;
    private readonly Dictionary<string, (string Chat, long Started, int Duration, bool PacesPosts)> reveals = new(StringComparer.Ordinal);
    private string watched = "";
    private bool active;
    private Action<bool>? pauseObserver;
    private Action<string>? networkObserver;
    private readonly Dictionary<object, TaskCompletionSource?> networkFailures = new();
    private bool pauseForNetwork;
    private Timer? readingTimer;
    private bool reportedPause;

    internal JsonObject? EnvironmentQuestion => world.Chat["_room_question"] as JsonObject;
    internal JsonObject? Question => EnvironmentQuestion ??
        (world.CopilotEnabled ? world.Chat["_copilot"]?["question"] as JsonObject : null);
    private bool ResponsePending => world.CopilotEnabled && world.Chat["_copilot"].GetBoolean("awaiting_status");
    internal bool PlayerPaused => world.Chat.GetBoolean("_paused_by_player");
    internal bool IsEnsemble => world.Mode == "ensemble";

    internal void SetPlayerPaused(bool paused)
    {
        lock (world.RoomGate)
        {
            if (paused == PlayerPaused) return;
            if (paused) world.Chat["_paused_by_player"] = true;
            else world.Chat.Remove("_paused_by_player");
            world.Save();
            Changed();
        }
    }
    private long RemainingResponseReading => world.CopilotEnabled
        ? (world.Chat["_copilot"]?["status_read_until_ms"]?.GetValue<long>() ?? 0) - DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
        : 0;
    internal bool IsPaused
    {
        get { lock (world.RoomGate) return Paused(copilotResponse: false) || NetworkPaused; }
    }
    internal int ReadingSpeed { get; set; } = DefaultReadingSpeed;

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
            networkObserver = null;
            readingTimer?.Dispose();
            readingTimer = null;
        }
    }

    private bool NetworkPaused => pauseForNetwork && networkFailures.Count > 0;
    internal bool SupportsNetworkRecovery { get { lock (world.RoomGate) return networkObserver is not null; } }
    internal bool IsNetworkRecovering { get { lock (world.RoomGate) return networkFailures.Count > 0; } }
    private string NetworkState => networkFailures.Count == 0 ? "" :
        networkFailures.Values.Any(waiter => waiter is not null) ? "failed" : "retrying";

    internal void ObserveNetwork(bool ensemble, Action<string> observer)
    {
        lock (world.RoomGate)
        {
            pauseForNetwork = ensemble;
            networkObserver = observer;
            observer(NetworkState);
        }
    }

    internal Task WaitForNetworkRetry(object source, CancellationToken token)
    {
        lock (world.RoomGate)
        {
            var waiter = NewSignal();
            networkFailures[source] = waiter;
            networkObserver?.Invoke(NetworkState);
            Changed();
            return waiter.Task.WaitAsync(token);
        }
    }

    internal void RetryNetwork()
    {
        lock (world.RoomGate)
        {
            foreach (var (source, waiter) in networkFailures.ToArray())
            {
                if (waiter is null) continue;
                networkFailures[source] = null;
                waiter.TrySetResult();
            }
            networkObserver?.Invoke(NetworkState);
        }
    }

    internal void FinishNetworkRetry(object source)
    {
        lock (world.RoomGate)
        {
            if (!networkFailures.Remove(source)) return;
            networkObserver?.Invoke(NetworkState);
            Changed();
        }
    }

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
            if (text.Length == 0) return 0;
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
            if (reveals.TryGetValue(block.GetString("id"), out var reveal) &&
                Environment.TickCount64 - reveal.Started is var elapsed && elapsed < reveal.Duration)
            {
                block["reveal_ms"] = reveal.Duration;
                block["reveal_elapsed_ms"] = elapsed;
            }
            return block;
        }
    }

    internal int RevealDuration(string text) => text.Length == 0 ? 0 :
        Math.Max(180, (int)(1000L * new StringInfo(text).LengthInTextElements / ReadingSpeed));

    internal Task WaitForRoom(CancellationToken token, bool copilotResponse = false, bool environment = false,
        Action? onReleased = null) => Wait(token, copilotResponse, environment, onReleased: onReleased);

    private bool Paused(bool copilotResponse) => PauseRemaining(copilotResponse) != 0;

    private long PauseRemaining(bool copilotResponse)
    {
        if (PlayerPaused || Question is not null || !copilotResponse && ResponsePending) return Timeout.Infinite;
        return copilotResponse ? 0 : Math.Max(0, RemainingResponseReading);
    }

    private long WaitRemaining(bool copilotResponse, bool environment, Effect effect)
    {
        if (!active) return 0;
        if (NetworkPaused) return Timeout.Infinite;
        var remaining = environment ? 0 : PauseRemaining(copilotResponse);
        if (remaining != 0) return remaining;
        if (copilotResponse && (effect == Effect.Question || effect is (Effect.Story or Effect.Post) && !ResponsePending) &&
            (remaining = RemainingResponseReading) > 0) return remaining;
        // Showing a message only paces the next public post. Other work can continue.
        return effect == Effect.Post ? Math.Max(0, revealUntil - Environment.TickCount64) : 0;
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

    internal async Task<T> Execute<T>(string tool, Func<Task<T>> action, CancellationToken token, bool copilotResponse = false,
        bool environment = false)
    {
        var effect = tool switch
        {
            "chat_send" => Effect.Post,
            "send_message" or "chat_join" or "chat_leave" or "show_chat" => Effect.Story,
            "ask_question" => Effect.Question,
            _ => Effect.None
        };
        while (true)
        {
            await Wait(token, copilotResponse, environment, effect);
            if (effect == Effect.None && tool is not ("update_copilot_status" or "resume_room"))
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

    internal JsonObject CreateQuestion(JsonObject args, string conversation)
    {
        var text = args.GetString("question").Trim();
        var options = args.GetArray("options");
        if (text.Length is 0 or > 600 || options.Count is < 2 or > 5)
            throw new ArgumentException("Provide a question of up to 600 characters with two to five choices.");
        var choices = new JsonArray();
        var labels = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var option in options)
        {
            var label = option.GetString("label").Trim();
            var description = option.GetString("description").Trim();
            if (label.Length is 0 or > 160 || description.Length > 400 || !labels.Add(label))
                throw new ArgumentException("Provide distinct short choice labels and optional descriptions.");
            var choice = new JsonObject { ["label"] = label, ["description"] = description };
            if (IsEnsemble)
            {
                choice["label_reveal_ms"] = RevealDuration(label);
                choice["description_reveal_ms"] = RevealDuration(description);
            }
            choices.AddNode(choice);
        }
        var question = new JsonObject { ["id"] = WorkspaceIds.New(), ["question"] = text,
            ["options"] = choices, ["conversation"] = conversation };
        if (IsEnsemble)
        {
            question["reveal_ms"] = RevealDuration(text);
            question["_reveal_started_ms"] = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        }
        return question;
    }

    internal static JsonObject? PresentQuestion(JsonObject? question)
    {
        if (question?.DeepClone() is not JsonObject visible) return null;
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

    internal static JsonObject Tool(string guidance) => Tools.Define("ask_question", guidance, new()
    {
        ["question"] = Tools.String(),
        ["options"] = new JsonObject { ["type"] = "array", ["items"] = new JsonObject
        {
            ["type"] = "object", ["required"] = new JsonArray("label"), ["properties"] = new JsonObject
            { ["label"] = Tools.String(), ["description"] = Tools.String() }
        }}
    }, "question", "options");
}
