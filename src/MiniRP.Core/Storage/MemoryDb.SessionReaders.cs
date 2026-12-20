using Microsoft.Win32.SafeHandles;
using System.Runtime.InteropServices;

namespace MiniRP.Core;

public sealed partial class MemoryDb
{
    private const int MaxIdleSessionReaders = 2;
    internal sealed class SessionReaderLease(MemoryDb reader, long epoch, bool poolable)
    {
        internal MemoryDb Reader { get; } = reader;
        internal long Epoch { get; } = epoch;
        internal bool Poolable { get; } = poolable;
    }
    private Stack<MemoryDb>? idleSessionReaders;
    private Dictionary<MemoryDb, SessionReaderLease>? leasedSessionReaders;
    private long sessionReaderEpoch;

    // A reader belongs to this exact owner, not to a path-wide cache. The
    // caller continues to acquire its own FileLease and check authorization.
    // No reader leaves checkout without pinning a new, independent snapshot.
    internal SessionReaderLease BeginSessionReader(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        lock (_gate)
        {
            ct.ThrowIfCancellationRequested();
            ObjectDisposedException.ThrowIf(_db == 0, this);
            if (Path == ":memory:") throw new InvalidOperationException("Expected a file-backed session database.");
            var reused = idleSessionReaders is { Count: > 0 };
            var reader = reused ? idleSessionReaders!.Pop() : ReadOnly(Path);
            try
            {
                var poolable = VerifySessionReaderFile(reader);
                if (reused && !poolable)
                {
                    // An unverified file identity is never sufficient to reuse
                    // an old connection. Preserve the fresh-open fallback.
                    reader.Dispose();
                    reader = ReadOnly(Path);
                    poolable = VerifySessionReaderFile(reader);
                }
                ct.ThrowIfCancellationRequested();
                reader.Execute("BEGIN");
                reader.Query(ct, "SELECT 1 FROM entries LIMIT 1");
                ct.ThrowIfCancellationRequested();
                var lease = new SessionReaderLease(reader, sessionReaderEpoch, poolable);
                (leasedSessionReaders ??= new()).Add(reader, lease);
                return lease;
            }
            catch
            {
                reader.Dispose();
                InvalidateIdleSessionReaders();
                throw;
            }
        }
    }

    internal void ReturnSessionReader(SessionReaderLease lease)
    {
        lock (_gate)
        {
            var reader = lease.Reader;
            // A stale lease cannot release a connection that has since been
            // borrowed by another scope. The owner closes its own active leases.
            if (leasedSessionReaders is null || !leasedSessionReaders.TryGetValue(reader, out var active) ||
                !ReferenceEquals(lease, active)) return;
            leasedSessionReaders.Remove(reader);
            if (_db != 0 && lease.Poolable && lease.Epoch == sessionReaderEpoch &&
                (idleSessionReaders?.Count ?? 0) < MaxIdleSessionReaders && reader.ReleaseReadSnapshot())
            {
                (idleSessionReaders ??= new()).Push(reader);
                return;
            }
            // Closing rolls back any remaining transaction, including the
            // case where a failed or cancelled operation made reset unsafe.
            reader.Dispose();
        }
    }

    private bool ReleaseReadSnapshot()
    {
        lock (_gate)
        {
            if (_db == 0 || !sessionReaderHealthy) return false;
            try
            {
                if (GetAutoCommit(_db) == 0) Execute("ROLLBACK");
                return GetAutoCommit(_db) != 0;
            }
            catch { return false; }
        }
    }

    // Schema changes can invalidate cached prepared statements and the
    // physical reader's assumptions. Existing scopes retain their pinned
    // snapshot but do not return to this owner's pool after a schema change.
    private void InvalidateIdleSessionReaders()
    {
        ++sessionReaderEpoch;
        if (idleSessionReaders is null) return;
        while (idleSessionReaders.TryPop(out var reader)) reader.Dispose();
    }

    private void DisposeSessionReaders()
    {
        InvalidateIdleSessionReaders();
        if (leasedSessionReaders is null) return;
        foreach (var reader in leasedSessionReaders.Keys) reader.Dispose();
        leasedSessionReaders.Clear();
    }

    private bool VerifySessionReaderFile(MemoryDb reader)
    {
        if (!OperatingSystem.IsWindows())
        {
            // SQLite's Unix VFS compares the live descriptor to the current
            // path. A VFS without file-movement checks uses fresh connections.
            const int hasMoved = 20;
            var ownerChecked = FileControlInt(_db, "main", hasMoved, out var ownerMoved) == 0;
            var readerChecked = FileControlInt(reader._db, "main", hasMoved, out var readerMoved) == 0;
            if (ownerChecked && ownerMoved != 0 || readerChecked && readerMoved != 0)
                throw new IOException("The session database backing file changed.");
            return ownerChecked && readerChecked;
        }

        // The Win32 VFS doesn't implement HAS_MOVED. Check the identifiers of
        // both SQLite handles against the file currently named by the path.
        if (!TryWindowsFileIdentity(_db, out var owner) ||
            !TryWindowsFileIdentity(reader._db, out var peer)) return false;
        if (!owner.Matches(peer)) throw new IOException("The session database backing file changed.");
        SafeFileHandle handle;
        try { handle = File.OpenHandle(Path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete); }
        catch (FileNotFoundException) { throw new IOException("The session database backing file changed."); }
        catch (DirectoryNotFoundException) { throw new IOException("The session database backing file changed."); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return false; }
        using (handle)
        {
            if (!TryWindowsFileIdentityFromHandle(handle.DangerousGetHandle(), out var current)) return false;
            if (!owner.Matches(current)) throw new IOException("The session database backing file changed.");
            return true;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WindowsFileIdentity
    {
        public ulong Volume, Low, High;
        internal readonly bool Matches(WindowsFileIdentity other) =>
            Volume == other.Volume && Low == other.Low && High == other.High;
    }

    private static bool TryWindowsFileIdentity(nint db, out WindowsFileIdentity identity)
    {
        const int getHandle = 29; // SQLITE_FCNTL_WIN32_GET_HANDLE
        identity = default;
        return FileControlHandle(db, "main", getHandle, out var handle) == 0 &&
            TryWindowsFileIdentityFromHandle(handle, out identity);
    }

    private static bool TryWindowsFileIdentityFromHandle(nint handle, out WindowsFileIdentity identity)
    {
        const int fileIdInfo = 18;
        identity = default;
        return handle != 0 && handle != -1 &&
            GetFileInformationByHandleEx(handle, fileIdInfo, out identity, 24) != 0 &&
            (identity.Low != 0 || identity.High != 0);
    }

    [LibraryImport("e_sqlite3", EntryPoint = "sqlite3_get_autocommit")]
    private static partial int GetAutoCommit(nint db);
    [LibraryImport("e_sqlite3", EntryPoint = "sqlite3_file_control", StringMarshalling = StringMarshalling.Utf8)]
    private static partial int FileControlInt(nint db, string schema, int operation, out int value);
    [LibraryImport("e_sqlite3", EntryPoint = "sqlite3_file_control", StringMarshalling = StringMarshalling.Utf8)]
    private static partial int FileControlHandle(nint db, string schema, int operation, out nint value);
    [LibraryImport("kernel32.dll", EntryPoint = "GetFileInformationByHandleEx")]
    private static partial int GetFileInformationByHandleEx(nint handle, int informationClass,
        out WindowsFileIdentity information, uint size);
}
