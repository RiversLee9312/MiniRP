namespace MiniRP.Core.Tests;

// Simulate a versioned owner around an isolated SQLite database. The tests
// inspect the published bytes independently of the bridge's live connection.
internal static class LibraryProjectionFixture
{
    internal static AgentLibraryBridge.Resource Open(Func<byte[]> read, Action<byte[]>? publish, Action<bool>? authorize = null)
    {
        var snapshot = read().ToArray();
        if (publish is null) return new(snapshot, Authorize: authorize);

        Task Apply(LibraryDb db, bool dryRun, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            authorize?.Invoke(true);
            if (!snapshot.AsSpan().SequenceEqual(read())) throw new IOException("Changed library.");
            if (!dryRun)
            {
                var next = db.Image();
                publish(next);
                snapshot = next.ToArray();
            }
            return Task.CompletedTask;
        }

        return new([], Authorize: authorize, DirectWrite: true, Connect: () => snapshot.Length == 0
            ? new LibraryDb(":memory:", true) : LibraryDb.EditImage(snapshot), PublishProjection: Apply);
    }
}
