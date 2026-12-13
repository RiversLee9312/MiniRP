using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace MiniRP.Core;

internal static partial class SparseDisk
{
    [StructLayout(LayoutKind.Sequential)]
    private struct Range
    {
        public long Offset;
        public long Length;
    }

    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static unsafe partial int DeviceIoControl(SafeFileHandle file, uint op,
        Range* input, int inputSize, Range* output, int outputSize, out int returned, nint overlapped);

    [LibraryImport("libc", EntryPoint = "lseek", SetLastError = true)]
    private static partial long Seek(SafeFileHandle file, long offset, int origin);

    // The virtual capacity follows available host space at boot. A checkpoint may
    // have come from a larger volume, so never truncate a restored file system.
    internal static void Initialize(FileStream stream, long previous, int chunk)
    {
        EnableHoles(stream);
        var folder = Path.GetDirectoryName(stream.Name)!;
        var drive = new DriveInfo(OperatingSystem.IsWindows() ? Path.GetPathRoot(folder)! : folder);
        long available = drive.AvailableFreeSpace;
        stream.SetLength(Math.Max(previous, available / chunk * chunk));
    }

    internal static unsafe void EnableHoles(FileStream stream)
    {
        if (OperatingSystem.IsWindows() &&
            DeviceIoControl(stream.SafeFileHandle, 0x900c4, null, 0, null, 0, out _, 0) == 0)
            throw new IOException("Sparse workspace storage is unavailable.", new Win32Exception(Marshal.GetLastPInvokeError()));
    }

    // The target is newly created. Replaying a whole legacy extent would allocate
    // up to 4 MiB of physical storage for a single ext4 metadata page.
    internal static async Task RestorePages(FileStream disk, long offset, byte[] bytes, CancellationToken ct)
    {
        const int page = 4096;
        var start = -1;
        for (var i = 0; i <= bytes.Length; i += page)
        {
            if (i < bytes.Length && bytes.AsSpan(i, page).ContainsAnyExcept((byte)0))
            {
                if (start < 0) start = i;
            }
            else if (start >= 0)
            {
                await RandomAccess.WriteAsync(disk.SafeFileHandle, bytes.AsMemory(start, i - start), offset + start, ct);
                start = -1;
            }
        }
    }

    internal static IEnumerable<long> Blocks(FileStream stream, int chunk, CancellationToken ct)
    {
        var file = stream.SafeFileHandle;
        var size = stream.Length;
        long offset = 0;
        while (offset < size)
        {
            ct.ThrowIfCancellationRequested();
            var range = OperatingSystem.IsWindows() ? Windows(file, offset, size) : Unix(file, offset, size);
            if (range.Length == 0) yield break;
            var end = Math.Min(checked(range.Offset + range.Length), size);
            if (end <= offset || range.Offset < 0) throw new IOException("Invalid disk extent.");
            for (var i = Math.Max(range.Offset, offset) / chunk; i * chunk < end; i++) yield return i;
            // Reads cover the whole chunk, including other extents in that chunk.
            offset = (end - 1) / chunk * chunk + chunk;
        }
    }

    private static unsafe Range Windows(SafeFileHandle file, long offset, long size)
    {
        Range input = new() { Offset = offset, Length = size - offset };
        Range output = default;
        if (DeviceIoControl(file, 0x940cf, &input, sizeof(Range), &output, sizeof(Range), out int bytes, 0) == 0 &&
            Marshal.GetLastPInvokeError() != 234) // ERROR_MORE_DATA
            throw new IOException("Cannot read workspace extents.", new Win32Exception(Marshal.GetLastPInvokeError()));
        return bytes == 0 ? default : output;
    }

    private static Range Unix(SafeFileHandle file, long offset, long size)
    {
        var start = Seek(file, offset, 3); // SEEK_DATA
        if (start < 0)
        {
            var error = Marshal.GetLastPInvokeError();
            if (error == 6) return default; // ENXIO, no more data
            if (error is 22 or 95) return new() { Offset = offset, Length = size - offset };
            throw new IOException("Cannot locate workspace data.", new Win32Exception(error));
        }
        var end = Seek(file, start, 4); // SEEK_HOLE
        if (end <= start) throw new IOException("Cannot locate workspace hole.");
        return new() { Offset = start, Length = end - start };
    }
}
