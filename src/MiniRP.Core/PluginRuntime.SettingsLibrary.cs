using System.Text.Json;
using System.Text.Json.Nodes;

namespace MiniRP.Core;

internal sealed partial class PluginRuntime
{
    private bool HasSettingsLibraryFile(PluginPackage package)
    {
        lock (PackageGate)
        {
            var owner = package.StorageKey;
            try
            {
                _ = storage.Get(owner, storage.Container(owner), PluginSettingsLibrary.FileName,
                    directory: false, create: false);
                return true;
            }
            catch (Exception error) when (error is FileNotFoundException or IOException) { return false; }
        }
    }

    private string StorageContainer(StorageSession session, Invocation invocation, JsonObject environment, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var package = invocation.Package;
        var preset = environment.GetString("preset");
        lock (PackageGate) RequireScope(package, preset);
        if (!PluginSettingsLibrary.UserSettings(package).Any() && !HasSettingsLibraryFile(package))
            return session.PluginContainer();
        var path = SettingLibrary(package);
        var policy = PluginSettingsLibrary.Policy(package);
        var container = session.PluginContainer();
        session.MountPluginSettings(container, PluginSettingsLibrary.FileName, path, policy, PluginSettingsLibrary.PluginRole,
            (db, token) =>
            {
                CommitPluginSettings(invocation, path, db, token);
                return ValueTask.CompletedTask;
            },
            () =>
            {
                lock (PackageGate) RequireInvocation(invocation);
            });
        return container;
    }

    private void EnsureSettingsLibrary(PluginPackage package, string path)
    {
        var policy = PluginSettingsLibrary.Policy(package);
        if (new FileInfo(path).Length > 0)
        {
            if (IsSettingsLibraryValid(path, package)) return;
            RepairSettingsLibrary(package, path, policy);
            return;
        }
        MigrateLegacySettingsLibrary(package, path, policy);
    }

    private bool IsSettingsLibraryValid(string path, PluginPackage package)
    {
        try
        {
            using var db = new LibraryDb(path, false);
            var stores = db.Schema().GetObject("stores");
            if (stores.Count != 1 ||
                !stores.TryGetPropertyValue(PluginSettingsLibrary.Store, out var storeNode) ||
                storeNode is not JsonObject store ||
                store.GetObject("indexes").Count != 0 ||
                store.GetString("keyPath").Length != 0) return false;
            db.Begin([PluginSettingsLibrary.Store], "readonly");
            try
            {
                var settings = PluginSettingsLibrary.UserSettings(package)
                    .ToDictionary(setting => setting.GetString("key"), StringComparer.Ordinal);
                var options = new JsonObject { ["limit"] = 128 };
                while (true)
                {
                    var rows = db.Scan(PluginSettingsLibrary.Store, options);
                    foreach (var row in rows)
                    {
                        var key = row?["primaryKey"];
                        var name = key is JsonValue keyValue && keyValue.TryGetValue<string>(out var text) ? text : null;
                        if (name is null || !settings.TryGetValue(name, out var setting) ||
                            !PluginSettingsLibrary.IsValidValue(setting, row?["value"])) return false;
                        if (key is null) return false;
                        options["afterKey"] = key.DeepClone();
                        options["afterPrimaryKey"] = key.DeepClone();
                    }
                    if (rows.Count < 128) break;
                }
                db.Commit();
                return true;
            }
            catch { db.Abort(); return false; }
        }
        catch (Exception error) when (PresetLibrary.IsUnreadable(error) || error is ArgumentException)
        {
            return false;
        }
    }

    private Dictionary<string, JsonNode?> ReadValidSettingsValues(string path, PluginPackage package)
    {
        var values = new Dictionary<string, JsonNode?>(StringComparer.Ordinal);
        try
        {
            using var db = new LibraryDb(path, false);
            var stores = db.Schema().GetObject("stores");
            if (!stores.ContainsKey(PluginSettingsLibrary.Store)) return values;
            db.Begin([PluginSettingsLibrary.Store], "readonly");
            try
            {
                var settings = PluginSettingsLibrary.UserSettings(package)
                    .ToDictionary(setting => setting.GetString("key"), StringComparer.Ordinal);
                var options = new JsonObject { ["limit"] = 128 };
                while (true)
                {
                    var rows = db.Scan(PluginSettingsLibrary.Store, options);
                    foreach (var row in rows)
                    {
                        var key = row?["primaryKey"];
                        if (key is null) return values;
                        options["afterKey"] = key.DeepClone();
                        options["afterPrimaryKey"] = key.DeepClone();
                        if (key is JsonValue keyValue && keyValue.TryGetValue<string>(out var name) &&
                            settings.TryGetValue(name, out var setting) &&
                            PluginSettingsLibrary.IsValidValue(setting, row?["value"]))
                            values[name] = row!["value"]?.DeepClone();
                    }
                    if (rows.Count < 128) break;
                }
                db.Commit();
                return values;
            }
            catch { db.Abort(); return values; }
        }
        catch (Exception error) when (PresetLibrary.IsUnreadable(error) || error is ArgumentException)
        {
            return values;
        }
    }

    private Dictionary<string, JsonNode?> ReadLegacySettingsValues(PluginPackage package)
    {
        var values = new Dictionary<string, JsonNode?>(StringComparer.Ordinal);
        MemoryDb? legacy = null;
        try
        {
            if (File.Exists(SettingsPath(package))) legacy = MemoryDb.ReadOnly(SettingsPath(package));
        }
        catch (Exception error) when (PresetLibrary.IsUnreadable(error) || error is ArgumentException)
        {
            legacy = null;
        }
        try
        {
            foreach (var setting in PluginSettingsLibrary.UserSettings(package))
            {
                var key = setting.GetString("key");
                JsonNode? value = null;
                try
                {
                    if (legacy?.Get("setting/" + key) is { } json)
                    {
                        var parsed = JsonNode.Parse(json);
                        if (parsed is not null && PluginSettingsLibrary.IsValidValue(setting, parsed)) value = parsed;
                    }
                }
                catch (Exception error) when (error is JsonException or ArgumentException or InvalidOperationException or IOException)
                {
                    legacy?.Dispose();
                    legacy = null;
                }
                if (value is null && setting["default"] is { } fallback && PluginSettingsLibrary.IsValidValue(setting, fallback))
                    value = fallback;
                if (value is not null) values[key] = value.DeepClone();
            }
            return values;
        }
        finally { legacy?.Dispose(); }
    }

    private static Dictionary<string, JsonNode?> CompleteSettingsValues(PluginPackage package, Dictionary<string, JsonNode?> preferred)
    {
        var values = new Dictionary<string, JsonNode?>(StringComparer.Ordinal);
        foreach (var setting in PluginSettingsLibrary.UserSettings(package))
        {
            var key = setting.GetString("key");
            if (preferred.TryGetValue(key, out var value) && value is not null &&
                PluginSettingsLibrary.IsValidValue(setting, value))
            {
                values[key] = value.DeepClone();
                continue;
            }
            if (setting["default"] is { } fallback && PluginSettingsLibrary.IsValidValue(setting, fallback))
                values[key] = fallback.DeepClone();
        }
        return values;
    }

    private void MigrateLegacySettingsLibrary(PluginPackage package, string path, LibraryPolicy policy)
    {
        using var lease = new FileLease(path, true);
        var values = CompleteSettingsValues(package, ReadLegacySettingsValues(package));
        WriteSettingsLibrary(package, path, values, policy, backup: null);
    }

    private void RepairSettingsLibrary(PluginPackage package, string path, LibraryPolicy policy)
    {
        using var lease = new FileLease(path, true);
        var values = CompleteSettingsValues(package, ReadValidSettingsValues(path, package));
        var backup = Path.Combine(root, "data", package.StorageKey, PluginSettingsLibrary.RepairBackupName);
        WriteSettingsLibrary(package, path, values, policy, backup);
    }

    private static void WriteSettingsLibrary(PluginPackage package, string path,
        Dictionary<string, JsonNode?> values, LibraryPolicy policy, string? backup)
    {
        var staging = path + "." + WorkspaceIds.New();
        try
        {
            using (var db = new LibraryDb(staging, true))
            {
                db.Begin([], "versionchange", 1);
                db.CreateStore(PluginSettingsLibrary.Store, new());
                foreach (var (key, value) in values)
                    if (value is not null) db.Put(PluginSettingsLibrary.Store, key, value);
                db.Commit();
            }
            using (var check = new LibraryDb(staging, false))
            {
                try
                {
                    check.ConfigurePolicy(policy, PluginSettingsLibrary.HostRole);
                    check.Begin([PluginSettingsLibrary.Store], "readonly");
                    foreach (var (key, value) in values)
                        if (value is not null && !JsonNode.DeepEquals(value, check.Get(PluginSettingsLibrary.Store, key)))
                            throw new InvalidDataException("Settings Library verification failed.");
                    check.Commit();
                }
                catch { check.Abort(); throw; }
            }
            if (backup is not null)
            {
                var directory = Path.GetDirectoryName(backup);
                if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
                if (!File.Exists(backup)) File.Copy(path, backup);
            }
            File.Move(staging, path, overwrite: true);
        }
        finally { File.Delete(staging); }
    }

    private void CommitPluginSettings(Invocation invocation, string path, LibraryDb writer, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var package = invocation.Package;
        var environment = invocation.Environment;
        var preset = environment.GetString("preset");
        var changed = new List<(string Key, JsonNode? Value)>();
        lock (PackageGate)
        {
            RequireInvocation(invocation);
            RequireScope(package, preset);
            var policy = PluginSettingsLibrary.Policy(package);
            var settings = PluginSettingsLibrary.UserSettings(package).ToArray();
            using (var previous = new LibraryDb(path, false))
            {
                try
                {
                    previous.ConfigurePolicy(policy, PluginSettingsLibrary.HostRole);
                    previous.Begin([PluginSettingsLibrary.Store], "readonly");
                    foreach (var setting in settings)
                    {
                        var key = setting.GetString("key");
                        var before = previous.Get(PluginSettingsLibrary.Store, key) ?? setting["default"];
                        var after = writer.Get(PluginSettingsLibrary.Store, key) ?? setting["default"];
                        if (!JsonNode.DeepEquals(before, after)) changed.Add((key, JsonValues.Clone(after)));
                    }
                    previous.Commit();
                }
                catch { previous.Abort(); throw; }
            }
            writer.Commit();
        }
        foreach (var (key, value) in changed)
            Publish("settings.changed", new() { ["key"] = key, ["value"] = JsonValues.Clone(value) }, environment, package.Id);
    }
}
