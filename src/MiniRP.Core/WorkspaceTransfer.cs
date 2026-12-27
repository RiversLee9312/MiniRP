using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace MiniRP.Core;

internal sealed partial class WorkspaceTransfer(Workspace workspace, PluginRuntime plugins, Action<int>? progress = null, WorkspaceCatalog? catalog = null, HostPort? port = null)
{
    private const string Header = "archive.json";
    private const long MaxBytes = VersionBlocks.Limit;
    private const int MaxEntries = 50000;
    private const long MaxJsonBytes = 256L * 1024 * 1024;
    private static readonly string[] Areas = ["data", "structured"];
    private static readonly EnumerationOptions SafeFiles = new() { AttributesToSkip = FileAttributes.ReparsePoint };
    private static readonly EnumerationOptions SafeTree = new()
    {
        RecurseSubdirectories = true, MaxRecursionDepth = 8, AttributesToSkip = FileAttributes.ReparsePoint
    };
    private static readonly EnumerationOptions ProjectSourceTree = new()
    {
        RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint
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
        var (metadata, preset, room, deltas, legacy) = await ReadHeader(zip, kind, ct);
        var (entries, expanded) = await StageEntries(zip, metadata, stage.Path, kind, preset, room, deltas, ct);
        var presetPath = $"presets/{preset}.json";
        var (config, contents) = await ValidateEntries(entries, stage.Path, expanded, kind, presetPath, preset, room, ct);
        // Publish both formats through the same content-addressed store. Otherwise
        // a v1 file could silently shadow (or be shadowed by) an existing v2 version.
        foreach (var (path, file) in entries.Where(pair => pair.Key.StartsWith("versions/", StringComparison.Ordinal)).ToArray())
        {
            ct.ThrowIfCancellationRequested();
            var installed = At(path.Split('/'));
            EnsureUnlinked(installed, workspace.Root);
            EnsureUnlinked(installed + ".gz", workspace.Root);
            EnsureUnlinked(installed + VersionBlocks.Extension, workspace.Root);
            if (File.Exists(installed) || File.Exists(installed + ".gz"))
            {
                using var existing = ConversationStorage.Open(installed);
                using var incoming = deltas ? await VersionBlocks.OpenAsync(file[..^VersionBlocks.Extension.Length], ct) : File.OpenRead(file);
                if (!SameContents(existing, incoming, ct))
                    throw new InvalidOperationException("The snapshot conflicts with existing saved data.");
            }
            if (!deltas)
            {
                using var input = File.OpenRead(file);
                await VersionBlocks.SaveAsync(file, input, ct);
                foreach (var hash in VersionBlocks.Read(file + VersionBlocks.Extension).Hashes)
                    entries.TryAdd(VersionBlocks.Area + "/" + hash, VersionBlocks.Blob(stage.Path, hash));
            }
            var manifest = deltas ? file : file + VersionBlocks.Extension;
            entries.Remove(path);
            entries.Add(path + VersionBlocks.Extension, manifest);
        }
        var storeEntry = $"layerfs/{preset}/store.tar";
        if (contents.LayerRoots.Count != 0)
        {
            if (port is null) throw new IOException("LayerFS archive support is unavailable.");
            var store = new AgentContainer.LayerStore(port, preset);
            await store.Archive("verify-backup", stage.Path, preset, contents.LayerRoots, ct);

            entries.Remove(storeEntry);
        }
        var changed = await RestoreArchive(entries, stage.Path, contents, config, kind, presetPath, preset, legacy, ct);
        return (preset, room, changed);
    }

    internal static bool SameContents(Stream first, Stream second, CancellationToken ct)
    {
        var buffer = new byte[65536];
        var other = new byte[buffer.Length];
        for (int count; (count = first.Read(buffer)) != 0;)
        {
            ct.ThrowIfCancellationRequested();
            if (second.ReadAtLeast(other.AsSpan(0, count), count, false) != count ||
                !buffer.AsSpan(0, count).SequenceEqual(other.AsSpan(0, count))) return false;
        }
        return second.ReadByte() == -1;
    }

    // Count the header in both directions. Check before addition so several
    // oversized ZIP64 declarations cannot overflow a signed accumulator.
    internal static void RequireEntryCount(int count)
    {
        if (count is < 1 or > MaxEntries) throw new InvalidDataException("Invalid workspace archive item count.");
    }

    internal static long ArchiveSize(long previous, long length)
    {
        if (previous is < 0 or > MaxBytes || length < 0 || length > MaxBytes - previous)
            throw new InvalidDataException("The workspace archive is too large.");
        return previous + length;
    }

    internal static void RequireEntrySize(string[] parts, string kind, string preset, long length)
    {
        if (parts[0] == VersionBlocks.Area && length > VersionBlocks.Size + 1024 ||
            kind == "preset" && parts[0] == "attachments" && length is <= 0 or > PresetAvatars.MaxBytes ||
            parts[0] == AgentContainer.Storage && length > AgentContainer.MaxChunkFileBytes ||
            parts[0] == ResearchAssets.Area && length > MessageAttachments.MaxAssetBytes ||
            parts is ["plugins", _] && length > PluginPackage.MaxPackageBytes ||
            KnowledgeFile(parts, preset) && length > PresetKnowledge.MaxFileBytes ||
            parts[^1].EndsWith(".json", StringComparison.Ordinal) && length > MaxJsonBytes)
            throw new InvalidDataException("The archive contains an oversized or invalid item.");
        if (parts is [RetryFile]) RequireRetrySize(length);
    }

    private static async Task<(ZipArchiveEntry Entry, string Preset, string Room, bool Deltas, bool Legacy)> ReadHeader(
        ZipArchive zip, string kind, CancellationToken ct)
    {
        RequireEntryCount(zip.Entries.Count);
        long total = 0;
        var packages = 0;
        foreach (var entry in zip.Entries)
        {
            ct.ThrowIfCancellationRequested();
            total = ArchiveSize(total, entry.Length);
            if (BundledPluginFile(entry.FullName) && ++packages > PluginRuntime.MaxInstalledPlugins)
                throw new InvalidDataException("The archive contains too many plugin packages.");
        }
        var metadata = zip.GetEntry(Header) ?? throw new InvalidDataException("This is not a MiniRP archive.");
        if (metadata.Length > 4096) throw new InvalidDataException("Invalid archive header.");
        JsonObject header;
        await using (var input = metadata.Open())
        using (var buffer = new MemoryStream())
        {
            await CopyEntry(input, buffer, metadata.Length, new byte[4096], ct);
            buffer.Position = 0;
            header = ParseRecord(buffer) as JsonObject ?? throw new InvalidDataException("Invalid archive header.");
        }
        if (header.GetInt32("version") is not (1 or 2) || header.GetString("kind") != kind)
            throw new InvalidDataException("The archive type or version does not match.");
        var preset = WorkspaceIds.Require(header.GetString("preset"));
        var room = kind == "room" ? WorkspaceIds.Require(header.GetString("room")) : "";
        return (metadata, preset, room, header.GetInt32("version") == 2, header.GetInt32("preset_format") != 1);
    }

    internal static async Task<(Dictionary<string, string> Entries, long Expanded)> StageEntries(
        ZipArchive zip, ZipArchiveEntry metadata, string stagePath, string kind, string preset, string room, bool deltas, CancellationToken ct)
    {
        var entries = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var buffer = new byte[65536];
        long expanded = 0;
        foreach (var entry in zip.Entries.OrderBy(item => item.FullName, StringComparer.Ordinal))
        {
            ct.ThrowIfCancellationRequested();
            if (ReferenceEquals(entry, metadata)) continue;
            var path = entry.FullName;
            var parts = path.Split('/');
            var blob = deltas && parts is [VersionBlocks.Area, var hash] && AgentContainer.IsHash(hash);
            if (!parts.All(Part) || (entry.ExternalAttributes & 0xf0000000) == 0xa0000000 ||
                !blob && !EntryAllowed(parts, preset, kind != "preset") &&
                    !(kind == "save" && path == RetryFile) ||
                kind == "room" && (parts[0] == "conversations" && Stem(parts[2]) != room ||
                    parts[0] == "preset_sessions" && !KnowledgeFile(parts, preset) && !PartsTemplateFile(parts, preset) ||
                    parts[0] == "plugins" && (parts.Length == 2 || WritableAssetFile(parts, preset))))
                throw new InvalidDataException("The archive contains an unsupported path or item.");
            RequireEntrySize(parts, kind, preset, entry.Length);
            var snapshot = deltas && parts[0] == "versions";
            var target = Path.Combine(stagePath, Path.Combine(parts)) + (snapshot ? VersionBlocks.Extension : "");
            if (!entries.TryAdd(path, target)) throw new InvalidDataException("The archive contains duplicate paths.");
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            await using var input = entry.Open();
            await using var output = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, useAsync: true);
            await CopyEntry(input, output, entry.Length, buffer, ct);
            if (!blob && !snapshot) expanded += entry.Length;
        }
        return (entries, expanded);
    }

    private static async Task<(JsonObject Config, Contents References)> ValidateEntries(
        Dictionary<string, string> entries, string stagePath, long expanded, string kind, string presetPath, string preset, string room, CancellationToken ct)
    {
        if (!entries.TryGetValue(presetPath, out var presetSource))
            throw new InvalidDataException("The archive is missing its preset.");
        var config = ReadObject(presetSource);
        AgentTemplate.RemoveRetiredTitle(config);
        if (config.GetString("id") != preset) throw new InvalidDataException("The preset identifier does not match the archive.");
        PrincipalGroup.FromPreset(preset, config);
        if (kind == "preset")
        {
            var avatars = PresetAvatars.Attachments(config).ToHashSet(StringComparer.Ordinal);
            if (entries.Keys.Any(path => path.StartsWith("attachments/", StringComparison.Ordinal) && !avatars.Contains(path["attachments/".Length..])))
                throw new InvalidDataException("The preset archive contains an attachment that is not a character avatar.");
        }
        if (kind == "room" && !entries.ContainsKey($"conversations/{preset}/{room}.json"))
            throw new InvalidDataException("The archive is missing its room.");
        var contents = new Contents(preset);
        if (entries.Remove(RetryFile, out var retries)) contents.Retries = ReadRetries(retries, preset, ct);
        // Most entries in a large archive are content blocks. Index those once
        // without splitting their paths in each validation pass.
        var unused = new HashSet<string>(StringComparer.Ordinal);
        var presetSession = $"preset_sessions/{preset}/";
        foreach (var (path, file) in entries)
        {
            ct.ThrowIfCancellationRequested();
            if (path.StartsWith(VersionBlocks.Area + "/", StringComparison.Ordinal))
                unused.Add(Path.GetFileName(path));
            else if (path.StartsWith("conversations/", StringComparison.Ordinal) && path.Split('/').Length == 3)
                contents.Room(Stem(file), ReadObject(file));
            else if (path.StartsWith(presetSession, StringComparison.Ordinal))
            {
                var parts = path.Split('/');
                if (parts.Length == 3 && parts[2] is "blocks.json" or "draft.json")
                    contents.Collect(ReadJson(file));
                else if (PartsTemplateFile(parts, preset))
                    PresetTemplateStore.DecodeTicket(ReadObject(file), Stem(parts[3]));
                else if (KnowledgeFile(parts, preset)) PresetKnowledge.Validate(ReadObject(file));
                else if (PluginProjectFile(parts, preset))
                {
                    var project = $"{presetSession}{PluginProjects.Folder}/{parts[3]}/";
                    if (!entries.ContainsKey(project + PluginProjects.MetadataFile))
                        throw new InvalidDataException("The archive is missing plugin project metadata.");
                    if (parts.Length == 5)
                    {
                        var portable = parts[4] == PluginProjects.MetadataFile
                            ? PluginProjects.ArchiveMetadata(file, preset, parts[3]) : PluginProjects.ArchiveDeployment(file);
                        if (!JsonNode.DeepEquals(portable, ReadObject(file)))
                            throw new InvalidDataException("The archive contains unsupported plugin project metadata.");
                    }
                }
                else if (parts.Length == 3 && parts[2] == SearchCache.FileName)
                {
                    SearchCache.ValidateFile(file);
                    contents.AddResearch(SearchCache.Hashes(file));
                }
            }
        }
        // Only room and preset records authorize versions. An imported
        // snapshot must not be able to authorize another snapshot by itself.
        var snapshots = new SnapshotReferences(stagePath, contents, ct);
        foreach (var path in entries.Keys)
            if (path.StartsWith("versions/", StringComparison.Ordinal) && !contents.Versions.Contains(path.Split('/')[1]))
                throw new InvalidDataException("The archive contains an unrelated snapshot.");
        foreach (var (path, file) in entries)
        {
            ct.ThrowIfCancellationRequested();
            if (path.StartsWith(presetSession, StringComparison.Ordinal) && PluginProjectSourceFile(path.Split('/'))) continue;
            if (file.EndsWith(VersionBlocks.Extension, StringComparison.Ordinal))
            {
                var layout = VersionBlocks.Read(file);
                expanded = ExpandedSize(expanded, path, layout.Length);
                unused.ExceptWith(layout.Hashes);
                await snapshots.Scan(path, stagePath, layout);
            }
            else if (path.StartsWith("versions/", StringComparison.Ordinal) &&
                Path.GetFileName(path) is SearchCache.FileName or WorldLibrary.FileName or KnowledgeLibrary.FileName)
            {
                if (Path.GetFileName(path) == SearchCache.FileName)
                {
                    SearchCache.ValidateFile(file);
                    contents.AddResearch(SearchCache.Hashes(file));
                }
                else if (Path.GetFileName(path) == KnowledgeLibrary.FileName)
                {
                    KnowledgeLibrary.ValidateFile(file);
                    foreach (var (_, record) in KnowledgeLibrary.ReadRecordsFile(file, ct)) contents.Collect(record);
                }
                else
                {
                    WorldLibrary.ValidateFile(file);
                    contents.Research(WorldLibrary.ReadStateFile(file));
                }
            }
            else if (path.EndsWith(".sqlite", StringComparison.Ordinal) && !path.StartsWith("plugins/", StringComparison.Ordinal))
                ReadSessionReferences(file, contents, ct);
            else if (Path.GetFileName(path) == KnowledgeLibrary.FileName)
            {
                KnowledgeLibrary.ValidateFile(file);
                foreach (var (_, record) in KnowledgeLibrary.ReadRecordsFile(file, ct)) contents.Collect(record);
            }
            else if (Path.GetFileName(path) == RoomFacts.FileName)
                foreach (var (_, record) in RoomFacts.ReadLegacyFactsRecords(file, ct)) contents.Collect(record);
            else if (Path.GetFileName(path) == SearchCache.FileName)
            {
                SearchCache.ValidateFile(file);
                contents.AddResearch(SearchCache.Hashes(file));
            }
            else if (Path.GetFileName(path) == WorldLibrary.FileName)
            {
                WorldLibrary.ValidateFile(file);
                contents.Research(WorldLibrary.ReadStateFile(file));
            }
            else if (Path.GetFileName(path) == ChatsLibrary.FileName)
            {
                ChatsLibrary.ValidateFile(file);
                var parts = path.Split('/');
                var roomId = parts.Length == 4 && parts[0] == "conversations" && WorkspaceIds.IsValid(parts[2]) ? parts[2] : null;
                contents.Chats(roomId, ChatsLibrary.LoadEnsembleFile(file));
            }
            else if (path.StartsWith("versions/", StringComparison.Ordinal) &&
                Path.GetFileName(path) == "preset-templates.json")
            {
                var snapshot = ReadObject(file);
                foreach (var role in AgentTemplate.Roles)
                    if (snapshot[role] is JsonObject templateDocument)
                        PresetTemplateStore.ValidateRecord(templateDocument, role, runnable: true);
                foreach (var (role, _) in snapshot)
                    if (!AgentTemplate.Roles.Contains(role, StringComparer.Ordinal))
                        throw new InvalidDataException("The snapshot contains an unsupported Agent role.");
            }
            else if (path.StartsWith("versions/", StringComparison.Ordinal) && path.EndsWith(".json", StringComparison.Ordinal))
                contents.Snapshot(Path.GetFileName(path), ReadJson(file));
        }
        foreach (var (id, mime) in contents.ChatImages)
        {
            ct.ThrowIfCancellationRequested();
            if (!entries.TryGetValue("attachments/" + id, out var file) || new FileInfo(file).Length is <= 0 or > PresetAvatars.MaxBytes)
                throw new InvalidDataException("Missing or oversized chat avatar.");
            using var image = File.OpenRead(file);
            var header = new byte[Math.Min(12, (int)image.Length)];
            image.ReadExactly(header);
            if (!ChatAvatars.Matches(header, mime)) throw new InvalidDataException("Invalid chat avatar format.");
        }
        if (unused.Count != 0) throw new InvalidDataException("Unexpected snapshot blocks.");
        foreach (var attachment in contents.Attachments.Where(id => id.StartsWith(AgentAssetStorage.FilePrefix, StringComparison.Ordinal)))
            if (!entries.ContainsKey("attachments/" + attachment))
                throw new InvalidDataException("The archive is missing an agent-owned Asset.");
        foreach (var hash in contents.ResearchBlobs)
        {
            if (!entries.TryGetValue($"{ResearchAssets.Area}/{preset}/{hash}", out var blob))
                throw new InvalidDataException("The archive is missing a research Asset.");
            await ResearchAssets.Verify(blob, hash, ct);
        }
        foreach (var (hash, block) in contents.ContainerChunks)
        {
            if (!entries.TryGetValue($"{AgentContainer.Storage}/{preset}/{hash}", out var chunk))
                throw new InvalidDataException("The archive is missing a container checkpoint.");
            await AgentContainer.ValidateChunk(chunk, hash, ct, block);
        }
        foreach (var path in entries.Keys)
        {
            if (path.StartsWith(VersionBlocks.Area + "/", StringComparison.Ordinal) ||
                path.StartsWith("versions/", StringComparison.Ordinal)) continue;
            var parts = path.Split('/');
            if (parts[0] == "conversations" && parts.Length > 3 && !contents.Rooms.Contains(parts[2]) ||
                parts[0] == "plugins" && parts.Length > 2 && !WritableAssetFile(parts, preset) && !ScopedFile(parts, contents, includePreset: kind == "save") ||
                parts[0] == AgentContainer.Storage && !contents.ContainerChunks.ContainsKey(parts[2]) ||
                parts[0] == ResearchAssets.Area && !contents.ResearchBlobs.Contains(parts[2]))
                throw new InvalidDataException("The archive contains state for another conversation.");
        }

        ValidateMigrationMaps(entries, contents, kind == "save");
        if (entries.ContainsKey($"layerfs/{preset}/store.tar") != (contents.LayerRoots.Count != 0))
            throw new InvalidDataException("Unexpected or missing LayerFS workspace archive.");
        contents.ObserveRetries();
        contents.Retries?.Validate();
        return (config, contents);
    }

    private async Task<bool> RestoreArchive(Dictionary<string, string> entries, string stagePath, Contents contents,
        JsonObject config, string kind, string presetPath, string preset, bool legacy, CancellationToken ct)
    {
        var conversations = At("conversations");
        foreach (var directory in contents.Rooms.Count > 0 && Directory.Exists(conversations)
                     ? Directory.GetDirectories(conversations, "*", SafeFiles) : [])
        {
            if (Path.GetFileName(directory) == preset) continue;
            if (contents.Rooms.Any(room => RoomLibrary.Exists(Path.Combine(directory, room + ".json"))))
                throw new InvalidOperationException("A Room with this identifier belongs to another preset.");
        }
        var legacyPreset = At("presets", preset + ".json");
        var installedPreset = PresetLibrary.Location(workspace.Root, preset);
        EnsureUnlinked(legacyPreset, workspace.Root);
        EnsureUnlinked(installedPreset, workspace.Root);
        var exists = File.Exists(installedPreset) || File.Exists(legacyPreset);
        var stagedTemplates = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var role in AgentTemplate.Roles)
        {
            var archivePath = $"preset_sessions/{preset}/templates/{role}.json";
            if (!entries.TryGetValue(archivePath, out var templateJson)) continue;
            var ticket = PresetTemplateStore.DecodeTicket(ReadObject(templateJson), role);
            var stagedTemplate = Path.Combine(stagePath, WorkspaceIds.New() + ".library");
            PresetTemplateStore.WriteNew(stagedTemplate, ticket.Working, ticket.Runnable);
            stagedTemplates[role] = stagedTemplate;
        }
        foreach (var (role, stagedTemplate) in PresetTemplateStore.MigrateConfigToStage(stagePath, preset, config, null))
            stagedTemplates.TryAdd(role, stagedTemplate);
        if (kind != "room" && exists && !JsonNode.DeepEquals(PresetLibrary.Read(workspace.Root, preset), config))
            throw new InvalidOperationException("A different preset with this identifier already exists.");
        var bundled = entries.Where(pair => BundledPluginFile(pair.Key)).Select(pair => pair.Value).ToArray();
        // Check immutable content before entering the package publication lock.
        // ReuseBlob refreshes the GC lease. Mutable targets are still checked
        // under the lock and published together with the plugin installation.
        var shared = new System.Collections.Concurrent.ConcurrentBag<string>();
        var options = new ParallelOptions { CancellationToken = ct, MaxDegreeOfParallelism = Math.Clamp(Environment.ProcessorCount, 2, 4) };
        await Parallel.ForEachAsync(entries.Keys, options, async (key, token) =>
        {
            var version = key.StartsWith(VersionBlocks.Area + "/", StringComparison.Ordinal);
            if (!version && !key.StartsWith(AgentContainer.Storage + "/", StringComparison.Ordinal)) return;
            var path = At(key.Split('/'));
            EnsureUnlinked(path, workspace.Root);
            if (!AgentContainer.ReuseBlob(path)) return;
            await AgentContainer.ValidateChunk(path, Path.GetFileName(path), token, version ? VersionBlocks.Size : 0);
            shared.Add(path);
        });
        Action? restoreStore = contents.LayerRoots.Count == 0 ? null : () =>
            new AgentContainer.LayerStore(port ?? throw new IOException("LayerFS archive support is unavailable."), preset)
                .Archive("restore", stagePath, preset, contents.LayerRoots, ct).GetAwaiter().GetResult();
        var changed = false;
        plugins.ImportPresetPlugins(preset, config, stagePath, bundled, pluginFiles =>
        {
            var knowledge = entries.Where(pair => KnowledgeFile(pair.Key.Split('/'), preset))
                .ToDictionary(pair => Path.GetFileNameWithoutExtension(pair.Key), pair => pair.Value, StringComparer.Ordinal);
            var files = entries.Where(pair => !BundledPluginFile(pair.Key) &&
                pair.Key != presetPath && !KnowledgeFile(pair.Key.Split('/'), preset) &&
                !PartsTemplateFile(pair.Key.Split('/'), preset) &&
                !pair.Key.StartsWith(ResearchAssets.Area + "/", StringComparison.Ordinal))
                .ToDictionary(pair => pair.Key.StartsWith(AgentContainer.LayerMigrationArea + "/", StringComparison.Ordinal)
                    ? ImportedMigrationPath(workspace.Root, pair.Key, pair.Value) : At(pair.Key.Split('/')),
                    pair => pair.Value, StringComparer.Ordinal);
            foreach (var (role, stagedTemplate) in stagedTemplates)
                files[PresetTemplateStore.Location(workspace.Root, preset, role)] = stagedTemplate;
            foreach (var path in shared)
            {
                ct.ThrowIfCancellationRequested();
                EnsureUnlinked(path, workspace.Root);
                if (File.Exists(path)) files.Remove(path);
            }
            // Portable archives carry JSON. Publish only closed, validated room
            // Libraries in the same rollback plan as sessions and version blocks.
            foreach (var room in contents.Rooms)
            {
                ct.ThrowIfCancellationRequested();
                var json = At("conversations", preset, room + ".json");
                var library = Path.ChangeExtension(json, ".library");
                EnsureUnlinked(json, workspace.Root);
                EnsureUnlinked(library, workspace.Root);
                var stagedRoom = files[json];
                files.Remove(json);
                var document = ReadObject(stagedRoom);
                if (RoomLibrary.Exists(json))
                {
                    // SQLite page layout is not a content identity. A rollback JSON
                    // must not shadow newer edits in a live Library either.
                    if (!JsonNode.DeepEquals(RoomLibrary.Read(json), document))
                        throw new InvalidOperationException("The archive conflicts with existing saved data.");
                    continue;
                }
                if (document["chat"] is JsonObject && document["blocks"] is not JsonArray)
                {
                    // Python records need their original bytes for the migration backup.
                    files.Add(json, stagedRoom);
                    continue;
                }
                RoomLibrary.Write(stagedRoom, document);
                files.Add(library, Path.ChangeExtension(stagedRoom, ".library"));
            }
            if (!exists)
            {
                var staged = Path.Combine(stagePath, WorkspaceIds.New() + ".library");
                PresetLibrary.Create(staged, config);
                files.Add(installedPreset, staged);
                if (legacy) files.Add(legacyPreset, entries[presetPath]);
            }
            foreach (var (target, file) in pluginFiles) files.Add(target, file);
            // These immutable records can be shared by different snapshots. Commit
            // them before making any newly restored reference visible.
            var research = new ResearchLibrary(workspace.Root, preset);
            var importedResearch = false;
            foreach (var hash in contents.ResearchBlobs)
                importedResearch |= research.Import(hash, entries[$"{ResearchAssets.Area}/{preset}/{hash}"], ct);
            changed = RestoreFiles(files, installedPreset, preset, ct,
                () => new PresetKnowledge(workspace.Root, preset, () => workspace.UpgradePlugins?.WakeLocalFlows(preset)).Import(knowledge, ct), contents.Retries, restoreStore) || importedResearch;
        }, ct);
        return changed;
    }

    private bool RestoreFiles(Dictionary<string, string> files, string presetFile, string preset, CancellationToken ct, Func<bool> commitKnowledge, RetryArchive? retries, Action? restoreStore)
    {
        var plan = new List<KeyValuePair<string, string>>();
        foreach (var pair in files.OrderBy(item => item.Key == presetFile))
        {
            ct.ThrowIfCancellationRequested();
            EnsureUnlinked(pair.Key, workspace.Root);
            if (File.Exists(pair.Key))
            {
                var wal = pair.Key + "-wal";
                var fileName = Path.GetFileName(pair.Key);
                if (PluginProjectSourceFile(Relative(pair.Key).Split('/')) ? !SameFile(pair.Key, pair.Value, ct) :
                    fileName == KnowledgeLibrary.FileName ? !KnowledgeLibrary.Matches(pair.Key, pair.Value, ct) :
                    fileName == RoomFacts.FileName ? !RoomFacts.LegacyMatches(pair.Key, pair.Value, ct) :
                    fileName == WorldLibrary.FileName ? !WorldLibrary.Matches(pair.Key, pair.Value, ct) :
                    fileName == ChatsLibrary.FileName ? !ChatsLibrary.Matches(pair.Key, pair.Value, ct) :
                    (pair.Key.EndsWith(".sqlite", StringComparison.Ordinal) &&
                    File.Exists(wal) && new FileInfo(wal).Length > 0) ||
                    !SameFile(pair.Key, pair.Value, ct))
                    throw new InvalidOperationException("The archive conflicts with existing saved data.");
            }
            else plan.Add(pair);
        }
        // The plugin signatures, preset identity, and all mutable target
        // conflicts have been validated before merging immutable Store roots.
        restoreStore?.Invoke();
        if (retries == null) return PublishFiles(plan, ct, commitKnowledge);
        var fresh = plan.Select(pair => Relative(pair.Key).Split('/'))
            .Where(parts => parts is ["conversations", _, _]).Select(parts => Stem(parts[2])).ToHashSet(StringComparer.Ordinal);
        using var owned = catalog == null ? new WorkspaceCatalog(workspace) : null;
        return PublishFiles(plan, ct, () => (catalog ?? owned!).ImportRetries(retries.Groups, fresh, commitKnowledge, ct,
            preset, retries.Lineage));
    }

    private static bool PublishFiles(List<KeyValuePair<string, string>> plan, CancellationToken ct, Func<bool>? commitKnowledge = null)
    {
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
            var imported = commitKnowledge?.Invoke() ?? false;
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
        if (parts is ["layerfs", var owner, "store.tar"]) return save && owner == preset;
        if (parts is [AgentContainer.LayerMigrationArea, var migrationOwner, var migration])
            return save && migrationOwner == preset && migration.EndsWith(".json", StringComparison.Ordinal) && WorkspaceIds.IsValid(Stem(migration));
        if (parts.Length == 2 && parts[0] == "presets") return parts[1] == preset + ".json";
        if (parts.Length == 2 && parts[0] == "plugins" && parts[1].EndsWith(".plugin", StringComparison.Ordinal)) return true;
        if (KnowledgeFile(parts, preset)) return true;
        if (PartsTemplateFile(parts, preset)) return true;
        if (!save) return parts is ["attachments", var avatar] && WorkspaceIds.IsValid(avatar);
        if (parts[0] is AgentContainer.Storage or ResearchAssets.Area)
            return parts.Length == 3 && parts[1] == preset && AgentContainer.IsHash(parts[2]);
        return parts[0] switch
        {
            "conversations" => parts.Length >= 3 && parts[1] == preset && RoomFile(parts),
            "preset_sessions" => PluginProjectFile(parts, preset) ||
                parts.Length == 3 && parts[1] == preset && parts[2] is "agent.sqlite" or "blocks.json" or "draft.json" or SearchCache.FileName,
            "versions" => VersionFile(parts),
            "attachments" => parts.Length == 2 && Id(parts[1]),
            "plugins" => WritableAssetFile(parts, preset) || PluginDatabase(parts),
            _ => false
        };
    }

    private static bool KnowledgeFile(string[] parts, string preset) => parts is
        ["preset_sessions", var owner, PresetKnowledge.Folder, var file] && owner == preset && PresetKnowledge.IsEntryFile(file);

    private static bool PluginProjectFile(string[] parts, string preset) =>
        parts.Length >= 5 && parts[0] == "preset_sessions" && parts[1] == preset &&
        parts[2] == PluginProjects.Folder && PluginProjects.IsProjectId(parts[3]) &&
        (parts.Length == 5 && parts[4] is PluginProjects.MetadataFile or "deployment.json" ||
         PluginProjectSourceFile(parts) && PluginPackage.SafePath(string.Join('/', parts[5..])));

    private static bool PluginProjectSourceFile(string[] parts) => parts.Length >= 6 &&
        parts[0] == "preset_sessions" && parts[2] == PluginProjects.Folder && parts[4] == "source";

    private static bool BundledPluginFile(string path) => path.StartsWith("plugins/", StringComparison.Ordinal) &&
        path.IndexOf('/', "plugins/".Length) < 0 && path.EndsWith(".plugin", StringComparison.Ordinal);

    private static bool PartsTemplateFile(string[] parts, string preset) => parts is
        ["preset_sessions", var owner, "templates", var file] && owner == preset &&
        file.EndsWith(".json", StringComparison.Ordinal) &&
        AgentTemplate.Roles.Contains(Stem(file), StringComparer.Ordinal);

    private static bool WritableAssetFile(string[] parts, string preset) => parts is
        ["plugins", PluginRuntime.WritableAssetArea, var storage, var owner, var id] && owner == preset &&
        Part(storage) && id.Length is > 0 and <= 48 && id.All(value => char.IsAsciiLetterLower(value) || char.IsAsciiDigit(value) || value is '-' or '_');

    private static bool RoomFile(string[] parts) =>
        parts.Length == 3 && parts[2].EndsWith(".json", StringComparison.Ordinal) && WorkspaceIds.IsValid(Stem(parts[2])) ||
        parts.Length == 4 && WorkspaceIds.IsValid(parts[2]) && parts[3] is KnowledgeLibrary.FileName or RoomFacts.FileName or SearchCache.FileName or WorldLibrary.FileName or ChatsLibrary.FileName ||
        parts.Length >= 5 && WorkspaceIds.IsValid(parts[2]) &&
        (parts.Length == 5 && parts[3] is "agents" or "fetch" && Sqlite(parts[4]) ||
         parts.Length == 5 && parts[3] == "migration" && parts[4] is "python-v1.json" or RoomFacts.LegacyFileName or WorldLibrary.LegacyFileName or ChatsLibrary.LegacyFileName ||
         parts.Length == 6 && parts[3] == "ensemble" && Id(parts[4]) && Sqlite(parts[5]));

    private static bool VersionFile(string[] parts) =>
        parts.Length == 3 && Id(parts[1]) && (parts[2] is "world.json" or "ensemble.json" or "preset.json" or "preset-templates.json" or "copilot.json" or "avatar.json" or "pause.json" or KnowledgeLibrary.FileName or RoomFacts.FileName or SearchCache.FileName or WorldLibrary.FileName or ChatsLibrary.FileName || Sqlite(parts[2]));

    private static bool PluginDatabase(string[] parts) =>
        parts.Length is 5 or 6 && Areas.Contains(parts[1]) && Sqlite(parts[^1]);

    // Both staging and export validate the path shape before checking ownership.
    private static bool ScopedFile(string[] parts, Contents contents, bool includePreset)
    {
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

    internal static async Task CopyEntry(Stream input, Stream output, long length, byte[] buffer, CancellationToken ct)
    {
        ArgumentOutOfRangeException.ThrowIfZero(buffer.Length);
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
        return left.Length == right.Length && SameContents(left, right, ct);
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
        return ParseRecord(stream);
    }
    private static JsonNode? ParseRecord(Stream stream)
    {
        try { return StrictJson.Parse(stream); }
        catch (JsonException error) { throw new InvalidDataException("Invalid workspace record.", error); }
    }
    private static JsonObject ReadObject(string file) =>
        ReadJson(file) as JsonObject ?? throw new InvalidDataException("Invalid workspace record.");

    internal sealed class Staging : IDisposable
    {
        private readonly string workspaceRoot;
        private readonly List<KeyValuePair<string, string>> pending = new();

        public Staging(string root)
        {
            workspaceRoot = root;
            Path = System.IO.Path.Combine(root, "trash", "archive-" + JsonValues.NewId());
            EnsureUnlinked(Path, root);
            Directory.CreateDirectory(Path);
        }
        public string Path { get; }

        public void Include(string file)
        {
            var destination = System.IO.Path.Combine(workspaceRoot, System.IO.Path.GetRelativePath(Path, file));
            EnsureUnlinked(destination, workspaceRoot);
            pending.Add(new(destination, file));
        }

        public void Publish(CancellationToken ct) => PublishFiles(pending, ct);
        public void Dispose() => Directory.Delete(Path, recursive: true);
    }

}
