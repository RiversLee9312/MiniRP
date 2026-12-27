using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json.Nodes;
using Org.BouncyCastle.Crypto.Digests;

namespace MiniRP.Core;

// Conversation snapshots retain the hash and metadata needed to reproduce older
// revisions. The per-preset Library owns the immutable, indexed text payloads.
internal sealed class ResearchLibrary(string root, string preset)
{
    private const string Payloads = "payloads";
    private const string Text = "text";
    private const string Revisions = "revisions";
    private const int CharactersPerPart = 16 * 1024;
    private static readonly Lock[] Creation = Enumerable.Range(0, 64).Select(_ => new Lock()).ToArray();
    internal static readonly UTF8Encoding Utf8 = new(false, true);

    private string DatabasePath => Location(root, preset);
    internal static string Location(string root, string preset) =>
        Path.Combine(root, ResearchAssets.Area, WorkspaceIds.Require(preset), "research.library");

    internal void Store(string hash, byte[] bytes, JsonObject revision, CancellationToken ct = default)
    {
        using var input = new MemoryStream(bytes, writable: false);
        Write(hash, input, revision, ct);
    }

    internal bool Import(string hash, string file, CancellationToken ct)
    {
        using var input = File.OpenRead(file);
        return Write(hash, input, null, ct);
    }

    internal void Copy(string hash, string file, CancellationToken ct)
    {
        var length = Ensure(hash, ct);
        using var output = new FileStream(file, FileMode.CreateNew, FileAccess.Write);
        using var db = Open(writable: false);
        foreach (var part in Parts(db, hash, length, ct)) output.Write(part);
        db.Commit();
    }

    internal byte[] Read(string hash, CancellationToken ct = default)
    {
        var length = Ensure(hash, ct);
        var bytes = new byte[length];
        var offset = 0;
        using var db = Open(writable: false);
        foreach (var part in Parts(db, hash, length, ct))
        {
            part.CopyTo(bytes, offset);
            offset += part.Length;
        }
        db.Commit();
        return bytes;
    }

    internal JsonObject Metadata(JsonObject revision, CancellationToken ct)
    {
        var hash = revision.GetString("hash");
        var id = RevisionId(revision);
        Ensure(hash, ct);
        using (var db = Open(writable: false))
        {
            var metadata = db.Get(Revisions, id);
            db.Commit();
            if (metadata is JsonObject stored) return stored;
        }
        using var writer = Open(writable: true);
        RecordRevision(writer, id, revision);
        writer.Commit();
        return revision.GetObject("metadata");
    }

    internal PluginRuntime.AssetContent Asset(string hash, string mime, string name, bool writable)
    {
        var size = ExistingLength(hash) ?? LegacyFile(hash).Length;
        return new(mime, size, token => ReadChunks(hash, token), Name: name, Writable: writable);
    }

    private async IAsyncEnumerable<byte[]> ReadChunks(string hash, [EnumeratorCancellation] CancellationToken ct)
    {
        await Task.Yield();
        var length = Ensure(hash, ct);
        using var db = Open(writable: false);
        foreach (var part in Parts(db, hash, length, ct)) yield return part;
        db.Commit();
    }

    private int Ensure(string hash, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (ExistingLength(hash) is { } size) return size;
        var legacy = LegacyFile(hash);
        using var input = legacy.OpenRead();
        Write(hash, input, null, ct);
        return ExistingLength(hash) ?? throw new InvalidDataException("The research Asset was not migrated.");
    }

    // Existing immutable content is readable without migrating a legacy blob
    // into the old live content Library.
    internal byte[] ReadExisting(string hash, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        if (File.Exists(DatabasePath) && ExistingLength(hash) is { } length)
        {
            var bytes = new byte[length];
            var offset = 0;
            using var db = OpenReadExisting();
            foreach (var part in Parts(db, hash, length, ct))
            {
                part.CopyTo(bytes, offset);
                offset += part.Length;
            }
            db.Commit();
            return bytes;
        }
        var file = LegacyFile(hash);
        if (file.Length > MessageAttachments.MaxAssetBytes) throw new InvalidDataException("Research Asset is too large.");
        var data = File.ReadAllBytes(file.FullName);
        if (data.Length > MessageAttachments.MaxAssetBytes) throw new InvalidDataException("Research Asset is too large.");
        return data;
    }

    private LibraryDb OpenReadExisting()
    {
        var db = new LibraryDb(DatabasePath, false);
        try
        {
            db.Begin([Payloads, Text, Revisions], "readonly");
            return db;
        }
        catch { db.Dispose(); throw; }
    }

    private FileInfo LegacyFile(string hash)
    {
        var path = ResearchAssets.PathFor(root, preset, hash);
        WorkspaceTransfer.EnsureUnlinked(path, root);
        var file = new FileInfo(path);
        if (!file.Exists) throw new FileNotFoundException("This research Asset is unavailable.");
        if (file.Length > MessageAttachments.MaxAssetBytes) throw new InvalidDataException("Research Asset is too large.");
        return file;
    }

    private int? ExistingLength(string hash)
    {
        if (!File.Exists(DatabasePath)) return null;
        using var db = Open(writable: false);
        var size = Length(db, hash);
        db.Commit();
        return size;
    }

    private static int? Length(LibraryDb db, string hash)
    {
        if (db.Get(Payloads, ResearchAssets.ValidHash(hash)) is not { } size) return null;
        if (size is JsonValue count && count.TryGetValue<int>(out var bytes) && bytes is >= 0 and <= MessageAttachments.MaxAssetBytes)
            return bytes;
        throw new InvalidDataException("Invalid research Asset length.");
    }

    private bool Write(string hash, Stream input, JsonObject? revision, CancellationToken ct)
    {
        if (input.Length > MessageAttachments.MaxAssetBytes) throw new InvalidDataException("Research Asset is too large.");
        using var db = Open(writable: true);
        var added = Length(db, hash) is null;
        if (added)
        {
            var digest = new Sha256Digest();
            using var reader = new StreamReader(input, Utf8, detectEncodingFromByteOrderMarks: false, leaveOpen: true);
            var chars = new char[CharactersPerPart + 1];
            var size = 0;
            for (var number = 0; ; number++)
            {
                ct.ThrowIfCancellationRequested();
                var count = reader.ReadBlock(chars, 0, CharactersPerPart);
                if (count == 0) break;
                // A Library record must not end between the halves of a surrogate pair.
                if (char.IsHighSurrogate(chars[count - 1]))
                {
                    var tail = reader.Read();
                    if (tail < 0 || !char.IsLowSurrogate((char)tail)) throw new InvalidDataException("Invalid UTF-8 research text.");
                    chars[count++] = (char)tail;
                }
                var text = new string(chars, 0, count);
                var part = Utf8.GetBytes(text);
                digest.BlockUpdate(part, 0, part.Length);
                size = checked(size + part.Length);
                db.Put(Text, PartKey(hash, number), JsonValue.Create(text), add: true);
            }
            if (size != input.Length || Convert.ToHexStringLower(ContentHash.Finish(digest)) != hash)
                throw new InvalidDataException("Research Asset checksum mismatch.");
            db.Put(Payloads, hash, JsonValue.Create(size), add: true);
        }
        if (revision is not null) RecordRevision(db, RevisionId(revision), revision);
        ct.ThrowIfCancellationRequested();
        db.Commit();
        return added;
    }

    private static string RevisionId(JsonObject revision) => ResearchAssets.Hash(Utf8.GetBytes(JsonValues.Serialize(revision)));

    private static void RecordRevision(LibraryDb db, string id, JsonObject revision)
    {
        if (db.Get(Revisions, id) is null) db.Put(Revisions, id, revision.GetObject("metadata"), add: true);
    }

    private static string PartKey(string hash, int part) => hash + "/" + part.ToString(CultureInfo.InvariantCulture);

    private static IEnumerable<byte[]> Parts(LibraryDb db, string hash, int length, CancellationToken ct)
    {
        var remaining = length;
        for (var number = 0; remaining > 0; number++)
        {
            ct.ThrowIfCancellationRequested();
            var text = db.Get(Text, PartKey(hash, number))?.GetValue<string>() ??
                throw new InvalidDataException("A research Asset part is missing.");
            var bytes = Utf8.GetBytes(text);
            if (bytes.Length == 0 || bytes.Length > remaining) throw new InvalidDataException("Invalid research Asset part.");
            remaining -= bytes.Length;
            yield return bytes;
        }
    }

    private LibraryDb Open(bool writable)
    {
        var path = DatabasePath;
        WorkspaceTransfer.EnsureUnlinked(path, root);
        if (!File.Exists(path))
        {
            if (!writable) throw new FileNotFoundException("The research Library is unavailable.");
            lock (Creation[(uint)StringComparer.OrdinalIgnoreCase.GetHashCode(path) % Creation.Length])
            {
                if (!File.Exists(path)) Initialize(path);
            }
        }
        var db = new LibraryDb(path, writable);
        try
        {
            db.Begin([Payloads, Text, Revisions], writable ? "readwrite" : "readonly");
            return db;
        }
        catch { db.Dispose(); throw; }
    }

    private static void Initialize(string path)
    {
        var stage = path + "." + WorkspaceIds.New() + ".tmp";
        try
        {
            using (var db = new LibraryDb(stage, writable: true))
            {
                db.Begin([], "versionchange", 1);
                db.CreateStore(Payloads, new());
                db.CreateStore(Text, new());
                db.CreateStore(Revisions, new());
                db.Commit();
            }
            using (var db = MemoryDb.OpenScratch(stage)) db.Execute("PRAGMA journal_mode=WAL");
            try { File.Move(stage, path); }
            catch (IOException) when (File.Exists(path)) { }
        }
        finally { File.Delete(stage); }
    }
}
