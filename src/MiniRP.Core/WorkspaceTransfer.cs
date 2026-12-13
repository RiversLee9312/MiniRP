using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace MiniRP.Core;

internal sealed partial class WorkspaceTransfer(Workspace workspace, PluginRuntime plugins)
{
    private const string Header = "archive.json";
    private const long MaxBytes = 8L * 1024 * 1024 * 1024;
    private const int MaxEntries = 50000;
    private const long MaxJsonBytes = 256L * 1024 * 1024;
    private static readonly string[] Areas = ["data", "structured"];
    private static readonly EnumerationOptions SafeFiles = new() { AttributesToSkip = FileAttributes.ReparsePoint };
    private static readonly EnumerationOptions SafeTree = new()
    {
        RecurseSubdirectories = true, MaxRecursionDepth = 8, AttributesToSkip = FileAttributes.ReparsePoint
    };

    public async Task Export(string kind, string preset, string room, string plugin, string destination, CancellationToken ct)
    {
        destination = Path.GetFullPath(destination);
        var output = destination + "." + JsonValues.NewId() + ".tmp";
        try
        {
            if (kind == "plugin")
                await Copy(plugins.ExportablePlugin(plugin), output, ct);
            else
            {
                if (kind is not ("preset" or "save" or "room")) throw new ArgumentException("Choose an archive type.");
                WorkspaceIds.Require(preset);
                if (kind == "room") WorkspaceIds.Require(room);
                await ExportWorkspace(kind, preset, room, output, ct);
            }
            ct.ThrowIfCancellationRequested();
            File.Move(output, destination);
        }
        finally { File.Delete(output); }
    }

    public async Task<string> Import(string kind, string source, CancellationToken ct) =>
        (await ImportWithResult(kind, source, ct)).Preset;

    internal async Task<(string Preset, string Room, bool Changed)> ImportWithResult(
        string kind, string source, CancellationToken ct)
    {
        if (kind is not ("preset" or "save" or "room")) throw new ArgumentException("Choose a MiniRP archive.");
        using var stage = new Staging(workspace.Root);
        using var zip = ZipFile.OpenRead(source);
        var (metadata, preset, room) = await ReadHeader(zip, kind, ct);
        var entries = await StageEntries(zip, metadata, stage.Path, kind, preset, room, ct);
        var presetPath = $"presets/{preset}.json";
        var (config, contents) = await ValidateEntries(entries, kind, presetPath, preset, room, ct);
        var changed = RestoreArchive(entries, stage.Path, contents, config, kind, presetPath, preset, ct);
        return (preset, room, changed);
    }

    private static async Task<(ZipArchiveEntry Entry, string Preset, string Room)> ReadHeader(
        ZipArchive zip, string kind, CancellationToken ct)
    {
        if (zip.Entries.Count is 0 or > MaxEntries || zip.Entries.Sum(entry => entry.Length) > MaxBytes)
            throw new InvalidDataException("The workspace archive exceeds its size limit.");
        var metadata = zip.GetEntry(Header) ?? throw new InvalidDataException("This is not a MiniRP archive.");
        if (metadata.Length > 4096) throw new InvalidDataException("Invalid archive header.");
        JsonObject header;
        await using (var input = metadata.Open())
        using (var buffer = new MemoryStream())
        {
            await CopyEntry(input, buffer, metadata.Length, ct);
            buffer.Position = 0;
            header = JsonNode.Parse(buffer) as JsonObject ?? throw new InvalidDataException("Invalid archive header.");
        }
        if (header.GetInt32("version") != 1 || header.GetString("kind") != kind)
            throw new InvalidDataException("The archive type or version does not match.");
        var preset = WorkspaceIds.Require(header.GetString("preset"));
        var room = kind == "room" ? WorkspaceIds.Require(header.GetString("room")) : "";
        return (metadata, preset, room);
    }

    private static async Task<Dictionary<string, string>> StageEntries(
        ZipArchive zip, ZipArchiveEntry metadata, string stagePath, string kind, string preset, string room, CancellationToken ct)
    {
        var entries = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in zip.Entries)
        {
            ct.ThrowIfCancellationRequested();
            if (ReferenceEquals(entry, metadata)) continue;
            var path = entry.FullName;
            var parts = path.Split('/');
            if (!parts.All(Part) || (entry.ExternalAttributes & 0xf0000000) == 0xa0000000 ||
                !EntryAllowed(parts, preset, kind != "preset") ||
                kind == "room" && (parts[0] == "conversations" && Stem(parts[2]) != room ||
                    parts[0] == "preset_sessions" && !KnowledgeFile(parts, preset) ||
                    parts[0] == "plugins" && (parts.Length == 2 || WritableAssetFile(parts, preset))) ||
                kind == "preset" && parts[0] == "attachments" && entry.Length is <= 0 or > PresetAvatars.MaxBytes ||
                parts[0] == AgentContainer.Storage && entry.Length > AgentContainer.MaxChunkFileBytes ||
                parts[0] == ResearchAssets.Area && entry.Length > MessageAttachments.MaxAssetBytes ||
                KnowledgeFile(parts, preset) && entry.Length > PresetKnowledge.MaxFileBytes ||
                parts[^1].EndsWith(".json", StringComparison.Ordinal) && entry.Length > MaxJsonBytes)
                throw new InvalidDataException("The archive contains an unsupported path or item.");
            var target = Path.Combine(stagePath, Path.Combine(parts));
            if (!entries.TryAdd(path, target)) throw new InvalidDataException("The archive contains duplicate paths.");
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            await using var input = entry.Open();
            await using var output = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, useAsync: true);
            await CopyEntry(input, output, entry.Length, ct);
        }
        return entries;
    }

    private static async Task<(JsonObject Config, Contents References)> ValidateEntries(
        Dictionary<string, string> entries, string kind, string presetPath, string preset, string room, CancellationToken ct)
    {
        if (!entries.TryGetValue(presetPath, out var presetSource))
            throw new InvalidDataException("The archive is missing its preset.");
        var config = ReadObject(presetSource);
        if (config.GetString("id") != preset) throw new InvalidDataException("The preset identifier does not match the archive.");
        if (kind == "preset")
        {
            var avatars = PresetAvatars.Attachments(config).ToHashSet(StringComparer.Ordinal);
            if (entries.Keys.Any(path => path.StartsWith("attachments/", StringComparison.Ordinal) && !avatars.Contains(path["attachments/".Length..])))
                throw new InvalidDataException("The preset archive contains an attachment that is not a character avatar.");
        }
        if (kind == "room" && !entries.ContainsKey($"conversations/{preset}/{room}.json"))
            throw new InvalidDataException("The archive is missing its room.");
        var contents = new Contents(preset);
        foreach (var (path, file) in entries)
        {
            var parts = path.Split('/');
            if (parts[0] != "conversations" || parts.Length != 3) continue;
            contents.Room(Stem(file), ReadObject(file));
        }
        foreach (var (path, file) in entries)
        {
            if (path == $"preset_sessions/{preset}/blocks.json" || path == $"preset_sessions/{preset}/draft.json")
                contents.Collect(ReadJson(file));
            if (KnowledgeFile(path.Split('/'), preset)) PresetKnowledge.Validate(ReadObject(file));
        }
        foreach (var (path, file) in entries)
        {
            if (path.Split('/') is ["versions", var version, "world.json"] && contents.Versions.Contains(version))
                contents.Research(ReadJson(file));
            if (path.EndsWith(".sqlite", StringComparison.Ordinal) && !path.StartsWith("plugins/", StringComparison.Ordinal))
            {
                using var db = MemoryDb.ReadOnly(file);
                if ((path == $"preset_sessions/{preset}/agent.sqlite" ||
                     path.Split('/') is ["versions", var checkpoint, "preset.sqlite"] && contents.Versions.Contains(checkpoint)) && db.HasEntriesTable())
                {
                    ReadContainerReferences(db, contents);
                    ReadPresetResearchReferences(db, contents);
                }
                foreach (var owned in AgentAssetStorage.Files(db)) contents.AddAttachment(owned);
            }
        }
        foreach (var attachment in contents.Attachments.Where(id => id.StartsWith(AgentAssetStorage.FilePrefix, StringComparison.Ordinal)))
            if (!entries.ContainsKey("attachments/" + attachment))
                throw new InvalidDataException("The archive is missing an agent-owned Asset.");
        foreach (var hash in contents.ResearchBlobs)
        {
            if (!entries.TryGetValue($"{ResearchAssets.Area}/{preset}/{hash}", out var blob))
                throw new InvalidDataException("The archive is missing a research Asset.");
            await ResearchAssets.Verify(blob, hash, ct);
        }
        foreach (var (path, file) in entries)
            if (path.EndsWith("/chat.sqlite", StringComparison.Ordinal) && !path.StartsWith("plugins/", StringComparison.Ordinal))
                ReadContainerReferences(file, contents);
        foreach (var (hash, block) in contents.ContainerChunks)
        {
            if (!entries.TryGetValue($"{AgentContainer.Storage}/{preset}/{hash}", out var chunk))
                throw new InvalidDataException("The archive is missing a container checkpoint.");
            await AgentContainer.ValidateChunk(chunk, hash, ct, block);
        }
        foreach (var path in entries.Keys)
        {
            var parts = path.Split('/');
            if (parts[0] == "conversations" && parts.Length > 3 && !contents.Rooms.Contains(parts[2]) ||
                parts[0] == "plugins" && parts.Length > 2 && !WritableAssetFile(parts, preset) && !ScopedFile(parts, contents, includePreset: true) ||
                parts[0] == AgentContainer.Storage && !contents.ContainerChunks.ContainsKey(parts[2]) ||
                parts[0] == ResearchAssets.Area && !contents.ResearchBlobs.Contains(parts[2]))
                throw new InvalidDataException("The archive contains state for another conversation.");
        }

        return (config, contents);
    }

    private bool RestoreArchive(Dictionary<string, string> entries, string stagePath, Contents contents,
        JsonObject config, string kind, string presetPath, string preset, CancellationToken ct)
    {
        var conversations = At("conversations");
        foreach (var directory in contents.Rooms.Count > 0 && Directory.Exists(conversations)
                     ? Directory.GetDirectories(conversations, "*", SafeFiles) : [])
        {
            if (Path.GetFileName(directory) == preset) continue;
            if (contents.Rooms.Any(room => File.Exists(Path.Combine(directory, room + ".json"))))
                throw new InvalidOperationException("A Room with this identifier belongs to another preset.");
        }
        var legacyPreset = At("presets", preset + ".json");
        var installedPreset = PresetLibrary.Location(workspace.Root, preset);
        EnsureUnlinked(legacyPreset, workspace.Root);
        EnsureUnlinked(installedPreset, workspace.Root);
        var exists = File.Exists(installedPreset) || File.Exists(legacyPreset);
        if (kind != "room" && exists && !JsonNode.DeepEquals(PresetLibrary.Read(workspace.Root, preset), config))
            throw new InvalidOperationException("A different preset with this identifier already exists.");
        var bundled = entries.Where(pair => pair.Key.StartsWith("plugins/", StringComparison.Ordinal) &&
                pair.Key.EndsWith(".plugin", StringComparison.Ordinal)).Select(pair => pair.Value).ToArray();
        var changed = false;
        plugins.ImportPresetPlugins(preset, config, stagePath, bundled, pluginFiles =>
        {
            var knowledge = entries.Where(pair => KnowledgeFile(pair.Key.Split('/'), preset))
                .ToDictionary(pair => Path.GetFileNameWithoutExtension(pair.Key), pair => pair.Value, StringComparer.Ordinal);
            var files = entries.Where(pair => !pair.Key.EndsWith(".plugin", StringComparison.Ordinal) &&
                pair.Key != presetPath && !KnowledgeFile(pair.Key.Split('/'), preset) &&
                !pair.Key.StartsWith(ResearchAssets.Area + "/", StringComparison.Ordinal))
                .ToDictionary(pair => At(pair.Key.Split('/')), pair => pair.Value, StringComparer.Ordinal);
            if (!exists)
            {
                var staged = Path.Combine(stagePath, WorkspaceIds.New() + ".library");
                PresetLibrary.Create(staged, config);
                files.Add(installedPreset, staged);
            }
            foreach (var (target, file) in pluginFiles) files.Add(target, file);
            // These immutable records can be shared by different snapshots. Commit
            // them before making any newly restored reference visible.
            var research = new ResearchLibrary(workspace.Root, preset);
            var importedResearch = false;
            foreach (var hash in contents.ResearchBlobs)
                importedResearch |= research.Import(hash, entries[$"{ResearchAssets.Area}/{preset}/{hash}"], ct);
            changed = RestoreFiles(files, installedPreset, ct,
                () => new PresetKnowledge(workspace.Root, preset).Import(knowledge, ct)) || importedResearch;
        }, ct);
        return changed;
    }

    private bool RestoreFiles(Dictionary<string, string> files, string preset, CancellationToken ct, Func<bool> commitKnowledge)
    {
        var plan = new List<KeyValuePair<string, string>>();
        foreach (var pair in files.OrderBy(item => item.Key == preset))
        {
            ct.ThrowIfCancellationRequested();
            EnsureUnlinked(pair.Key, workspace.Root);
            if (Relative(pair.Key).StartsWith(AgentContainer.Storage + "/", StringComparison.Ordinal))
            {
                if (AgentContainer.ReuseBlob(pair.Key))
                    AgentContainer.ValidateChunk(pair.Key, Path.GetFileName(pair.Key), ct).GetAwaiter().GetResult();
                else plan.Add(pair);
                continue;
            }
            if (File.Exists(pair.Key))
            {
                var wal = pair.Key + "-wal";
                if ((pair.Key.EndsWith(".sqlite", StringComparison.Ordinal) &&
                    File.Exists(wal) && new FileInfo(wal).Length > 0) ||
                    !SameFile(pair.Key, pair.Value, ct))
                    throw new InvalidOperationException("The archive conflicts with existing saved data.");
            }
            else plan.Add(pair);
        }
        var moved = new Stack<string>();
        try
        {
            foreach (var (target, source) in plan)
            {
                ct.ThrowIfCancellationRequested();
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                File.Move(source, target);
                moved.Push(target);
            }
            // Commit last, so a conflict rolls back both the SQLite batch and the file moves.
            var imported = commitKnowledge();
            return imported || plan.Count > 0;
        }
        catch
        {
            foreach (var file in moved) File.Delete(file);
            throw;
        }
    }

    private static bool EntryAllowed(string[] parts, string preset, bool save)
    {
        if (parts.Length == 2 && parts[0] == "presets") return parts[1] == preset + ".json";
        if (parts.Length == 2 && parts[0] == "plugins" && parts[1].EndsWith(".plugin", StringComparison.Ordinal)) return true;
        if (KnowledgeFile(parts, preset)) return true;
        if (!save) return parts is ["attachments", var avatar] && WorkspaceIds.IsValid(avatar);
        return parts[0] switch
        {
            "conversations" => parts.Length >= 3 && parts[1] == preset && RoomFile(parts),
            "preset_sessions" => parts.Length == 3 && parts[1] == preset && parts[2] is "agent.sqlite" or "blocks.json" or "draft.json",
            "versions" => VersionFile(parts),
            "attachments" => parts.Length == 2 && Id(parts[1]),
            AgentContainer.Storage => parts.Length == 3 && parts[1] == preset && AgentContainer.IsHash(parts[2]),
            ResearchAssets.Area => parts.Length == 3 && parts[1] == preset && AgentContainer.IsHash(parts[2]),
            "plugins" => WritableAssetFile(parts, preset) || parts.Length is 5 or 6 && Areas.Contains(parts[1]) && Sqlite(parts[^1]),
            _ => false
        };
    }

    private static bool KnowledgeFile(string[] parts, string preset) => parts is
        ["preset_sessions", var owner, PresetKnowledge.Folder, var file] && owner == preset && PresetKnowledge.IsEntryFile(file);

    private static bool WritableAssetFile(string[] parts, string preset) => parts is
        ["plugins", PluginRuntime.WritableAssetArea, var storage, var owner, var id] && owner == preset &&
        Part(storage) && id.Length is > 0 and <= 48 && id.All(value => char.IsAsciiLetterLower(value) || char.IsAsciiDigit(value) || value is '-' or '_');

    private static bool RoomFile(string[] parts) =>
        parts.Length == 3 && parts[2].EndsWith(".json", StringComparison.Ordinal) && WorkspaceIds.IsValid(Stem(parts[2])) ||
        parts.Length >= 5 && WorkspaceIds.IsValid(parts[2]) &&
        (parts.Length == 5 && parts[3] is "agents" or "fetch" && Sqlite(parts[4]) ||
         parts.Length == 5 && parts[3] == "migration" && parts[4] == "python-v1.json" ||
         parts.Length == 6 && parts[3] == "ensemble" && Id(parts[4]) && Sqlite(parts[5]));

    private static bool VersionFile(string[] parts) =>
        parts.Length == 3 && Id(parts[1]) && (parts[2] is "world.json" or "ensemble.json" or "preset.json" || Sqlite(parts[2]));

    private static bool ScopedFile(string[] parts, Contents contents, bool includePreset)
    {
        if (parts.Length is not (5 or 6) || !Sqlite(parts[^1]) ||
            !parts.All(Part) || !Areas.Contains(parts[1])) return false;
        var id = Stem(parts[^1]);
        if (parts.Length == 6)
            return parts[3] == "chat" && contents.Children.TryGetValue(parts[4], out var children) && children.Contains(id);
        return parts[3] switch
        {
            "preset" => includePreset && id == contents.Preset,
            "room" or "chat" => contents.Rooms.Contains(id),
            "session" => id == "preset-" + contents.Preset ? includePreset :
                contents.Rooms.Any(room => SessionForRoom(id, room)),
            _ => false
        };
    }

    private static bool SessionForRoom(string session, string room)
    {
        foreach (var role in new[] { "chat", "env", "search", "title", "fetch" })
        {
            var prefix = role + "-" + room;
            if (session == prefix || session.StartsWith(prefix + "-", StringComparison.Ordinal)) return true;
        }
        return false;
    }

    private static async Task Copy(string source, string destination, CancellationToken ct)
    {
        await using var input = File.OpenRead(source);
        await using var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, useAsync: true);
        await input.CopyToAsync(output, ct);
    }

    private static async Task CopyEntry(Stream input, Stream output, long length, CancellationToken ct)
    {
        var buffer = new byte[65536];
        long written = 0;
        for (int count; (count = await input.ReadAsync(buffer, ct)) != 0;)
        {
            written += count;
            if (written > length) throw new InvalidDataException("An archive item exceeds its declared size.");
            await output.WriteAsync(buffer.AsMemory(0, count), ct);
        }
        if (written != length) throw new InvalidDataException("An archive item is truncated.");
    }

    internal static bool SameFile(string first, string second, CancellationToken ct)
    {
        if (first.Length == 0 || !File.Exists(first)) return false;
        using var left = File.OpenRead(first);
        using var right = File.OpenRead(second);
        if (left.Length != right.Length) return false;
        var a = new byte[65536];
        var b = new byte[65536];
        for (long remaining = left.Length; remaining > 0;)
        {
            ct.ThrowIfCancellationRequested();
            var count = (int)Math.Min(remaining, a.Length);
            left.ReadExactly(a.AsSpan(0, count));
            right.ReadExactly(b.AsSpan(0, count));
            if (!a.AsSpan(0, count).SequenceEqual(b.AsSpan(0, count))) return false;
            remaining -= count;
        }
        return true;
    }

    internal static void EnsureUnlinked(string path, string root)
    {
        foreach (var part in Path.GetRelativePath(root, path).Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))
        {
            if (!Part(part)) throw new InvalidDataException("Invalid workspace archive path.");
            root = Path.Combine(root, part);
            try
            {
                if (File.GetAttributes(root).HasFlag(FileAttributes.ReparsePoint))
                    throw new InvalidDataException("Linked paths are unavailable in workspace archives.");
            }
            catch (FileNotFoundException) { }
            catch (DirectoryNotFoundException) { }
        }
    }

    private string At(params string[] parts) => Path.Combine(workspace.Root, Path.Combine(parts));
    private string Relative(string path) => Path.GetRelativePath(workspace.Root, path).Replace('\\', '/');
    private static string[] Files(string path, string match, bool recursive = false) =>
        Directory.Exists(path) ? Directory.GetFiles(path, match, recursive ? SafeTree : SafeFiles) : [];
    private static string Stem(string path) => Path.GetFileNameWithoutExtension(path);
    private static bool Part(string value) => value.Length is > 0 and <= 230 && value[0] != '.' &&
        value[^1] != '.' && value.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_') &&
        PluginPackage.SafePath(value);
    private static bool Id(string value) => Part(value) && !value.Contains('.');
    private static bool Sqlite(string name) => name.EndsWith(".sqlite", StringComparison.Ordinal) && Id(Stem(name));
    private static JsonNode? ReadJson(string file)
    {
        using var stream = File.OpenRead(file);
        if (stream.Length > MaxJsonBytes) throw new InvalidDataException("A workspace record exceeds the archive limit.");
        return JsonNode.Parse(stream);
    }
    private static JsonObject ReadObject(string file) =>
        ReadJson(file) as JsonObject ?? throw new InvalidDataException("Invalid workspace record.");

    private sealed class Staging : IDisposable
    {
        public Staging(string root)
        {
            Path = System.IO.Path.Combine(root, "trash", "archive-" + JsonValues.NewId());
            EnsureUnlinked(Path, root);
            Directory.CreateDirectory(Path);
        }
        public string Path { get; }
        public void Dispose() => Directory.Delete(Path, recursive: true);
    }

}
