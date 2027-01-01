using System.Runtime.InteropServices;

namespace MiniRP.Core;

public sealed partial class MemoryDb
{
    private bool libraryFunctionsRegistered;

    internal unsafe void RegisterLibraryFunctions(delegate* unmanaged[Cdecl]<nint, int, nint*, void> key,
        delegate* unmanaged[Cdecl]<nint, int, nint*, void> text, delegate* unmanaged[Cdecl]<nint, int, nint*, void> cosine)
    {
        lock (_gate)
        {
            if (libraryFunctionsRegistered) return;
            ObjectDisposedException.ThrowIf(_db == 0, this);
            const int flags = 1 | 0x800 | 0x80000; // UTF-8, deterministic, direct-only.
            Check(CreateFunction(_db, "minirp_library_key", 1, flags, 0, key, 0, 0, 0));
            Check(CreateFunction(_db, "minirp_library_text", 3, flags, 0, text, 0, 0, 0));
            Check(CreateFunction(_db, "minirp_library_cosine", 3, flags, 0, cosine, 0, 0, 0));
            libraryFunctionsRegistered = true;
        }
    }

    [LibraryImport("e_sqlite3", EntryPoint = "sqlite3_create_function_v2", StringMarshalling = StringMarshalling.Utf8)]
    private static unsafe partial int CreateFunction(nint db, string name, int argc, int flags, nint userData,
        delegate* unmanaged[Cdecl]<nint, int, nint*, void> function, nint step, nint final, nint destroy);
}
