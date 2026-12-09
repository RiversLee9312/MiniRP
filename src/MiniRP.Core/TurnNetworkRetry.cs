namespace MiniRP.Core;

// Per-turn automatic retries and the one recovery ticket registered with a room.
internal sealed class TurnNetworkRetry(HostPort port)
{
    private int automaticAttempts;
    private RoomNetworkRecovery? registeredRoom;

    public bool Recovering => registeredRoom is not null;

    public async Task<bool> TryAgain(RoomNetworkRecovery? room, CancellationToken token)
    {
        if (!Recovering && automaticAttempts < ModelEvents.MaximumRetries)
        {
            await port.ModelRetryDelay(ModelEvents.Backoff(automaticAttempts++), token);
            return true;
        }

        if (room is not { IsObserved: true }) return false;
        if (registeredRoom is { } previous && !ReferenceEquals(previous, room)) previous.Finish(this);
        registeredRoom = room;
        await room.WaitForRetry(this, token);
        return true;
    }

    public void Succeeded()
    {
        Finish();
        automaticAttempts = 0;
    }

    public void Finish()
    {
        var room = registeredRoom;
        registeredRoom = null;
        room?.Finish(this);
    }
}
