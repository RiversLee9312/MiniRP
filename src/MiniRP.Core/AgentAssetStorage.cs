using System.Text;
using System.Text.Json.Nodes;

namespace MiniRP.Core;

internal sealed class AgentAssetStorage(PluginRuntime runtime, MemoryDb db, string directory,
    bool protectDraftAssets = false, bool draft = false)
{
    internal const string SkillId = "Assets";
    internal const string EntryPrefix = "_context/owned-asset/";
    private const string DraftPrefix = "_context/plugin-draft-file/";
    private string OwnedPrefix => draft ? DraftPrefix : EntryPrefix;
    internal const string FilePrefix = "asset-owned-";
    private const string Prefix = "minirp://assets/minirp.agent/";
    internal const string OutputPrefix = "_context/tool-output/";
    private static readonly TimeSpan OutputLifetime = TimeSpan.FromDays(7);


    internal static bool IsUrl(string url) => url.StartsWith(Prefix, StringComparison.Ordinal) &&
        WorkspaceIds.IsValid(url[Prefix.Length..]);

    internal JsonObject? Find(string url)
    {
        if (!IsUrl(url)) return null;
        var id = url[Prefix.Length..];
        if (db.Get(OwnedPrefix + id) is { Length: > 0 } owned) return JsonValues.ParseObject(owned);
        if (draft) return null;
        if (db.Get(OutputPrefix + id) is not { Length: > 0 } output) return null;
        var file = JsonValues.ParseObject(output);
        return IsCurrentOutput(file) ? file : null;
    }

    internal static string? DraftFileId(MemoryDb db, string url)
    {
        if (!IsUrl(url) || db.Get(DraftPrefix + url[Prefix.Length..]) is not { Length: > 0 } content) return null;
        var id = JsonValues.ParseObject(content).GetString("id");
        return id.StartsWith(FilePrefix, StringComparison.Ordinal) && PluginProjects.IsProjectId(id[FilePrefix.Length..])
            ? id : null;
    }

    internal PluginRuntime.AssetContent Open(string url)
    {
        var file = Find(url) ?? throw new UnauthorizedAccessException("This Asset is unavailable in the session.");
        return runtime.OpenAttachmentAsset(file) with { Writable = !file.ContainsKey("expires_at") && CanEdit(url) };
    }

    internal AgentAssetStorage WithDatabase(MemoryDb connection) => new(runtime, connection, directory, protectDraftAssets);
    internal AgentAssetStorage ForDraft() => new(runtime, db, directory, draft: true);
    internal void RequireWritable(string url) => _ = Require(url);

    internal void RequireLibraryWatch(string url, LibraryAccessContext context)
    {
        var file = Find(url) ?? throw new UnauthorizedAccessException("This Asset is unavailable in the session.");
        LibraryDb.RequireDeclaredWatch(Path.Combine(directory, file.GetString("id")), context);
    }

    internal async Task<JsonObject> StoreOutput(string name, string mime, string? url,
        Func<Stream, CancellationToken, Task> write, CancellationToken ct)
    {
        var file = new JsonObject { ["name"] = Name(new() { ["name"] = name }),
            ["mime"] = MessageAttachments.Mime(new JsonObject { ["mime"] = mime }),
            ["expires_at"] = DateTimeOffset.UtcNow.Add(OutputLifetime).ToUnixTimeSeconds() };
        url ??= Prefix + WorkspaceIds.New();
        var id = FilePrefix + WorkspaceIds.New();
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, id);
        try
        {
            await using (var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, useAsync: true))
            {
                await write(stream, ct);
                if (stream.Length > MessageAttachments.MaxAssetBytes) throw new IOException("The output Asset is too large.");
                file["size"] = stream.Length;
            }
            ct.ThrowIfCancellationRequested();
            file["id"] = id;
            db.Write(OutputPrefix + url[Prefix.Length..], JsonValues.Serialize(file), internalWrite: true);
            return new() { ["asset_url"] = url, ["size"] = JsonValues.Clone(file["size"]),
                ["instruction"] = "Use this authorized Asset URL to inspect the output." };
        }
        catch { File.Delete(path); throw; }
    }

    internal const string OwnedAssetInstructions =
        "Use const fs = api.ContainerFS, root = await api.Storage.getContainerAssetURL('session', {}), file = await fs.getFile(root,name,{create:true}), " +
        "url = await fs.open(file,['read','write']); try { await blob.stream().pipeTo(await api.Assets.openWrite(url)) } finally { await fs.close(url) } Reply with [Download filename](minirp://assets/…).";

    internal IEnumerable<JsonObject> Entries()
    {
        foreach (var row in db.Query("SELECT key, content FROM entries WHERE key GLOB '_context/owned-asset/*' AND content <> '' ORDER BY key"))
            yield return Describe(Prefix + row["key"][EntryPrefix.Length..], JsonValues.ParseObject(row["content"]));
    }

    internal JsonObject Rename(string url, JsonObject args)
    {
        var filename = Name(args);
        return Describe(url, Update(url, file => { file["name"] = filename; return true; }));
    }

    internal void Remove(string url) => Update(url, _ => false);

    internal Task<JsonObject> CreateFile(JsonObject args, CancellationToken ct)
    {
        var value = AssetText.Named(args.GetString("encoding", "utf-8")).GetBytes(args.GetString("text"));
        return Create(args, new(args.ContainsKey("text") ? "text/plain" : "application/octet-stream",
            value.Length, token => PluginRuntime.ReadBytes(value, token)), ct);
    }

    internal async Task<JsonObject> Create(JsonObject args, PluginRuntime.AssetContent source, CancellationToken ct,
        Func<string, (string Key, string? Content)>? link = null)
    {
        var name = Name(args);
        var mime = MessageAttachments.Mime(new JsonObject { ["mime"] = args.GetString("mime", source.MimeType) });
        var url = Prefix + WorkspaceIds.New();
        var path = await AssetCodecs.Stage(directory, source, FilePrefix, MessageAttachments.MaxAssetBytes, ct);
        try
        {
            ct.ThrowIfCancellationRequested();
            var file = new JsonObject { ["id"] = Path.GetFileName(path), ["name"] = name,
                ["mime"] = mime, ["size"] = new FileInfo(path).Length };
            if (link is null) Save(url, file);
            else db.WriteInternal((OwnedPrefix + url[Prefix.Length..], JsonValues.Serialize(file)), link(url));
            return Describe(url, file);
        }
        catch { File.Delete(path); throw; }
    }

    internal Task<JsonObject> Edit(string method, string url, JsonObject args, CancellationToken ct) =>
        Replace(url, async (output, token) =>
        {
            await using var input = new AssetStream(Open(url), token);
            return await PluginRuntime.ApplyAssetEdit(method, input, output, args, token);
        }, ct);

    internal Task<JsonObject> Import(string url, Stream input, CancellationToken ct) =>
        Replace(url, async (output, token) =>
        {
            var buffer = new byte[65536];
            for (int count; (count = await input.ReadAsync(buffer, token)) > 0;)
            {
                if (output.Length + count > MessageAttachments.MaxAssetBytes) throw new IOException("The Asset is too large.");
                await output.WriteAsync(buffer.AsMemory(0, count), token);
            }
            return 1;
        }, ct);

    internal AgentLibraryBridge.Resource Library(string url, Action? check = null, SemaphoreSlim? gate = null,
        Action<string, long>? afterCommit = null)
    {
        var file = Require(url);
        var source = runtime.OpenAttachmentAsset(file);
        if (source.Length > MessageAttachments.MaxAssetBytes) throw new IOException("The library is too large.");
        var id = file.GetString("id");
        var suffix = id.StartsWith(FilePrefix, StringComparison.Ordinal) ? id[FilePrefix.Length..] : "";
        if (!WorkspaceIds.IsValid(suffix) && !(suffix.Length == 12 && suffix.All(char.IsAsciiHexDigitLower)))
            throw new InvalidDataException("Invalid owned Asset identity.");

        void Authorize(bool write)
        {
            check?.Invoke();
            _ = Require(url);
            if (write && !CanEdit(url)) throw MissingWritableAsset();
        }
        async Task Publish(string original, string next, CancellationToken ct)
        {
            if (gate is not null) await gate.WaitAsync(ct);
            try
            {
                Authorize(true);
                ct.ThrowIfCancellationRequested();
                var size = new FileInfo(next).Length;
                if (size > MessageAttachments.MaxAssetBytes) throw new IOException("The library is too large.");
                var revision = Path.GetFileName(next);
                PublishFile(url, Path.GetFileName(original), revision, size);
                afterCommit?.Invoke(revision, size);
            }
            finally { gate?.Release(); }
        }
        return new([], Authorize, DirectWrite: CanEdit(url),
            File: new(Path.Combine(directory, id), Publish),
            LockPath: Path.Combine(directory, "library-" + url[Prefix.Length..]),
            WatchAccess: context => LibraryDb.RequireDeclaredWatch(Path.Combine(directory, Require(url).GetString("id")), context));
    }

    private JsonObject PublishFile(string url, string original, string id, long size) =>
        Update(url, current =>
        {
            if (current.GetString("id") != original)
                throw new IOException("The Asset changed while it was being written. Re-read it and retry.");
            current["id"] = id;
            current["size"] = size;
            return true;
        });

    private async Task<JsonObject> Replace(string url, Func<Stream, CancellationToken, Task<int>> write, CancellationToken ct)
    {
        var original = Require(url).GetString("id");
        LibraryDb.RequireRawAccess(Path.Combine(directory, original), write: true);
        var id = FilePrefix + WorkspaceIds.New();
        var path = Path.Combine(directory, id);
        try
        {
            int changes;
            long size;
            await using (var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, useAsync: true))
            {
                changes = await write(output, ct);
                if (output.Length > MessageAttachments.MaxAssetBytes) throw new IOException("The Asset is too large.");
                size = output.Length;
            }
            ct.ThrowIfCancellationRequested();
            var file = PublishFile(url, original, id, size);
            var result = Describe(url, file);
            result["changes"] = changes;
            return result;
        }
        catch { File.Delete(path); throw; }
    }

    private JsonObject Require(string url) => Find(url) is { } file && !file.ContainsKey("expires_at")
        ? file : throw MissingWritableAsset();

    private JsonObject Update(string url, Func<JsonObject, bool> update)
    {
        if (!IsUrl(url)) throw MissingWritableAsset();
        JsonObject? record = null;
        db.UpdateInternal(OwnedPrefix + url[Prefix.Length..], stored =>
        {
            if (protectDraftAssets) PluginProjectAssets.RequireWritable(db, url);
            if (string.IsNullOrEmpty(stored)) throw MissingWritableAsset();
            record = JsonValues.ParseObject(stored);
            return update(record) ? JsonValues.Serialize(record) : "";
        });
        return record!;
    }

    private static UnauthorizedAccessException MissingWritableAsset() => new("This session has no writable Asset at that URL.");
    private void Save(string url, JsonObject record) => db.Write(OwnedPrefix + url[Prefix.Length..], JsonValues.Serialize(record), internalWrite: true);

    internal (string Key, string? Content) RemoveDraft(string url) => (DraftPrefix + url[Prefix.Length..], null);

    private bool CanEdit(string url) => !protectDraftAssets || !PluginProjectAssets.ContainsAsset(db, url);

    private JsonObject Describe(string url, JsonObject file) => new()
    {
        ["url"] = url, ["name"] = file.GetString("name"), ["mime"] = file.GetString("mime"),
        ["size"] = JsonValues.Clone(file["size"]), ["writable"] = CanEdit(url)
    };

    private static string Name(JsonObject args)
    {
        var name = args.GetString("name").Trim();
        if (name.Length is < 1 or > 180 || name is "." or ".." || name.Any(c => char.IsControl(c) || "<>:\"/\\|?*".Contains(c)))
            throw new ArgumentException("Provide a filename without path separators or reserved characters.");
        return name;
    }

    internal static IEnumerable<string> Files(MemoryDb db)
    {
        if (!db.HasEntriesTable()) yield break;
        foreach (var row in db.Query("SELECT content FROM entries WHERE key GLOB '_context/owned-asset/*' AND content <> ''"))
            yield return JsonValues.ParseObject(row["content"]).GetString("id");
        foreach (var row in db.Query("SELECT content FROM entries WHERE key GLOB ?", DraftPrefix + "*"))
            yield return JsonValues.ParseObject(row["content"]).GetString("id");
        foreach (var row in db.Query("SELECT content FROM entries WHERE key GLOB '_context/tool-output/*' AND content <> ''"))
        {
            var file = JsonValues.ParseObject(row["content"]);
            if (IsCurrentOutput(file)) yield return file.GetString("id");
        }
    }

    private static bool IsCurrentOutput(JsonObject file) =>
        file["expires_at"]?.GetValue<long>() > DateTimeOffset.UtcNow.ToUnixTimeSeconds();
}
