using System.Text.Json.Nodes;

namespace MiniRP.Core;

// Authoritative storage for preset editing. The preset Library holds the
// editable working record in the managed "preset" store and the most recent
// validated runnable document in the host-only "runnable" store. Every edit
// transaction commits directly to the real SQLite store; validation promotes a
// valid working head into the runnable store without copying the whole file.
internal static class PresetStore
{
    internal const string Store = "preset";
    internal const string RunnableStore = "runnable";
    internal const string Key = "root";
    internal const string EditorRole = "preset";
    internal const string HostRole = "host";
    internal const string EditingBackupSuffix = ".before-preset-editing";
    internal const string RepairBackupSuffix = ".before-repair";

    internal static readonly string[] EditableFields =
    [
        "groupId", "name", "default_room_name", "subtitle", "world", "phase", "canon",
        "chat_mode", "search_enabled", "ensemble", "date_mode", "sim_date", "appearance",
        "copilot", "chat_agent", "env_agent", "agentTemplates", "search_editor",
        "page_editor", "page_generator", "stage", "setup_status"
    ];

    private static readonly JsonObject RecordSchema = CreateSchema();
    private static readonly LibraryPolicy ManagedPolicy = CreatePolicy();

    internal static JsonObject Schema => (JsonObject)RecordSchema.DeepClone();
    internal static LibraryPolicy Policy => ManagedPolicy;

    internal static JsonObject CreateSchema()
    {
        static JsonObject Text() => new() { ["type"] = "string" };
        static JsonObject NullableText() => new() { ["type"] = new JsonArray("string", "null") };
        static JsonObject Object() => new() { ["type"] = "object" };
        static JsonObject NullableObject() => new() { ["type"] = new JsonArray("object", "null") };
        return new()
        {
            ["type"] = "object",
            ["required"] = new JsonArray("id"),
            ["properties"] = new JsonObject
            {
                ["id"] = new JsonObject { ["type"] = "string", ["minLength"] = 1 },
                ["groupId"] = NullableText(),
                ["name"] = Text(),
                ["default_room_name"] = Text(),
                ["subtitle"] = Text(),
                ["world"] = Object(),
                ["phase"] = Text(),
                ["canon"] = new JsonObject { ["type"] = "array" },
                ["chat_mode"] = NullableText(),
                ["search_enabled"] = new JsonObject { ["type"] = "boolean" },
                ["ensemble"] = NullableObject(),
                ["date_mode"] = Text(),
                ["sim_date"] = Text(),
                ["appearance"] = Object(),
                ["copilot"] = Object(),
                ["chat_agent"] = Object(),
                ["env_agent"] = Object(),
                ["agentTemplates"] = Object(),
                ["agentTemplateAssets"] = Object(),
                ["search_editor"] = Object(),
                ["page_editor"] = Object(),
                ["page_generator"] = Object(),
                ["stage"] = Object(),
                ["setup_status"] = NullableText()
            }
        };
    }

    private static LibraryPolicy CreatePolicy()
    {
        var read = new[] { EditorRole, HostRole };
        var fields = new Dictionary<string, LibraryFieldPolicy>(StringComparer.Ordinal);
        foreach (var name in EditableFields)
            fields[name] = new(read, read);
        foreach (var name in new[] { "id", "agentTemplateAssets" })
            fields[name] = new(read, [HostRole]);
        var store = new LibraryStorePolicy(RecordSchema,
            new LibraryAccessRule(read, [EditorRole, HostRole]), fields,
            defaultField: new LibraryFieldPolicy(read, [HostRole]));
        // The runnable snapshot and any future host-only records are never
        // visible to an editing role.
        var hostOnly = new LibraryStorePolicy(new JsonObject { ["type"] = "object" },
            new LibraryAccessRule([HostRole], [HostRole]));
        return new LibraryPolicy(new Dictionary<string, LibraryStorePolicy>
        {
            [Store] = store,
            [RunnableStore] = hostOnly
        });
    }

    internal static bool HasRunnableStore(string path)
    {
        using var db = new LibraryDb(path, false);
        var stores = db.Schema().GetObject("stores");
        if (!stores.ContainsKey(Store)) throw new InvalidDataException("Missing preset document.");
        return stores.ContainsKey(RunnableStore);
    }

    internal static JsonObject ReadWorking(string path)
    {
        using var db = new LibraryDb(path, false);
        var stores = db.Schema().GetObject("stores");
        if (!stores.ContainsKey(Store)) throw new InvalidDataException("Missing preset document.");
        db.Begin([Store], "readonly");
        try
        {
            var working = db.Get(Store, Key) as JsonObject
                ?? throw new InvalidDataException("Missing preset document.");
            db.Commit();
            return working;
        }
        catch { db.Abort(); throw; }
    }

    internal static JsonObject ReadRunnable(string path)
    {
        using var db = new LibraryDb(path, false);
        var stores = db.Schema().GetObject("stores");
        if (!stores.ContainsKey(Store)) throw new InvalidDataException("Missing preset document.");
        var store = stores.ContainsKey(RunnableStore) ? RunnableStore : Store;
        db.Begin([store], "readonly");
        try
        {
            var runnable = db.Get(store, Key) as JsonObject
                ?? throw new InvalidDataException(store == RunnableStore
                    ? "Missing runnable preset document." : "Missing preset document.");
            db.Commit();
            return runnable;
        }
        catch { db.Abort(); throw; }
    }

    internal static (JsonObject Working, JsonObject Runnable, bool HasRunnable) ReadState(string path)
    {
        using var db = new LibraryDb(path, false);
        var stores = db.Schema().GetObject("stores");
        if (!stores.ContainsKey(Store)) throw new InvalidDataException("Missing preset document.");
        var hasRunnable = stores.ContainsKey(RunnableStore);
        db.Begin(hasRunnable ? [Store, RunnableStore] : [Store], "readonly");
        try
        {
            var working = db.Get(Store, Key) as JsonObject
                ?? throw new InvalidDataException("Missing preset document.");
            var runnable = hasRunnable
                ? db.Get(RunnableStore, Key) as JsonObject
                    ?? throw new InvalidDataException("Missing runnable preset document.")
                : (JsonObject)working.DeepClone();
            db.Commit();
            return (working, runnable, hasRunnable);
        }
        catch { db.Abort(); throw; }
    }

    // Existing presets predate the runnable snapshot store. Migrate the
    // structural change once, preserving the exact original file as the
    // fallback copy before touching the authoritative file.
    internal static void EnsureStructure(string path)
    {
        PresetLibrary.Locked(path, () =>
        {
            if (!File.Exists(path)) throw new FileNotFoundException("Missing preset Library.", path);
            var (working, runnable, hasRunnable) = ReadState(path);
            if (hasRunnable) return;
            PresetStore.WriteFullLocked(path, working, runnable, replace: true,
                backup: path + EditingBackupSuffix, lockTaken: true);
        });
    }

    internal static void WriteNew(string path, JsonObject working, JsonObject runnable)
    {
        PresetLibrary.Locked(path, () => WriteFullLocked(path,
            (JsonObject)working.DeepClone(), (JsonObject)runnable.DeepClone(),
            replace: false, backup: null, lockTaken: true));
    }

    internal static void Replace(string path, JsonObject working, JsonObject runnable, string? backup)
    {
        PresetLibrary.Locked(path, () => WriteFullLocked(path,
            (JsonObject)working.DeepClone(), (JsonObject)runnable.DeepClone(),
            replace: true, backup: backup, lockTaken: true));
    }

    internal static void SetWorking(string path, JsonObject working)
    {
        PresetLibrary.Locked(path, () =>
        {
            var (currentWorking, runnable, hasRunnable) = ReadState(path);
            _ = runnable;
            if (!hasRunnable) throw new InvalidDataException("Missing runnable preset document.");
            if (JsonNode.DeepEquals(currentWorking, working)) return;
            UpdateLocked(path, (JsonObject)working.DeepClone(), null, hasRunnable);
        });
    }

    internal static void SetBoth(string path, JsonObject working, JsonObject runnable)
    {
        PresetLibrary.Locked(path, () =>
        {
            var (currentWorking, currentRunnable, hasRunnable) = ReadState(path);
            if (!hasRunnable)
                EnsureStructureLocked(path, currentWorking, currentRunnable);
            var nextWorking = (JsonObject)working.DeepClone();
            var nextRunnable = (JsonObject)runnable.DeepClone();
            var writeWorking = !JsonNode.DeepEquals(currentWorking, nextWorking);
            var writeRunnable = !hasRunnable || !JsonNode.DeepEquals(currentRunnable, nextRunnable);
            if (!writeWorking && !writeRunnable) return;
            UpdateLocked(path, writeWorking ? nextWorking : null,
                writeRunnable ? nextRunnable : null, hasRunnable: true);
        });
    }

    // Host persistence entry point. A divergent working head is a repairable
    // unpublished edit and is merged onto the new runnable document instead of
    // being discarded; a working head equal to the previous runnable follows
    // the host update.
    internal static void WriteHost(string path, JsonObject config)
    {
        PresetLibrary.Locked(path, () =>
        {
            if (!File.Exists(path))
            {
                WriteFullLocked(path, (JsonObject)config.DeepClone(), (JsonObject)config.DeepClone(),
                    replace: false, backup: null, lockTaken: true);
                return;
            }
            JsonObject oldWorking;
            JsonObject oldRunnable;
            bool hasRunnable;
            try
            {
                (oldWorking, oldRunnable, hasRunnable) = ReadState(path);
            }
            catch (Exception error) when (PresetLibrary.IsUnreadable(error))
            {
                var backup = path + RepairBackupSuffix;
                if (!File.Exists(backup)) File.Copy(path, backup);
                WriteFullLocked(path, (JsonObject)config.DeepClone(), (JsonObject)config.DeepClone(),
                    replace: true, backup: null, lockTaken: true);
                return;
            }
            if (!hasRunnable)
            {
                WriteFullLocked(path, (JsonObject)config.DeepClone(), (JsonObject)config.DeepClone(),
                    replace: true, backup: path + EditingBackupSuffix, lockTaken: true);
                return;
            }
            JsonObject newWorking;
            if (JsonNode.DeepEquals(oldWorking, oldRunnable) || JsonNode.DeepEquals(oldWorking, config))
                newWorking = (JsonObject)config.DeepClone();
            else
                newWorking = LegacyTurnEdits.Rebase(config, oldRunnable, oldWorking);
            var writeWorking = !JsonNode.DeepEquals(oldWorking, newWorking);
            var writeRunnable = !JsonNode.DeepEquals(oldRunnable, config);
            if (!writeWorking && !writeRunnable) return;
            UpdateLocked(path, writeWorking ? newWorking : null,
                writeRunnable ? (JsonObject)config.DeepClone() : null, hasRunnable: true);
        });
    }

    private static void EnsureStructureLocked(string path, JsonObject working, JsonObject runnable) =>
        WriteFullLocked(path, (JsonObject)working.DeepClone(), (JsonObject)runnable.DeepClone(),
            replace: true, backup: path + EditingBackupSuffix, lockTaken: true);

    private static void WriteFullLocked(string path, JsonObject working, JsonObject runnable,
        bool replace, string? backup, bool lockTaken)
    {
        _ = lockTaken;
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
                    ?? throw new InvalidDataException("Preset Library verification failed.");
                var savedRunnable = verify.Get(RunnableStore, Key) as JsonObject
                    ?? throw new InvalidDataException("Preset Library verification failed.");
                if (!JsonNode.DeepEquals(working, savedWorking) || !JsonNode.DeepEquals(runnable, savedRunnable))
                    throw new InvalidDataException("Preset Library verification failed.");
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
            if (!hasRunnable) throw new InvalidDataException("Missing runnable preset document.");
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

    // Migration/content updates performed while reading a preset must retain
    // the original fallback bytes exactly like the previous host publish path.
    internal static void ReplaceWithBackupCopy(string path, JsonObject working, JsonObject runnable,
        bool hasRunnable, string backup)
    {
        PresetLibrary.Locked(path, () =>
        {
            if (!hasRunnable)
            {
                WriteFullLocked(path, (JsonObject)working.DeepClone(), (JsonObject)runnable.DeepClone(),
                    replace: true, backup: backup, lockTaken: true);
                return;
            }
            if (!File.Exists(backup)) File.Copy(path, backup);
            var (currentWorking, currentRunnable, currentHasRunnable) = ReadState(path);
            if (!currentHasRunnable) throw new InvalidDataException("Missing runnable preset document.");
            var writeWorking = !JsonNode.DeepEquals(currentWorking, working);
            var writeRunnable = !JsonNode.DeepEquals(currentRunnable, runnable);
            if (!writeWorking && !writeRunnable) return;
            UpdateLocked(path, writeWorking ? (JsonObject)working.DeepClone() : null,
                writeRunnable ? (JsonObject)runnable.DeepClone() : null, hasRunnable: true);
        });
    }
}
