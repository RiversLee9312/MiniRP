using System.IO.Compression;
using System.Text;
using System.Text.Json.Nodes;

namespace MiniRP.Core;

internal sealed partial class WorkspaceTransfer
{
    private async Task ExportWorkspace(string kind, string preset, string room, string output, CancellationToken ct)
    {
        using var stage = new Staging(workspace.Root);
        EnsureUnlinked(At("presets", preset + ".json"), workspace.Root);
        EnsureUnlinked(PresetLibrary.Location(workspace.Root, preset), workspace.Root);
        var config = PresetLibrary.Read(workspace.Root, preset);
        config["id"] = preset;
        var bundle = kind == "room" ? [] : plugins.PresetPlugins(preset, config, workspace.Root);
        var blocked = kind == "room" ? [] : plugins.PresetLegacyPlugins(preset, config, workspace.Root);
        var legacy = new JsonObject();
        foreach (var package in bundle.Where(plugin => plugin.PresetId.Length == 0))
            legacy[package.Id] = package.Signer;
        foreach (var (_, identity) in blocked.Where(item => item.Value.PresetId.Length == 0))
            legacy[identity.Id] = identity.Signer;
        config.Remove(PluginRuntime.LegacyOwners);
        if (legacy.Count > 0) config[PluginRuntime.LegacyOwners] = legacy;
        var contents = new Contents(preset);
        var sources = new ExportEntries(workspace.Root, stage.Path, contents, ct);
        var configPath = Path.Combine(stage.Path, "preset.json");
        File.WriteAllText(configPath, JsonValues.Serialize(config));
        sources.Add($"presets/{preset}.json", configPath);
        foreach (var package in bundle) sources.Add($"plugins/{package.Id}.plugin", package.ArchivePath);
        foreach (var (path, identity) in blocked) sources.Add($"plugins/{identity.Id}.plugin", path);
        // Keep the transfer format portable, but never export the rollback copy.
        foreach (var (id, record) in new PresetKnowledge(workspace.Root, preset).Records(ct))
        {
            var snapshot = Path.Combine(stage.Path, id + ".json");
            AtomicFile.Write(snapshot, JsonValues.Serialize(record));
            sources.Add($"preset_sessions/{preset}/{PresetKnowledge.Folder}/{id}.json", snapshot);
        }
        foreach (var role in AgentTemplate.Roles)
        {
            ct.ThrowIfCancellationRequested();
            if (!PresetTemplateStore.Exists(workspace.Root, preset, role)) continue;
            PresetTemplateStore.Ticket ticket;
            try { ticket = PresetTemplateStore.ReadForSnapshot(workspace.Root, preset, role); }
            catch (Exception error) when (PresetLibrary.IsUnreadable(error))
            {
                // A damaged unpublished template is retained locally and does
                // not prevent exporting the preset's runnable document.
                continue;
            }
            var snapshot = Path.Combine(stage.Path, "template-" + role + ".json");
            AtomicFile.Write(snapshot, JsonValues.Serialize(PresetTemplateStore.EncodeTicket(ticket.Working, ticket.Runnable)));
            sources.Add($"preset_sessions/{preset}/templates/{role}.json", snapshot);
        }

        if (kind is "save" or "room")
        {
            if (kind == "save")
            {
                using var owned = catalog == null ? new WorkspaceCatalog(workspace) : null;
                var index = catalog ?? owned!;
                var groups = index.ExportRetries(preset);
                var lineage = index.ExportRetryLineage(preset);
                if (groups.Count > 0 || lineage.Count > 0) contents.Retries = new(groups, lineage);
            }
            var parent = At("conversations", preset);
            var rooms = kind == "room" ? new[] { Path.Combine(parent, room + ".json") } : RoomLibrary.Files(parent);
            foreach (var path in rooms)
            {
                ct.ThrowIfCancellationRequested();
                var id = Stem(path);
                if (!WorkspaceIds.IsValid(id)) continue;
                var json = Path.ChangeExtension(path, ".json");
                var library = Path.ChangeExtension(path, ".library");
                EnsureUnlinked(library, workspace.Root);
                EnsureUnlinked(json, workspace.Root);
                var stored = File.Exists(library);
                var document = stored ? RoomLibrary.Read(library) : ReadObject(json);
                var roomJournal = Path.Combine(parent, id, RunTraceJournal.FileName);
                var replay = File.Exists(roomJournal);
                if (replay)
                {
                    EnsureUnlinked(roomJournal, workspace.Root);
                    new RunTraceJournal(roomJournal, workspace.Root).Restore(document);
                }
                if (stored || replay) sources.AddRecovered(json, document, collect: false);
                else sources.Add(Relative(json), json);
                // Room already collects references from the parsed document.
                contents.Room(id, document);
                foreach (var child in Files(Path.Combine(parent, id), "*", recursive: true))
                    if (RoomFile(Relative(child).Split('/'))) sources.Add(child);
            }
            if (kind == "save")
            {
                contents.ObserveRetries();
                contents.Retries?.Write(stage.Path, sources, ct);
                var presetJournal = At("preset_sessions", preset, RunTraceJournal.FileName);
                foreach (var path in Files(At("preset_sessions", preset), "*"))
                {
                    if (Path.GetFileName(path) == "blocks.json" && File.Exists(presetJournal) && ReadJson(path) is JsonArray blocks)
                    {
                        EnsureUnlinked(presetJournal, workspace.Root);
                        new RunTraceJournal(presetJournal, workspace.Root).Restore(blocks);
                        sources.AddRecovered(path, blocks);
                    }
                    else if (Path.GetFileName(path) is "agent.sqlite" or "blocks.json" or "draft.json") sources.Add(path);
                }
                foreach (var project in PluginProjects.List(workspace.Root, preset))
                {
                    ct.ThrowIfCancellationRequested();
                    var directory = PluginProjects.ProjectDirectory(workspace.Root, preset, project.Id);
                    var metadata = Path.Combine(directory, PluginProjects.MetadataFile);
                    sources.AddRecovered(metadata, PluginProjects.ArchiveMetadata(metadata, preset, project.Id), collect: false);
                    var deployment = Path.Combine(directory, "deployment.json");
                    if (File.Exists(deployment))
                        sources.AddRecovered(deployment, PluginProjects.ArchiveDeployment(deployment), collect: false);
                    var source = Path.Combine(directory, "source");
                    EnsureUnlinked(source, workspace.Root);
                    foreach (var path in Directory.Exists(source) ? Directory.EnumerateFiles(source, "*", ProjectSourceTree) : [])
                    {
                        var entry = Relative(path);
                        if (!PluginProjectFile(entry.Split('/'), preset))
                            throw new InvalidDataException("Invalid plugin project source path.");
                        EnsureUnlinked(path, workspace.Root);
                        sources.Add(entry, path);
                    }
                }
                var overlays = At("plugins", PluginRuntime.WritableAssetArea);
                if (Directory.Exists(overlays))
                    foreach (var package in Directory.EnumerateDirectories(overlays, "*", SafeFiles))
                        foreach (var path in Files(Path.Combine(package, preset), "*"))
                            if (WritableAssetFile(Relative(path).Split('/'), preset)) sources.Add(path);
                var presetCache = SearchCache.PresetLocation(workspace.Root, preset);
                if (File.Exists(presetCache)) sources.Add(presetCache);
            }
            var versions = contents.Versions.ToArray();
            var lastPercent = -1;
            for (var index = 0; index < versions.Length; index++)
            {
                var version = versions[index];
                var percent = index * 40 / versions.Length;
                if (percent != lastPercent) progress?.Invoke(lastPercent = percent);
                foreach (var path in Files(At("versions", version), "*")
                    .Select(path => path.EndsWith(VersionBlocks.Extension, StringComparison.Ordinal) ? path[..^VersionBlocks.Extension.Length] :
                        path.EndsWith(".gz", StringComparison.Ordinal) ? path[..^3] : path).Distinct())
                    if (VersionFile(Relative(path).Split('/'))) await sources.AddVersion(path);
            }
            foreach (var area in Areas)
            {
                var areaPath = At("plugins", area);
                if (!Directory.Exists(areaPath)) continue;
                foreach (var package in Directory.EnumerateDirectories(areaPath, "*", SafeFiles))
                    foreach (var path in Files(package, "*.sqlite", recursive: true))
                    {
                        var parts = Relative(path).Split('/');
                        if (PluginDatabase(parts) && parts.All(Part) && ScopedFile(parts, contents, kind == "save"))
                            sources.Add(path);
                    }
            }
            foreach (var hash in contents.ContainerChunks.Keys)
                sources.Add(AgentContainer.Blob(workspace.Root, preset, hash));
            var research = new ResearchLibrary(workspace.Root, preset);
            foreach (var hash in contents.ResearchBlobs)
            {
                var snapshot = Path.Combine(stage.Path, "research-" + hash);
                try { research.Copy(hash, snapshot, ct); }
                catch (FileNotFoundException error)
                {
                    if (!SearchCache.TryCopyHash(workspace.Root, preset, hash, snapshot, ct))
                        throw new FileNotFoundException(error.Message, error);
                }
                sources.Add($"{ResearchAssets.Area}/{preset}/{hash}", snapshot);
            }
        }
        foreach (var attachment in contents.Attachments.Concat(PresetAvatars.Attachments(config)).Distinct(StringComparer.Ordinal))
        {
            var path = At("attachments", attachment);
            if (File.Exists(path)) sources.Add(path);
            else if (contents.ChatImages.ContainsKey(attachment))
                throw new InvalidDataException("A chat avatar is missing from the workspace.");
            else if (attachment.StartsWith(AgentAssetStorage.FilePrefix, StringComparison.Ordinal))
                throw new InvalidDataException("A required agent-owned Asset is missing from the workspace.");
        }

        if (kind is "save" or "room") ExportMigrationMaps(workspace.Root, stage.Path, contents, kind == "save", sources);
        if (contents.LayerRoots.Count != 0)
        {
            if (port is null) throw new IOException("LayerFS archive support is unavailable.");
            var store = new AgentContainer.LayerStore(port, preset);
            await store.Archive("backup", stage.Path, preset, contents.LayerRoots, ct);
            await store.Archive("verify-backup", stage.Path, preset, contents.LayerRoots, ct);
            var path = $"layerfs/{preset}/store.tar";
            sources.Add(path, Path.Combine(stage.Path, "layerfs", preset, "store.tar"));
        }
        await WriteArchive(output, kind, preset, room, sources.Files, sources.Expanded, ct);
    }

    private async Task WriteArchive(string output, string kind, string preset, string room,
        Dictionary<string, string> sources, long expanded, CancellationToken ct)
    {
        await using var stream = new FileStream(output, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, useAsync: true);
        using var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true);
        var deltas = sources.Keys.Any(path => path.StartsWith("versions/", StringComparison.Ordinal));
        var header = JsonValues.Serialize(new JsonObject { ["version"] = deltas ? 2 : 1, ["kind"] = kind, ["preset"] = preset,
            ["preset_format"] = workspace.NeedsUpgrade(preset) ? 0 : 1, ["room"] = kind == "room" ? room : null });
        await using (var entry = zip.CreateEntry(Header).Open())
            await entry.WriteAsync(Encoding.UTF8.GetBytes(header), ct);
        long total = Encoding.UTF8.GetByteCount(header);
        var buffer = new byte[65536];
        var start = deltas ? 40 : 0;
        var lastPercent = -1;
        var completed = 0;
        foreach (var (entry, file) in sources.OrderBy(pair => pair.Key, StringComparer.Ordinal))
        {
            ct.ThrowIfCancellationRequested();
            var percent = start + (90 - start) * completed++ / sources.Count;
            if (percent != lastPercent) progress?.Invoke(lastPercent = percent);
            await using var input = File.OpenRead(file);
            var length = input.Length;
            if (!entry.StartsWith("versions/", StringComparison.Ordinal) && !entry.StartsWith(VersionBlocks.Area + "/", StringComparison.Ordinal))
                expanded = ExpandedSize(expanded, entry, length);
            RequireEntrySize(entry.Split('/'), kind, preset, length);
            total = ArchiveSize(total, length);
            await using var target = zip.CreateEntry(entry, entry.StartsWith(VersionBlocks.Area + "/", StringComparison.Ordinal) ||
                entry.StartsWith("attachments/", StringComparison.Ordinal) ||
                entry.StartsWith(AgentContainer.Storage + "/", StringComparison.Ordinal) ||
                entry.EndsWith(".plugin", StringComparison.Ordinal) ? CompressionLevel.NoCompression : CompressionLevel.Optimal).Open();
            await CopyEntry(input, target, length, buffer, ct);
        }
    }

    private sealed class ExportEntries(string root, string stagePath, Contents contents, CancellationToken ct)
    {
        public Dictionary<string, string> Files { get; } = new(StringComparer.OrdinalIgnoreCase);

        public void Add(string entry, string source)
        {
            RequireEntryCount(Files.Count + 2); // new entry plus archive.json
            if (!Files.TryAdd(entry, source)) throw new InvalidDataException("The archive contains duplicate paths.");
        }

        public void Add(string path)
        {
            ct.ThrowIfCancellationRequested();
            EnsureUnlinked(path, root);
            var relative = Path.GetRelativePath(root, path).Replace('\\', '/');
            if (path.EndsWith(".sqlite", StringComparison.Ordinal) ||
                Path.GetFileName(path) is KnowledgeLibrary.FileName or RoomFacts.FileName or SearchCache.FileName or WorldLibrary.FileName or ChatsLibrary.FileName)
            {
                var snapshot = Path.Combine(stagePath, JsonValues.NewId() + ".sqlite");
                using (var db = MemoryDb.ReadOnly(path)) db.Snapshot(snapshot);
                Add(relative, snapshot);
                if (Path.GetFileName(path) == KnowledgeLibrary.FileName)
                {
                    KnowledgeLibrary.ValidateFile(snapshot);
                    foreach (var (_, record) in KnowledgeLibrary.ReadRecordsFile(snapshot, ct)) contents.Collect(record);
                }
                else if (Path.GetFileName(path) == RoomFacts.FileName)
                    foreach (var (_, record) in RoomFacts.ReadLegacyFactsRecords(snapshot, ct)) contents.Collect(record);
                else if (Path.GetFileName(path) == SearchCache.FileName)
                {
                    SearchCache.ValidateFile(snapshot);
                    contents.AddResearch(SearchCache.Hashes(snapshot));
                }
                else if (Path.GetFileName(path) == WorldLibrary.FileName)
                {
                    WorldLibrary.ValidateFile(snapshot);
                    contents.Research(WorldLibrary.ReadStateFile(snapshot));
                }
                else if (Path.GetFileName(path) == ChatsLibrary.FileName)
                {
                    ChatsLibrary.ValidateFile(snapshot);
                    var parts = relative.Split('/');
                    var roomId = parts.Length == 4 && parts[0] == "conversations" &&
                        WorkspaceIds.IsValid(parts[2]) ? parts[2] : null;
                    contents.Chats(roomId, ChatsLibrary.LoadEnsembleFile(snapshot));
                }
                else if (!relative.StartsWith("plugins/", StringComparison.Ordinal))
                    ReadSessionReferences(snapshot, contents, ct);
            }
            else
            {
                Add(relative, path);
                if (path.EndsWith(".json", StringComparison.Ordinal))
                {
                    var json = ReadJson(path);
                    contents.Collect(json);
                }
            }
        }

        public void AddRecovered(string path, JsonNode document, bool collect = true)
        {
            EnsureUnlinked(path, root);
            var snapshot = Path.Combine(stagePath, JsonValues.NewId() + ".json");
            // The staged file is private until WriteArchive finishes. Avoid a
            // second UTF-16 transcript and the UTF-8 round trip for large rooms.
            using (var stream = File.Create(snapshot))
            using (var writer = new System.Text.Json.Utf8JsonWriter(stream, new() { Encoder = JsonValues.Options.Encoder }))
                document.WriteTo(writer, JsonValues.Options);
            Add(Path.GetRelativePath(root, path).Replace('\\', '/'), snapshot);
            if (collect) contents.Collect(document);
        }

        private readonly SnapshotReferences references = new(stagePath, contents, ct);
        internal long Expanded { get; private set; }

        public async Task AddVersion(string path)
        {
            ct.ThrowIfCancellationRequested();
            var relative = Path.GetRelativePath(root, path).Replace('\\', '/');
            var manifest = path + VersionBlocks.Extension;
            if (!File.Exists(manifest))
            {
                EnsureUnlinked(File.Exists(path) ? path : path + ".gz", root);
                using var input = ConversationStorage.Open(path);
                var staged = Path.Combine(stagePath, relative);
                await VersionBlocks.SaveAsync(staged, input, ct);
                manifest = staged + VersionBlocks.Extension;
            }
            else EnsureUnlinked(manifest, root);
            var layout = VersionBlocks.Read(manifest);
            Expanded = ExpandedSize(Expanded, path, layout.Length);
            var storage = VersionBlocks.Root(manifest);
            Add(relative, manifest);
            foreach (var hash in layout.Hashes)
            {
                var entry = VersionBlocks.Area + "/" + hash;
                if (Files.ContainsKey(entry)) continue;
                var blob = VersionBlocks.Blob(storage, hash);
                EnsureUnlinked(blob, storage);
                Add(entry, blob);
            }
            await references.Scan(path, storage, layout);
        }
    }
}
