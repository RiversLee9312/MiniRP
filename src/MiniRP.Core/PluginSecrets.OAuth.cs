using System.Text.Json.Nodes;

namespace MiniRP.Core;

internal static partial class PluginSecrets
{
    private static Task<JsonObject> Form(HostPort port, PluginPackage package, JsonObject oauth, string endpoint,
        Dictionary<string, string> fields, CancellationToken ct)
    {
        fields["client_id"] = oauth.GetString("clientId");
        var body = string.Join("&", fields.Select(field => field.Key + "=" + Uri.EscapeDataString(field.Value)));
        return port.CallHost("plugin_http", new()
        {
            ["url"] = EndpointValue(package, oauth[endpoint]), ["method"] = "POST",
            ["headers"] = new JsonObject { ["content-type"] = "application/x-www-form-urlencoded" },
            ["body"] = body
        }, ct);
    }

    // RFC 8628. Keep the device code in the sealed slot across short-lived isolate calls.
    private static async Task<JsonObject> OAuth(HostPort port, PluginPackage package, string method,
        JsonObject record, JsonObject oauth, long now, CancellationToken ct)
    {
        var fields = new Dictionary<string, string>();
        var interval = record.GetInt32("interval", 5);
        if (method == "authorize")
        {
            if (record.ContainsKey("access")) throw new InvalidOperationException("Revoke the previous grant first.");
            if (oauth.GetString("scope").Length > 0) fields["scope"] = oauth.GetString("scope");
            var response = await Form(port, package, oauth, "device", fields, ct);
            if (response.GetInt32("status") != 200) throw new InvalidDataException();
            var data = JsonValues.ParseObject(response.GetString("body"));
            var expires = data.GetInt32("expires_in");
            interval = data.GetInt32("interval", 5);
            if (expires <= 0 || interval <= 0) throw new InvalidDataException();
            record["deviceCode"] = Token(data.GetString("device_code"));
            record["authorizationId"] = WorkspaceIds.New();
            record["deadline"] = now + expires;
            record["interval"] = interval;
            record["next"] = now + interval;
            var verification = Endpoint(package, data.GetString("verification_uri"));
            var userCode = Token(data.GetString("user_code"));
            RejectReflection(verification, record);
            RejectReflection(userCode, record);
            return new() { ["verificationUri"] = SkillUrlValue.Write(verification, "web"), ["userCode"] = userCode,
                ["interval"] = interval, ["expiresIn"] = expires };
        }
        if (method == "poll")
        {
            if (record["deadline"] is not JsonValue deadline || deadline.GetValue<long>() <= now)
                throw new InvalidOperationException("Authorization expired.");
            var next = record["next"]!.GetValue<long>();
            if (now < next) return new() { ["authorized"] = false, ["interval"] = next - now };
            fields["grant_type"] = "urn:ietf:params:oauth:grant-type:device_code";
            fields["device_code"] = Token(record.GetString("deviceCode"));
        }
        else if (method == "refresh")
        {
            fields["grant_type"] = "refresh_token";
            fields["refresh_token"] = Token(record.GetString("refresh"));
        }
        else throw new ArgumentException("Unknown credential operation.");

        var result = await Form(port, package, oauth, "token", fields, ct);
        var token = JsonValues.ParseObject(result.GetString("body"));
        if (result.GetInt32("status") != 200)
        {
            var error = token.GetString("error");
            if (method != "poll" || result.GetInt32("status") != 400 ||
                error is not ("authorization_pending" or "slow_down")) throw new InvalidDataException();
            if (error == "slow_down") interval = checked(interval + 5);
            record["next"] = now + interval;
            record["interval"] = interval;
            return new() { ["authorized"] = false, ["interval"] = interval };
        }
        if (!token.GetString("token_type").Equals("Bearer", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException();
        foreach (var field in new[] { "deviceCode", "deadline", "next", "interval", "expires" }) record.Remove(field);
        record["access"] = Token(token.GetString("access_token"));
        if (token.ContainsKey("refresh_token")) record["refresh"] = Token(token.GetString("refresh_token"));
        if (token.ContainsKey("expires_in"))
        {
            if (token.GetInt32("expires_in") <= 0) throw new InvalidDataException();
            record["expires"] = now + token.GetInt32("expires_in");
        }
        return new() { ["authorized"] = true };
    }
}
