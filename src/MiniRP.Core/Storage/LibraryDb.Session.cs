using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace MiniRP.Core;

internal sealed partial class LibraryDb
{
    // The only reusable images are these two empty, fixed schemas. Every
    // session still gets a private SQLite connection and independent memory.
    private static readonly EmptySessionSchema MemorySchema = new(false);
    private static readonly EmptySessionSchema HistorySchema = new(true);

    internal static LibraryDb Session(AgentSessionLibrary source, bool history)
    {
        var library = (history ? HistorySchema : MemorySchema).Open();
        library.session = source;
        return library;
    }

    private sealed class EmptySessionSchema(bool history)
    {
        private readonly object gate = new();
        private byte[]? image;
        private bool attempted;

        internal LibraryDb Open()
        {
            byte[]? template;
            lock (gate)
            {
                if (!attempted)
                {
                    var fresh = CreateSessionSchema(history);
                    // Serialize before attaching the owner or starting a guest
                    // transaction. A failed optional cache never poisons opens.
                    try { image = fresh.Image(); }
                    catch (Exception error) when (ImageUnavailable(error)) { }
                    catch { fresh.Dispose(); throw; }
                    attempted = true;
                    return fresh;
                }
                template = image;
            }
            if (template is not null)
            {
                try { return EditImage(template); }
                catch (Exception error) when (ImageUnavailable(error))
                {
                    lock (gate) image = null;
                }
            }
            return CreateSessionSchema(history);
        }

        private static bool ImageUnavailable(Exception error) => error is
            IOException or InvalidOperationException or EntryPointNotFoundException or PlatformNotSupportedException;
    }

    private static LibraryDb CreateSessionSchema(bool history)
    {
        var library = new LibraryDb(":memory:", true);
        try
        {
            library.Begin([], "versionchange", 1);
            library.CreateStore(history ? "messages" : "notes", new());
            if (history) library.CreateStore(HistoryAttachments.Store, new());
            else library.CreateStore("jobs", new());
            library.Commit();
            return library;
        }
        catch { library.Dispose(); throw; }
    }
}
