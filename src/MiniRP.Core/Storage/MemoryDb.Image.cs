using System.Runtime.InteropServices;

namespace MiniRP.Core;

public sealed partial class MemoryDb
{
    // SQLite copies an in-memory database as a single portable file. The caller
    // owns serialize's buffer. FREEONCLOSE transfers the input to SQLite even on failure.
    internal byte[] Image()
    {
        lock (_gate)
        {
            var ptr = SerializeDb(_db, "main", out var size, 0);
            if (ptr == 0) throw new IOException("Cannot export the SQLite library.");
            try
            {
                var bytes = new byte[checked((int)size)];
                Marshal.Copy(ptr, bytes, 0, bytes.Length);
                return bytes;
            }
            finally { FreeNative(ptr); }
        }
    }

    internal static void RequireHeader(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length < 100 || !bytes.StartsWith("SQLite format 3\0"u8))
            throw new InvalidDataException("Expected a SQLite library.");
    }

    internal static MemoryDb FromImage(byte[] bytes, bool writable = false)
    {
        RequireHeader(bytes);
        var db = OpenScratch(":memory:");
        try
        {
            var ptr = AllocateNative(bytes.Length);
            if (ptr == 0) throw new OutOfMemoryException();
            Marshal.Copy(bytes, 0, ptr, bytes.Length);
            db.Check(DeserializeDb(db._db, "main", ptr, bytes.Length, bytes.Length, writable ? 1u | 2u : 1u | 4u));
            db.Execute("PRAGMA trusted_schema=OFF");
            if (!writable) db.Execute("PRAGMA query_only=ON");
            return db;
        }
        catch { db.Dispose(); throw; }
    }

    [LibraryImport("e_sqlite3", EntryPoint = "sqlite3_serialize", StringMarshalling = StringMarshalling.Utf8)]
    private static partial nint SerializeDb(nint db, string name, out long size, uint flags);
    [LibraryImport("e_sqlite3", EntryPoint = "sqlite3_deserialize", StringMarshalling = StringMarshalling.Utf8)]
    private static partial int DeserializeDb(nint db, string name, nint ptr, long size, long capacity, uint flags);
    [LibraryImport("e_sqlite3", EntryPoint = "sqlite3_malloc64")]
    private static partial nint AllocateNative(long size);
    [LibraryImport("e_sqlite3", EntryPoint = "sqlite3_free")]
    private static partial void FreeNative(nint ptr);
}
