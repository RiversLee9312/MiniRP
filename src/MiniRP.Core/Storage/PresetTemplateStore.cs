using System.Text.Json.Nodes;

namespace MiniRP.Core;

// Authoritative per-role template Libraries and the derived read-only preset
// catalog. Each template Library keeps an editable working record in "template"
// and the last validated runnable record in the host-only "runnable" store.
// Legacy embedded agentTemplateAssets are migrated once and removed from the
// preset document so the template Library remains the single authority.
internal static class PresetTemplateStore
{
    internal const string Store = "template";
    internal const string RunnableStore = "runnable";
    internal const string Key = PresetStore.Key;
    internal const string EditorRole = PresetStore.EditorRole;
    internal const string HostRole = PresetStore.HostRole;
    internal const string CatalogStore = "catalog";
    internal const string CatalogFileName = "catalog.library";
    internal const string EditingBackupSuffix = ".before-template-editing";
    internal const string ReassignBackupSuffix = ".before-template-reassignment";
    internal const string RepairBackupSuffix = ".before-template-repair";
    internal const string PresetMigrationBackupSuffix = ".before-template-assets";
    internal const string CatalogRepairBackupSuffix = ".before-catalog-repair";

    private static readonly JsonObject TemplateSchema = CreateTemplateSchema();
    private static readonly LibraryPolicy ManagedPolicy = CreatePolicy();
    private static readonly JsonObject CatalogSchema = CreateCatalogSchema();
    private static readonly LibraryPolicy CatalogManagedPolicy = CreateCatalogPolicy();

    internal static JsonObject Schema => (JsonObject)TemplateSchema.DeepClone();
    internal static LibraryPolicy Policy => ManagedPolicy;
    internal static LibraryPolicy CatalogPolicy => CatalogManagedPolicy;

    internal static string Directory(string root, string preset) =>
        Path.Combine(SessionFiles.PresetDirectory(root, WorkspaceIds.Require(preset)), "templates");

    internal static string Location(string root, string preset, string role)
    {
        if (!AgentTemplate.Roles.Contains(role, StringComparer.Ordinal))
            throw new ArgumentException("Unknown active template role.", nameof(role));
        return Path.Combine(Directory(root, preset), role + ".library");
    }

    internal static string CatalogLocation(string root, string preset) =>
        Path.Combine(Directory(root, preset), CatalogFileName);

    private static JsonObject CreateTemplateSchema()
    {
        var roles = new JsonArray(AgentTemplate.Roles.Select(role => (JsonNode?)JsonValue.Create(role)).ToArray());
        return new()
        {
            ["type"] = "object",
            ["additionalProperties"] = false,
            ["required"] = new JsonArray("url", "role", "name", "instructions"),
            ["properties"] = new JsonObject
            {
                ["url"] = new JsonObject { ["type"] = "object", ["format"] = "typed-url", ["kind"] = "asset" },
                ["role"] = new JsonObject { ["type"] = "string", ["enum"] = roles.DeepClone() },
                ["name"] = new JsonObject { ["type"] = "string" },
                ["instructions"] = new JsonObject { ["type"] = "string" }
            }
        };
    }

    private static LibraryPolicy CreatePolicy()
    {
        var read = new[] { EditorRole, HostRole };
        var fields = new Dictionary<string, LibraryFieldPolicy>(StringComparer.Ordinal)
        {
            ["url"] = new(read, [HostRole]),
            ["role"] = new(read, [HostRole]),
            ["name"] = new(read, read),
            ["instructions"] = new(read, read)
        };
        var store = new LibraryStorePolicy(TemplateSchema,
            new LibraryAccessRule(read, read), fields,
            defaultField: new LibraryFieldPolicy(read, [HostRole]));
        var hostOnly = new LibraryStorePolicy(new JsonObject { ["type"] = "object" },
            new LibraryAccessRule([HostRole], [HostRole]));
        return new LibraryPolicy(new Dictionary<string, LibraryStorePolicy>
        {
            [Store] = store,
            [RunnableStore] = hostOnly
        });
    }

    private static JsonObject CreateCatalogSchema()
    {
        return new()
        {
            ["type"] = "object",
            ["additionalProperties"] = false,
            ["required"] = new JsonArray("templates", "backgrounds"),
            ["properties"] = new JsonObject
            {
                ["templates"] = new JsonObject
                {
                    ["type"] = "array",
                    ["items"] = new JsonObject { ["type"] = "object", ["format"] = "typed-url", ["kind"] = "asset" }
                },
                ["backgrounds"] = new JsonObject
                {
                    ["type"] = "array",
                    ["items"] = new JsonObject { ["type"] = "object" }
                }
            }
        };
    }

    private static LibraryPolicy CreateCatalogPolicy()
    {
        var store = new LibraryStorePolicy(CatalogSchema,
            new LibraryAccessRule([EditorRole, HostRole], [HostRole]));
        return new LibraryPolicy(new Dictionary<string, LibraryStorePolicy>
        {
            [CatalogStore] = store
        });
    }

    internal static bool HasRunnableStore(string path)
    {
        using var db = new LibraryDb(path, false);
        var stores = db.Schema().GetObject("stores");
        if (!stores.ContainsKey(Store)) throw new InvalidDataException("Missing template document.");
        return stores.ContainsKey(RunnableStore);
    }

    internal static JsonObject ReadWorking(string path)
    {
        using var db = new LibraryDb(path, false);
        var stores = db.Schema().GetObject("stores");
        if (!stores.ContainsKey(Store)) throw new InvalidDataException("Missing template document.");
        db.Begin([Store], "readonly");
        try
        {
            var working = db.Get(Store, Key) as JsonObject
                ?? throw new InvalidDataException("Missing template document.");
            db.Commit();
            return working;
        }
        catch { db.Abort(); throw; }
    }

    internal static JsonObject ReadRunnable(string path)
    {
        using var db = new LibraryDb(path, false);
        var stores = db.Schema().GetObject("stores");
        if (!stores.ContainsKey(Store)) throw new InvalidDataException("Missing template document.");
        var store = stores.ContainsKey(RunnableStore) ? RunnableStore : Store;
        db.Begin([store], "readonly");
        try
        {
            var runnable = db.Get(store, Key) as JsonObject
                ?? throw new InvalidDataException("Missing template document.");
            db.Commit();
            return runnable;
        }
        catch { db.Abort(); throw; }
    }

    internal static (JsonObject Working, JsonObject Runnable, bool HasRunnable) ReadState(string path)
    {
        using var db = new LibraryDb(path, false);
        var stores = db.Schema().GetObject("stores");
        if (!stores.ContainsKey(Store)) throw new InvalidDataException("Missing template document.");
        var hasRunnable = stores.ContainsKey(RunnableStore);
        db.Begin(hasRunnable ? [Store, RunnableStore] : [Store], "readonly");
        try
        {
            var working = db.Get(Store, Key) as JsonObject
                ?? throw new InvalidDataException("Missing template document.");
            var runnable = hasRunnable
                ? db.Get(RunnableStore, Key) as JsonObject
                    ?? throw new InvalidDataException("Missing runnable template document.")
                : (JsonObject)working.DeepClone();
            db.Commit();
            return (working, runnable, hasRunnable);
        }
        catch { db.Abort(); throw; }
    }

    internal static bool Exists(string root, string preset, string role) =>
        AgentTemplate.Roles.Contains(role, StringComparer.Ordinal) &&
        File.Exists(Location(root, preset, role));

    internal static void EnsureStructure(string path)
    {
        PresetLibrary.Locked(path, () =>
        {
            if (!File.Exists(path)) throw new FileNotFoundException("Missing template Library.", path);
            var (working, runnable, hasRunnable) = ReadState(path);
            if (hasRunnable) return;
            WriteFullLocked(path, (JsonObject)working.DeepClone(), (JsonObject)runnable.DeepClone(),
                replace: true, backup: path + EditingBackupSuffix);
        });
    }

    internal static void WriteNew(string path, JsonObject working, JsonObject runnable)
    {
        PresetLibrary.Locked(path, () => WriteFullLocked(path,
            (JsonObject)working.DeepClone(), (JsonObject)runnable.DeepClone(),
            replace: false, backup: null));
    }

    internal static void Replace(string path, JsonObject working, JsonObject runnable, string? backup = null)
    {
        PresetLibrary.Locked(path, () => WriteFullLocked(path,
            (JsonObject)working.DeepClone(), (JsonObject)runnable.DeepClone(),
            replace: true, backup: backup));
    }

    internal static void SetWorking(string path, JsonObject working)
    {
        PresetLibrary.Locked(path, () =>
        {
            var (currentWorking, _, hasRunnable) = ReadState(path);
            if (!hasRunnable) throw new InvalidDataException("Missing runnable template document.");
            if (JsonNode.DeepEquals(currentWorking, working)) return;
            UpdateLocked(path, (JsonObject)working.DeepClone(), null, hasRunnable);
        });
    }

    internal static void SetBoth(string path, JsonObject working, JsonObject runnable)
    {
        PresetLibrary.Locked(path, () =>
        {
            var (currentWorking, currentRunnable, hasRunnable) = ReadState(path);
            if (!hasRunnable) throw new InvalidDataException("Missing runnable template document.");
            var nextWorking = (JsonObject)working.DeepClone();
            var nextRunnable = (JsonObject)runnable.DeepClone();
            var writeWorking = !JsonNode.DeepEquals(currentWorking, nextWorking);
            var writeRunnable = !JsonNode.DeepEquals(currentRunnable, nextRunnable);
            if (!writeWorking && !writeRunnable) return;
            UpdateLocked(path, writeWorking ? nextWorking : null,
                writeRunnable ? nextRunnable : null, hasRunnable: true);
        });
    }

    private static void WriteFullLocked(string path, JsonObject working, JsonObject runnable,
        bool replace, string? backup)
    {
        System.IO.Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temporary = path + "." + WorkspaceIds.New() + ".tmp";
        try
        {
            using (var created = new LibraryDb(temporary, true))
            {
                created.Begin([], "versionchange", 1);
                created.CreateStore(Store, new());
                created.CreateStore(RunnableStore, new() { ["skipFullText"] = true });
                created.Commit();
            }
            using (var writer = new LibraryDb(temporary, true))
            {
                writer.Begin([Store, RunnableStore], "readwrite");
                writer.Put(Store, Key, working);
                writer.Put(RunnableStore, Key, runnable);
                writer.Commit();
            }
            using (var verify = new LibraryDb(temporary, false))
            {
                verify.Begin([Store, RunnableStore], "readonly");
                var savedWorking = verify.Get(Store, Key) as JsonObject
                    ?? throw new InvalidDataException("Template Library verification failed.");
                var savedRunnable = verify.Get(RunnableStore, Key) as JsonObject
                    ?? throw new InvalidDataException("Template Library verification failed.");
                if (!JsonNode.DeepEquals(working, savedWorking) || !JsonNode.DeepEquals(runnable, savedRunnable))
                    throw new InvalidDataException("Template Library verification failed.");
                verify.Commit();
            }
            if (replace && backup is not null && !File.Exists(backup))
                File.Replace(temporary, path, backup);
            else
                File.Move(temporary, path, overwrite: replace);
            LibraryChanges.Publish(path);
        }
        finally { File.Delete(temporary); }
    }

    private static void UpdateLocked(string path, JsonObject? working, JsonObject? runnable, bool hasRunnable)
    {
        using var db = new LibraryDb(path, true);
        var stores = new List<string>();
        if (working is not null) stores.Add(Store);
        if (runnable is not null)
        {
            if (!hasRunnable) throw new InvalidDataException("Missing runnable template document.");
            stores.Add(RunnableStore);
        }
        db.Begin(stores, "readwrite");
        try
        {
            if (working is not null) db.Put(Store, Key, working);
            if (runnable is not null) db.Put(RunnableStore, Key, runnable);
            db.Commit();
        }
        catch { db.Abort(); throw; }
        LibraryChanges.Publish(path);
    }

    internal static JsonObject NormalizeDocument(string role, string url, JsonObject source)
    {
        var document = new JsonObject
        {
            ["url"] = AssetUrlValue.Write(url),
            ["role"] = role,
            ["name"] = source["name"] is JsonValue n && n.TryGetValue<string>(out var name) ? name : "",
            ["instructions"] = source["instructions"] is JsonValue i && i.TryGetValue<string>(out var instructions) ? instructions : ""
        };
        return document;
    }

    internal static string RemapLocalUrl(string preset, string role, string url)
    {
        if (!url.StartsWith(AgentTemplate.Preset + "agent-", StringComparison.Ordinal)) return url;
        var suffix = url[(AgentTemplate.Preset.Length + 6)..];
        if (suffix.Length < 34 || suffix[32] != '-' || !Guid.TryParseExact(suffix[..32], "N", out _)) return url;
        return AgentTemplate.Preset + "agent-" + preset.Replace("-", "") + suffix[32..];
    }

    internal static bool IsLocalUrl(string url) =>
        url.StartsWith(AgentTemplate.Preset + "agent-", StringComparison.Ordinal);

    // Move legacy embedded local templates into authoritative template
    // Libraries and remove agentTemplateAssets from the preset document.
    // Existing template Libraries are never overwritten, so repeated migration
    // and interrupted reopen preserve the working head.
    private static string Reference(JsonObject fields, string key)
    {
        if (fields[key] is not { } value) return "";
        if (value is JsonValue text && text.TryGetValue<string>(out var href))
            return AssetUrlValue.RequireHref(href);
        return AssetUrlValue.Read(value);
    }

    internal static bool MigrateConfig(string root, string preset, JsonObject config)
    {
        var changed = MigrateConfigCore(root, preset, config, null);
        return changed;
    }

    internal static Dictionary<string, string> MigrateConfigToStage(string stageRoot, string preset, JsonObject config,
        IReadOnlyDictionary<string, JsonObject>? snapshot = null)
    {
        var generated = new Dictionary<string, string>(StringComparer.Ordinal);
        var changed = MigrateConfigCore(stageRoot, preset, config, snapshot, generated);
        _ = changed;
        return generated;
    }

    private static bool MigrateConfigCore(string root, string preset, JsonObject config,
        IReadOnlyDictionary<string, JsonObject>? snapshot, Dictionary<string, string>? generated = null)
    {
        var changed = false;
        var references = config["agentTemplates"] as JsonObject;
        var assets = config["agentTemplateAssets"] as JsonObject;
        if (references is null)
        {
            if (config.Remove("agentTemplateAssets")) changed = true;
            return changed;
        }
        var id = config.GetString("id", preset);
        foreach (var role in AgentTemplate.Roles)
        {
            if (snapshot is not null && snapshot.TryGetValue(role, out var snapshotDocument))
            {
                var currentUrl = Reference(references, role);
                var targetUrl = RemapLocalUrl(id, role, currentUrl);
                if (currentUrl.Length == 0 || !IsLocalUrl(currentUrl))
                {
                    // A base/plugin assignment does not own a local snapshot entry.
                    if (currentUrl.Length > 0 && !IsLocalUrl(currentUrl)) continue;
                }
                if (targetUrl.Length == 0) continue;
                if (targetUrl != currentUrl)
                {
                    references[role] = AssetUrlValue.Write(targetUrl);
                    changed = true;
                }
                var snapshotPath = Location(root, id, role);
                var snapshotRecord = NormalizeDocument(role, targetUrl, snapshotDocument);
                if (!File.Exists(snapshotPath))
                {
                    WriteNew(snapshotPath, (JsonObject)snapshotRecord.DeepClone(), (JsonObject)snapshotRecord.DeepClone());
                    generated?[role] = snapshotPath;
                }
                continue;
            }
            var originalUrl = Reference(references, role);
            if (originalUrl.Length == 0) continue;
            var url = RemapLocalUrl(id, role, originalUrl);
            var referenceChanged = false;
            if (url != originalUrl)
            {
                references[role] = AssetUrlValue.Write(url);
                changed = true;
                referenceChanged = true;
            }
            JsonObject? legacy = null;
            if (assets is not null)
            {
                if (assets[url] is JsonObject direct) legacy = direct;
                else if (url != originalUrl && assets[originalUrl] is JsonObject previous) legacy = previous;
            }
            if (legacy is null)
            {
                _ = referenceChanged;
                continue;
            }
            if (legacy.GetString("role") is { Length: > 0 } legacyRole &&
                (legacyRole != role || AgentRoles.Retired.Contains(legacyRole) || !AgentTemplate.Roles.Contains(legacyRole)))
                continue;
            if (!IsLocalUrl(url) && !url.StartsWith(AgentTemplate.Preset + "agent-", StringComparison.Ordinal)) continue;
            var path = Location(root, id, role);
            var document = NormalizeDocument(role, url, legacy);
            if (!File.Exists(path))
            {
                WriteNew(path, (JsonObject)document.DeepClone(), (JsonObject)document.DeepClone());
                generated?[role] = path;
            }
            changed = true;
        }
        if (config.Remove("agentTemplateAssets")) changed = true;
        return changed;
    }

    internal static Ticket ReadForSnapshot(string root, string preset, string role)
    {
        var path = Location(root, preset, role);
        var (working, runnable, _) = ReadState(path);
        return new Ticket((JsonObject)working.DeepClone(), (JsonObject)runnable.DeepClone());
    }

    internal static bool IsValidAssignment(string root, string preset, string role, string url)
    {
        if (!IsLocalUrl(url) || !AgentTemplate.Roles.Contains(role, StringComparer.Ordinal)) return false;
        var path = Location(root, preset, role);
        if (!File.Exists(path)) return false;
        try
        {
            var document = ReadRunnable(path);
            if (AssetUrlValue.Read(document["url"]) != url) return false;
            return AgentTemplate.Parse(url, document).Role == role;
        }
        catch (Exception error) when (PresetLibrary.IsUnreadable(error) || error is ArgumentException)
        {
            return false;
        }
    }

    internal sealed record Ticket(JsonObject Working, JsonObject Runnable);

    // Export/import and branch snapshots carry the two durable records as JSON,
    // never raw live Library bytes.
    internal static JsonObject EncodeTicket(JsonObject working, JsonObject runnable) => new()
    {
        ["working"] = working.DeepClone(),
        ["runnable"] = runnable.DeepClone()
    };

    internal static Ticket DecodeTicket(JsonObject archive, string expectedRole)
    {
        JsonObject working;
        JsonObject runnable;
        if (archive["working"] is JsonObject workingDocument && archive["runnable"] is JsonObject runnableDocument)
        {
            working = (JsonObject)workingDocument.DeepClone();
            runnable = (JsonObject)runnableDocument.DeepClone();
        }
        else
        {
            working = (JsonObject)archive.DeepClone();
            runnable = (JsonObject)archive.DeepClone();
        }
        ValidateRecord(working, expectedRole, runnable: false);
        ValidateRecord(runnable, expectedRole, runnable: true);
        return new(working, runnable);
    }

    internal static void ValidateRecord(JsonObject document, string expectedRole, bool runnable)
    {
        try
        {
            LibraryRecordSchema.Validate(document, TemplateSchema, Store);
            var role = document.GetString("role");
            if (role != expectedRole) throw new InvalidDataException("The template role does not match its file.");
            var url = AssetUrlValue.Read(document["url"]);
            if (runnable)
            {
                var parsed = AgentTemplate.Parse(url, document);
                if (parsed.Role != expectedRole) throw new InvalidDataException("The template role does not match its file.");
            }
        }
        catch (Exception error) when (error is ArgumentException or System.Text.Json.JsonException)
        {
            throw new InvalidDataException("Invalid template record: " + error.Message, error);
        }
    }

    internal static bool TryReadRunnableForUrl(string root, string preset, JsonObject config, string url, out JsonObject document)
    {
        document = new JsonObject();
        foreach (var role in AgentTemplate.Roles)
        {
            if (PresetLibrary.AssetReference(config.GetObject("agentTemplates"), role) != url) continue;
            var path = Location(root, preset, role);
            if (!File.Exists(path)) continue;
            try
            {
                document = ReadRunnable(path);
                return true;
            }
            catch (Exception error) when (PresetLibrary.IsUnreadable(error))
            {
                throw new InvalidDataException("The template Library is unreadable.", error);
            }
        }
        return false;
    }

    internal static JsonObject CaptureRunnables(string root, string preset, JsonObject config)
    {
        var snapshot = new JsonObject();
        foreach (var role in AgentTemplate.Roles)
        {
            var url = PresetLibrary.AssetReference(config.GetObject("agentTemplates"), role);
            if (!IsLocalUrl(url)) continue;
            var path = Location(root, preset, role);
            if (File.Exists(path))
            {
                try
                {
                    snapshot[role] = ReadRunnable(path).DeepClone();
                }
                catch (Exception error) when (PresetLibrary.IsUnreadable(error))
                {
                    // A damaged unpublished template must not break capturing the preset.
                }
                continue;
            }
            if (config.GetObject("agentTemplateAssets")[url] is JsonObject legacy)
                snapshot[role] = NormalizeDocument(role, url, legacy);
        }
        return snapshot;
    }

    internal static JsonObject BuildCatalog(string root, string preset, JsonObject working, PluginRuntime? plugins)
    {
        var urls = new List<string>();
        urls.AddRange(AgentTemplate.Roles.Select(AgentTemplate.BaseUrl));
        if (plugins is not null) urls.AddRange(plugins.TemplateUrls(preset));
        var legacy = working.GetObject("agentTemplateAssets");
        urls.AddRange(legacy.Select(entry => entry.Key));
        if (System.IO.Directory.Exists(Directory(root, preset)))
        {
            foreach (var role in AgentTemplate.Roles)
            {
                var path = Location(root, preset, role);
                if (!File.Exists(path)) continue;
                try
                {
                    var (stateWorking, stateRunnable, _) = ReadState(path);
                    foreach (var doc in new[] { stateWorking, stateRunnable })
                        if (doc["url"] is { } uri) urls.Add(AssetUrlValue.Read(uri));
                }
                catch (Exception error) when (PresetLibrary.IsUnreadable(error) || error is ArgumentException)
                {
                    // A damaged template must not make the read-only catalog or
                    // unrelated presets unusable.
                }
            }
        }
        return new JsonObject
        {
            ["templates"] = new JsonArray(urls.Distinct(StringComparer.Ordinal)
                .Select(url => (JsonNode?)AssetUrlValue.Write(url)).ToArray()),
            ["backgrounds"] = plugins?.PresetBackgroundAssets(preset) ?? new JsonArray()
        };
    }

    internal static string EnsureCatalog(string root, string preset, JsonObject working, PluginRuntime? plugins)
    {
        var path = CatalogLocation(root, preset);
        var content = BuildCatalog(root, preset, working, plugins);
        PresetLibrary.Locked(path, () =>
        {
            JsonObject? current = null;
            try
            {
                if (File.Exists(path))
                {
                    using var db = new LibraryDb(path, false);
                    db.Begin([CatalogStore], "readonly");
                    current = db.Get(CatalogStore, Key) as JsonObject;
                    db.Commit();
                }
            }
            catch (Exception error) when (PresetLibrary.IsUnreadable(error))
            {
                var backup = path + CatalogRepairBackupSuffix;
                if (!File.Exists(backup)) File.Copy(path, backup);
                current = null;
            }
            if (current is not null && JsonNode.DeepEquals(current, content)) return;
            WriteCatalogLocked(path, content);
        });
        return path;
    }

    private static void WriteCatalogLocked(string path, JsonObject content)
    {
        System.IO.Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        LibraryRecordSchema.Validate(content, CatalogSchema, CatalogStore);
        if (!File.Exists(path))
        {
            var temporary = path + "." + WorkspaceIds.New() + ".tmp";
            try
            {
                using (var created = new LibraryDb(temporary, true))
                {
                    created.Begin([], "versionchange", 1);
                    created.CreateStore(CatalogStore, new() { ["skipFullText"] = true });
                    created.Commit();
                }
                using (var writer = new LibraryDb(temporary, true))
                {
                    writer.Begin([CatalogStore], "readwrite");
                    writer.Put(CatalogStore, Key, content);
                    writer.Commit();
                }
                File.Move(temporary, path);
            }
            finally { File.Delete(temporary); }
            LibraryChanges.Publish(path);
            return;
        }
        try
        {
            using var db = new LibraryDb(path, true);
            db.Begin([CatalogStore], "readwrite");
            db.Put(CatalogStore, Key, content);
            db.Commit();
            LibraryChanges.Publish(path);
        }
        catch (Exception error) when (PresetLibrary.IsUnreadable(error))
        {
            var backup = path + CatalogRepairBackupSuffix;
            if (!File.Exists(backup)) File.Copy(path, backup);
            ReplaceCatalogLocked(path, content);
        }
    }

    private static void ReplaceCatalogLocked(string path, JsonObject content)
    {
        var temporary = path + "." + WorkspaceIds.New() + ".tmp";
        try
        {
            using (var created = new LibraryDb(temporary, true))
            {
                created.Begin([], "versionchange", 1);
                created.CreateStore(CatalogStore, new() { ["skipFullText"] = true });
                created.Commit();
            }
            using (var writer = new LibraryDb(temporary, true))
            {
                writer.Begin([CatalogStore], "readwrite");
                writer.Put(CatalogStore, Key, content);
                writer.Commit();
            }
            File.Move(temporary, path, overwrite: true);
            LibraryChanges.Publish(path);
        }
        finally { File.Delete(temporary); }
    }

    internal static void Trash(string root, string preset, string target)
    {
        // Template Libraries and their backups live inside the preset session
        // directory, which Workspace.Trash moves as one unit.
        _ = root;
        _ = preset;
        _ = target;
    }
}
