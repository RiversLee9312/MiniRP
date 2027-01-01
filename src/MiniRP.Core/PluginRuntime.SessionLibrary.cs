using System.Text.Json.Nodes;

namespace MiniRP.Core;

internal sealed partial class PluginRuntime
{
    private const string LibraryReferencePrefix = "minirp://assets/minirp.storage/library-";
    private const string LibraryReferenceRecords = "_context/library-references/v1/";
    private static readonly Dictionary<string, (string Read, string? Write)> SessionLibraryViews = new(StringComparer.Ordinal)
    {
        ["presets"] = ("listPresets", null), ["rooms"] = ("listRooms", null), ["chats"] = ("listChats", null),
        ["room"] = ("readRoom", "renameRoom"), ["chat"] = ("readChat", "renameChat"),
        ["worldDate"] = ("getWorldDate", "setWorldDate"), ["session"] = ("readSession", null)
    };

    private JsonObject DiscoverLibraries(PluginPackage package, JsonObject context)
    {
        if (preview || !(package.Signed || package.BuiltIn) || !WorkspaceIds.IsValid(context.GetString("preset")))
            return LibraryDiscovery.Directory([]);
        return LibraryDiscovery.Directory(AvailableLibraries(package, context));
    }

    private static IEnumerable<string> DeclaredStateScopes(PluginPackage package) =>
        package.Manifest.GetArray("stateEntries").OfType<JsonObject>()
            .Select(entry => entry.GetString("scope")).Distinct(StringComparer.Ordinal);

    private static string ScopeTitle(string scope) => scope switch
    {
        "session" => "Session", "chat" => "Chat", "room" => "Room", "preset" => "Preset",
        _ => throw new ArgumentException("Unknown plugin scope.")
    };

    private static IEnumerable<LibraryDiscovery.Entry> AvailableLibraries(PluginPackage package, JsonObject context)
    {
        foreach (var scope in DeclaredStateScopes(package))
            if (DatabaseScope(context, scope).Length != 0)
                yield return new("state", ScopeTitle(scope) + " plugin state", new() { ["scope"] = scope }, Write: true, Watch: true);

        var read = package.Has("harness.read");
        var write = package.Has("harness.write");
        var readViews = SessionLibraryViews.Where(pair => !write || pair.Value.Write is null).Select(pair => pair.Key);
        var writeViews = SessionLibraryViews.Where(pair => pair.Value.Write is not null).Select(pair => pair.Key);
        if (read)
            yield return new("sessions", "Session directory and records", SessionsScope(readViews, false), Query: true);
        if (read && write)
            yield return new("sessions", "Editable session records", SessionsScope(writeViews, false), Write: true, Query: true);
        if (write)
            yield return new("sessions", "Write-only session updates", SessionsScope(writeViews, true), Write: true, Query: true, Read: false);
    }

    private static JsonObject SessionsScope(IEnumerable<string> views, bool writeOnly)
    {
        var schema = JsonValues.ParseObject("""
            {"type":"object","additionalProperties":false,"required":["view"],"properties":{"view":{"type":"string"},"preset":{"type":"string"},"room":{"type":"string"},"chat":{"type":"string"},"participant":{"type":"string"},"agent":{"type":"string"},"id":{"type":"string"},"offset":{"type":"integer"},"limit":{"type":"integer"},"writeOnly":{"type":"boolean"}}}
            """);
        var properties = schema.GetObject("properties");
        properties.GetObject("view")["enum"] = new JsonArray(views.Select(view => (JsonNode?)JsonValue.Create(view)).ToArray());
        properties.GetObject("writeOnly")["const"] = writeOnly;
        if (writeOnly) schema.GetArray("required").AddNode(JsonValue.Create("writeOnly"));
        return schema;
    }

    private static void RequireSessionsScope(JsonObject scope)
    {
        foreach (var (name, value) in scope)
        {
            var valid = name switch
            {
                "view" or "preset" or "room" or "chat" or "participant" or "agent" or "id" =>
                    value is JsonValue text && text.TryGetValue<string>(out _),
                "offset" or "limit" => value is JsonValue number && number.TryGetValue<int>(out _),
                "writeOnly" => value is JsonValue flag && flag.TryGetValue<bool>(out _),
                _ => false
            };
            if (!valid) throw new ArgumentException("Invalid sessions Library scope. Check Storage.listLibraries().");
        }
    }

    private JsonObject LibraryReference(Invocation invocation, string kind, JsonObject scope)
    {
        if (preview) throw new UnauthorizedAccessException("Libraries are unavailable in isolated preview.");
        var package = invocation.Package;
        var context = invocation.Environment;
        var preset = WorkspaceIds.Require(context.GetString("preset"));
        RequireScope(package, preset);
        if (kind == "sessions")
        {
            RequireSessionsScope(scope);
            if (!SessionLibraryViews.TryGetValue(scope.GetString("view"), out var view))
                throw new ArgumentException("Unknown sessions Library view.");
            Require(package, scope.GetBoolean("writeOnly") ? "harness.write" : "harness.read");
            if (scope.GetBoolean("writeOnly") && view.Write is null) throw new UnauthorizedAccessException("This projection is read-only.");
            RequireScope(package, WorkspaceIds.Require(scope.GetString("preset", preset)));
        }
        else if (kind != "state" || scope.Count != 1 || !DeclaredStateScopes(package).Contains(scope.GetString("scope"), StringComparer.Ordinal) ||
            DatabaseScope(context, scope.GetString("scope")).Length == 0)
            throw new UnauthorizedAccessException("No declared state Library exists in this invocation.");
        var binding = new JsonObject();
        foreach (var key in new[] { "preset", "chat", "room", "session", "agent", "participant", "conversation", "locale",
            "_ensemble", "_private_ensemble_dm" })
            if (context[key] is { } value) binding[key] = value.DeepClone();
        var locator = new JsonObject { ["kind"] = kind, ["environment"] = binding,
            ["scope"] = new JsonObject(scope.OrderBy(pair => pair.Key, StringComparer.Ordinal)
                .Select(pair => new KeyValuePair<string, JsonNode?>(pair.Key, pair.Value?.DeepClone()))) };
        var content = locator.ToJsonString();
        var id = ContentHash.Hex(System.Text.Encoding.UTF8.GetBytes(package.StorageKey + "\n" + content));
        lock (PackageGate)
        {
            RequireScope(package, preset);
            using var db = SettingsDb(package);
            var key = LibraryReferenceRecords + id;
            if (db.Get(key) is null) db.WriteInternal((key, content));
        }
        return AssetUrlValue.Write(LibraryReferencePrefix + id);
    }

    private JsonObject AuthorizedLibraryReference(Invocation invocation, string url)
    {
        var package = invocation.Package;
        var preset = invocation.Environment.GetString("preset");
        var id = url[LibraryReferencePrefix.Length..];
        if (preview || id.Length != 64 || !id.All(char.IsAsciiHexDigit))
            throw new UnauthorizedAccessException("This Library reference is unavailable.");
        RequireScope(package, preset);
        using var db = SettingsDb(package);
        if (db.Get(LibraryReferenceRecords + id) is not { } stored)
            throw new UnauthorizedAccessException("Use Storage.getLibraryAssetURL to obtain an authorized Library reference.");
        var locator = JsonValues.ParseObject(stored);
        var context = locator.GetObject("environment");
        if (context.GetString("preset") != preset ||
            (context.GetBoolean("_private_ensemble_dm") || invocation.Environment.GetBoolean("_private_ensemble_dm")) &&
            (context.GetBoolean("_private_ensemble_dm") != invocation.Environment.GetBoolean("_private_ensemble_dm") ||
                context.GetString("session") != invocation.Environment.GetString("session")))
            throw new UnauthorizedAccessException("This Library reference belongs to another preset.");
        return locator;
    }

    private string StateReferenceScope(Invocation invocation, JsonObject locator)
    {
        var context = locator.GetObject("environment");
        var kind = locator.GetObject("scope").GetString("scope");
        if (locator.GetString("kind") != "state" || kind is not ("preset" or "room" or "chat" or "session") ||
            context.GetString(kind) != invocation.Environment.GetString(kind) ||
            !invocation.Package.Manifest.GetArray("stateEntries").Any(entry => entry.GetString("scope") == kind))
            throw new UnauthorizedAccessException("This state Library belongs to another scope.");
        return kind;
    }

    private FlowSession.Binding WatchLibraryReference(Invocation invocation, string url)
    {
        var locator = AuthorizedLibraryReference(invocation, url);
        var scope = StateReferenceScope(invocation, locator);
        var binding = locator.GetObject("environment");
        var path = ScopedDatabase("structured", invocation.Package.StorageKey, binding, scope);
        var context = LibraryAccessContext.Capture(LibraryAccessBinding.Available(scope, DatabaseScope(binding, scope)));
        return LibraryChanges.Watch(url, path, () =>
        {
            RequireInvocation(invocation);
            _ = StateReferenceScope(invocation, AuthorizedLibraryReference(invocation, url));
            LibraryDb.RequireDeclaredWatch(path, context);
        });
    }

    private async Task<string> ReopenLibraryReference(Invocation invocation, StorageSession session, string url,
        bool writing, CancellationToken token)
    {
        var package = invocation.Package;
        var locator = AuthorizedLibraryReference(invocation, url);
        var context = locator.GetObject("environment");
        var scope = locator.GetObject("scope");
        if (locator.GetString("kind") == "sessions")
        {
            if (invocation.Environment["_workspace_command"] is { } command) context["_workspace_command"] = command.DeepClone();
            return JsonValues.GetText(await SessionLibrary(session, package, context, scope, writing, token));
        }
        var kind = StateReferenceScope(invocation, locator);
        var container = StateContainer(session, package, context, kind, token);
        var file = await session.Call("containerFS.file", new() { ["url"] = container, ["path"] = "state.library" }, token);
        return JsonValues.GetText(await session.Call("containerFS.open", new()
        {
            ["url"] = JsonValues.GetText(file), ["access"] = writing ? new JsonArray("read", "write") : new JsonArray("read")
        }, token));
    }

    private async Task<JsonNode?> UseLibraryReference(Invocation invocation, StorageSession session, string method,
        string url, JsonObject args, CancellationToken token)
    {
        var opening = method == "library.open";
        var handle = opening ? await ReopenLibraryReference(invocation, session, url, args.GetString("scope") is "readwrite" or "upgrade", token) :
            session.LibraryHandle(url, args.GetString("scopeId"));
        var request = (JsonObject)args.DeepClone();
        request["url"] = handle;
        var closeAfter = method is ("library.commit" or "library.abort") && args.GetBoolean("close");
        var keep = !opening && method != "library.close" && !closeAfter;
        try
        {
            var result = await session.Call(method, request, token);
            if (opening)
            {
                session.RegisterLibraryHandle(url, result.GetString("scopeId"), handle);
                keep = true;
            }
            return result;
        }
        finally
        {
            if (!keep)
            {
                session.RemoveLibraryHandle(url, args.GetString("scopeId"));
                await session.Call("containerFS.close", new() { ["url"] = handle }, CancellationToken.None);
            }
        }
    }

    // Every handle is an invocation-local, bounded projection. No raw workspace
    // database or private ensemble chat is exposed to a plugin.
    private async Task<JsonNode> SessionLibrary(StorageSession storage, PluginPackage package, JsonObject context,
        JsonObject request, bool writing, CancellationToken ct)
    {
        if (preview) throw new UnauthorizedAccessException("Sessions are unavailable in isolated preview.");
        if (!package.Signed && !package.BuiltIn) throw new UnauthorizedAccessException("A signed plugin is required.");
        var view = request.GetString("view");
        if (!SessionLibraryViews.TryGetValue(view, out var operation)) throw new ArgumentException("Unknown sessions Library view.");
        var (read, write) = operation;
        var args = (JsonObject)request.DeepClone(); args.Remove("view"); args.Remove("writeOnly");
        var writable = package.Has("harness.write") && write is not null;
        var writeOnly = request.GetBoolean("writeOnly");
        if (writeOnly && !writable) throw new UnauthorizedAccessException("This projection is not writable.");
        if (writing && !writable) throw new UnauthorizedAccessException("This projection is read-only.");
        if (!writing && writeOnly) throw new UnauthorizedAccessException("This projection requires Library.modify.");
        var target = args.ContainsKey("preset") ? WorkspaceIds.Require(args.GetString("preset")) : context.GetString("preset");
        void Authorize(bool write)
        {
            Require(package, write ? "harness.write" : "harness.read");
            RequireScope(package, target);
        }
        Authorize(writeOnly);
        var projection = writeOnly ? new JsonObject { [view == "worldDate" ? "date" : "name"] = "" } :
            await harness(package, context, read, args, ct);
        var baseline = projection?.DeepClone();
        var url = storage.MountSessionProjection(projection, writing, async (db, token) =>
        {
            var next = db.Get("records", "value");
            if (JsonNode.DeepEquals(baseline, next)) { db.Commit(); return; }
            if (!writable || baseline is not JsonObject before || next is not JsonObject changed)
                throw new UnauthorizedAccessException("This projection is read-only.");
            var field = view == "worldDate" ? "date" : "name";
            var normalized = (JsonObject)changed.DeepClone();
            normalized[field] = JsonValues.Clone(before[field]);
            if (!JsonNode.DeepEquals(before, normalized) || changed[field] is not JsonValue)
                throw new UnauthorizedAccessException("Only the name or world date can be changed.");
            if (view == "worldDate") _ = WorldCalendar.RequireDate(changed.GetString(field));
            else _ = PresetDesign.Name(changed.GetString(field));
            if (!writeOnly)
            {
                Authorize(false);
                var fresh = await harness(package, context, read, args, token);
                if (!JsonNode.DeepEquals(before, fresh)) throw new InvalidOperationException("The session changed. Open a fresh Library.");
            }
            var mutation = (JsonObject)args.DeepClone();
            mutation[field] = JsonValues.Clone(changed[field]);
            if (!writeOnly) mutation["_library_expected"] = JsonValues.Clone(before[field]);
            token.ThrowIfCancellationRequested();
            Authorize(true);
            await harness(package, context, write!, mutation, token);
            // The local view is private to this invocation. A refused host
            // mutation must leave its previous value visible on the handle.
            db.Commit();
            baseline = changed.DeepClone();
        }, () => Authorize(writeOnly));
        return JsonValue.Create(url)!;
    }
}
