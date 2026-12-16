using System.Text.Json.Nodes;

namespace MiniRP.Core;

public sealed partial class Engine
{
    private Dictionary<string, RoomCharacter> roomCharacters = new(StringComparer.Ordinal);
    private RoomActivity? roomActivity;
    private CancellationTokenSource? preparingRoom;

    internal AgentSession? LoadedCharacterSession(string participant, string role) =>
        Volatile.Read(ref roomCharacters).TryGetValue(participant, out var actor) ? actor.LoadedSession(role) : null;

    private async Task CloseRoomAgents()
    {
        Workspace.Pacing.StopObserving();
        var player = Interlocked.Exchange(ref copilot, null);
        var mail = Interlocked.Exchange(ref roomAgentMail, null);
        var activity = Interlocked.Exchange(ref roomActivity, null);
        try
        {
            // Drain all producers before disposing their character sessions or switching worlds.
            await Task.WhenAll(player?.DisposeAsync().AsTask() ?? Task.CompletedTask,
                mail?.DisposeAsync().AsTask() ?? Task.CompletedTask, activity?.StopAsync() ?? Task.CompletedTask);
        }
        finally
        {
            var closing = Interlocked.Exchange(ref roomCharacters, new(StringComparer.Ordinal));
            foreach (var actor in closing.Values) actor.Dispose();
        }
    }

    private async Task PrepareRoom(Workspace workspace, EnsembleConversation room,
        Dictionary<string, RoomCharacter> characters, AgentSession environmentSession, bool newRoom, CancellationToken token)
    {
        foreach (var definition in room.Agents)
        {
            var id = definition.GetString("id");
            characters.Add(id, new(this, room, workspace, id, (recipient, delivery, input) =>
            {
                if (recipient == "EnvAgent")
                {
                    environmentSession.QueueSteer(delivery, input);
                    return true;
                }
                if (!room.IsEnabled(recipient) || !characters.TryGetValue(recipient, out var target)) return false;
                target.Steer(delivery, input);
                return true;
            }));
        }
        var greeting = workspace.ChatGreeting;
        var participants = characters.Values.Where(character => room.IsEnabled(character.Id)).ToArray();

        var ready = 0;
        var limits = plugins.RoomLoadingLimits(workspace.PresetId, participants.Select(character => character.Id));
        var declaredProgress = limits.Count > 0;
        long Maximum(string id) => limits.GetValueOrDefault(id, 100);
        var totalProgress = participants.Sum(character => Maximum(character.Id));
        var progress = new Dictionary<string, long>(StringComparer.Ordinal);
        var progressGate = new object();
        void EmitLoading(bool loading) => Emit(new()
        {
            ["kind"] = "room_loading", ["preset"] = workspace.PresetId, ["room"] = workspace.ChatId,
            ["value"] = loading, ["creating"] = newRoom, ["ready"] = ready, ["total"] = participants.Length,
            ["declared_progress"] = declaredProgress,
            ["progress"] = totalProgress == 0 ? 1d : progress.Values.Sum() / (double)totalProgress,
            ["messages"] = workspace.Config.GetObject("ensemble").GetArray("loading_messages").DeepClone()
        });
        using var preparation = CancellationTokenSource.CreateLinkedTokenSource(token);
        Volatile.Write(ref preparingRoom, preparation);
        async Task Together<T>(IEnumerable<T> work, Func<T, Task> run) => await Task.WhenAll(work.Select(async item =>
        {
            try { await run(item); }
            catch
            {
                await preparation.CancelAsync();
                throw;
            }
        }));

        var saved = false;
        try
        {
            EmitLoading(true);
            await Together(characters.Values, character => character.Initialize(preparation.Token));
            var pending = participants.Where(character => !character.IsReady(greeting)).ToArray();
            ready = participants.Length - pending.Length;
            foreach (var character in participants.Where(character => character.IsReady(greeting)))
                progress[character.Id] = Maximum(character.Id);
            EmitLoading(true);
            if (pending.Length == 0) return;
            if (!CanGreet) throw new InvalidOperationException("Configure a provider and model first.");
            if (newRoom)
            {
                workspace.Save();
                saved = true;
            }
            await Together(pending, async character =>
            {
                var maximum = Maximum(character.Id);
                await character.Prepare(greeting, maximum, limits.ContainsKey(character.Id), value =>
                {
                    lock (progressGate)
                    {
                        progress[character.Id] = value;
                        EmitLoading(true);
                    }
                }, preparation.Token);
                lock (progressGate)
                {
                    ready++;
                    progress[character.Id] = maximum;
                    EmitLoading(true);
                }
            });
        }
        catch
        {
            if (saved)
                await Index(workspace);
            throw;
        }
        finally
        {
            Volatile.Write(ref preparingRoom, null);
            EmitLoading(false);
        }
    }


}
