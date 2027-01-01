using System.Text.Json.Nodes;

namespace MiniRP.Core;

// The editor reads its durable working document from the authoritative preset
// Library. Existing Agent sessions retain the templates they opened until their
// next safe reload boundary; validated edits promote a runnable snapshot without
// copying the preset file or replaying the transaction.
internal sealed class PresetContainer(Workspace world, AgentSession? session, PluginRuntime? plugins, JsonObject config) : IDisposable
{
    private const string WorkingKey = "_context/editor/preset";
    private readonly string id = WorkspaceIds.New();
    private readonly string preset = world.PresetId;
    private readonly string location = PresetLibrary.Location(world.Root, world.PresetId);
    private string backing = "";
    private bool temporary;
    private bool ready;
    private readonly object editLock = new();

    private void EnsureReady()
    {
        if (ready) return;
        lock (editLock)
        {
            if (ready) return;
            if (session is null)
            {
                backing = Path.Combine(Path.GetTempPath(), "minirp-preset-edit-" + id + ".library");
                temporary = true;
                try
                {
                    try { PresetTemplateStore.MigrateConfig(world.Root, preset, config); }
                    catch (Exception error) when (PresetLibrary.IsUnreadable(error)) { }
                    PresetStore.WriteNew(backing, (JsonObject)config.DeepClone(), (JsonObject)config.DeepClone());
                }
                catch
                {
                    try { File.Delete(backing); } catch { }
                    throw;
                }
            }
            else
            {
                backing = location;
                if (!File.Exists(backing)) throw new FileNotFoundException("Missing preset Library.", backing);
                PresetStore.EnsureStructure(backing);
                var working = PresetStore.ReadWorking(backing);
                var runnable = PresetStore.ReadRunnable(backing);
                var migrated = false;
                try
                {
                    migrated |= PresetTemplateStore.MigrateConfig(world.Root, preset, working);
                    migrated |= PresetTemplateStore.MigrateConfig(world.Root, preset, runnable);
                }
                catch (Exception error) when (PresetLibrary.IsUnreadable(error)) { }
                if (migrated)
                {
                    var backup = backing + PresetTemplateStore.PresetMigrationBackupSuffix;
                    if (!File.Exists(backup)) File.Copy(backing, backup);
                    PresetStore.SetBoth(backing, working, runnable);
                    if (!JsonNode.DeepEquals(runnable, world.Config))
                        world.CommitConfig((JsonObject)runnable.DeepClone());
                }
            }
            ready = true;
        }
    }

    internal async Task OpenEditingHead(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        EnsureReady();
        if (session is null) return;
        await Task.CompletedTask;
        lock (editLock)
        {
            ct.ThrowIfCancellationRequested();
            if (session.Db.Get(WorkingKey) is { } stored)
            {
                try
                {
                    var record = JsonValues.ParseObject(stored);
                    if (record["basis"] is JsonObject basis && record["document"] is JsonObject document)
                    {
                        var merged = LegacyTurnEdits.Rebase(world.Config, basis, document);
                        try { PresetTemplateStore.MigrateConfig(world.Root, preset, merged); }
                        catch (Exception error) when (PresetLibrary.IsUnreadable(error)) { }
                        PresetStore.SetWorking(backing, merged);
                    }
                    else ArchiveLegacyWorking(stored);
                }
                catch (Exception error) when (PresetLibrary.IsUnreadable(error))
                {
                    ArchiveLegacyWorking(stored);
                }
                session.Db.WriteInternal((WorkingKey, null));
            }
            else if (LegacyTurnEdits.Read(session, world.Config) is { } migrated)
            {
                try { PresetTemplateStore.MigrateConfig(world.Root, preset, migrated); }
                catch (Exception error) when (PresetLibrary.IsUnreadable(error)) { }
                PresetStore.SetWorking(backing, migrated);
                ReconcileLocked();
                LegacyTurnEdits.PreserveOriginal(session);
                return;
            }
            ReconcileLocked();
        }
    }

    private void ArchiveLegacyWorking(string stored)
    {
        if (session is null) return;
        session.Db.WriteInternal((AgentRun.Prefix + "legacy-editor/" + WorkspaceIds.New(), stored));
    }

    private void ReplaceView(JsonObject document)
    {
        config.Clear();
        foreach (var field in document) config[field.Key] = field.Value?.DeepClone();
    }

    private JsonObject ReadWorking()
    {
        EnsureReady();
        return PresetStore.ReadWorking(backing);
    }

    private JsonObject ReadRunnable()
    {
        if (session is null) return (JsonObject)config.DeepClone();
        return (JsonObject)world.Config.DeepClone();
    }

    private sealed class AuthorizeState
    {
        internal volatile bool Write;
    }

    // Validation is intentionally outside the storage transaction: a committed
    // working edit is durable even when it cannot become runnable yet. Only
    // declarative policy/schema failures are rejected inside the transaction;
    // semantic publication failures return an explicit unpublished diagnostic
    // and leave the last runnable version active.
    private string? CurrentDiagnostic(AuthorizeState state)
    {
        lock (editLock) return ReconcileLocked(state.Write);
    }

    private string? ReconcileLocked(bool strict = false, bool reconcileTemplates = true)
    {
        var working = PresetStore.ReadWorking(backing);
        var runnable = ReadRunnable();
        var candidate = (JsonObject)working.DeepClone();
        try
        {
            Validate(candidate, runnable, CancellationToken.None).GetAwaiter().GetResult();
        }
        catch (Exception error) when (IsValidationError(error))
        {
            if (session is not null) ReplaceView(working);
            if (strict && error is InvalidOperationException &&
                error.Message.Contains("Create a new preset to use the other format.", StringComparison.Ordinal))
                throw new InvalidOperationException("Unpublished working version saved; the last runnable preset remains active: " + error.Message, error);
            return "Unpublished working version: " + error.Message;
        }
        if (session is null)
        {
            if (!JsonNode.DeepEquals(working, candidate) || !JsonNode.DeepEquals(config, candidate))
            {
                PresetStore.SetBoth(backing, candidate, candidate);
                ReplaceView(candidate);
            }
            return null;
        }
        var workingDiff = !JsonNode.DeepEquals(working, candidate);
        var runnableDiff = !JsonNode.DeepEquals(world.Config, candidate);
        if (workingDiff || runnableDiff)
        {
            PresetStore.SetBoth(backing, candidate, candidate);
            var current = PresetStore.ReadWorking(backing);
            if (!JsonNode.DeepEquals(current, candidate)) ReplaceView(current);
        }
        if (runnableDiff)
        {
            var promoted = (JsonObject)candidate.DeepClone();
            world.CommitConfig(promoted);
            if (!JsonNode.DeepEquals(PresetStore.ReadWorking(backing), world.Config))
                PresetStore.SetBoth(backing, world.Config, world.Config);
        }
        // A valid preset repair unblocks any template working heads that were
        // waiting for preset publication. Promotion is idempotent and skips
        // invalid working heads so one damaged template cannot break the preset.
        if (reconcileTemplates) ReconcileTemplatesLocked();
        ReplaceView(PresetStore.ReadWorking(backing));
        return null;
    }

    private void ReconcileTemplatesLocked()
    {
        if (session is null) return;
        foreach (var role in AgentTemplate.Roles)
        {
            var path = PresetTemplateStore.Location(world.Root, preset, role);
            if (!File.Exists(path)) continue;
            try { _ = ReconcileTemplateLocked(role); }
            catch (Exception error) when (PresetLibrary.IsUnreadable(error)) { }
        }
    }

    private string? CurrentTemplateDiagnostic(string role, AuthorizeState state)
    {
        lock (editLock) return ReconcileTemplateLocked(role);
    }

    private string? ReconcileTemplateLocked(string role)
    {
        var path = PresetTemplateStore.Location(world.Root, preset, role);
        var working = PresetTemplateStore.ReadWorking(path);
        var runnable = PresetTemplateStore.ReadRunnable(path);
        var candidate = (JsonObject)working.DeepClone();
        try
        {
            if (candidate.GetString("role") != role)
                throw new ArgumentException("The template role does not match its file.");
            var workingUrl = candidate["url"] is { } workingUrlNode ? AssetUrlValue.Read(workingUrlNode) : "";
            if (workingUrl.Length == 0) throw new ArgumentException("The template URL is missing.");
            var runnableUrl = runnable["url"] is { } runnableUrlNode ? AssetUrlValue.Read(runnableUrlNode) : workingUrl;
            if (runnableUrl.Length == 0) runnableUrl = workingUrl;
            var presetWorking = PresetStore.ReadWorking(backing);
            var assigned = PresetLibrary.AssetReference(presetWorking.GetObject("agentTemplates"), role, AgentTemplate.BaseUrl(role));
            var contentChanged = !JsonNode.DeepEquals(candidate["name"], runnable["name"]) ||
                !JsonNode.DeepEquals(candidate["instructions"], runnable["instructions"]) || workingUrl != runnableUrl;
            string desiredUrl;
            if (PresetTemplateStore.IsLocalUrl(assigned)) desiredUrl = assigned;
            else if (PresetTemplateStore.IsLocalUrl(runnableUrl)) desiredUrl = runnableUrl;
            else if (PresetTemplateStore.IsLocalUrl(workingUrl)) desiredUrl = workingUrl;
            else if (contentChanged) desiredUrl = AgentTemplate.LocalUrl(preset, role, runnableUrl);
            else desiredUrl = runnableUrl;
            candidate["url"] = AssetUrlValue.Write(desiredUrl);
            var parsed = AgentTemplate.Parse(desiredUrl, candidate);
            if (parsed.Role != role) throw new ArgumentException("The template role does not match its file.");
            var normalized = parsed.Document();
            var presetDiagnostic = ReconcileLocked(false, reconcileTemplates: false);
            if (presetDiagnostic is { Length: > 0 })
                return "Unpublished template working version: Resolve preset diagnostics before assigning a template. " + presetDiagnostic;
            var configWorking = PresetStore.ReadWorking(backing);
            var currentAssigned = PresetLibrary.AssetReference(configWorking.GetObject("agentTemplates"), role, "");
            if (currentAssigned != desiredUrl)
            {
                if (session is null)
                {
                    var updated = (JsonObject)configWorking.DeepClone();
                    var references = updated.GetObject("agentTemplates");
                    if (references.Parent is null) updated["agentTemplates"] = references;
                    references[role] = AssetUrlValue.Write(desiredUrl);
                    PresetStore.SetBoth(backing, updated, updated);
                    ReplaceView(updated);
                }
                else
                {
                    var runnableConfig = (JsonObject)world.Config.DeepClone();
                    var updatedWorking = (JsonObject)configWorking.DeepClone();
                    var workingRefs = updatedWorking.GetObject("agentTemplates");
                    if (workingRefs.Parent is null) updatedWorking["agentTemplates"] = workingRefs;
                    workingRefs[role] = AssetUrlValue.Write(desiredUrl);
                    var runnableRefs = runnableConfig.GetObject("agentTemplates");
                    if (runnableRefs.Parent is null) runnableConfig["agentTemplates"] = runnableRefs;
                    runnableRefs[role] = AssetUrlValue.Write(desiredUrl);
                    PresetStore.SetBoth(backing, updatedWorking, runnableConfig);
                    world.CommitConfig((JsonObject)runnableConfig.DeepClone());
                    var committed = (JsonObject)world.Config.DeepClone();
                    PresetStore.SetBoth(backing, committed, committed);
                    ReplaceView(committed);
                }
            }
            if (!JsonNode.DeepEquals(working, normalized) || !JsonNode.DeepEquals(runnable, normalized))
                PresetTemplateStore.SetBoth(path, normalized, normalized);
            return null;
        }
        catch (Exception error) when (IsValidationError(error))
        {
            return "Unpublished template working version: " + error.Message;
        }
    }

    private string EnsureCatalog()
    {
        EnsureReady();
        return PresetTemplateStore.EnsureCatalog(world.Root, preset, ReadWorking(), plugins);
    }

    private async Task EnsureTemplateFileAsync(string role, CancellationToken ct)
    {
        EnsureReady();
        await templateGate.WaitAsync(ct);
        try
        {
            ct.ThrowIfCancellationRequested();
            var path = PresetTemplateStore.Location(world.Root, preset, role);
            var presetWorking = ReadWorking();
            var assigned = PresetLibrary.AssetReference(presetWorking.GetObject("agentTemplates"), role, AgentTemplate.BaseUrl(role));
            if (File.Exists(path))
            {
                try { PresetTemplateStore.EnsureStructure(path); }
                catch (Exception error) when (PresetLibrary.IsUnreadable(error))
                {
                    var repair = path + PresetTemplateStore.RepairBackupSuffix;
                    if (!File.Exists(repair)) File.Copy(path, repair);
                    ct.ThrowIfCancellationRequested();
                    var fallback = await AgentTemplate.Assigned(role, world, presetWorking, plugins, ct);
                    var repaired = fallback.Document();
                    PresetTemplateStore.Replace(path, (JsonObject)repaired.DeepClone(), (JsonObject)repaired.DeepClone());
                    return;
                }
                var runnable = PresetTemplateStore.ReadRunnable(path);
                var fileUrl = runnable["url"] is { } node ? AssetUrlValue.Read(node) : "";
                if (fileUrl == assigned || PresetTemplateStore.IsLocalUrl(assigned)) return;
                var backup = path + PresetTemplateStore.ReassignBackupSuffix;
                if (!File.Exists(backup)) File.Copy(path, backup);
                ct.ThrowIfCancellationRequested();
                var effective = await AgentTemplate.Assigned(role, world, presetWorking, plugins, ct);
                var document = effective.Document();
                PresetTemplateStore.Replace(path, (JsonObject)document.DeepClone(), (JsonObject)document.DeepClone());
                return;
            }
            ct.ThrowIfCancellationRequested();
            var template = await AgentTemplate.Assigned(role, world, presetWorking, plugins, ct);
            var created = template.Document();
            PresetTemplateStore.WriteNew(path, (JsonObject)created.DeepClone(), (JsonObject)created.DeepClone());
        }
        finally { templateGate.Release(); }
    }

    private static bool IsValidationError(Exception error) =>
        error is ArgumentException or UnauthorizedAccessException or InvalidOperationException or
            InvalidDataException or IOException or KeyNotFoundException or NotSupportedException;

    private JsonObject RequireWorkingSnapshot()
    {
        EnsureReady();
        return PresetStore.ReadWorking(backing);
    }

    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, (string Path, FileLease Lease)> handles = new(StringComparer.Ordinal);

    public void Dispose()
    {
        foreach (var handle in handles.Values) handle.Lease.Dispose();
        handles.Clear();
        gate.Dispose();
        templateGate.Dispose();
        if (temporary && backing.Length > 0)
        {
            try { File.Delete(backing); } catch { }
        }
    }

    private readonly SemaphoreSlim gate = new(1);
    private readonly SemaphoreSlim templateGate = new(1);
    private string Container => "minirp://containers/" + id;
    private string FileUrl(string path) => "minirp://files/" + id + "/" + Uri.EscapeDataString(path);
    private bool OwnsManaged(JsonObject args)
    {
        foreach (var key in new[] { "container", "file", "url" })
        {
            var value = args.GetString(key);
            if (value.Length == 0) continue;
            if (value == Container || value.StartsWith("minirp://files/" + id + "/", StringComparison.Ordinal) ||
                value.StartsWith("minirp://assets/minirp.preset/file-", StringComparison.Ordinal)) return true;
        }
        return false;
    }
    private static string TemplatePath(string role) => $"templates/{role}.library";
    private static readonly Dictionary<string, string> Templates = AgentTemplate.Roles.ToDictionary(TemplatePath);
    private static readonly string[] Paths = ["preset.library", "catalog.library", .. Templates.Keys];

    // Trace cards may show the host-defined names, never guest-supplied paths or handles.
    internal static JsonObject? TraceFilePath(string path) =>
        path is "templates" || Paths.Contains(path, StringComparer.Ordinal) ? new() { ["path"] = path } : null;

    internal AgentSkill Editing() => new("PresetEditing", "Edit this preset and its Agent templates.", new(),
        (_, _, _) => throw new InvalidOperationException(), Required: true,
        Important: "Verify every requested role template before completing setup. Use PluginDev for missing or new plugin assets.",
        Instructions: """
            In the manual Library (api.Storage.getLibraryAssetURL("manual", {})), read the content field of knowledge/preset-creation.
            "Edit and complete" contains the transaction helper and role-template example. Use "Regular preset" or "Ensemble" for the chosen mode, and "Templates and player settings" for appearance.
            """) { ManagedFiles = FileOperation, FileRipgrep = Ripgrep, FileLibraryResource = OpenLibrary,
                OwnsManagedArguments = OwnsManaged };

    private async Task<JsonNode?> FileOperation(string method, JsonObject args, CancellationToken ct)
    {
        EnsureReady();
        await gate.WaitAsync(ct);
        try
        {
            if (method is "entries" or "getFile" or "getDirectory" && args.GetString("container") != Container)
                throw new UnauthorizedAccessException("Choose this preset's container.");
            switch (method)
            {
                case "getContainer": return Container;
                case "entries":
                    return new JsonObject { ["files"] = new JsonArray(Paths.Select(path =>
                        (JsonNode)new JsonObject { ["path"] = path, ["file"] = FileUrl(path) }).ToArray()) };
                case "getFile":
                    var path = args.GetString("path");
                    if (!Paths.Contains(path)) throw new FileNotFoundException("Unknown preset file.");
                    return FileUrl(path);
                case "getDirectory":
                    var directory = args.GetString("path");
                    if (directory is not ("" or "templates")) throw new DirectoryNotFoundException("Unknown preset directory.");
                    return FileUrl(directory);
                case "stat":
                    var selected = args.GetString("file");
                    if (selected == FileUrl("") || selected == FileUrl("templates"))
                        return new JsonObject { ["path"] = selected == FileUrl("") ? "" : "templates", ["kind"] = "directory", ["size"] = 0 };
                    var item = Paths.FirstOrDefault(p => FileUrl(p) == selected)
                        ?? throw new UnauthorizedAccessException("Use a PathURL from this preset.");
                    if (item == "preset.library")
                        return new JsonObject { ["path"] = item, ["kind"] = "file", ["size"] = new FileInfo(backing).Length };
                    if (item == "catalog.library")
                    {
                        var catalogPath = EnsureCatalog();
                        return new JsonObject { ["path"] = item, ["kind"] = "file", ["size"] = new FileInfo(catalogPath).Length };
                    }
                    var templateRole = Templates[item];
                    await EnsureTemplateFileAsync(templateRole, ct);
                    var templatePath = PresetTemplateStore.Location(world.Root, preset, templateRole);
                    return new JsonObject { ["path"] = item, ["kind"] = "file", ["size"] = new FileInfo(templatePath).Length };
                case "rename": throw new UnauthorizedAccessException("Preset file names are managed by the host.");
                case "open":
                    var entry = Paths.FirstOrDefault(p => FileUrl(p) == args.GetString("file"))
                        ?? throw new UnauthorizedAccessException("Use a PathURL from this preset.");
                    var handle = "minirp://assets/minirp.preset/file-" + WorkspaceIds.New();
                    if (!handles.TryAdd(handle, (entry, new FileLease(Path.Combine(backing, entry), entry != "catalog.library"))))
                        throw new IOException("Unable to allocate preset handle.");
                    return handle;
                case "close":
                    if (!handles.TryRemove(args.GetString("url"), out var closed)) throw new UnauthorizedAccessException("Unknown preset handle.");
                    closed.Lease.Dispose();
                    return new JsonObject { ["closed"] = true };
                default: throw new ArgumentException("Unknown file operation.");
            }
        }
        finally { gate.Release(); }
    }

    private async Task<AgentLibraryBridge.Resource?> OpenLibrary(string url, CancellationToken ct)
    {
        if (!url.StartsWith("minirp://assets/minirp.preset/file-", StringComparison.Ordinal)) return null;
        EnsureReady();
        await gate.WaitAsync(ct);
        try
        {
            if (!handles.TryGetValue(url, out var opened)) throw new UnauthorizedAccessException("This preset handle is closed.");
            var state = new AuthorizeState();
            void Check(bool write)
            {
                state.Write = write;
                if (!handles.TryGetValue(url, out var current) || current.Path != opened.Path)
                    throw new UnauthorizedAccessException("This preset handle is closed.");
                if (world.PresetId != preset) throw new InvalidOperationException("The preset changed during editing.");
            }
            if (opened.Path == "preset.library")
            {
                // Real managed Library: every transaction commits directly to
                // the authoritative SQLite store and standard locks/observation
                // stay in the shared bridge path.
                return new AgentLibraryBridge.Resource([], Check,
                    ReadOnlyPath: backing,
                    DirectWrite: true,
                    Connect: () => new LibraryDb(backing, true),
                    LockPath: backing,
                    AccessBinding: new("preset", preset),
                    Policy: PresetStore.Policy,
                    Role: PresetStore.EditorRole,
                    Diagnostic: () => CurrentDiagnostic(state));
            }
            if (opened.Path == "catalog.library")
            {
                var catalogPath = EnsureCatalog();
                return new AgentLibraryBridge.Resource([], Check,
                    ReadOnlyPath: catalogPath,
                    DirectWrite: false,
                    LockPath: catalogPath,
                    AccessBinding: new("preset", preset),
                    Policy: PresetTemplateStore.CatalogPolicy,
                    Role: PresetStore.EditorRole);
            }
            var role = Templates[opened.Path];
            await EnsureTemplateFileAsync(role, ct);
            var templatePath = PresetTemplateStore.Location(world.Root, preset, role);
            return new AgentLibraryBridge.Resource([], Check,
                ReadOnlyPath: templatePath,
                DirectWrite: true,
                Connect: () => new LibraryDb(templatePath, true),
                LockPath: templatePath,
                AccessBinding: new("preset", preset),
                Policy: PresetTemplateStore.Policy,
                Role: PresetStore.EditorRole,
                Diagnostic: () => CurrentTemplateDiagnostic(role, state));
        }
        finally { gate.Release(); }
    }

    private async Task<JsonObject?> Ripgrep(JsonObject args, bool replace, CancellationToken ct)
    {
        var resource = await OpenLibrary(args.GetString("asset"), ct);
        if (resource is null) return null;
        var result = await resource.Ripgrep(args, replace, ct);
        if (replace && resource.Diagnostic?.Invoke() is { } diagnostic) result["diagnostic"] = diagnostic;
        return result;
    }

    private async Task Validate(JsonObject next, JsonObject config, CancellationToken ct)
    {
        bool Changed(string field) => !JsonNode.DeepEquals(next[field], config[field]);
        foreach (var field in next.Select(p => p.Key).Concat(config.Select(p => p.Key)).Distinct())
        {
            if (!Changed(field)) continue;
            if (field is not ("groupId" or "name" or "default_room_name" or "subtitle" or "world" or "phase" or "canon" or "chat_mode" or "search_enabled"
                or "ensemble" or "date_mode" or "sim_date" or "appearance" or "copilot" or "chat_agent" or "env_agent"
                or "agentTemplates" or "search_editor" or "page_editor" or "page_generator" or "stage" or "setup_status"))
                throw new ArgumentException("Cannot edit this field in the preset document: " + field);
        }
        if (Changed("setup_status"))
        {
            if (next.GetString("setup_status") != "complete") throw new ArgumentException("Only completion of a draft is allowed.");
            PresetDesign.RequireSetupChoices(config);
        }
        if (Changed("groupId"))
        {
            try { PrincipalGroup.FromPreset(world.PresetId, next); }
            catch (InvalidDataException error) { throw new ArgumentException("Invalid preset groupId.", error); }
        }
        if (Changed("name")) next["name"] = PresetDesign.Name(next.GetString("name"));
        if (Changed("default_room_name") && next.ContainsKey("default_room_name"))
        {
            if (next["default_room_name"] is not JsonValue roomName || !roomName.TryGetValue<string>(out var value))
                throw new ArgumentException("Use a string for default_room_name.");
            next["default_room_name"] = value.Trim().Length == 0 ? "" : PresetDesign.Name(value);
        }
        if (Changed("search_enabled") && (next["search_enabled"] is not JsonValue search || !search.TryGetValue<bool>(out _)))
            throw new ArgumentException("Use a boolean for search_enabled.");
        if (Changed("chat_mode") || Changed("ensemble"))
        {
            var target = config.DeepClone().AsObject();
            var mode = next.GetString("chat_mode");
            PresetDesign.SetExperience(target, new()
            {
                ["mode"] = mode, ["search_enabled"] = next["search_enabled"]?.DeepClone(),
                ["ensemble"] = next["ensemble"]?.DeepClone()
            }, () => world.ChatEntries(world.PresetId).Any());
            if (mode == "ensemble") next["ensemble"] = target["ensemble"]!.DeepClone();
            else if (Changed("ensemble")) throw new ArgumentException("Ensemble data needs ensemble mode.");
        }
        if (Changed("date_mode")) WorldCalendar.Configure(next, next.GetString("date_mode"), WorldCalendar.Today);
        if (Changed("sim_date")) WorldCalendar.RequireDate(next.GetString("sim_date"));
        if (Changed("copilot") && (next["copilot"] is not JsonObject copilot || copilot["enabled"] is not JsonValue enabled ||
            !enabled.TryGetValue<bool>(out _) || next.GetObject("copilot").GetString("player_prompt").Length > 16000))
            throw new ArgumentException("Provide a Copilot switch and up to 16,000 characters of instructions.");
        foreach (var (section, key) in new[] { ("chat_agent", "greeting_system_message"), ("env_agent", "chat_identity") })
        {
            if (!Changed(section)) continue;
            var previous = config.GetObject(section);
            var document = next[section] as JsonObject ?? throw new ArgumentException("Expected Agent settings.");
            if (document.Select(e => e.Key).Concat(previous.Select(e => e.Key)).Any(field =>
                    field != key && !JsonNode.DeepEquals(document[field], previous[field])))
                throw new ArgumentException("Edit system instructions through the assigned template Library.");
            var text = document.GetString(key);
            if (key == "chat_identity")
            {
                if (string.IsNullOrWhiteSpace(text)) document.Remove(key);
                else document[key] = PresetDesign.Name(text);
            }
        }
        if (Changed("agentTemplates"))
        {
            var roles = next.GetObject("agentTemplates");
            if (roles.Count != AgentTemplate.Roles.Length) throw new ArgumentException("Keep all Agent roles.");
            foreach (var role in AgentTemplate.Roles)
            {
                var url = AssetUrlValue.Read(roles[role]);
                if (url == PresetLibrary.AssetReference(config.GetObject("agentTemplates"), role)) continue;
                if ((await AgentTemplate.Resolve(url, world, next, plugins, ct)).Role != role)
                    throw new ArgumentException("Choose a declared template with the matching role.");
            }
        }
        if (Changed("appearance")) await ValidateAppearance(next, config, ct);
        ct.ThrowIfCancellationRequested();
    }

    private async Task ValidateAppearance(JsonObject next, JsonObject config, CancellationToken ct)
    {
        var value = next["appearance"] as JsonObject ?? throw new ArgumentException("Expected appearance settings.");
        var background = PresetLibrary.AssetReference(value, "background_url");
        if (background != "" && background != PresetLibrary.AssetReference(config.GetObject("appearance"), "background_url"))
            (plugins ?? throw new InvalidOperationException("Preset assets are unavailable.")).RequirePresetBackground(background, world.PresetId);
        if (value.ContainsKey("background_blur") &&
            (value["background_blur"] is not JsonValue blur || !blur.TryGetValue<bool>(out _)))
            throw new ArgumentException("Use a boolean for background_blur.");
        var color = value.GetString("theme_color");
        if (color.Length == 0) value.Remove("theme_color");
        else if (color.Length == 7 && color[0] == '#' && color[1..].All(char.IsAsciiHexDigit))
            value["theme_color"] = color.ToUpperInvariant();
        else throw new ArgumentException("Provide a #RRGGBB theme color or an empty string.");
        var previous = PresetAvatars.Entries(config);
        foreach (var (character, avatar) in PresetAvatars.Entries(next).ToArray())
        {
            if (JsonNode.DeepEquals(avatar, previous[character])) continue;
            var url = AssetUrlValue.Read(avatar);
            await PresetAvatars.Set(world, next, character, url,
                source => (session?.Assets ?? throw new InvalidOperationException("Preset assets are unavailable.")).Open(source, new()), ct);
        }
    }
}
