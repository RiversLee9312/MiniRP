using System.Runtime.InteropServices;

namespace MiniRP.Core;

public sealed partial class MemoryDb
{
    [LibraryImport("e_sqlite3", EntryPoint = "sqlite3_bind_blob")]
    private static unsafe partial int BindBlob(nint statement, int index, void* data, int length, nint destructor);

    [LibraryImport("e_sqlite3", EntryPoint = "sqlite3_column_type")]
    private static partial int ColumnType(nint statement, int index);

    [LibraryImport("e_sqlite3", EntryPoint = "sqlite3_column_blob")]
    private static partial nint ColumnBlob(nint statement, int index);

    private static unsafe int BindVector(nint statement, int index, float[] data)
    {
        fixed (float* pointer = data)
            return BindBlob(statement, index, pointer, checked(data.Length * sizeof(float)), -1);
    }

    private static unsafe int BindBytes(nint statement, int index, ReadOnlyMemory<byte> data)
    {
        fixed (byte* pointer = data.Span)
            return BindBlob(statement, index, pointer, data.Length, -1);
    }

    // Attachment chunks and their descriptor become visible together. Replaying the
    // same message uses the existing immutable bytes.
    internal void WriteHistoryAttachment(string key, string content, string chunks, Stream source, long length,
        CancellationToken ct)
    {
        lock (_gate)
        {
            if (Get(key) is not null) return;
            Execute("BEGIN IMMEDIATE");
            try
            {
                var buffer = new byte[HistoryAttachments.ChunkSize];
                for (var index = 0; length > 0; index++)
                {
                    ct.ThrowIfCancellationRequested();
                    var size = (int)Math.Min(length, buffer.Length);
                    source.ReadExactly(buffer.AsSpan(0, size));
                    Execute("INSERT INTO entries VALUES (?, ?, 1, '')",
                        chunks + index, new ReadOnlyMemory<byte>(buffer, 0, size));
                    length -= size;
                }
                if (source.ReadByte() != -1) throw new IOException("The attachment changed while saving history.");
                ct.ThrowIfCancellationRequested();
                UpsertUnindexed(key, content);
                Execute("COMMIT");
            }
            catch { Execute("ROLLBACK"); throw; }
        }
    }

    // SQLite owns both spans until the next step. The callback cannot retain them.
    internal unsafe void ScanBinary(string sql, Action<ReadOnlySpan<byte>, ReadOnlySpan<byte>, bool> visit,
        CancellationToken ct, params object?[] values)
    {
        lock (_gate)
        {
            var statement = Prepare(sql, values);
            try
            {
                using var registration = InterruptOnCancel(ct);
                ct.ThrowIfCancellationRequested();
                int step;
                while ((step = Step(statement)) == 100)
                {
                    ct.ThrowIfCancellationRequested();
                    const int sqliteBlob = 4;
                    var binary = ColumnType(statement, 1) == sqliteBlob;
                    var key = new ReadOnlySpan<byte>((void*)ColumnText(statement, 0), ColumnBytes(statement, 0));
                    var data = new ReadOnlySpan<byte>((void*)ColumnBlob(statement, 1), ColumnBytes(statement, 1));
                    visit(key, data, binary);
                }
                ct.ThrowIfCancellationRequested();
                if (step != 101) Check(step);
            }
            catch { sessionReaderHealthy = false; throw; }
            finally { ReleaseStatement(sql, statement); }
        }
    }
}
