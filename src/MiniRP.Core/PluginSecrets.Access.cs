using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using MiniRP.Protocol;

namespace MiniRP.Core;

internal sealed partial class PluginRuntime
{
    internal Task ConfigureSecret(JsonObject input, string preset, CancellationToken ct)
    {
        var package = Installed(input.GetString("plugin"));
        RequireScope(package, preset);
        if (preview || !package.Signed || input.GetString("signer") != package.Signer ||
            input.GetString("packageName") != package.PackageName)
            throw new UnauthorizedAccessException("Check the installed plugin identity.");
        return PluginSecrets.Configure(port, package, input.GetObject("config"), ct);
    }
}

internal static partial class PluginSecrets
{
    // Serialise read/modify/write across concurrent invocations, including refresh token rotation.
    private static readonly SemaphoreSlim[] Locks = Enumerable.Range(0, 64).Select(_ => new SemaphoreSlim(1, 1)).ToArray();

    private static (string Owner, string Id, SemaphoreSlim Gate) Slot(PluginPackage package, JsonObject args)
    {
        if (!package.Signed || !package.Has("secrets") || !package.Has("http"))
            throw new UnauthorizedAccessException("Signed plugins need secrets and http permissions.");
        var id = args.GetString("id");
        if (!PluginSecretNames.ValidId(id)) throw new ArgumentException("Invalid credential id.");
        var owner = "credentials-" + package.StorageKey;
        return (owner, id, Locks[(uint)HashCode.Combine(owner, id) % Locks.Length]);
    }

    private static string Endpoint(PluginPackage package, string endpoint)
    {
        if (!PluginPackage.TryHttp(endpoint, out var uri) || uri.Scheme != Uri.UriSchemeHttps ||
            uri.Fragment.Length > 0 || endpoint.Contains('\\') ||
            !package.Manifest.GetArray("network").Any(origin => JsonValues.GetText(origin) == uri.GetLeftPart(UriPartial.Authority)))
            throw new UnauthorizedAccessException("Use a declared HTTPS endpoint.");
        return uri.AbsoluteUri;
    }

    private static JsonObject EndpointValue(PluginPackage package, JsonNode? value) =>
        SkillUrlValue.Write(Endpoint(package, SkillUrlValue.Read(value, "web")), "web");

    private static string BackupOwner(string owner) => "legacy-url-" + owner;

    private static async Task UpgradeEndpoints(HostPort port, PluginPackage package, string owner, string id, string stored,
        JsonObject record, CancellationToken token)
    {
        var changed = false;
        void Upgrade(JsonObject container, string field)
        {
            if (container[field] is not JsonValue old || !old.TryGetValue<string>(out var endpoint)) return;
            container[field] = SkillUrlValue.Write(Endpoint(package, endpoint), "web");
            changed = true;
        }
        Upgrade(record, "resource");
        if (record["oauth"] is JsonObject oauth)
            foreach (var field in new[] { "device", "token", "revoke" }) Upgrade(oauth, field);
        if (!changed) return;
        var backup = BackupOwner(owner);
        if ((await Call(port, backup, "get", id, null, token)).GetString("value").Length == 0)
            await Call(port, backup, "set", id, stored, token);
        await Call(port, owner, "set", id, record.ToJsonString(), token);
    }

    private static string Token(string value) =>
        value.Length is > 0 and <= 16384 && value.All(ch => ch is >= '!' and <= '~')
            ? value : throw new InvalidDataException("Invalid credential.");

    // Called only by the user-facing host. No endpoint, header or token comes from a plugin call.
    internal static async Task Configure(HostPort port, PluginPackage package, JsonObject config, CancellationToken ct)
    {
        var (owner, id, gate) = Slot(package, config);
        var record = new JsonObject
        {
            ["resource"] = EndpointValue(package, config["resource"]),
            ["method"] = config.GetString("method", "GET") is "GET" or "POST" ? config.GetString("method", "GET") :
                throw new ArgumentException("Choose GET or POST.")
        };
        if (config["oauth"] is JsonObject oauth)
        {
            var binding = new JsonObject { ["clientId"] = Token(oauth.GetString("clientId")), ["scope"] = oauth.GetString("scope") };
            foreach (var key in new[] { "device", "token", "revoke" })
            {
                var url = EndpointValue(package, oauth[key]);
                if (JsonNode.DeepEquals(url, record["resource"])) throw new ArgumentException("Choose a separate resource endpoint.");
                binding[key] = url;
            }
            record["oauth"] = binding;
        }
        else
        {
            record["access"] = Token(config.GetString("value"));
            record["header"] = config.GetString("header", "authorization") switch
            {
                "authorization" => "authorization", "x-api-key" => "x-api-key",
                _ => throw new ArgumentException("Unsupported credential header.")
            };
        }
        await gate.WaitAsync(ct);
        try { await Call(port, owner, "set", id, JsonValues.Serialize(record), ct); }
        finally { gate.Release(); }
    }

    internal static async Task<JsonNode?> Access(HostPort port, PluginPackage package, string method, JsonObject args,
        CancellationToken ct, TimeProvider? clock = null)
    {
        var (owner, id, gate) = Slot(package, args);
        if (args.Any(field => field.Key != "id" && !(method == "request" && field.Key == "body")))
            throw new ArgumentException("Unexpected credential arguments.");
        string? authorization = null;
        var time = clock ?? TimeProvider.System;
        while (true)
        {
            var result = await Step();
            if (method != "waitForAuthorization" || result.GetBoolean("authorized")) return result;
            // Release the slot between requests so another invocation can revoke or replace it.
            await Task.Delay(TimeSpan.FromSeconds(result.GetInt32("interval")), time, ct);
        }

        async Task<JsonNode?> Step()
        {
            await gate.WaitAsync(ct);
            try
            {
                var stored = (await Call(port, owner, "get", id, null, ct)).GetString("value");
                var record = stored.Length == 0 ? new JsonObject() : JsonValues.ParseObject(stored);
                if (stored.Length > 0) await UpgradeEndpoints(port, package, owner, id, stored, record, ct);
                var oauth = record.GetObject("oauth");
                var now = time.GetUtcNow().ToUnixTimeSeconds();
                var valid = record.GetString("access").Length > 0 && (!record.ContainsKey("expires") ||
                    record["expires"]!.GetValue<long>() > now);
                if (method == "status") return new JsonObject { ["configured"] = stored.Length > 0, ["authorized"] = valid };
                if (stored.Length == 0) throw new InvalidOperationException("Configure this credential in the host.");
                if (method == "revoke")
                {
                    if (oauth.Count > 0)
                        foreach (var key in new[] { "refresh", "access" })
                            if (record.GetString(key).Length > 0)
                            {
                                var result = await Form(port, package, oauth, "revoke", new()
                                {
                                    ["token"] = record.GetString(key), ["token_type_hint"] = key + "_token"
                                }, ct);
                                if (result.GetInt32("status") != 200) throw new InvalidOperationException("Revocation failed.");
                            }
                    await Call(port, BackupOwner(owner), "delete", id, null, ct);
                    await Call(port, owner, "delete", id, null, ct);
                    return null;
                }
                if (method == "request")
                {
                    if (!valid) throw new InvalidOperationException("Authorize or refresh this credential.");
                    return await Request(port, package, record, args, ct);
                }
                if (oauth.Count == 0) throw new InvalidOperationException("OAuth is unavailable.");
                var wait = method == "waitForAuthorization";
                if (wait)
                {
                    record["authorizationId"] ??= WorkspaceIds.New();
                    var current = record.GetString("authorizationId");
                    authorization ??= current;
                    if (current != authorization) throw new InvalidOperationException("Authorization changed.");
                    if (valid) return new JsonObject { ["authorized"] = true };
                }
                var response = await OAuth(port, package, wait ? "poll" : method, record, oauth, now, ct);
                if (wait && !response.GetBoolean("authorized"))
                    response["interval"] = (int)Math.Clamp(record["next"]!.GetValue<long>() - now, 1,
                        Math.Clamp(record["deadline"]!.GetValue<long>() - now, 1, 86400));
                await Call(port, owner, "set", id, JsonValues.Serialize(record), ct);
                return response;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception) { throw new InvalidOperationException("Credential operation failed. Check authorization and the configured endpoint."); }
            finally { gate.Release(); }
        }
    }

    // The user chooses the trusted resource. Guard against accidental echoes
    // in plaintext, percent-encoded fields, JSON strings and common token encodings.
    private static void RejectReflection(string body, JsonObject record)
    {
        if (body.Length == 0) return;
        var sensitive = new HashSet<string>(StringComparer.Ordinal);
        foreach (var field in new[] { "access", "refresh", "deviceCode" })
        {
            var token = record.GetString(field);
            if (token.Length == 0) continue;
            sensitive.Add(token);
            foreach (var raw in new[] { token, "Bearer " + token })
            {
                var encoded = Convert.ToBase64String(Encoding.UTF8.GetBytes(raw));
                sensitive.Add(encoded);
                sensitive.Add(encoded.TrimEnd('=').Replace('+', '-').Replace('/', '_'));
            }
        }

        void Check(string text)
        {
            var decoded = text.Contains('%') ? Uri.UnescapeDataString(text) : text;
            foreach (var secret in sensitive)
                if (text.Contains(secret, StringComparison.Ordinal) || decoded.Contains(secret, StringComparison.Ordinal))
                    throw new InvalidDataException("The resource reflected a credential.");
        }

        Check(body);
        if (!body.Contains('\\')) return;
        var reader = new Utf8JsonReader(Encoding.UTF8.GetBytes(body));
        try
        {
            while (reader.Read())
                if (reader.ValueIsEscaped && reader.TokenType is JsonTokenType.String or JsonTokenType.PropertyName)
                    Check(reader.GetString()!);
        }
        catch (JsonException) when (body.AsSpan().TrimStart() is not ['{' or '[' or '"', ..])
        {
            // The endpoint can return ordinary text containing a backslash.
        }
    }

    private static async Task<JsonObject> Request(HostPort port, PluginPackage package, JsonObject record, JsonObject args, CancellationToken ct)
    {
        var key = record.GetString("header", "authorization");
        var value = Token(record.GetString("access"));
        var headers = new JsonObject { [key] = key == "authorization" ? "Bearer " + value : value };
        var request = new JsonObject { ["method"] = record.GetString("method"), ["headers"] = headers,
            ["url"] = EndpointValue(package, record["resource"]) };
        if (request.GetString("method") == "POST")
        {
            var body = args.GetString("body");
            if (body.Length > 262144) throw new ArgumentException("Request too large.");
            headers["content-type"] = "application/json";
            request["body"] = body;
        }
        var result = await port.CallHost("plugin_http", request, ct);
        var status = result.GetInt32("status");
        // Neither response headers, redirect locations nor error diagnostics cross the boundary.
        var text = status is >= 200 and < 300 ? result.GetString("body") : "";
        RejectReflection(text, record);
        return new() { ["status"] = status, ["body"] = text };
    }
}
