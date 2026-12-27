using System.Text.Json;
using System.Text.Json.Nodes;

namespace MiniRP.Core;

internal sealed record PluginProjectInfo(string Id, string Name, bool Legacy, string PresetId, string PackageName,
    string Signer, bool HasDeployment);

// Host-owned index of plugin projects for one preset. Draft files still live in
// PluginProjectAssets containers and the preset session Library; this only records
// project ownership and upgrades legacy plugin_agents drafts into copies.
internal static class PluginProjects
{
    internal const string Folder = "plugin_projects";
    internal const string MetadataFile = "project.json";
    internal const string SelectedKey = "_context/plugin-project/selected";
    private const int FormatVersion = 1;
    private const int MaxFiles = 1024;
    private const long MaxMetadataBytes = 64 * 1024;
    private const long MaxManifestBytes = 2 * 1024 * 1024;
    private const string RegisterPrefix = ".register-";
    private const string RecoveryFolder = ".recovery";
    private static readonly object MigrationGate = new();

    internal static bool IsProjectId(string id) => WorkspaceIds.IsValid(id) ||
        id.Length == 12 && id.All(value => value is >= '0' and <= '9' or >= 'a' and <= 'f');

    internal static string ProjectDirectory(string root, string preset, string id)
    {
        WorkspaceIds.Require(preset);
        if (!IsProjectId(id)) throw new ArgumentException("Invalid plugin project identifier.", nameof(id));
        return Path.Combine(SessionFiles.PresetDirectory(root, preset), Folder, id);
    }

    internal static string ProjectRoot(string root, string preset)
    {
        WorkspaceIds.Require(preset);
        return Path.Combine(SessionFiles.PresetDirectory(root, preset), Folder);
    }

    internal static void EnsureLegacyRegistered(string root, string preset)
    {
        if (!WorkspaceIds.IsValid(preset)) return;
        var legacyRoot = SessionFiles.PluginDirectory(root, preset);
        lock (MigrationGate)
        {
            var projects = ProjectRoot(root, preset);
            var stored = StoredManifests(root, preset);
            if (!Directory.Exists(legacyRoot) && stored.Count == 0) return;
            try
            {
                Directory.CreateDirectory(projects);
                CleanupStaging(projects);
            }
            catch (Exception error) when (IsFileError(error)) { return; }
            var legacyProjects = Directory.Exists(legacyRoot) ? Directory.EnumerateDirectories(legacyRoot) : [];
            foreach (var legacy in legacyProjects.Order(StringComparer.Ordinal))
            {
                var id = Path.GetFileName(legacy);
                if (!IsProjectId(id)) continue;
                try
                {
                    if (!LooksLikeLegacyProject(legacy)) continue;
                    RegisterLegacy(root, preset, id, legacy, projects, stored.GetValueOrDefault(id));
                }
                catch (Exception error) when (IsFileError(error) || error is JsonException or ArgumentException or InvalidOperationException) { }
            }
            foreach (var (id, file) in stored)
            {
                if (Directory.Exists(ProjectDirectory(root, preset, id)) ||
                    ReadStoredManifest(root, preset, id, file) is not { } manifest) continue;
                try { RegisterLegacy(root, preset, id, null, projects, file, manifest); }
                catch (Exception error) when (IsFileError(error) || error is JsonException or ArgumentException) { }
            }
        }
    }

    internal static void EnsureAllLegacyRegistered(string root)
    {
        try
        {
            var sessions = Path.Combine(root, "preset_sessions");
            if (!Directory.Exists(sessions)) return;
            foreach (var directory in Directory.EnumerateDirectories(sessions).Order(StringComparer.Ordinal))
            {
                var preset = Path.GetFileName(directory);
                if (WorkspaceIds.IsValid(preset)) EnsureLegacyRegistered(root, preset);
            }
        }
        catch (Exception error) when (IsFileError(error)) { }
    }

    internal static PluginProjectInfo[] List(string root, string preset)
    {
        EnsureLegacyRegistered(root, preset);
        var projects = ProjectRoot(root, preset);
        if (!Directory.Exists(projects)) return [];
        var result = new List<PluginProjectInfo>();
        foreach (var directory in Directory.EnumerateDirectories(projects).Order(StringComparer.Ordinal))
        {
            var id = Path.GetFileName(directory);
            if (!IsProjectId(id) || TryRead(root, preset, id, out var info) is false) continue;
            result.Add(info);
        }
        return result.ToArray();
    }

    internal static PluginProjectInfo? Read(string root, string preset, string id)
    {
        var canonical = id.StartsWith("draft-", StringComparison.Ordinal) && IsProjectId(id[6..]) ? id[6..] : id;
        return TryRead(root, preset, canonical, out var info) ? info : null;
    }

    internal static string Create(string root, string preset, string? name)
    {
        var projects = ProjectRoot(root, preset);
        Directory.CreateDirectory(projects);
        var id = WorkspaceIds.New();
        var value = string.IsNullOrWhiteSpace(name) ? "Plugin project" : name.Trim();
        if (value.Length is 0 or > 120 || value.Any(char.IsControl))
            throw new ArgumentException("Provide a short plugin project name without control characters.");
        var temporary = Path.Combine(projects, RegisterPrefix + "new-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temporary);
        try
        {
            var metadata = new JsonObject
            {
                ["format"] = FormatVersion, ["id"] = id, ["preset"] = preset, ["name"] = value,
                ["legacy"] = false, ["packageName"] = PluginDevelopmentProject.DraftPackageName(id),
                ["createdAt"] = DateTimeOffset.UtcNow.ToString("O")
            };
            AtomicFile.Write(Path.Combine(temporary, MetadataFile), JsonValues.Serialize(metadata));
            VerifyMetadata(Path.Combine(temporary, MetadataFile), preset, id);
            Directory.Move(temporary, ProjectDirectory(root, preset, id));
            return id;
        }
        catch
        {
            TryDelete(temporary);
            throw;
        }
    }

    internal static void Select(string root, string preset, MemoryDb database, string id)
    {
        if (Read(root, preset, id) is not { } info)
            throw new ArgumentException("There is no plugin project with that ID in this preset.");
        database.WriteInternal((SelectedKey, info.Id));
    }

    internal static string? StoredSelection(MemoryDb database) =>
        database.Get(SelectedKey) is { Length: > 0 } value ? value : null;

    internal static string? Selected(string root, string preset, MemoryDb database)
    {
        var id = StoredSelection(database);
        if (id is null || !IsProjectId(id)) return null;
        return Read(root, preset, id) is null ? null : id;
    }

    internal static JsonObject Describe(string root, string preset, PluginProjectInfo info, bool selected) => new()
    {
        ["id"] = info.Id, ["name"] = info.Name, ["legacy"] = info.Legacy, ["packageName"] = info.PackageName,
        ["signer"] = info.Signer, ["deployment"] = info.HasDeployment,
        ["hasDeployment"] = info.HasDeployment, ["selected"] = selected,
        ["container"] = SkillUrlValue.Write("minirp://containers/" + (WorkspaceIds.IsValid(info.Id) ? info.Id :
            WorkspaceIds.Named($"container/plugin-draft/{preset}/{info.Id}")), "container")
    };

    private static void RegisterLegacy(string root, string preset, string id, string? legacy, string projects,
        string? file, JsonObject? manifest = null)
    {
        var target = ProjectDirectory(root, preset, id);
        if (Directory.Exists(target))
        {
            if (TryRead(root, preset, id, out _)) return;
            var recovery = Path.Combine(projects, RecoveryFolder);
            Directory.CreateDirectory(recovery);
            Directory.Move(target, Path.Combine(recovery, id + "-" + Guid.NewGuid().ToString("N")));
        }
        else if (File.Exists(target)) throw new InvalidDataException("A file occupies the plugin project path.");

        var temporary = Path.Combine(projects, RegisterPrefix + id + "-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temporary);
        try
        {
            manifest ??= ReadStoredManifest(root, preset, id, file);
            var worker = legacy is null ? null : ReadJson(Path.Combine(legacy, "worker.json"));
            var name = CleanName(worker?.GetString("name") ?? manifest?.GetString("name"), id);
            var deploymentPath = legacy is null ? null : Path.Combine(legacy, "deployment.json");
            var signerPath = legacy is null ? null : Path.Combine(legacy, "signer.json");
            string signer = "";
            if (deploymentPath is not null && File.Exists(deploymentPath))
            {
                RequireRegularFile(deploymentPath);
                File.Copy(deploymentPath, Path.Combine(temporary, "deployment.json"), overwrite: false);
                signer = ReadJson(Path.Combine(temporary, "deployment.json"))?.GetString("signer") ?? "";
            }
            if (signerPath is not null && File.Exists(signerPath))
            {
                RequireRegularFile(signerPath);
                File.Copy(signerPath, Path.Combine(temporary, "signer.json"), overwrite: false);
            }
            var source = legacy is null ? null : Path.Combine(legacy, "source");
            var copiedSource = Path.Combine(temporary, "source");
            if (source is not null && Directory.Exists(source))
            {
                RequireDirectory(source);
                CopyTree(source, copiedSource);
            }
            else if (manifest is null)
            {
                WriteRepairStarter(copiedSource, id, preset, name);
            }
            var packageName = manifest?.GetString("packageName") ??
                ReadPackageName(copiedSource) ?? PluginDevelopmentProject.DraftPackageName(id, legacy: true);
            var metadata = new JsonObject
            {
                ["format"] = FormatVersion, ["id"] = id, ["preset"] = preset, ["name"] = name,
                ["legacy"] = true, ["packageName"] = packageName,
                ["createdAt"] = legacy is null ? "" : DateTimeOffset.UtcNow.ToString("O")
            };
            if (signer.Length > 0) metadata["signer"] = signer;
            AtomicFile.Write(Path.Combine(temporary, MetadataFile), JsonValues.Serialize(metadata));
            VerifyMetadata(Path.Combine(temporary, MetadataFile), preset, id);
            if (legacy is not null) VerifyCopiedFiles(legacy, temporary);
            Directory.Move(temporary, target);
        }
        catch
        {
            TryDelete(temporary);
            throw;
        }
    }

    private static Dictionary<string, string> StoredManifests(string root, string preset)
    {
        var database = SessionFiles.PresetDatabase(SessionFiles.PresetDirectory(root, preset));
        if (!File.Exists(database)) return [];
        try
        {
            using var db = MemoryDb.ReadOnly(database);
            return PluginProjectAssets.StoredManifests(db).ToDictionary(entry => entry.Id, entry => entry.ManifestFile, StringComparer.Ordinal);
        }
        catch (Exception error) when (IsFileError(error) || error is InvalidOperationException or ArgumentException)
        {
            return [];
        }
    }

    private static JsonObject? ReadStoredManifest(string root, string preset, string id, string? file)
    {
        if (file is null) return null;
        try
        {
            var path = Path.Combine(root, "attachments", file);
            if (!File.Exists(path)) return null;
            RequireRegularFile(path);
            var info = new FileInfo(path);
            if (info.Length is <= 0 or > MaxManifestBytes) return null;
            var bytes = File.ReadAllBytes(path);
            var manifest = bytes.AsSpan().StartsWith("SQLite format 3\0"u8)
                ? LibraryDb.ReadDocument("manifest", bytes)
                : StrictJson.Parse(bytes) as JsonObject;
            var package = manifest.GetString("packageName");
            return manifest.GetString("id") == "draft-" + id && manifest.GetString("presetId") == preset &&
                (package == PluginDevelopmentProject.DraftPackageName(id) ||
                 package == PluginDevelopmentProject.DraftPackageName(id, legacy: true)) ? manifest : null;
        }
        catch (Exception error) when (IsFileError(error) || error is JsonException or InvalidOperationException or ArgumentException)
        {
            return null;
        }
    }

    private static void VerifyCopiedFiles(string legacy, string temporary)
    {
        foreach (var name in new[] { "deployment.json", "signer.json" })
        {
            var source = Path.Combine(legacy, name);
            if (!File.Exists(source)) continue;
            if (!SameFile(source, Path.Combine(temporary, name)))
                throw new IOException("The plugin project metadata copy did not verify.");
        }
        var sourceTree = Path.Combine(legacy, "source");
        if (!Directory.Exists(sourceTree)) return;
        foreach (var source in Directory.EnumerateFiles(sourceTree, "*", new EnumerationOptions
                 { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint }))
        {
            var relative = Path.GetRelativePath(sourceTree, source);
            if (!SameFile(source, Path.Combine(temporary, "source", relative)))
                throw new IOException("A copied plugin project file did not verify.");
        }
    }

    private static bool LooksLikeLegacyProject(string directory)
    {
        foreach (var name in new[] { "deployment.json", "signer.json", "source", "draft.library" })
            if (File.Exists(Path.Combine(directory, name)) || Directory.Exists(Path.Combine(directory, name))) return true;
        var worker = ReadJson(Path.Combine(directory, "worker.json"));
        return worker is not null && (worker.GetString("role") is "plugin" or "PluginAgent" ||
            worker.GetString("template_role") is "plugin" or "PluginAgent");
    }

    private static bool TryRead(string root, string preset, string id, out PluginProjectInfo info)
    {
        info = null!;
        if (!IsProjectId(id)) return false;
        var directory = ProjectDirectory(root, preset, id);
        if (!Directory.Exists(directory)) return false;
        try
        {
            var metadata = VerifyMetadata(Path.Combine(directory, MetadataFile), preset, id);
            if (metadata is null) return false;
            var name = metadata.GetString("name");
            if (name.Length is 0 or > 120 || name.Any(char.IsControl)) return false;
            var deployment = Path.Combine(directory, "deployment.json");
            string signer;
            try { signer = ReadJson(deployment)?.GetString("signer") ?? metadata.GetString("signer"); }
            catch (Exception error) when (IsFileError(error) || error is JsonException) { signer = ""; }
            info = new(id, name, metadata.GetBoolean("legacy"), preset, metadata.GetString("packageName"),
                signer, File.Exists(deployment));
            return true;
        }
        catch (Exception error) when (IsFileError(error) || error is JsonException or ArgumentException)
        {
            return false;
        }
    }

    private static JsonObject? VerifyMetadata(string path, string preset, string id)
    {
        if (!File.Exists(path)) return null;
        RequireRegularFile(path);
        var length = new FileInfo(path).Length;
        if (length is <= 0 or > MaxMetadataBytes) throw new InvalidDataException("Invalid plugin project metadata size.");
        var document = StrictJson.Parse(File.ReadAllText(path)) as JsonObject
            ?? throw new InvalidDataException("Expected a plugin project metadata object.");
        if (document.GetInt32("format") != FormatVersion || document.GetString("preset") != preset ||
            document.GetString("id") != id || document["name"] is not JsonValue nameValue ||
            !nameValue.TryGetValue<string>(out var name) || string.IsNullOrWhiteSpace(name))
            throw new InvalidDataException("The plugin project metadata does not belong to this preset.");
        return document;
    }

    internal static JsonObject ArchiveMetadata(string path, string preset, string id)
    {
        var metadata = VerifyMetadata(path, preset, id)
            ?? throw new InvalidDataException("The archive is missing plugin project metadata.");
        var name = metadata.GetString("name");
        var package = metadata.GetString("packageName");
        if (name.Length > 120 || name.Any(char.IsControl))
            throw new InvalidDataException("Invalid plugin project display name.");
        if (package != PluginDevelopmentProject.DraftPackageName(id) &&
            package != PluginDevelopmentProject.DraftPackageName(id, legacy: true))
            package = PluginDevelopmentProject.DraftPackageName(id, metadata.GetBoolean("legacy"));
        var portable = new JsonObject
        {
            ["format"] = FormatVersion, ["id"] = id, ["preset"] = preset, ["name"] = name,
            ["legacy"] = metadata.GetBoolean("legacy"), ["packageName"] = package,
            ["createdAt"] = metadata.GetString("createdAt")
        };
        if (metadata.GetString("signer") is { Length: > 0 } signer)
            portable["signer"] = RequireFingerprint(signer);
        return portable;
    }

    internal static JsonObject ArchiveDeployment(string path)
    {
        RequireRegularFile(path);
        if (new FileInfo(path).Length > MaxMetadataBytes)
            throw new InvalidDataException("Invalid plugin deployment metadata size.");
        var deployment = ReadJson(path);
        return new() { ["signer"] = RequireFingerprint(deployment.GetString("signer")) };
    }

    private static string RequireFingerprint(string fingerprint) =>
        fingerprint.Length == 64 && fingerprint.All(char.IsAsciiHexDigit) ? fingerprint :
            throw new InvalidDataException("Invalid plugin project signing fingerprint.");

    private static string? ReadPackageName(string source)
    {
        var manifestJson = Path.Combine(source, "manifest.json");
        if (File.Exists(manifestJson))
        {
            RequireRegularFile(manifestJson);
            if (new FileInfo(manifestJson).Length <= MaxManifestBytes)
                try { return ReadJson(manifestJson).GetString("packageName") is { Length: > 0 } value ? value : null; }
                catch (JsonException) { }
        }
        var manifestLibrary = Path.Combine(source, PluginPackage.ManifestFile);
        if (File.Exists(manifestLibrary))
        {
            RequireRegularFile(manifestLibrary);
            if (new FileInfo(manifestLibrary).Length <= MaxManifestBytes)
                try
                {
                    var bytes = File.ReadAllBytes(manifestLibrary);
                    if (LibraryDb.ReadDocument("manifest", bytes).GetString("packageName") is { Length: > 0 } value) return value;
                }
                catch (Exception error) when (error is InvalidDataException or JsonException or ArgumentException or InvalidOperationException) { }
        }
        return null;
    }

    private static void WriteRepairStarter(string source, string id, string preset, string name)
    {
        Directory.CreateDirectory(source);
        var manifest = new JsonObject
        {
            ["id"] = "draft-" + id, ["packageName"] = PluginDevelopmentProject.DraftPackageName(id, legacy: true),
            ["presetId"] = preset, ["name"] = name, ["apiVersion"] = 2, ["entry"] = "index.js",
            ["actions"] = new JsonObject { ["handlers"] = new JsonObject() }
        };
        AtomicFile.Write(Path.Combine(source, "manifest.json"), JsonValues.Serialize(manifest));
        File.WriteAllText(Path.Combine(source, "index.js"), "globalThis.handlers = {};\n");
    }

    private static void CopyTree(string source, string destination)
    {
        Directory.CreateDirectory(destination);
        var count = 0;
        var pending = new Stack<(string Source, string Destination)>();
        pending.Push((source, destination));
        while (pending.TryPop(out var current))
        {
            foreach (var entry in Directory.EnumerateFileSystemEntries(current.Source, "*", new EnumerationOptions
                     { RecurseSubdirectories = false, AttributesToSkip = 0 }))
            {
                if (++count > MaxFiles) throw new InvalidDataException("A legacy plugin project has too many files.");
                var attributes = File.GetAttributes(entry);
                if ((attributes & FileAttributes.ReparsePoint) != 0)
                    throw new InvalidDataException("Links are unavailable in plugin projects.");
                var relative = Path.GetRelativePath(source, entry).Replace('\\', '/');
                if (!PluginPackage.SafePath(relative) || relative.Split('/').Any(part => part is "." or ".."))
                    throw new InvalidDataException("The plugin project contains an unsafe path.");
                var target = Path.Combine(current.Destination, Path.GetFileName(entry));
                if ((attributes & FileAttributes.Directory) != 0)
                {
                    Directory.CreateDirectory(target);
                    pending.Push((entry, target));
                }
                else File.Copy(entry, target, overwrite: false);
            }
        }
    }

    private static void RequireDirectory(string path)
    {
        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            throw new InvalidDataException("Links are unavailable in plugin projects.");
    }

    private static void RequireRegularFile(string path)
    {
        var attributes = File.GetAttributes(path);
        if ((attributes & (FileAttributes.ReparsePoint | FileAttributes.Directory)) != 0)
            throw new InvalidDataException("The plugin project contains an unsupported file.");
    }

    private static JsonObject? ReadJson(string path)
    {
        if (!File.Exists(path)) return null;
        try { return StrictJson.Parse(File.ReadAllText(path)) as JsonObject; }
        catch (JsonException) { return null; }
    }

    private static string CleanName(string? value, string fallback)
    {
        var name = value?.Trim() ?? "";
        if (name.Length is 0 or > 120 || name.Any(char.IsControl)) return fallback;
        return name;
    }

    private static void CleanupStaging(string projects)
    {
        foreach (var path in Directory.EnumerateFileSystemEntries(projects, RegisterPrefix + "*", new EnumerationOptions
                 { RecurseSubdirectories = false, AttributesToSkip = FileAttributes.ReparsePoint }))
        {
            if (Directory.Exists(path)) Directory.Delete(path, recursive: true);
            else File.Delete(path);
        }
    }

    private static bool SameFile(string left, string right)
    {
        if (!File.Exists(left) || !File.Exists(right)) return false;
        using var first = File.OpenRead(left);
        using var second = File.OpenRead(right);
        if (first.Length != second.Length) return false;
        var leftBuffer = new byte[65536];
        var rightBuffer = new byte[65536];
        while (true)
        {
            var readLeft = first.ReadAtLeast(leftBuffer, leftBuffer.Length, throwOnEndOfStream: false);
            var readRight = second.ReadAtLeast(rightBuffer, rightBuffer.Length, throwOnEndOfStream: false);
            if (readLeft != readRight || !leftBuffer.AsSpan(0, readLeft).SequenceEqual(rightBuffer.AsSpan(0, readRight)))
                return false;
            if (readLeft == 0) return true;
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (Directory.Exists(path)) Directory.Delete(path, recursive: true);
            else if (File.Exists(path)) File.Delete(path);
        }
        catch (Exception error) when (IsFileError(error)) { }
    }

    private static bool IsFileError(Exception error) =>
        error is IOException or UnauthorizedAccessException or InvalidDataException or NotSupportedException;
}
