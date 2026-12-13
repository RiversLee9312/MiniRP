using System.Text.Json.Nodes;
using System.Collections.Concurrent;

namespace MiniRP.Core;

public sealed partial class AgentSession
{
    private static readonly AsyncLocal<(Func<CancellationToken> Source, CancellationToken Token)?> RunForeground = new();
    private static readonly AsyncLocal<TurnInbox?> CallingInbox = new();
    private static readonly ConcurrentDictionary<string, AgentSession> RunningSessions = new(
        OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
    private readonly SemaphoreSlim turns = new(1, 1);

    public Task<JsonObject> Run(string system, string input, AgentSkill skill, CancellationToken ct, Func<bool>? submitted = null, IReadOnlySet<string>? terminalTools = null, JsonArray? attachments = null, string? historyInput = null, Func<string?>? historySubmission = null, string inputRole = "user", string? reference = null, bool privateInput = false, string? inputId = null) =>
        RunTurn(system, input, [skill], ct, submitted, terminalTools, attachments, historyInput, historySubmission,
            inputRole, reference, privateInput, inputId: inputId);

    internal Task<JsonObject> Run(string system, string input, CancellationToken ct, bool privateInput = false) =>
        RunTurn(system, input, [], ct, null, null, null, null, null, "user", null, privateInput);

    internal async Task<JsonObject> RunTurn(string system, string input, IReadOnlyList<AgentSkill> taskSkills, CancellationToken ct,
        Func<bool>? submitted = null, IReadOnlySet<string>? terminalTools = null, JsonArray? attachments = null,
        string? historyInput = null, Func<string?>? historySubmission = null, string inputRole = "user", string? reference = null, bool privateInput = false,
        bool checkpointBranch = false, Func<bool>? finishAfterTool = null, bool taskSkillsOnly = false, string? inputId = null)
    {
        var foregroundSource = ForegroundToken;
        var foregroundToken = RunForeground.Value is { } parent && parent.Source == foregroundSource
            ? parent.Token : foregroundSource?.Invoke() ?? default;
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(ct, foregroundToken);
        ct = lifetime.Token;
        await turns.WaitAsync(ct);
        var path = Db.Path == ":memory:" ? null : Path.GetFullPath(Db.Path);
        if (path is not null && !RunningSessions.TryAdd(path, this))
        {
            turns.Release();
            throw new InvalidOperationException("This session already has an active run.");
        }
        try
        {
            return await AgentRunService.Execute(async () =>
            {
                ct.ThrowIfCancellationRequested();
                if (foregroundSource is not null) RunForeground.Value = (foregroundSource, foregroundToken);
                AgentMessageAttachments.Current.Value = null;
                var ownsInbox = Inbox is null;
                if (ownsInbox) Inbox = new TurnInbox("", "", _ => null);
                // Nested search and browser sessions inherit private mail visibility.
                // Keep their working context, but omit both sides from public history.
                if (CallingInbox.Value?.HideReplies == true) Inbox!.HideReplies = true;
                CallingInbox.Value = Inbox;
                var message = new JsonObject { ["role"] = inputRole, ["content"] = input };
                if (privateInput || Inbox!.HideReplies) message["_harness_hidden"] = true;
                if (attachments is { Count: > 0 })
                {
                    message["attachments"] = attachments.DeepClone();
                    if (profile.InlineMedia && inputRole == "user") message["_harness_asset"] = true;
                }
                var interaction = InteractiveRun.For(this);
                if (interaction is not null) message[InteractiveRun.MessageKey] = interaction.Id;
                var run = ActiveRun = new AgentRun(this, RequestedRunId, checkpointBranch ? null : message, inputId);
                void WakeOnHook(string preset, string url)
                {
                    if (HookPreset() == preset && Db.Get(AgentRun.ExternalPrefix + url) is not null) Inbox?.SignalInput();
                }
                if (HookBus is not null) HookBus.AgentHookPublished += WakeOnHook;
                var status = "failed";
                try
                {
                    model.Port.RunStateChanged?.Invoke(run, "running");
                    var result = interaction is { Resuming: true } && interaction.ReadFinal() is { } final ? final
                        : await RunTurnCore(system, message, taskSkills, ct, submitted, terminalTools, historyInput,
                            historySubmission, reference, checkpointBranch, finishAfterTool, taskSkillsOnly, inputId, interaction);
                    status = "completed";
                    return result;
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { status = "interrupted"; throw; }
                finally
                {
                    if (HookBus is not null) HookBus.AgentHookPublished -= WakeOnHook;
                    try { run.End(status); }
                    finally
                    {
                        ActiveRun = null;
                        try { if (ownsInbox) CompleteInbox(); }
                        finally { model.Port.RunStateChanged?.Invoke(run, status); }
                    }
                }
            });
        }
        catch (TaskCanceledException) when (ct.IsCancellationRequested)
        {
            throw new OperationCanceledException(ct);
        }
        finally
        {
            if (path is not null) RunningSessions.TryRemove(path, out _);
            turns.Release();
        }
    }
}
