using System.Text.Json.Nodes;
using System.IO.Enumeration;

namespace MiniRP.Core;

public sealed partial class AgentSession
{
    private sealed class TurnTools(
        AgentSession session, AgentRun run, ContextBudget budget, bool checkpointBranch,
        Func<bool>? submitted, Func<bool>? finishAfterTool, InteractiveRun? interaction)
    {
        private readonly System.Collections.Concurrent.ConcurrentDictionary<string, (string Kind, JsonObject Scope)> dataLibraries = new(StringComparer.Ordinal);
        public async Task<string> DataLibrary(AgentSkill.Turn enabled, string kind, JsonObject scope, CancellationToken ct)
        {
            _ = await enabled.TryGetDataLibrary(kind, scope, ct) ?? throw new UnauthorizedAccessException("This library is unavailable.");
            var url = "minirp://assets/minirp.agent/data-" + WorkspaceIds.New();
            dataLibraries[url] = (kind, (JsonObject)scope.DeepClone());
            return url;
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
            "catalog" => "minirp://assets/minirp.session/catalog",
            "research" when !checkpointBranch && session.bindings.Assets is { } assets => assets.ResearchLibrary(),
            "memory" => AgentSessionLibrary.MemoryUrl,
            "history" when !session.delegatedSearch => AgentSessionLibrary.HistoryUrl,
            _ => throw new UnauthorizedAccessException("This session library is unavailable.")
        };
        public AgentLibraryBridge Library(AgentSkill.Turn enabled, AgentFileBridge files) => new(async (url, ct) =>
        {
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
            if (!enabled.AllowsLibrary) throw new UnauthorizedAccessException("Activate the library Skill first.");
            if (await Projection(enabled, url, ct) is { } projection) return Restricted(projection);
            if (enabled.LibraryReference(url) is { } reference)
                return Restricted(new(await LibraryDb.ReadBytes(reference, MessageAttachments.MaxAssetBytes, ct),
                    Authorize: _ => reference.Authorize?.Invoke()));
            if (await enabled.LibraryFile(url, ct) is { } file) return Restricted(file);
            var assets = session.bindings.Assets ?? throw new UnauthorizedAccessException("Asset access is unavailable.");
            return Restricted(await assets.LibraryResource(url, ct));
        });
        private async Task<AgentLibraryBridge.Resource?> Projection(AgentSkill.Turn enabled, string url, CancellationToken ct)
        {
            if (url == "minirp://assets/minirp.session/catalog") return (session.bindings.Assets ?? throw new UnauthorizedAccessException()).PluginLibraryCatalog();
            if (url == PluginDevelopmentDocs.Library && ManualLibrary() == url) return new(PluginDevelopmentDocs.LibraryImage());
            if (await enabled.StateResource(url, ct) is { } state) return state;
            if (url == ResearchAssets.Library)
            {
                if (checkpointBranch || session.bindings.Assets is not { } assets)
                    throw new UnauthorizedAccessException("This research context is unavailable.");
                return await assets.LibraryResource(url, ct);
            }
            if (url == AgentSessionLibrary.MemoryUrl) return AgentSessionLibrary.Open(session.Db, false, checkpointBranch);
            if (url == AgentSessionLibrary.HistoryUrl && !session.delegatedSearch) return AgentSessionLibrary.Open(session.Db, true);
            if (dataLibraries.TryGetValue(url, out var data))
                return await enabled.TryGetDataLibrary(data.Kind, data.Scope, ct) ?? throw new UnauthorizedAccessException("This library is unavailable.");
            return null;
        }

        public Task<JsonNode?> RipgrepWithPacing(AgentSkill.Turn enabled, AgentFileBridge bridge, bool replace, JsonObject args, CancellationToken ct) =>
            session.Pacing is { } gate
                ? gate.Execute(RoomPacing.Effect.None, () => Ripgrep(enabled, bridge, args, replace, ct), ct, session.CanRunDuringCopilotResponse, session.RunsWhileRoomPaused)
                : Ripgrep(enabled, bridge, args, replace, ct);

        private async Task<JsonNode?> Ripgrep(AgentSkill.Turn enabled, AgentFileBridge bridge, JsonObject args, bool replace, CancellationToken ct)
        {
            if (checkpointBranch && replace)
                throw new UnauthorizedAccessException("Checkpoint resources are read-only.");
            if (bridge.IsWorkspace(args.GetString("path", args.GetString("asset"))))
                return await bridge.SearchWorkspace(args, replace, ct);
            if (!args.ContainsKey("path"))
            {
                var url = args.GetString("asset");
                bridge.Require(url, replace ? ResourceAccess.Read | ResourceAccess.Write : ResourceAccess.Read);
                const string resultPrefix = "minirp://assets/minirp.session/result-";
                if (url.StartsWith(resultPrefix, StringComparison.Ordinal))
                {
                    var id = url[resultPrefix.Length..];
                    if (replace || !WorkspaceIds.IsValid(id) || args.ContainsKey("string") || args.ContainsKey("blob"))
                        throw new UnauthorizedAccessException("This retained result is read-only.");
                    var key = (session.delegatedSearch ? "_archive/public/tool/" : "_archive/tool/") + id;
                    var text = session.Db.Get(key) ?? throw new UnauthorizedAccessException("The retained result is unavailable.");
                    return StorageSession.RipgrepImage(System.Text.Encoding.UTF8.GetBytes(text), args, false, ct).Result;
                }
                if (enabled.AllowsLibrary && await Projection(enabled, url, ct) is { } projected)
                {
                    if (args.ContainsKey("string") || args.ContainsKey("blob")) throw new ArgumentException("Specify one search target.");
                    return await projected.Ripgrep(args, replace, ct);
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
                    var resource = await assets.LibraryResource(url, ct);
                    return await resource.Ripgrep(args, replace, ct);
                }
                return await enabled.RipgrepFile(args, replace, ct) ?? await assets.Ripgrep(args, replace, ct);
            }
            var pathAssets = session.bindings.Assets ?? throw new UnauthorizedAccessException("Asset access is unavailable.");
            var path = args.GetString("path");
            if (path.Length == 0 || args.ContainsKey("asset") || args.ContainsKey("blob") || args.ContainsKey("string"))
                throw new ArgumentException("Supply one PathURL.");
            var info = await bridge.Call("containerFS.stat", new() { ["url"] = path }, ct);
            if (info.GetString("kind") == "directory") return await RipgrepDirectory(enabled, pathAssets, bridge, path, info.GetString("path"), args, replace, ct);
            return await RipgrepFile(enabled, pathAssets, bridge, path, args, replace, ct);
        }

        private static async Task<JsonNode?> RipgrepFile(AgentSkill.Turn enabled, AgentAssets assets, AgentFileBridge bridge, string path,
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
                var result = await enabled.RipgrepFile(request, replace, ct) ?? await assets.Ripgrep(request, replace, ct);
                foreach (var match in result.GetArray("matches").OfType<JsonObject>()) match["path"] = path;
                foreach (var file in result.GetArray("files").OfType<JsonObject>()) { file.Remove("asset"); file["path"] = path; }
                return result;
            }
            finally { await bridge.Call("containerFS.close", new() { ["url"] = url }, CancellationToken.None); }
        }

        private static async Task<JsonNode?> RipgrepDirectory(AgentSkill.Turn enabled, AgentAssets assets, AgentFileBridge bridge, string path,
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
                    try { preview = await RipgrepFile(enabled, assets, bridge, file, request, true, ct); }
                    catch (Exception error) when (error is not OperationCanceledException)
                    { throw new IOException("Ripgrep preflight failed for " + file, error); }
                    changes = checked(changes + preview.GetInt32("changes"));
                    prepared.Add((file, request));
                }
                if (!args.GetBoolean("dryRun")) foreach (var (file, request) in prepared)
                {
                    request["dryRun"] = false;
                    try { await RipgrepFile(enabled, assets, bridge, file, request, true, ct); }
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
                var page = await RipgrepFile(enabled, assets, bridge, file, request, false, ct);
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
            return JsonValues.Serialize(reply);
        }

        public (PendingTool Tool, JsonObject Journal, CancellationTokenSource Cancellation) Start(
            AgentSkill.Turn enabled, JsonNode? call, string name, string id, bool last,
            Func<string, string, ReplyCheckpoint>? roomPost, CancellationToken lifetime, string? skill = null, string? parent = null,
            Func<CancellationToken, Task<JsonNode?>>? native = null)
        {
            var offered = native is not null || enabled.Offers(name, skill);
            var owner = native is null ? enabled.OwnerOf(name, skill) : skill;
            var policy = native is null ? enabled.Behavior(name, skill) : new SkillBehavior(SessionState: true, Result: SkillResult.Contract);
            var cancellation = CancellationTokenSource.CreateLinkedTokenSource(lifetime);
            var journal = run.Start(id, name, cancellation, interaction?.Id, parent);
            void EmitTool(string kind, string phase, string text, bool plain = false)
            {
                if (!offered) return;
                var item = new JsonObject { ["kind"] = kind, ["agent"] = session.Name, ["block"] = session.traceDatabase is null ? id : journal.GetString("id"), ["name"] = name,
                    [phase == ToolPresentation.Arguments ? "arguments" : "text"] = text };
                if (kind == "tool_start" && run.LastMeasurement is { } request)
                    item["_measurement"] = request.DeepClone();
                if (kind == "tool_start" && session.traceDatabase is not null)
                {
                    item[RunTraceJournal.Database] = session.traceDatabase;
                    item[RunTraceJournal.Call] = journal.GetString("id");
                }
                item[ToolTrace.Source] = native is null ? enabled.TraceSource(name, skill) : new JsonObject { ["kind"] = "native", ["skill"] = skill };
                if (phase == ToolPresentation.Result) item[ToolTrace.ResultPlain] = plain;
                if (native is null && enabled.Presentation(name, phase, text, plain, skill) is { } presentation)
                {
                    item[ToolPresentation.DisplayKey(phase)] = presentation.Display;
                    item[ToolPresentation.ReferenceKey(phase)] = presentation.Reference;
                }
                session.emit(item);
            }
            Task<ToolCompletion> InvokeTool() =>
                Invoke(enabled, call, name, owner, policy, last, roomPost, cancellation, journal, native);

            void Report(ToolCompletion result) => EmitTool("tool_end", ToolPresentation.Result, result.Text, result.Plain);
            EmitTool("tool_start", ToolPresentation.Arguments, call.GetObject("function").GetString("arguments"));
            // A synchronous platform adapter must never occupy the session scheduler.
            var work = policy.SessionState ? AgentRunService.Execute(InvokeTool) : Task.Run(InvokeTool);
            return (new(id, name, work, Report), journal, cancellation);
        }

        private async Task<ToolCompletion> Invoke(AgentSkill.Turn enabled, JsonNode? call, string name, string? owner, SkillBehavior policy, bool last,
            Func<string, string, ReplyCheckpoint>? roomPost,
            CancellationTokenSource cancellation, JsonObject journal, Func<CancellationToken, Task<JsonNode?>>? native)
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
                            ? await gate.Execute(policy.Effect, Execute, token, session.CanRunDuringCopilotResponse, session.RunsWhileRoomPaused)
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
                var text = !checkpointBranch && policy.Result != SkillResult.Structured && result is JsonValue value
                    ? value.ToString() : JsonValues.Serialize(result);
                var plain = result is JsonValue scalar && scalar.TryGetValue<string>(out var rawText) && rawText == text;
                failed |= policy.Result != SkillResult.Contract && result is JsonObject diagnostic && diagnostic["diagnostic"] is not null;
                run.Finish(journal, failed ? "failed" : "completed",
                    text, plain);
                return new(text, plain, result, failed && result is JsonObject issue && issue["error"] is JsonValue);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                run.Finish(journal, "cancelled", "Tool call cancelled.");
                return new("Tool call cancelled.", true, JsonValues.Error("Tool call cancelled.", "cancelled"), true);
            }
            catch (Exception error)
            {
                run.Finish(journal, "failed", error.Message);
                throw;
            }
            finally { cancellation.Dispose(); }
        }
    }
}
