using System.Text;

namespace MiniRP.Protocol;

public static class AtomicFile
{
    private static readonly object[] Gates = Enumerable.Range(0, 64).Select(_ => new object()).ToArray();
    private static readonly StringComparer Paths = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    private static object Gate(string path) => Gates[Paths.GetHashCode(path) & (Gates.Length - 1)];

    public static string Read(string path)
    {
        path = Path.GetFullPath(path);
        // Windows can reject the replacement while a reader still holds the destination open.
        lock (Gate(path)) return File.ReadAllText(path);
    }

    public static void Write(string path, string content)
    {
        path = Path.GetFullPath(path);
        lock (Gate(path))
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var temporary = path + ".tmp";
            if (OperatingSystem.IsWindows()) File.WriteAllText(temporary, content, Encoding.UTF8);
            else
            {
                temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
                using var writer = new StreamWriter(temporary, Encoding.UTF8, new FileStreamOptions
                {
                    Mode = FileMode.CreateNew, Access = FileAccess.Write,
                    UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite
                });
                writer.Write(content);
            }
            File.Move(temporary, path, overwrite: true);
        }
    }
}
