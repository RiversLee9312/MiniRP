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

    internal static string Pack(string root, string name, X509Certificate2 certificate, string manifest, string js, Action<string>? files = null)
    {
        var source = Path.Combine(root, name);
        Directory.CreateDirectory(source);
        File.WriteAllText(Path.Combine(source, "manifest.json"), manifest);
        File.WriteAllText(Path.Combine(source, "index.js"), js);
        files?.Invoke(source);
        var package = Path.Combine(root, name + ".plugin");
        PluginArchive.Pack(source, package, certificate);
        return package;
    }

    internal static string ChatDb(string root, string package, X509Certificate2 certificate, string id) =>
        Path.Combine(root, "plugins", "data", package + "." + certificate.GetCertHashString(HashAlgorithmName.SHA256), "chat", id + ".sqlite");

    internal static void Configure(Engine engine) => engine.Dispatch(new() { ["op"] = "configure",
        ["provider"] = new JsonObject { ["url"] = "http://fixture.invalid/v1", ["model"] = "fixture" } });

    internal static bool Offers(JsonObject request, string tool) => JsonValues.ParseObject(request.GetString("body")).GetArray("tools")
        .Any(item => item.GetObject("function").GetString("name") == tool);

    internal static void CompletePreparation(Engine engine, JsonObject request)
    {
        var definition = JsonValues.ParseObject(request.GetString("body")).GetArray("tools")
            .Select(tool => tool.GetObject("function")).Single(tool => tool.GetString("name") == "room_progress");
        var (field, schema) = definition.GetObject("parameters").GetObject("properties").Single();
        ReplyTool(engine, request, "room_progress", new() { [field] = schema.GetInt32("maximum") });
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
        var call = new JsonObject { ["id"] = JsonValues.NewId(), ["type"] = "function",
            ["function"] = new JsonObject { ["name"] = name, ["arguments"] = JsonValues.Serialize(args) } };
        var frame = new JsonObject { ["choices"] = new JsonArray(new JsonObject
            { ["delta"] = new JsonObject { ["tool_calls"] = new JsonArray(call) } }) };
        if (promptTokens > 0) frame["usage"] = new JsonObject { ["prompt_tokens"] = promptTokens };
        engine.Dispatch(new() { ["op"] = "io_reply", ["id"] = request.GetString("id"), ["done"] = true,
            ["data"] = "data: " + JsonValues.Serialize(frame) + "\n\n" });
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
        if (!request.GetString("body").Contains("\"inspect_world\"", StringComparison.Ordinal) || !Offers(request, "inspect_world")) return false;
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
            if (item.GetString("body").Contains("\"room_progress\"", StringComparison.Ordinal) && Offers(item, "room_progress"))
                CompletePreparation(engine, item);
            else Reply(engine, item, """["One","Two","Three","Four","Five","Six"]""");
        }
    }
}
