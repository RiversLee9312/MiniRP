using System.Text.Json.Nodes;
using System.IO.Enumeration;

namespace MiniRP.Core;

public sealed partial class AgentSession
{
    internal const string LibraryLocators = AgentRun.Prefix + "library-locators/";

    private sealed class TurnTools(
        AgentSession session, AgentRun run, ContextBudget budget, bool checkpointBranch,
        Func<bool>? submitted, Func<bool>? finishAfterTool, InteractiveRun? interaction)
    {
        internal async Task<string> GetLibraryAssetURL(AgentSkill.Turn enabled, string kind, JsonObject scope, CancellationToken ct)
        {
            var (url, resource) = await ResolveLibrary(enabled, kind, scope, ct);
            if (resource is null) return url!;
            var locator = new JsonObject
            {
                ["kind"] = kind,
                ["scope"] = new JsonObject((resource.LocatorScope ?? scope).OrderBy(pair => pair.Key, StringComparer.Ordinal)
                    .Select(pair => new KeyValuePair<string, JsonNode?>(pair.Key, pair.Value?.DeepClone())))
            };
            if (resource.RoomObservation is { } observation)
            {
                locator["room"] = observation.Room;
                if (observation.Observation is { } observationId) locator["observation"] = observationId;
            }
            var content = JsonValues.Serialize(locator);
            var id = ContentHash.Hex(System.Text.Encoding.UTF8.GetBytes(run.SessionId + "\n" + content));
            ct.ThrowIfCancellationRequested();
            session.Db.WriteInternal((LibraryLocators + id, content));
            return AgentLibraryBridge.LocatorPrefix + id;
        }

        internal JsonObject ListLibraries(AgentSkill.Turn enabled, CancellationToken ct) =>
            LibraryDiscovery.Directory(enabled.AllowsLibrary ? DiscoverLibraries(enabled, ct) : [], checkpointBranch);

        private IEnumerable<LibraryDiscovery.Entry> DiscoverLibraries(AgentSkill.Turn enabled, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            var watchSession = session.Db.Path != ":memory:";
            yield return new("memory", "Session memory", new(), Write: true, Watch: watchSession);
            yield return new("history", "Session history", new(), Watch: watchSession);
            yield return new("flows", "Flow values", new());
            if (session.bindings.Assets is { } assets)
            {
                yield return new("catalog", "Plugin library catalog", new());
                if (assets.KnowledgeLibraryContext is { } knowledge)
                    yield return new("knowledge", "Knowledge", ContextScope(knowledge),
                        Write: assets.CanTransformLibrary("knowledge"), Watch: true);
                if (!checkpointBranch && assets.SearchCacheLibraryContext is { } research)
                    yield return new("searchCache", "Search cache", ContextScope(research), Watch: assets.CanWatchResearch);
                if (assets.CanReadManual)
                    yield return new("manual", "Development manual", new());
            }
            foreach (var entry in enabled.ListDataLibraries(ct)) yield return entry;
        }

        private static JsonObject ContextScope(string context) => new() { ["context"] = context };

        private async Task<(string? Url, AgentLibraryBridge.Resource? Projection)> ResolveLibrary(
            AgentSkill.Turn enabled, string kind, JsonObject scope, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            if (!enabled.AllowsLibrary) throw new UnauthorizedAccessException("Activate the Library Skill first.");
            if (kind is "world" or "chats")
            {
                if (kind == "chats" && scope.GetString("view") is not ("directory" or "manage" or "history"))
                    throw new ArgumentException("Choose a chats view listed by Storage.listLibraries().");
                var resource = await enabled.TryGetDataLibrary(kind, scope, ct) ??
                    throw new UnauthorizedAccessException("This Library is unavailable. Check Storage.listLibraries() for the current context.");
                return (null, resource);
            }
            if (kind is "knowledge" or "searchCache")
            {
                if (scope.Count != 1 || scope.GetString("context") is not ("room" or "preset"))
                    throw new ArgumentException("Choose a room or preset context from Storage.listLibraries().");
                var assets = session.bindings.Assets;
                var context = kind == "knowledge" ? assets?.KnowledgeLibraryContext : assets?.SearchCacheLibraryContext;
                if (scope.GetString("context") != context)
                    throw new UnauthorizedAccessException("This Library context is unavailable.");
            }
            else LibraryDiscovery.RequireFixedScope(scope);
            return (kind switch
            {
                "knowledge" => KnowledgeLibrary(),
                "manual" => ManualLibrary(),
                "memory" or "history" or "searchCache" or "catalog" or "flows" => SessionLibrary(kind),
                _ => throw new ArgumentException("Unknown Library kind. Check Storage.listLibraries().")
            }, null);
        }
        public bool SentReply { get; private set; }
        public bool HasEnded => SentReply || submitted?.Invoke() == true || finishAfterTool?.Invoke() == true;
        public HostPort Port => session.model.Port;
        public MemoryDb Database => session.Db;
        public string KnowledgeLibrary()
        {
            var assets = session.bindings.Assets ?? throw new UnauthorizedAccessException("Asset access is unavailable.");
            return assets.KnowledgeLibrary();
        }
        public string ManualLibrary() => (session.bindings.Assets ?? throw new UnauthorizedAccessException("Asset access is unavailable.")).ManualLibrary();
        public string SessionLibrary(string kind) => kind switch
        {
            "catalog" when session.bindings.Assets is not null => "minirp://assets/minirp.session/catalog",
            "searchCache" when !checkpointBranch && session.bindings.Assets is { } assets => assets.SearchCacheLibrary(),
            "memory" => AgentSessionLibrary.MemoryUrl,
            "history" => AgentSessionLibrary.HistoryUrl,
            "flows" => AgentFlowLibrary.Url,
            _ => throw new UnauthorizedAccessException("This session library is unavailable.")
        };
        public AgentLibraryBridge Library(AgentSkill.Turn enabled, AgentFileBridge files) => Library(() => enabled, files);
        public AgentLibraryBridge Library(Func<AgentSkill.Turn> authority, AgentFileBridge files) => new(async (url, ct) =>
        {
            var enabled = authority();
            files.Require(url, ResourceAccess.Read);
            AgentLibraryBridge.Resource Restricted(AgentLibraryBridge.Resource resource)
            {
                var authorized = resource with { Authorize = writing =>
                {
                    files.Require(url, writing ? ResourceAccess.Read | ResourceAccess.Write : ResourceAccess.Read);
                    resource.Authorize?.Invoke(writing);
                }};
                return checkpointBranch ? authorized with { DirectWrite = false, PublishProjection = null } : authorized;
            }
            if (!enabled.AllowsLibrary) throw new UnauthorizedAccessException("Activate the Library Skill first.");
            if (await Projection(enabled, url, ct) is { } projection) return Restricted(projection);
            if (enabled.LibraryReference(url) is { } reference)
                return Restricted(new(await LibraryDb.ReadBytes(reference, MessageAttachments.MaxAssetBytes, ct),
                    Authorize: _ => reference.Authorize?.Invoke(), AccessBinding: reference.AccessBinding));
            if (await enabled.LibraryFile(url, ct) is { } file) return Restricted(file);
            var assets = session.bindings.Assets ?? throw new UnauthorizedAccessException("Asset access is unavailable.");
            var resource = await assets.LibraryResource(url, ct);
            if (!checkpointBranch && session.Db.Path != ":memory:")
            {
                if (resource.RoomObservation is { } roomView)
                    resource = resource with { DurableChanges = FlowOrigin.RoomChanges(run.Execution.Subject, roomView, url) };
                else if (resource.PresetObservation is { } presetView)
                    resource = resource with { DurableChanges = FlowOrigin.PresetChanges(run.Execution.Subject, presetView, url) };
            }
            return Restricted(resource);
        });
        private async Task<AgentLibraryBridge.Resource?> Projection(AgentSkill.Turn enabled, string url, CancellationToken ct)
        {
            if (url == AgentFlowLibrary.Url)
                return (session.HookBus?.FlowValuesResource(session) ?? AgentFlowLibrary.Empty()) with
                { AccessBinding = new("session", run.SessionId) };
            if (url == "minirp://assets/minirp.session/catalog") return (session.bindings.Assets ?? throw new UnauthorizedAccessException()).PluginLibraryCatalog();
            if (url == PluginDevelopmentDocs.Library && ManualLibrary() == url) return new(PluginDevelopmentDocs.LibraryImage());
            if (await enabled.StateResource(url, ct) is { } state) return state;
            if (ResearchAssets.IsLibraryUrl(url))
            {
                if (checkpointBranch || session.bindings.Assets is not { } assets)
                    throw new UnauthorizedAccessException("This research context is unavailable.");
                var resource = await assets.LibraryResource(url, ct);
                if (session.Db.Path != ":memory:")
                {
                    if (resource.RoomObservation is { } source)
                        return resource with { DurableChanges = FlowOrigin.RoomChanges(run.Execution.Subject, source, url) };
                    if (resource.PresetObservation is { } view)
                        return resource with { DurableChanges = FlowOrigin.PresetChanges(run.Execution.Subject, view, url) };
                }
                return resource;
            }
            if (url == AgentSessionLibrary.MemoryUrl || url == AgentSessionLibrary.HistoryUrl)
            {
                var history = url == AgentSessionLibrary.HistoryUrl;
                var view = history ? SessionLibraryView.History : SessionLibraryView.Memory;
                return AgentSessionLibrary.Open(session.Db, history, checkpointBranch) with
                {
                    AccessBinding = new("session", run.SessionId),
                    DurableChanges = !checkpointBranch && session.Db.Path != ":memory:" ? FlowOrigin.SessionChanges(run.Execution.Subject, view) : null
                };
            }
            if (url.StartsWith(AgentLibraryBridge.LocatorPrefix, StringComparison.Ordinal))
            {
                var id = url[AgentLibraryBridge.LocatorPrefix.Length..];
                if (id.Length != 64 || !id.All(char.IsAsciiHexDigit) || session.Db.Get(LibraryLocators + id) is not { } saved)
                    throw new ToolFailure("This Library reference is unavailable in the current session.", "library_reference_expired",
                        "availability", "Use Storage.getLibraryAssetURL with the original kind and scope to obtain a new reference.");
                var locator = JsonValues.ParseObject(saved);
                // Old room locators can still name the facts view. Resolve the saved scope
                // against today's grants without allowing new lookups by the retired name.
                var resource = await enabled.TryGetDataLibrary(locator.GetString("kind"), locator.GetObject("scope"), ct) ??
                    throw new UnauthorizedAccessException("This library is unavailable.");
                if (locator.ContainsKey("room") && locator.GetString("room") != resource.RoomObservation?.Room)
                    throw new UnauthorizedAccessException("This Library belongs to a different room.");
                if (locator.ContainsKey("observation") && locator.GetString("observation") != resource.RoomObservation?.Observation)
                    throw new UnauthorizedAccessException("This Library belongs to a different chat audience.");
                if (checkpointBranch) resource = resource with { ObservationPath = null, PrepareWatch = null };
                if (resource.RoomObservation is { } watched && !checkpointBranch && session.Db.Path != ":memory:")
                    return resource with { DurableChanges = FlowOrigin.RoomChanges(run.Execution.Subject, watched, url) };
                return resource;
            }
            return null;
        }

        public Task<JsonNode?> RipgrepWithPacing(AgentSkill.Turn enabled, AgentFileBridge bridge, AgentLibraryBridge libraries, bool replace, JsonObject args, CancellationToken ct) =>
            session.Pacing is { } gate
                ? gate.Execute(RoomPacing.Effect.None, () => Ripgrep(enabled, bridge, libraries, args, replace, ct), ct,
                    session.CanRunDuringCopilotResponse, session.RunsWhileRoomPaused, session.PacingRole, session.PacingSessionId)
                : Ripgrep(enabled, bridge, libraries, args, replace, ct);

        private async Task<JsonNode?> Ripgrep(AgentSkill.Turn enabled, AgentFileBridge bridge, AgentLibraryBridge libraries, JsonObject args, bool replace, CancellationToken ct)
        {
            if (checkpointBranch && replace)
                throw new UnauthorizedAccessException("Checkpoint resources are read-only.");
            if (bridge.IsWorkspace(args.GetString("path", args.GetString("asset"))))
                return await bridge.SearchWorkspace(args, replace, ct);
            if (!args.ContainsKey("path"))
            {
                var url = args.GetString("asset");
                if (ExecOutputStore.IsUrl(url))
                {
                    if (replace) throw new UnauthorizedAccessException("Exec output Assets are read-only.");
                    if (args.ContainsKey("string") || args.ContainsKey("blob"))
                        throw new ArgumentException("Specify one search target.");
                    var output = ExecOutputStore.Open(session.Db, url);
                    return StorageSession.RipgrepImage(System.Text.Encoding.UTF8.GetBytes(output.Text), args, false, ct).Result;
                }
                bridge.Require(url, replace ? ResourceAccess.Read | ResourceAccess.Write : ResourceAccess.Read);
                const string resultPrefix = "minirp://assets/minirp.session/result-";
                if (url.StartsWith(resultPrefix, StringComparison.Ordinal))
                {
                    var id = url[resultPrefix.Length..];
                    if (replace || !WorkspaceIds.IsValid(id) || args.ContainsKey("string") || args.ContainsKey("blob"))
                        throw new UnauthorizedAccessException("This retained result is read-only.");
                    var text = session.RetainedResult(id) ?? throw new UnauthorizedAccessException("The retained result is unavailable.");
                    return StorageSession.RipgrepImage(System.Text.Encoding.UTF8.GetBytes(text), args, false, ct).Result;
                }
                if (SearchCache.IsManagedLibraryUrl(url) && !enabled.AllowsLibrary)
                    throw new UnauthorizedAccessException("Activate the Library Skill first.");
                if (enabled.AllowsLibrary && await Projection(enabled, url, ct) is not null)
                {
                    if (args.ContainsKey("string") || args.ContainsKey("blob")) throw new ArgumentException("Specify one search target.");
                    return await libraries.Ripgrep(url, args, replace, ct);
                }
                if (enabled.LibraryReference(url) is { } reference)
                {
                    if (!enabled.AllowsLibrary || replace || args.ContainsKey("string") || args.ContainsKey("blob"))
                        throw new UnauthorizedAccessException("Search this Skill reference with read access.");
                    var image = await LibraryDb.ReadBytes(reference, MessageAttachments.MaxAssetBytes, ct);
                    reference.Authorize?.Invoke();
                    return StorageSession.RipgrepImage(image, args, false, ct).Result;
                }
                var assets = session.bindings.Assets ?? throw new UnauthorizedAccessException("Asset access is unavailable.");
                if (url.StartsWith(PresetKnowledge.Prefix, StringComparison.Ordinal) && url == assets.KnowledgeLibrary())
                {
                    if (!enabled.AllowsLibrary || args.ContainsKey("string") || args.ContainsKey("blob"))
                        throw new UnauthorizedAccessException("Search this library with read access.");
                    return await libraries.Ripgrep(url, args, replace, ct);
                }
                return await enabled.RipgrepFile(args, replace, ct) ?? await assets.Ripgrep(args, replace, ct, enabled.AllowsLibrary ? libraries : null);
            }
            var pathAssets = session.bindings.Assets ?? throw new UnauthorizedAccessException("Asset access is unavailable.");
            var path = args.GetString("path");
            if (path.Length == 0 || args.ContainsKey("asset") || args.ContainsKey("blob") || args.ContainsKey("string"))
                throw new ArgumentException("Supply one PathURL.");
            var info = await bridge.Call("containerFS.stat", new() { ["url"] = path }, ct);
            if (info.GetString("kind") == "directory") return await RipgrepDirectory(enabled, pathAssets, bridge, libraries, path, info.GetString("path"), args, replace, ct);
            return await RipgrepFile(enabled, pathAssets, bridge, libraries, path, args, replace, ct);
        }

        private static async Task<JsonNode?> RipgrepFile(AgentSkill.Turn enabled, AgentAssets assets, AgentFileBridge bridge, AgentLibraryBridge libraries, string path,
            JsonObject args, bool replace, CancellationToken ct)
        {
            foreach (var edit in args.GetArray("edits"))
                if (edit is JsonObject item && item.ContainsKey("path") && item.GetString("path") != path)
                    throw new UnauthorizedAccessException("The edit targets a different path.");
            var opened = await bridge.Call("containerFS.open", new() { ["url"] = path,
                ["access"] = replace ? new JsonArray("read", "write") : new JsonArray("read") }, ct);
            var url = JsonValues.GetText(opened);
            if (url.Length == 0) throw new IOException("Unable to open the file.");
            try
            {
                var request = (JsonObject)args.DeepClone();
                request.Remove("path");
                request["asset"] = url;
                var result = await enabled.RipgrepFile(request, replace, ct) ?? await assets.Ripgrep(request, replace, ct, enabled.AllowsLibrary ? libraries : null);
                foreach (var match in result.GetArray("matches").OfType<JsonObject>()) match["path"] = path;
                foreach (var file in result.GetArray("files").OfType<JsonObject>()) { file.Remove("asset"); file["path"] = path; }
                return result;
            }
            finally { await bridge.Call("containerFS.close", new() { ["url"] = url }, CancellationToken.None); }
        }

        private static async Task<JsonNode?> RipgrepDirectory(AgentSkill.Turn enabled, AgentAssets assets, AgentFileBridge bridge, AgentLibraryBridge libraries, string path,
            string directory, JsonObject args, bool replace, CancellationToken ct)
        {
            if (!path.StartsWith("minirp://files/", StringComparison.Ordinal)) throw new ArgumentException("Invalid PathURL.");
            var parts = path["minirp://files/".Length..].Split('/', 2);
            if (parts.Length != 2 || !WorkspaceIds.IsValid(parts[0])) throw new ArgumentException("Invalid PathURL.");
            var container = "minirp://containers/" + parts[0];
            var targets = new List<string>();
            var pending = new Stack<string>();
            pending.Push(directory);
            while (pending.TryPop(out var current))
            {
                var page = await bridge.Call("containerFS.list", new() { ["url"] = container, ["path"] = current }, ct);
                foreach (var item in page!.AsArray())
                {
                    var name = item.GetString("path");
                    if (item.GetString("kind") == "directory") { pending.Push(name); continue; }
                    bool Matches(string key) => args.GetArray(key).Any(value => FileSystemName.MatchesSimpleExpression(JsonValues.GetText(value), name, false));
                    if (Matches("exclude") || args.GetArray("include").Count > 0 && !Matches("include")) continue;
                    targets.Add(item.GetString("url"));
                }
            }
            if (replace)
            {
                var edits = args.GetArray("edits");
                var files = edits.Select(edit => edit.GetString("path")).Distinct(StringComparer.Ordinal).ToArray();
                if (files.Length == 0 || files.Any(file => file.Length == 0 || !targets.Contains(file, StringComparer.Ordinal)))
                    throw new ArgumentException("Each directory edit must target an included file.");
                var prepared = new List<(string Path, JsonObject Request)>();
                var changes = 0;
                foreach (var file in files)
                {
                    var request = (JsonObject)args.DeepClone();
                    request["edits"] = new JsonArray(edits.Where(edit => edit.GetString("path") == file)
                        .Select(edit => edit!.DeepClone()).ToArray());
                    request["dryRun"] = true;
                    JsonNode? preview;
                    try { preview = await RipgrepFile(enabled, assets, bridge, libraries, file, request, true, ct); }
                    catch (Exception error) when (error is not OperationCanceledException)
                    { throw new IOException("Ripgrep preflight failed for " + file, error); }
                    changes = checked(changes + preview.GetInt32("changes"));
                    prepared.Add((file, request));
                }
                if (!args.GetBoolean("dryRun")) foreach (var (file, request) in prepared)
                {
                    request["dryRun"] = false;
                    try { await RipgrepFile(enabled, assets, bridge, libraries, file, request, true, ct); }
                    catch (Exception error) when (error is not OperationCanceledException)
                    { throw new IOException("Ripgrep commit failed for " + file + "; earlier files may already be committed.", error); }
                }
                return new JsonObject { ["changes"] = changes };
            }
            var offset = args.GetInt32("offset");
            var limit = args.GetInt32("limit", 100);
            if (offset < 0 || limit is < 1 or > 10000) throw new ArgumentException("Invalid search page.");
            var total = 0; var filesMatched = 0; var matches = new JsonArray(); var filesPage = new JsonArray();
            foreach (var file in targets)
            {
                ct.ThrowIfCancellationRequested();
                var request = (JsonObject)args.DeepClone();
                request["offset"] = Math.Max(0, offset - total);
                request["limit"] = Math.Max(1, limit - matches.Count);
                if (matches.Count == limit) request["mode"] = "count";
                var page = await RipgrepFile(enabled, assets, bridge, libraries, file, request, false, ct);
                var count = page.GetInt32("total");
                total = checked(total + count);
                if (count > 0)
                {
                    if (filesMatched >= offset && filesPage.Count < limit)
                        filesPage.Add((JsonNode)new JsonObject { ["path"] = file, ["count"] = count });
                    filesMatched++;
                }
                foreach (var item in page.GetArray("matches")) matches.AddNode(item!.DeepClone());
            }
            var result = new JsonObject { ["matches"] = matches, ["total"] = total };
            if (args.GetString("mode") == "files")
            {
                result["files"] = filesPage; result["fileCount"] = filesMatched;
                if ((long)offset + filesPage.Count < filesMatched) result["nextOffset"] = offset + filesPage.Count;
            }
            else if (args.GetString("mode") != "count" && (long)offset + matches.Count < total)
                result["nextOffset"] = offset + matches.Count;
            return result;
        }
        public async Task<string> FormatCodeResult(JsonNode? result, CancellationToken ct)
        {
            if (checkpointBranch) return JsonValues.Serialize(result);
            var plain = result is JsonValue scalar && scalar.TryGetValue<string>(out _);
            var text = plain ? JsonValues.GetText(result) : JsonValues.Serialize(result);
            var limit = Math.Clamp(budget.Hard / 8, 128, 7333);
            if (ContextBudget.Text(text) <= limit) return text;

            var preview = CompactionPlan.FitText(text, limit / 2, "");
            var reply = session.bindings.Assets is { } assets && session.profile.Plugins != PluginAccess.None
                ? await assets.Output.Store(text, plain ? "exec-output.txt" : "exec-output.json",
                    plain ? "text/plain" : "application/json", null, ct)
                : new JsonObject { ["instruction"] = "The result was shortened. Use exec to return a smaller selection." };
            if (reply.ContainsKey("asset_url"))
                reply["instruction"] = "Use await api.Ripgrep.search({asset: url, pattern}) inside exec to inspect matching parts of the saved result.";
            reply["preview"] = preview;
            reply["total_chars"] = text.Length;
            if (result is JsonObject item && item["diagnostic"] is JsonObject diagnostic)
                reply["diagnostic"] = diagnostic.DeepClone();
            if (result.GetObject("verification")["diagnostic"] is JsonObject verification)
                reply["verification_diagnostic"] = verification.DeepClone();
            return JsonValues.Serialize(PluginRuntime.PublicResult(reply));
        }

        public (PendingTool Tool, JsonObject Journal, CancellationTokenSource Cancellation) Start(
            AgentSkill.Turn enabled, JsonNode? call, string name, string id, bool last,
            Func<string, string, ReplyCheckpoint>? roomPost, CancellationToken lifetime, string? skill = null, string? parent = null,
            Func<CancellationToken, Task<JsonNode?>>? native = null, Func<JsonNode?, string>? traceResult = null,
            bool executionOwned = false)
        {
            var offered = native is not null || enabled.Offers(name, skill);
            var owner = native is null ? enabled.OwnerOf(name, skill) : skill;
            var policy = native is null ? enabled.Behavior(name, skill) : new SkillBehavior(SessionState: true, Result: SkillResult.Contract);
            var cancellation = CancellationTokenSource.CreateLinkedTokenSource(lifetime);
            var journal = run.Start(id, name, cancellation, interaction?.Id, parent);
            // Model ToolCall IDs may repeat across turns or collide with transcript block IDs.
            var block = journal.GetString("id");
            void Trace(string phase, string text, bool plain = false)
            {
                if (!offered) return;
                var source = native is null ? enabled.TraceSource(name, skill) : new JsonObject { ["kind"] = "native", ["skill"] = skill };
                var item = ToolEvent(block, name, phase, text, source, plain);
                if (phase == ToolPresentation.Arguments && session.traceDatabase is not null)
                {
                    item[RunTraceJournal.Database] = session.traceDatabase;
                    item[RunTraceJournal.Call] = block;
                }
                if (phase == ToolPresentation.Arguments && executionOwned) item[ToolTrace.ExecutionOwned] = true;
                if (native is null && enabled.Presentation(name, phase, text, plain, skill) is { } presentation)
                {
                    item[ToolPresentation.DisplayKey(phase)] = presentation.Display;
                    item[ToolPresentation.ReferenceKey(phase)] = presentation.Reference;
                }
                session.emit(item);
            }
            Task<ToolCompletion> InvokeTool() =>
                Invoke(enabled, call, name, owner, policy, last, roomPost, cancellation, journal, native, traceResult);

            void Report(ToolCompletion result) => Trace(ToolPresentation.Result,
                traceResult is not null && result.Rejected && !result.Plain
                    ? TraceStatus(AgentRun.TerminalStatus.Failed) : result.Text, result.Plain);
            Trace(ToolPresentation.Arguments, call.GetObject("function").GetString("arguments"));
            // A synchronous platform adapter must never occupy the session scheduler.
            var work = policy.SessionState ? AgentRunService.Execute(InvokeTool) : Task.Run(InvokeTool);
            return (new(id, name, work, Report), journal, cancellation);
        }

        private JsonObject ToolEvent(string block, string name, string phase, string text, JsonObject? source, bool plain = false)
        {
            var start = phase == ToolPresentation.Arguments;
            var item = new JsonObject { ["kind"] = start ? "tool_start" : "tool_end",
                ["agent"] = session.Name, ["block"] = block, ["name"] = name,
                [start ? "arguments" : "text"] = text, [ToolTrace.Source] = source?.DeepClone() };
            if (start && run.LastMeasurement is { } request) item["_measurement"] = request.DeepClone();
            if (!start) item[ToolTrace.ResultPlain] = plain;
            return item;
        }

        // Persist these events in the transcript journal without writing another
        // call receipt to the session SQLite file, which may itself be the target
        // of an open Library transaction.
        internal Action<AgentRun.TerminalStatus> ObserveNative(string skill, string name, string? id = null)
        {
            var finish = StartNativeTrace(skill, name, null, id);
            return status => finish(status, null);
        }

        internal Action<AgentRun.TerminalStatus, JsonObject?> StartNativeTrace(string skill, string name,
            JsonObject? arguments, string? id = null)
        {
            var block = id ?? WorkspaceIds.New();
            var source = new JsonObject { ["kind"] = "native", ["skill"] = skill };
            var start = ToolEvent(block, name, ToolPresentation.Arguments, arguments is null ? "{}" : JsonValues.Serialize(arguments), source);
            start[ToolTrace.ExecutionOwned] = true;
            session.emit(start);
            var finished = 0;
            return (status, details) =>
            {
                if (Interlocked.Exchange(ref finished, 1) != 0) return;
                session.emit(ToolEvent(block, name, ToolPresentation.Result, TraceStatus(status, details), source));
            };
        }

        private static string TraceStatus(AgentRun.TerminalStatus status, JsonObject? details = null)
        {
            details ??= new();
            details["status"] = AgentRun.StatusName(status);
            return JsonValues.Serialize(details);
        }

        private async Task<ToolCompletion> Invoke(AgentSkill.Turn enabled, JsonNode? call, string name, string? owner, SkillBehavior policy, bool last,
            Func<string, string, ReplyCheckpoint>? roomPost,
            CancellationTokenSource cancellation, JsonObject journal, Func<CancellationToken, Task<JsonNode?>>? native,
            Func<JsonNode?, string>? traceResult = null)
        {
            var token = cancellation.Token;
            try
            {
                JsonNode? result;
                var failed = false;
                try
                {
                    token.ThrowIfCancellationRequested();
                    var args = ToolDiagnostics.ReadArguments(call.GetObject("function").GetString("arguments", "{}"));
                    if (policy.Terminal && !last)
                        throw new ToolFailure("A submission must be the final tool in its batch. No changes submitted.",
                            "submission_order", "execution", "Make any prerequisite calls first. Submit last.");
                    if (HasEnded)
                        throw new ToolFailure("Submission must be the final tool in a batch.",
                            "submission_order", "execution", "Make any prerequisite calls before the submission.");

                    var priorAttachments = AgentMessageAttachments.Current.Value;
                    var priorRoomPost = RoomPost.Value;
                    AgentMessageAttachments.Current.Value = policy.Attachments
                        ? AgentMessageAttachments.Read(args, session.bindings.Assets) : null;
                    RoomPost.Value = (roomPost, run.LastMeasurement);
                    try
                    {
                        Task<JsonNode?> Execute() => native is null ? enabled.Invoke(name, args, token, owner) : native(token);
                        result = ToolDiagnostics.AnnotateResult(name, owner, !policy.SkipPacing && session.Pacing is { } gate
                            ? await gate.Execute(policy.Effect, Execute, token, session.CanRunDuringCopilotResponse,
                                session.RunsWhileRoomPaused, session.PacingRole, session.PacingSessionId)
                            : await Execute(), policy.Result);
                    }
                    finally
                    {
                        AgentMessageAttachments.Current.Value = priorAttachments;
                        RoomPost.Value = priorRoomPost;
                    }
                }
                catch (Exception error) when (error is not OperationCanceledException || !token.IsCancellationRequested)
                {
                    failed = true;
                    result = ToolDiagnostics.FromException(name, owner, error);
                }
                if (policy.Effect == RoomPacing.Effect.Post && session.Name == "ChatAgent" && session.Pacing?.IsEnsemble != true &&
                    finishAfterTool is null && submitted is null && result.GetBoolean("sent"))
                    SentReply = true;
                failed |= policy.Result != SkillResult.Contract && result is JsonObject diagnostic && diagnostic["diagnostic"] is not null;
                var text = traceResult is not null ? (failed ? TraceStatus(AgentRun.TerminalStatus.Failed) : traceResult(result))
                    : !checkpointBranch && policy.Result != SkillResult.Structured && result is JsonValue value
                        ? value.ToString() : JsonValues.Serialize(result);
                var plain = traceResult is null && result is JsonValue scalar && scalar.TryGetValue<string>(out var rawText) && rawText == text;
                run.Finish(journal, failed ? AgentRun.TerminalStatus.Failed : AgentRun.TerminalStatus.Completed,
                    text, plain);
                return new(text, plain, result, failed && result is JsonObject issue && issue["error"] is JsonValue);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                run.Finish(journal, AgentRun.TerminalStatus.Cancelled, "Tool call cancelled.");
                return new("Tool call cancelled.", true, JsonValues.Error("Tool call cancelled.", "cancelled"), true);
            }
            catch (Exception error)
            {
                run.Finish(journal, AgentRun.TerminalStatus.Failed,
                    traceResult is null ? error.Message : TraceStatus(AgentRun.TerminalStatus.Failed));
                throw;
            }
            finally { cancellation.Dispose(); }
        }
    }
}
