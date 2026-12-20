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
