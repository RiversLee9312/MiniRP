using System.IO.Compression;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.ClearScript;
using MiniRP.Desktop;
using MiniRP.Core;

namespace MiniRP.Core.Tests;

internal static class ExtensionTestFixtures
{
    internal static AgentSkill.Turn ActivatedTurn(IEnumerable<AgentSkill> skills, string[] urls)
    {
        var catalog = skills.ToArray();
        return new(catalog, urls.Select(url => catalog.Single(skill => skill.Name == url).BindingId));
    }

    internal static string NewRoot() => Path.Combine(Path.GetTempPath(), "minirp-extensions-" + Guid.NewGuid().ToString("N"));

    internal static JsonObject StoredEnsemble(Workspace workspace) =>
        ChatsLibrary.LoadEnsembleFile(ChatsLibrary.Location(workspace.ChatRoot));

    internal static JsonObject StoredEnsemble(string roomJson) =>
        ChatsLibrary.LoadEnsembleFile(ChatsLibrary.Location(Path.ChangeExtension(roomJson, null)));

    internal static string WriteEnsemblePreset(string root)
    {
        var preset = Guid.NewGuid().ToString("D");
        AtomicFile.Write(Path.Combine(root, "presets", preset + ".json"), $$$"""
            {"name":"Cast","chat_mode":"ensemble","agentic_search":true,
             "ensemble":{"agents":[{"id":"ada","name":"Ada"},{"id":"bryn","name":"Bryn"}],
             "loading_messages":["Watch the navigation lights.","Read the watch roster."],
             "chats":[{"id":"{{{Guid.NewGuid():D}}}","name":"Bridge","members":["ada","bryn"]},
                      {"id":"{{{Guid.NewGuid():D}}}","name":"Lab","members":["bryn"]}]}}
            """);
        return preset;
    }

    internal static void AssertCanonicalUuid(string id)
    {
        Assert.IsTrue(Guid.TryParseExact(id, "D", out var parsed), $"Expected UUID, got '{id}'.");
        Assert.AreNotEqual(Guid.Empty, parsed);
        Assert.AreEqual(parsed.ToString("D"), id);
    }

    internal static X509Certificate2 Certificate()
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest("CN=Test plugin", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        return request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
    }

    internal static void WriteManifest(string directory, string json) =>
        File.WriteAllBytes(Path.Combine(directory, PluginPackage.ManifestFile),
            LibraryDb.Document("manifest", JsonValues.ParseObject(json)));

    internal static void ExportHook(string folder, string endpoint, string allowed = "same-signer", bool assetChange = false)
    {
        var path = Path.Combine(folder, PluginPackage.ManifestFile);
        var manifest = LibraryDb.ReadDocument("manifest", File.ReadAllBytes(path));
        var package = manifest.GetString("packageName");
        if (manifest["assets"] is null) manifest["assets"] = new JsonArray();
        if (manifest["skills"] is null) manifest["skills"] = new JsonArray();
        manifest.GetArray("assets").AddNode(new JsonObject { ["id"] = "reference", ["type"] = "file",
            ["accessibility"] = "public", ["mimeType"] = "application/vnd.sqlite3", ["path"] = "reference.library" });
        manifest.GetArray("skills").AddNode(new JsonObject { ["name"] = "Notices", ["description"] = "Fixture notifications.",
            ["service"] = $"minirp://actions/{package}/notices",
            ["access"] = new JsonObject { ["plugins"] = new JsonArray(allowed) },
            ["documentation"] = $"minirp://assets/{package}/reference" });
        var actions = manifest.GetObject("actions");
        if (actions["services"] is null) actions["services"] = new JsonObject();
        actions["services"]!["notices"] = new JsonObject { ["interface"] = "Notices", ["source"] = "notices.ts" };
        var state = assetChange ? "AssetChangedEvent" :
            "{ assets?: { item?: AssetURL; secret?: AssetURL; shared?: AssetURL; generated?: AssetURL } }";
        File.WriteAllText(Path.Combine(folder, "notices.ts"),
            $"interface Notices {{ /** New notice. */ readonly {endpoint}: HookField<{state}> }}");
        WriteGuideLibrary(Path.Combine(folder, "reference.library"),
            new JsonObject { ["body"] = "Fixture notifications.", ["contract"] = $"readonly {endpoint}: HookField<{state}>" },
            new JsonObject(), new JsonObject { [endpoint] = FixtureGuideRecord(endpoint, true, true) });
        File.WriteAllBytes(path, LibraryDb.Document("manifest", manifest));
    }

    private static JsonObject FixtureGuideRecord(string name, bool documented, bool hook)
    {
        var record = new JsonObject
        {
            ["usage"] = (hook ? "Read " : "Call ") + name + " in this fixture.",
            ["examples"] = new JsonArray((hook ? "const next = client." + name + ".next();" : "await client." + name + "({});"))
        };
        if (!documented) record["description"] = (hook ? "Fixture Hook " : "Fixture Action ") + name + ".";
        return record;
    }

    internal static void AddGuideMember(string path, string store, string name, bool documented)
    {
        using var db = LibraryDb.EditImage(File.ReadAllBytes(path));
        db.Begin([store], "readwrite");
        db.Put(store, name, FixtureGuideRecord(name, documented, store == "hooks"));
        db.Commit();
        File.WriteAllBytes(path, db.Image());
    }

    private static List<(string Name, bool Hook, bool Documented)> FixtureMembers(string contract)
    {
        var result = new List<(string, bool, bool)>();
        var start = 0;
        var depth = 0;
        var block = false;
        void Add(int end)
        {
            var trimmed = contract[start..end].Trim();
            start = end + 1;
            if (trimmed.Length == 0) return;
            var documented = trimmed.Contains("/**", StringComparison.Ordinal);
            var code = Regex.Replace(trimmed, @"/\*.*?\*/", "", RegexOptions.Singleline).Trim();
            var match = Regex.Match(code, @"^(?:readonly\s+)?([A-Za-z_$][A-Za-z0-9_$]*)\b");
            if (!match.Success) return;
            var name = match.Groups[1].Value;
            var hook = Regex.IsMatch(code, @"^readonly\s+" + Regex.Escape(name) + @"\s*:\s*HookField\s*<");
            result.Add((name, hook, documented));
        }
        for (var i = 0; i < contract.Length; i++)
        {
            if (block)
            {
                if (i + 1 < contract.Length && contract[i] == '*' && contract[i + 1] == '/') { block = false; i++; }
                continue;
            }
            if (i + 1 < contract.Length && contract[i] == '/' && contract[i + 1] == '*') { block = true; i++; continue; }
            if (contract[i] is '(' or '{' or '[') depth++;
            else if (contract[i] is ')' or '}' or ']') depth--;
            else if (contract[i] == ';' && depth == 0) Add(i);
        }
        if (start < contract.Length) Add(contract.Length);
        return result;
    }

    internal static void WriteGuideLibrary(string path, JsonObject root, JsonObject actions, JsonObject hooks, JsonObject? properties = null)
    {
        using var db = new LibraryDb(":memory:", true);
        db.Begin([], "versionchange", 1);
        db.CreateStore("documentation", new());
        db.Put("documentation", "root", root);
        foreach (var (store, records) in new[] { ("actions", actions), ("hooks", hooks), ("properties", properties ?? new JsonObject()) })
        {
            db.CreateStore(store, new());
            foreach (var (name, record) in records) db.Put(store, name, record!.DeepClone());
        }
        db.Commit();
        File.WriteAllBytes(path, db.Image());
    }

    // Minimal author-owned RPC fixture. Use a real TypeScript interface and a
    // real guide so the tests exercise compilation, signing and verification.
    internal static void WriteService(string folder, string contract, string handler)
    {
        var path = Path.Combine(folder, PluginPackage.ManifestFile);
        var manifest = LibraryDb.ReadDocument("manifest", File.ReadAllBytes(path));
        var skill = manifest.GetArray("skills")[0]!.AsObject();
        var package = manifest.GetString("packageName");
        skill["service"] = $"minirp://actions/{package}/fixture";
        skill["documentation"] = $"minirp://assets/{package}/guide";
        manifest.GetObject("actions")["services"] = new JsonObject { ["fixture"] = new JsonObject
            { ["interface"] = "Fixture", ["source"] = "contract.ts" } };
        if (manifest["assets"] is null) manifest["assets"] = new JsonArray();
        manifest.GetArray("assets").AddNode(new JsonObject { ["id"] = "guide", ["type"] = "file",
            ["accessibility"] = "public", ["path"] = "guide.library", ["mimeType"] = "application/vnd.sqlite3" });
        var actions = new JsonObject();
        var hooks = new JsonObject();
        foreach (var (name, hook, documented) in FixtureMembers(contract))
            (hook ? hooks : actions)[name] = FixtureGuideRecord(name, documented, hook);
        WriteGuideLibrary(Path.Combine(folder, "guide.library"),
            new JsonObject { ["body"] = skill.GetString("description"), ["contract"] = contract }, actions, hooks);
        File.WriteAllText(Path.Combine(folder, "contract.ts"), "interface Fixture { " + contract + " }");
        var method = contract.Split('(')[0];
        File.AppendAllText(Path.Combine(folder, "index.js"), $$$"""

            globalThis.services = {fixture: {
                {{{method}}}: async (input, api) => globalThis.handlers.{{{handler}}}({name:"actions.call", arguments:input}, api)
            }};
            """);
        File.WriteAllBytes(path, LibraryDb.Document("manifest", manifest));
    }

    internal static string PackService(string root, string name, X509Certificate2 certificate,
        string contract, string handler, string manifest, string js, Action<string>? files = null) =>
        Pack(root, name, certificate, manifest, js, folder =>
        {
            WriteService(folder, contract, handler);
            files?.Invoke(folder);
        });

    internal static string Pack(string root, string name, X509Certificate2 certificate, string manifest, string js, Action<string>? files = null)
    {
        var source = Path.Combine(root, name);
        Directory.CreateDirectory(source);
        ExtensionTestFixtures.WriteManifest(source, manifest);
        File.WriteAllText(Path.Combine(source, "index.js"), js);
        files?.Invoke(source);
        var package = Path.Combine(root, name + ".plugin");
        PluginArchive.Pack(source, package, certificate);
        return package;
    }

    internal static void Configure(Engine engine) => engine.Dispatch(new() { ["op"] = "configure",
        ["provider"] = new JsonObject { ["url"] = WebUrl.Parse("http://fixture.invalid/v1")!.ToJson(), ["model"] = "fixture" } });

    internal static bool Script(HostPort port, PluginScripts scripts, JsonObject item, CancellationToken token = default)
    {
        if (item.GetString("kind") == "plugin_isolate_close")
        {
            scripts.Close(item.GetString("isolate"));
            return true;
        }
        if (item.GetString("kind") != "plugin_script") return false;
        var reply = new JsonObject { ["id"] = item.GetString("id") };
        try { reply["result"] = scripts.Step(item, token, port.TakeBinary, port.WriteBinary); }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            reply["error"] = error.Message;
            reply["timed_out"] = error is TimeoutException;
        }
        port.Reply(reply);
        return true;
    }

    internal static JsonObject CodeCatalog(JsonObject body)
    {
        var wire = body.GetArray("tools").Select(item => item?["function"] as JsonObject ?? item)
            .FirstOrDefault(item => item.GetString("name") == CodeMode.Name);
        var description = wire.GetString("description");
        var index = description.LastIndexOf(CodeMode.CatalogLabel, StringComparison.Ordinal);
        return index < 0 ? new() : JsonValues.ParseObject(description[(index + CodeMode.CatalogLabel.Length)..]);
    }

    internal static bool Offers(JsonObject request, string tool) =>
        request.GetString("body") is { Length: > 0 } body && OffersInBody(JsonValues.ParseObject(body), tool);

    internal static bool OffersInBody(JsonObject body, string tool) => body.GetArray("tools")
        .Any(item => item.GetObject("function").GetString("name") == tool) ||
        CodeCatalog(body).Any(entry => entry.Value is JsonArray tools && tools.Any(name => JsonValues.GetText(name) == tool));

    internal static bool HasSkillInBody(JsonObject body, string name) => CodeCatalog(body).ContainsKey(name);
    internal static bool HasSkill(JsonObject request, string name) =>
        request.GetString("body").TrimStart() is { Length: > 0 } body && body[0] == '{' &&
        HasSkillInBody(JsonValues.ParseObject(body), name);

    internal static void CompletePreparation(Engine engine, JsonObject request)
    {
        Assert.IsTrue(Offers(request, "roomProgress"));
        var maximum = Regex.Match(request.GetString("body"), @"Report (percent|progress) = (\d+)");
        Assert.IsTrue(maximum.Success, "The preparation request must describe its progress range.");
        ReplyTool(engine, request, "roomProgress", new() { [maximum.Groups[1].Value] = int.Parse(maximum.Groups[2].Value) });
    }

    internal static void Reply(Engine engine, JsonObject request, string text)
    {
        var fixture = JsonValues.ParseObject(request.GetString("body")).ContainsKey("input")
            ? new JsonObject { ["type"] = "response.completed", ["response"] = new JsonObject { ["status"] = "completed",
                ["output"] = new JsonArray(new JsonObject { ["type"] = "message", ["role"] = "assistant",
                    ["content"] = new JsonArray(new JsonObject { ["type"] = "output_text", ["text"] = text }) }) } }
            : new JsonObject { ["choices"] = new JsonArray(new JsonObject { ["delta"] = new JsonObject { ["content"] = text } }) };
        engine.Dispatch(new() { ["op"] = "io_reply", ["id"] = request.GetString("id"), ["done"] = true, ["data"] = "data: " + JsonValues.Serialize(fixture) + "\n\n" });
    }

    internal static string CopilotResponseId(JsonObject request)
    {
        var matches = Regex.Matches(request.GetString("body"), "Current responseId: ([0-9a-f-]{36})");
        Assert.IsTrue(matches.Count > 0, "Copilot did not receive the active response ID.");
        return matches[^1].Groups[1].Value;
    }

    internal static void ReplyTool(Engine engine, JsonObject request, string name, JsonObject args, int promptTokens = 0)
    {
        var call = CodeCall(name, args, JsonValues.ParseObject(request.GetString("body")));
        var frame = new JsonObject { ["choices"] = new JsonArray(new JsonObject
            { ["delta"] = new JsonObject { ["tool_calls"] = new JsonArray(call) } }) };
        if (promptTokens > 0) frame["usage"] = new JsonObject { ["prompt_tokens"] = promptTokens };
        engine.Dispatch(new() { ["op"] = "io_reply", ["id"] = request.GetString("id"), ["done"] = true,
            ["data"] = "data: " + JsonValues.Serialize(frame) + "\n\n" });
    }

    internal static void ReplyRipgrep(Engine engine, JsonObject request, string operation, JsonObject args) =>
        ReplyTool(engine, request, CodeMode.Name, new() { ["code"] =
            "return await api.Ripgrep." + operation + "(" + JsonValues.Serialize(args) + ");" });

    // Exercise the public Library API while preserving concise test scenario names.
    internal static async Task<JsonNode?> DataView(AgentSkill.Turn turn, string operation, JsonObject args, CancellationToken ct)
    {
        var scope = operation == "chat_history" ? (JsonObject)args.DeepClone() : new JsonObject();
        scope.Remove("text");
        if (operation == "chat_history") scope["history"] = true;
        var resource = await turn.TryGetDataLibrary("chats", scope, ct) ?? throw new UnauthorizedAccessException();
        using var db = resource.Open();
        db.Begin(["chats"], "readonly");
        var doc = db.Get("chats", "root")!.AsObject();
        db.Commit();
        if (operation == "chat_history") return doc["history"]?.DeepClone();
        if (operation == "chat_participation") return doc["participation"]?.DeepClone();
        if (operation == "my_chats") return doc["chats"]?.DeepClone();
        var chats = doc.GetObject("directory").GetArray("chats");
        if (operation == "delete_ensemble_chat")
        {
            var found = chats.Single(item => item.GetString("id") == args.GetString("chat")); chats.Remove(found);
        }
        else if (operation == "set_chat_members")
            chats.Single(item => item.GetString("id") == args.GetString("chat"))!["members"] = args.GetArray("members").DeepClone();
        else if (operation == "create_ensemble_chat")
        {
            var item = new JsonObject { ["name"] = args.GetString("name"), ["members"] = args.GetArray("members").DeepClone() };
            if (args.GetString("group").Length > 0) item["group"] = args.GetString("group");
            chats.AddNode(item);
        }
        else throw new ArgumentException("Unknown data fixture operation.");
        db.Begin(["chats"], "readwrite"); db.Put("chats", "root", doc); db.Commit();
        return new JsonObject { ["updated"] = true };
    }

    internal static string? DataCall(string name, JsonObject args)
    {
        var data = JsonValues.Serialize(args);
        var world = name is "inspect_world" or "set_phase" or "set_date" or "set_room_title" or "set_chat_search_guidance";
        var chats = name is "my_chats" or "chat_history" or "chat_participation" or "inspect_chats" or "create_ensemble_chat" or "set_chat_members" or "delete_ensemble_chat";
        if (!world && !chats) return null;
        var body = name switch
        {
            "inspect_world" => "return doc;",
            "set_phase" => "doc.phase = input.phase;",
            "set_date" => "doc.sim_date = input.date;",
            "set_room_title" => "doc.title = input.title; doc.replace_manual = !!input.replace_manual;",
            "set_chat_search_guidance" => "doc.chat_search_guidance = input.guidance;",
            "my_chats" => "return doc.chats;",
            "chat_history" => "return doc.history;",
            "chat_participation" => "return doc.participation;",
            "inspect_chats" => "return doc.directory;",
            "create_ensemble_chat" => "doc.directory.chats.push({name:input.name,...(input.group ? {group:input.group} : {}),members:input.members});",
            "set_chat_members" => "doc.directory.chats.find(c=>c.id===input.chat).members=input.members;",
            "delete_ensemble_chat" => "doc.directory.chats=doc.directory.chats.filter(c=>c.id!==input.chat);",
            _ => throw new ArgumentException("Unsupported fixture call.")
        };
        var writable = name is not ("inspect_world" or "my_chats" or "chat_history" or "chat_participation" or "inspect_chats");
        var scopeArgs = (JsonObject)args.DeepClone(); scopeArgs["history"] = true;
        var scope = name == "chat_history" ? JsonValues.Serialize(scopeArgs) : "{}";
        var store = world ? "world" : "chats";
        var method = writable ? "transform" : "read";
        var suffix = writable ? "await db.put(store, doc, 'root'); await db.finish(); return {committed:true,updated:true};" : "";
        return $$$"""
            const input = {{{data}}};
            const url = await api.Storage.getLibrary("{{{store}}}", {{{scope}}});
            const store = "{{{store}}}";
            await using db = await api.Library.{{{method}}}(url);
            const doc = await db.get(store, "root");
            {{{body}}}
            {{{suffix}}}
            """;
    }

    internal static JsonObject CodeCall(string name, JsonObject args, JsonObject? body = null, string? id = null)
    {
        // Native recovery must bypass the VM, including in fixtures.
        var wrap = name is not (CodeMode.Name or CodeMode.Reset);
        if (name == AgentSkill.Turn.Activate)
        {
            var targets = args.GetString("name") is { Length: > 0 } single ? new JsonArray(single) : args.GetArray("names");
            args = new() { ["names"] = new JsonArray(targets.Select(target => target is JsonObject
                ? target.DeepClone() : FixtureSkillUrl(JsonValues.GetText(target))).ToArray()) };
        }
        else if (wrap && DataCall(name, args) is { } dataCode)
        {
            name = CodeMode.Name; args = new() { ["code"] = dataCode };
        }
        else if (wrap)
        {
            var nameJson = JsonValues.Serialize(JsonValue.Create(name));
            var owner = body is null ? null : CodeCatalog(body).Where(entry => entry.Value is JsonArray tools &&
                tools.Any(tool => JsonValues.GetText(tool) == name)).Select(entry => entry.Key).SingleOrDefault();
            JsonNode? target = owner?.StartsWith("minirp://skills/", StringComparison.Ordinal) == true
                ? FixtureSkillUrl(owner) : JsonValue.Create(owner);
            var code = owner is null ?
                $"for (const {{url,name,callable}} of await api.Skills.listActive()) {{ if (!callable) continue; const service = await api.Skills.open(/^[A-Z]/.test(name) ? url : name); if (Object.hasOwn(service, {nameJson})) return await service[{nameJson}]({JsonValues.Serialize(args)}); }} throw new Error('tool_unavailable');" :
                $"return await (await api.Skills.open({JsonValues.Serialize(target)}))[{nameJson}]({JsonValues.Serialize(args)});";
            name = CodeMode.Name;
            args = new() { ["code"] = code };
        }
        return new() { ["id"] = id ?? JsonValues.NewId(), ["type"] = "function",
            ["function"] = new JsonObject { ["name"] = name, ["arguments"] = JsonValues.Serialize(args) } };
    }

    internal static JsonObject FixtureSkillUrl(string name) => SkillUrl.Write(name.StartsWith("minirp://", StringComparison.Ordinal)
        ? name : NativeSkillDirectory.Entries.Any(entry => entry.Id == name)
            ? PluginRuntime.NativeSkillUrl(name) : "minirp://skills/minirp.base/" + name);

    internal static JsonObject CodeCalls(JsonObject delta, JsonObject body)
    {
        if (delta["tool_calls"] is not JsonArray calls) return delta;
        delta["tool_calls"] = new JsonArray(calls.Select((call, index) =>
        {
            var function = call.GetObject("function");
            var converted = CodeCall(function.GetString("name"), JsonValues.ParseObject(function.GetString("arguments", "{}")), body,
                call.GetString("id"));
            converted["index"] = index;
            return (JsonNode?)converted;
        }).ToArray());
        return delta;
    }

    internal static async Task<JsonObject> NextModel(Engine engine, PluginScripts scripts, Action<JsonObject>? observe = null,
        Func<JsonObject, bool>? includeBackground = null)
        => (await NextModels(engine, scripts, 1, observe, includeBackground))[0];

    internal static async Task<List<JsonObject>> NextModels(Engine engine, PluginScripts scripts, int count, Action<JsonObject>? observe = null,
        Func<JsonObject, bool>? includeBackground = null)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var requests = new List<JsonObject>();
        while (true)
        {
            foreach (var item in engine.Poll().OfType<JsonObject>())
            {
                observe?.Invoke(item);
                if (item.GetString("kind") == "http_request")
                {
                    if (IsBackgroundEnvRequest(item) && includeBackground?.Invoke(item) != true) Reply(engine, item, "");
                    else requests.Add(item);
                }
                else Process(engine, item, scripts, timeout.Token);
            }
            if (requests.Count >= count) return requests;
            await Task.Delay(8, timeout.Token);
        }
    }

    internal static async Task<JsonObject> Until(Engine engine, string kind, PluginScripts? scripts = null, Action<JsonObject>? observe = null, Func<JsonObject, bool>? match = null)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        while (true)
        {
            JsonObject? found = null;
            foreach (var item in engine.Poll().OfType<JsonObject>())
            {
                observe?.Invoke(item);
                if (item.GetString("kind") == kind && (match is null || match(item))) found = item;
                if (item.GetString("kind") != kind || kind != "error") Process(engine, item, scripts, timeout.Token);
            }
            if (found is not null) return found;
            await Task.Delay(8, timeout.Token);
        }
    }

    internal static bool IsBackgroundEnvRequest(JsonObject request)
    {
        if (!HasSkill(request, "WorldState")) return false;
        var body = JsonValues.ParseObject(request.GetString("body"));
        var messages = body["messages"] as JsonArray ?? body.GetArray("input");
        return messages.Reverse().Where(message => message.GetString("role") is "user" or "system" or "developer")
            .Select(message => message.GetString("content")).FirstOrDefault(text => text.Length > 0 &&
                !text.StartsWith("Apply the preceding system instruction", StringComparison.Ordinal) &&
                !text.StartsWith("Conversation reference:\n", StringComparison.Ordinal) &&
                !text.StartsWith("A ChatAgent posted in the room.", StringComparison.Ordinal) &&
                !text.StartsWith("Direct message from a room agent.", StringComparison.Ordinal) &&
                !text.StartsWith("Room playback paused.", StringComparison.Ordinal) &&
                !text.StartsWith("Room playback resumed.", StringComparison.Ordinal) &&
                !text.StartsWith("Room participation changed.", StringComparison.Ordinal) &&
                !text.StartsWith("The first conversation turn in this room has completed.", StringComparison.Ordinal) &&
                !text.StartsWith("Session configuration update.", StringComparison.Ordinal))
            ?.StartsWith("Process your inbox. Choose whether to respond.", StringComparison.Ordinal) == true;
    }

    internal static bool IsFirstConversationUpdate(JsonObject request)
    {
        if (!IsBackgroundEnvRequest(request)) return false;
        var body = JsonValues.ParseObject(request.GetString("body"));
        var messages = body["messages"] as JsonArray ?? body.GetArray("input");
        return messages.Reverse().TakeWhile(message => !message.GetString("content").StartsWith("Process your inbox. Choose whether to respond.", StringComparison.Ordinal))
            .Any(message => message.GetString("role") is "system" or "developer" && message.GetString("content").StartsWith("The first conversation turn in this room has completed.", StringComparison.Ordinal));
    }

    internal static void Process(Engine engine, JsonObject item, PluginScripts? scripts, CancellationToken token)
    {
        var name = item.GetString("kind");
        Assert.IsFalse(name is "error" or "plugin_error", item.GetString("message"));
        if (scripts is null) return;
        if (name == "plugin_script") engine.Dispatch(new() { ["op"] = "io_reply", ["id"] = item.GetString("id"),
            ["result"] = scripts.Step(item, token, engine.Port.TakeBinary, engine.Port.WriteBinary) });
        if (name == "plugin_isolate_close") scripts.Close(item.GetString("isolate"));
        if (name == "http_request")
        {
            if (Offers(item, "roomProgress"))
                CompletePreparation(engine, item);
            else Reply(engine, item, """["One","Two","Three","Four","Five","Six"]""");
        }
    }
}
