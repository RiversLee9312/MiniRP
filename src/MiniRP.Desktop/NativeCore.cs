using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using MiniRP.Protocol;

namespace MiniRP.Desktop;

internal sealed partial class NativeCore : IDisposable
{
    private readonly long handle;

    static NativeCore()
    {
        var sqlite = OperatingSystem.IsWindows() ? "e_sqlite3.dll" : OperatingSystem.IsMacOS() ? "libe_sqlite3.dylib" : "libe_sqlite3.so";
        // A standalone NativeAOT library does not inherit the managed host's NuGet native search paths.
        // Load its packaged dependency once, retaining it for the process lifetime.
        NativeLibrary.Load(Path.Combine(AppContext.BaseDirectory, sqlite));
    }

    public NativeCore(string root)
    {
        handle = Create(root, seedDefaultPreset: 0);
        if (handle == 0)
        {
            throw new IOException("Could not initialize the native chat engine.");
        }
        // Older native libraries do not support the Run-scoped desktop VM
        // protocol or the corresponding event-driven pump.
        try { SupportsEventWait = EnableCodeModeRunVmNative(handle) != 0; }
        catch (EntryPointNotFoundException)
        {
            try { SupportsEventWait = EnableDesktopRunVmNative(handle) != 0; }
            catch (EntryPointNotFoundException) { }
        }
    }

    public bool SupportsEventWait { get; }

    public void Send(JsonObject command)
    {
        var value = Dispatch(handle, JsonValues.Serialize(command));
        var result = JsonValues.ParseObject(Read(value));
        if (result.ContainsKey("error")) throw new DesktopCommandException(result);
    }

    public JsonArray Poll() => JsonNode.Parse(Read(PollNative(handle)))!.AsArray();

    public bool WaitForEvents() => WaitForEventsNative(handle) != 0;
    public void StopWaitingForEvents() => StopWaitingForEventsNative(handle);

    internal byte[] TakeBinary(string id)
    {
        var buffer = TakeBinaryNative(handle, id, out int length);
        if (buffer == 0) throw new IOException("Binary chunk is unavailable.");
        try
        {
            var bytes = new byte[length];
            Marshal.Copy(buffer, bytes, 0, length);
            return bytes;
        }
        finally { Release(buffer); }
    }

    internal void DiscardBinary(string id)
    {
        var buffer = TakeBinaryNative(handle, id, out _);
        if (buffer != 0) Release(buffer);
    }

    internal unsafe void WriteBinary(string id, byte[] bytes)
    {
        fixed (byte* buffer = bytes)
            if (WriteBinaryNative(handle, id, (nint)buffer, bytes.Length) == 0)
                throw new IOException("Binary transfer was rejected.");
    }

    private static string Read(nint value)
    {
        try
        {
            return Marshal.PtrToStringUTF8(value)!;
        }
        finally { Release(value); }
    }

    public void Dispose() => Destroy(handle);

    [LibraryImport("libminirpcore", EntryPoint = "mc_create_with_options", StringMarshalling = StringMarshalling.Utf8)]
    private static partial long Create(string root, int seedDefaultPreset);
    [LibraryImport("libminirpcore", EntryPoint = "mc_enable_desktop_run_vm")]
    private static partial int EnableDesktopRunVmNative(long handle);
    [LibraryImport("libminirpcore", EntryPoint = "mc_enable_code_mode_run_vm")]
    private static partial int EnableCodeModeRunVmNative(long handle);
    [LibraryImport("libminirpcore", EntryPoint = "mc_dispatch", StringMarshalling = StringMarshalling.Utf8)]
    private static partial nint Dispatch(long handle, string json);
    [LibraryImport("libminirpcore", EntryPoint = "mc_poll")]
    private static partial nint PollNative(long handle);
    [LibraryImport("libminirpcore", EntryPoint = "mc_wait_for_events")]
    private static partial int WaitForEventsNative(long handle);
    [LibraryImport("libminirpcore", EntryPoint = "mc_stop_waiting_for_events")]
    private static partial void StopWaitingForEventsNative(long handle);
    [LibraryImport("libminirpcore", EntryPoint = "mc_binary_take", StringMarshalling = StringMarshalling.Utf8)]
    private static partial nint TakeBinaryNative(long handle, string id, out int length);
    [LibraryImport("libminirpcore", EntryPoint = "mc_binary_write", StringMarshalling = StringMarshalling.Utf8)]
    private static partial int WriteBinaryNative(long handle, string id, nint buffer, int length);
    [LibraryImport("libminirpcore", EntryPoint = "mc_release")]
    private static partial void Release(nint value);
    [LibraryImport("libminirpcore", EntryPoint = "mc_destroy")]
    private static partial void Destroy(long handle);
}
