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
        var legacy = new JsonObject();
        foreach (var package in bundle.Where(plugin => plugin.PresetId.Length == 0))
            legacy[package.Id] = package.Signer;
        config.Remove(PluginRuntime.LegacyOwners);
        if (legacy.Count > 0) config[PluginRuntime.LegacyOwners] = legacy;
        var contents = new Contents(preset);
        var sources = new ExportEntries(workspace.Root, stage.Path, contents, ct);
        var configPath = Path.Combine(stage.Path, "preset.json");
        File.WriteAllText(configPath, JsonValues.Serialize(config));
        sources.Add($"presets/{preset}.json", configPath);
        foreach (var package in bundle) sources.Add($"plugins/{package.Id}.plugin", package.ArchivePath);
        // Keep the transfer format portable, but never export the rollback copy.
        foreach (var (id, record) in new PresetKnowledge(workspace.Root, preset).Records(ct))
        {
            var snapshot = Path.Combine(stage.Path, id + ".json");
            AtomicFile.Write(snapshot, JsonValues.Serialize(record));
            sources.Add($"preset_sessions/{preset}/{PresetKnowledge.Folder}/{id}.json", snapshot);
        }

        if (kind is "save" or "room")
        {
            var parent = At("conversations", preset);
            var rooms = kind == "room" ? new[] { Path.Combine(parent, room + ".json") } : Files(parent, "*.json");
            foreach (var path in rooms)
            {
                ct.ThrowIfCancellationRequested();
                var id = Stem(path);
                if (!WorkspaceIds.IsValid(id)) continue;
                var document = ReadObject(path);
                var roomJournal = Path.Combine(parent, id, RunTraceJournal.FileName);
                if (File.Exists(roomJournal))
                {
                    EnsureUnlinked(roomJournal, workspace.Root);
                    new RunTraceJournal(roomJournal, workspace.Root).Restore(document);
                    sources.AddRecovered(path, document);
                }
                else sources.Add(path);
                contents.Room(id, document);
                foreach (var child in Files(Path.Combine(parent, id), "*", recursive: true))
                    if (RoomFile(Relative(child).Split('/'))) sources.Add(child);
            }
            if (kind == "save")
            {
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
                var overlays = At("plugins", PluginRuntime.WritableAssetArea);
                if (Directory.Exists(overlays))
                    foreach (var package in Directory.EnumerateDirectories(overlays, "*", SafeFiles))
                        foreach (var path in Files(Path.Combine(package, preset), "*"))
                            if (WritableAssetFile(Relative(path).Split('/'), preset)) sources.Add(path);
            }
            foreach (var version in contents.Versions.ToArray())
                foreach (var path in Files(At("versions", version), "*"))
                    if (VersionFile(Relative(path).Split('/'))) sources.Add(path);
                    else if (path.EndsWith(".gz", StringComparison.Ordinal) &&
                             VersionFile(Relative(path[..^3]).Split('/')) && !File.Exists(path[..^3])) sources.AddCompressed(path[..^3]);
            foreach (var area in Areas)
            {
                var areaPath = At("plugins", area);
                if (!Directory.Exists(areaPath)) continue;
                foreach (var package in Directory.EnumerateDirectories(areaPath, "*", SafeFiles))
                    foreach (var path in Files(package, "*.sqlite", recursive: true))
                        if (ScopedFile(Relative(path).Split('/'), contents, kind == "save")) sources.Add(path);
            }
            foreach (var hash in contents.ContainerChunks.Keys)
                sources.Add(AgentContainer.Blob(workspace.Root, preset, hash));
            var research = new ResearchLibrary(workspace.Root, preset);
            foreach (var hash in contents.ResearchBlobs)
            {
                var snapshot = Path.Combine(stage.Path, "research-" + hash);
                research.Copy(hash, snapshot, ct);
                sources.Add($"{ResearchAssets.Area}/{preset}/{hash}", snapshot);
            }
        }
        foreach (var attachment in contents.Attachments.Concat(PresetAvatars.Attachments(config)).Distinct(StringComparer.Ordinal))
        {
            var path = At("attachments", attachment);
            if (File.Exists(path)) sources.Add(path);
        }

        await WriteArchive(output, kind, preset, room, sources.Files, ct);
    }

    private static async Task WriteArchive(string output, string kind, string preset, string room,
        Dictionary<string, string> sources, CancellationToken ct)
    {
        await using var stream = new FileStream(output, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, useAsync: true);
        using var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true);
        var header = JsonValues.Serialize(new JsonObject { ["version"] = 1, ["kind"] = kind, ["preset"] = preset,
            ["room"] = kind == "room" ? room : null });
        await using (var entry = zip.CreateEntry(Header).Open())
            await entry.WriteAsync(Encoding.UTF8.GetBytes(header), ct);
        long total = 0;
        if (sources.Count >= MaxEntries) throw new InvalidDataException("The workspace has too many archive items.");
        var buffer = new byte[65536];
        foreach (var (entry, file) in sources)
        {
            ct.ThrowIfCancellationRequested();
            await using var input = file.EndsWith(".gz", StringComparison.Ordinal) ? ConversationStorage.Open(file[..^3]) : File.OpenRead(file);
            await using var target = zip.CreateEntry(entry, entry.StartsWith("attachments/", StringComparison.Ordinal) ||
                entry.StartsWith(AgentContainer.Storage + "/", StringComparison.Ordinal) ||
                entry.EndsWith(".plugin", StringComparison.Ordinal) ? CompressionLevel.NoCompression : CompressionLevel.Optimal).Open();
            for (int count; (count = await input.ReadAsync(buffer, ct)) > 0;)
            {
                total += count;
                if (total > MaxBytes) throw new InvalidDataException("The workspace archive is too large.");
                await target.WriteAsync(buffer.AsMemory(0, count), ct);
            }
        }
    }

    private sealed class ExportEntries(string root, string stagePath, Contents contents, CancellationToken ct)
    {
        public Dictionary<string, string> Files { get; } = new(StringComparer.Ordinal);

        public void Add(string entry, string source) => Files.Add(entry, source);

        public void Add(string path)
        {
            ct.ThrowIfCancellationRequested();
            EnsureUnlinked(path, root);
            var relative = Path.GetRelativePath(root, path).Replace('\\', '/');
            if (path.EndsWith(".sqlite", StringComparison.Ordinal))
            {
                var snapshot = Path.Combine(stagePath, JsonValues.NewId() + ".sqlite");
                using (var db = MemoryDb.ReadOnly(path)) db.Snapshot(snapshot);
                Files.Add(relative, snapshot);
                if (!relative.StartsWith("plugins/", StringComparison.Ordinal))
                    ReadSessionReferences(snapshot, contents, ct);
            }
            else
            {
                Files.Add(relative, path);
                if (path.EndsWith(".json", StringComparison.Ordinal))
                {
                    var json = ReadJson(path);
                    contents.Collect(json);
                    if (relative.StartsWith("versions/", StringComparison.Ordinal) && Path.GetFileName(path) == "world.json")
                        contents.Research(json);
                }
            }
        }

        public void AddRecovered(string path, JsonNode document)
        {
            EnsureUnlinked(path, root);
            var snapshot = Path.Combine(stagePath, JsonValues.NewId() + ".json");
            AtomicFile.Write(snapshot, JsonValues.Serialize(document));
            Files.Add(Path.GetRelativePath(root, path).Replace('\\', '/'), snapshot);
            contents.Collect(document);
        }

        public void AddCompressed(string path)
        {
            ct.ThrowIfCancellationRequested();
            EnsureUnlinked(path + ".gz", root);
            Files.Add(Path.GetRelativePath(root, path).Replace('\\', '/'), path + ".gz");
            using var input = ConversationStorage.Open(path);
            if (path.EndsWith(".json", StringComparison.Ordinal))
            {
                var world = JsonNode.Parse(input);
                contents.Collect(world);
                if (Path.GetFileName(path) == "world.json") contents.Research(world);
                return;
            }
            var snapshot = Path.Combine(stagePath, JsonValues.NewId() + ".sqlite");
            try
            {
                using (var output = File.Create(snapshot)) input.CopyTo(output);
                ReadSessionReferences(snapshot, contents, ct);
            }
            finally { File.Delete(snapshot); }
        }
    }
}
