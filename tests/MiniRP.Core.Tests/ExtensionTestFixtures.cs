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
    internal static string NewRoot() => Path.Combine(Path.GetTempPath(), "minirp-extensions-" + Guid.NewGuid().ToString("N"));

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

    internal static void ExportHook(string folder, string endpoint, string allowed = "same-signer")
    {
        var path = Path.Combine(folder, PluginPackage.ManifestFile);
        var manifest = LibraryDb.ReadDocument("manifest", File.ReadAllBytes(path));
        var package = manifest.GetString("packageName");
        if (manifest["assets"] is null) manifest["assets"] = new JsonArray();
        if (manifest["skills"] is null) manifest["skills"] = new JsonArray();
        manifest.GetArray("assets").AddNode(new JsonObject { ["id"] = "reference", ["type"] = "file",
            ["accessibility"] = "public", ["mimeType"] = "application/vnd.sqlite3", ["path"] = "reference.library" });
        manifest.GetArray("skills").AddNode(new JsonObject { ["name"] = "notices", ["description"] = "Fixture notifications.",
            ["service"] = $"minirp://actions/{package}/notices",
            ["access"] = new JsonObject { ["plugins"] = new JsonArray(allowed) },
            ["documentation"] = $"minirp://assets/{package}/reference" });
        var actions = manifest.GetObject("actions");
        if (actions["services"] is null) actions["services"] = new JsonObject();
        actions["services"]!["notices"] = new JsonObject { ["interface"] = "Notices", ["source"] = "notices.ts" };
        File.WriteAllText(Path.Combine(folder, "notices.ts"),
            "interface Notices { /** New notice. */ readonly " + endpoint +
            ": AsyncIterable<{ assets?: { item?: string; secret?: string; shared?: string; generated?: string } }> }");
        File.WriteAllBytes(Path.Combine(folder, "reference.library"),
            LibraryDb.Document("documentation", new() { ["text"] = "Fixture notifications." }));
        File.WriteAllBytes(path, LibraryDb.Document("manifest", manifest));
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
        File.WriteAllBytes(Path.Combine(folder, "guide.library"), LibraryDb.Document("documentation",
            new() { ["body"] = skill.GetString("description"), ["contract"] = contract }));
        File.WriteAllText(Path.Combine(folder, "contract.ts"), "interface Fixture { " + contract + " }");
        var method = contract.Split('(')[0];
        File.AppendAllText(Path.Combine(folder, "index.js"), $$$"""

            globalThis.services = {fixture: {
                {{{method}}}: (input, api, caller) => globalThis.handlers.{{{handler}}}({name:"actions.call", ...caller, arguments:input}, api)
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
        ["provider"] = new JsonObject { ["url"] = "http://fixture.invalid/v1", ["model"] = "fixture" } });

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
        var wire = body.GetArray("tools").Select(item => item.GetObject("function"))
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

    internal static void CompletePreparation(Engine engine, JsonObject request)
    {
        Assert.IsTrue(Offers(request, "room_progress"));
        var maximum = Regex.Match(request.GetString("body"), @"Report (percent|progress) = (\d+)");
        Assert.IsTrue(maximum.Success, "The preparation request must describe its progress range.");
        ReplyTool(engine, request, "room_progress", new() { [maximum.Groups[1].Value] = int.Parse(maximum.Groups[2].Value) });
    }

    internal static void Reply(Engine engine, JsonObject request, string text)
    {
        var fixture = new JsonObject { ["choices"] = new JsonArray(new JsonObject { ["delta"] = new JsonObject { ["content"] = text } }) };
        engine.Dispatch(new() { ["op"] = "io_reply", ["id"] = request.GetString("id"), ["done"] = true, ["data"] = "data: " + JsonValues.Serialize(fixture) + "\n\n" });
    }

    internal static string CopilotResponseId(JsonObject request)
    {
        var matches = Regex.Matches(request.GetString("body"), "Current response_id: ([0-9a-f-]{36})");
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

    internal static JsonObject CodeCall(string name, JsonObject args, JsonObject? body = null, string? id = null)
    {
        if (name == AgentSkill.Turn.Activate)
        {
            if (args.GetString("name") is { Length: > 0 } legacy) args = new() { ["names"] = new JsonArray(legacy) };
        }
        else if (name != CodeMode.Name)
        {
            var nameJson = JsonValues.Serialize(JsonValue.Create(name));
            var owner = body is null ? null : CodeCatalog(body).Where(entry => entry.Value is JsonArray tools &&
                tools.Any(tool => JsonValues.GetText(tool) == name)).Select(entry => entry.Key).SingleOrDefault();
            var code = owner is null ?
                $"const owner = Object.keys(skills).find(id => Object.hasOwn(skills[id], {nameJson})); return await skills[owner][{nameJson}]({JsonValues.Serialize(args)});" :
                $"return await skills[{JsonValues.Serialize(JsonValue.Create(owner))}][{nameJson}]({JsonValues.Serialize(args)});";
            name = CodeMode.Name;
            args = new() { ["code"] = code };
        }
        return new() { ["id"] = id ?? JsonValues.NewId(), ["type"] = "function",
            ["function"] = new JsonObject { ["name"] = name, ["arguments"] = JsonValues.Serialize(args) } };
    }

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
        if (!Offers(request, "inspect_world")) return false;
        var messages = JsonValues.ParseObject(request.GetString("body")).GetArray("messages");
        return messages.Reverse().Where(message => message.GetString("role") is "user" or "system")
            .Select(message => message.GetString("content")).FirstOrDefault(text => text.Length > 0 &&
                !text.StartsWith("Apply the preceding system instruction", StringComparison.Ordinal) &&
                !text.StartsWith("A ChatAgent posted in the room.", StringComparison.Ordinal) &&
                !text.StartsWith("Direct message from a room agent.", StringComparison.Ordinal) &&
                !text.StartsWith("Room playback paused.", StringComparison.Ordinal) &&
                !text.StartsWith("Room playback resumed.", StringComparison.Ordinal) &&
                !text.StartsWith("Room participation changed.", StringComparison.Ordinal) &&
                !text.StartsWith("Session configuration update.", StringComparison.Ordinal))
            ?.StartsWith("Process your inbox. Choose whether to respond.", StringComparison.Ordinal) == true;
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
            if (Offers(item, "room_progress"))
                CompletePreparation(engine, item);
            else Reply(engine, item, """["One","Two","Three","Four","Five","Six"]""");
        }
    }
}
