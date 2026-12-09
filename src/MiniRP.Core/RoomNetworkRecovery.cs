namespace MiniRP.Core;

internal sealed class RoomNetworkRecovery(object gate, Action changed)
{
    private enum Phase { WaitingForRetry, Retrying }
    private sealed record Attempt(TaskCompletionSource Resume, Phase Phase);

    private readonly Dictionary<object, Attempt> attempts = new();
    private Action<string>? observer;
    private bool pauseRoom;

    public bool IsObserved { get { lock (gate) return observer is not null; } }
    public bool IsActive { get { lock (gate) return attempts.Count > 0; } }
    public bool PausesRoom { get { lock (gate) return pauseRoom && attempts.Count > 0; } }

    public void Observe(bool pauseOnFailure, Action<string> report)
    {
        lock (gate)
        {
            pauseRoom = pauseOnFailure;
            observer = report;
            Publish();
        }
    }

    public void StopObserving()
    {
        lock (gate) observer = null;
    }

    public Task WaitForRetry(object source, CancellationToken token)
    {
        lock (gate)
        {
            var waiter = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            attempts[source] = new(waiter, Phase.WaitingForRetry);
            Publish();
            changed();
            return waiter.Task.WaitAsync(token);
        }
    }

    public void Retry()
    {
        lock (gate)
        {
            foreach (var (source, attempt) in attempts.ToArray())
            {
                if (attempt.Phase == Phase.Retrying) continue;
                attempts[source] = attempt with { Phase = Phase.Retrying };
                attempt.Resume.TrySetResult();
            }
            Publish();
        }
    }

    public void Finish(object source)
    {
        lock (gate)
        {
            if (!attempts.Remove(source)) return;
            Publish();
            changed();
        }
    }

    private void Publish() => observer?.Invoke(attempts.Count == 0 ? "" :
        attempts.Values.Any(attempt => attempt.Phase == Phase.WaitingForRetry) ? "failed" : "retrying");
}
