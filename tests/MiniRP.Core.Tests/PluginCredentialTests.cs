using System.Text.Json.Nodes;
using MiniRP.Protocol;

namespace MiniRP.Core.Tests;

[TestClass]
public sealed class PluginCredentialTests
{
    private sealed class Clock : TimeProvider
    {
        public int Seconds { get; set; }
        public override DateTimeOffset GetUtcNow() => DateTimeOffset.UnixEpoch.AddSeconds(Seconds);
    }

    [TestMethod]
    public async Task DeviceAuthorizationIsBoundToIdentityAndEndpointAndRotatesBeforeRevocation()
    {
        var clock = new Clock();
        var vault = new Dictionary<string, string>();
        var requests = new List<JsonObject>();
        var answers = new Queue<(int Status, string Body)>();
        HostPort? port = null;
        port = new(message =>
        {
            var result = new JsonObject();
            if (message.GetString("kind") == "plugin_secret")
            {
                var key = message.GetString("owner") + "/" + message.GetString("key");
                switch (message.GetString("operation"))
                {
                    case "set": vault[key] = message.GetString("value"); break;
                    case "get": result["value"] = vault.GetValueOrDefault(key); break;
                    case "delete": vault.Remove(key); break;
                }
            }
            else
            {
                requests.Add(message);
                var (status, body) = answers.Dequeue();
                result["status"] = status;
                result["body"] = body;
            }
            port!.Reply(new() { ["id"] = message.GetString("id"), ["result"] = result });
        });
        var package = new PluginPackage("reports", "Reports", "", JsonValues.ParseObject("""
            {"packageName":"test.reports","permissions":["secrets","http"],"network":["https://auth.example","https://api.example"]}
            """), Signer: "fixture");
        var binding = JsonValues.ParseObject("""
            {"id":"reports","resource":"https://api.example/reports","oauth":{"device":"https://auth.example/device",
            "token":"https://auth.example/token","revoke":"https://auth.example/revoke","clientId":"app","scope":"reports read"}}
            """);
        var original = binding.ToJsonString();
        binding["resource"] = WebUrl.Parse(binding.GetString("resource"))!.ToJson();
        foreach (var field in new[] { "device", "token", "revoke" })
            binding.GetObject("oauth")[field] = WebUrl.Parse(binding.GetObject("oauth").GetString(field))!.ToJson();
        Task<JsonNode?> Invoke(string name, PluginPackage? caller = null, JsonObject? args = null) =>
            PluginSecrets.Access(port, caller ?? package, name, args ?? new() { ["id"] = "reports" }, default, clock);

        await PluginSecrets.Configure(port, package, binding, default);
        var slot = vault.Keys.Single();
        var configured = JsonValues.ParseObject(vault[slot]);
        Assert.AreEqual("https://api.example/reports", configured.GetObject("resource").GetString("href"));
        vault[slot] = original;
        Assert.IsTrue((await Invoke("status")).GetBoolean("configured"));
        Assert.AreEqual(original, vault["legacy-url-" + slot]);
        Assert.AreEqual("web", JsonValues.ParseObject(vault[slot]).GetObject("oauth").GetObject("device").GetString("type"));
        Assert.IsFalse((await Invoke("status", package with { Signer = "other" })).GetBoolean("configured"));
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => Invoke("get"));
        await Assert.ThrowsExactlyAsync<ArgumentException>(() => Invoke("request", args: new()
            { ["id"] = "reports", ["url"] = "https://other.example/" }));
        Assert.IsEmpty(requests);
        answers.Enqueue((200, """
            {"verification_uri":"https://auth.example/confirm","device_code":"device-fixture","user_code":"USER","interval":2,"expires_in":90}
            """));
        var start = await Invoke("authorize");
        Assert.AreEqual("USER", start.GetString("userCode"));
        Assert.AreEqual("https://auth.example/confirm", start.GetObject("verificationUri").GetString("href"));
        Assert.IsFalse(start!.ToJsonString().Contains("device-fixture"));
        Assert.AreEqual(2, (await Invoke("poll")).GetInt32("interval"));
        using (var stop = new CancellationTokenSource(TimeSpan.FromSeconds(5)))
        {
            var waiting = PluginSecrets.Access(port, package, "waitForAuthorization", new() { ["id"] = "reports" },
                stop.Token, clock);
            Assert.IsFalse(waiting.IsCompleted);
            Assert.IsFalse((await Invoke("status").WaitAsync(stop.Token)).GetBoolean("authorized"));
            stop.Cancel();
            await Assert.ThrowsAsync<OperationCanceledException>(() => waiting);
        }
        Assert.HasCount(1, requests);
        clock.Seconds = 2;
        answers.Enqueue((400, """{"error":"slow_down"}"""));
        Assert.AreEqual(7, (await Invoke("poll")).GetInt32("interval"));
        clock.Seconds = 9;
        answers.Enqueue((200, """{"access_token":"first","token_type":"Bearer","refresh_token":"old","expires_in":2}"""));
        Assert.AreEqual("""{"authorized":true}""", (await Invoke("waitForAuthorization"))!.ToJsonString());
        Assert.AreEqual("""{"authorized":true}""", (await Invoke("waitForAuthorization"))!.ToJsonString());
        clock.Seconds = 11;
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => Invoke("request"));
        answers.Enqueue((200, """{"access_token":"second","token_type":"bearer","refresh_token":"new"}"""));
        await Invoke("refresh");
        StringAssert.Contains(requests.Last().GetString("body"), "refresh_token=old");
        answers.Enqueue((200, "ok"));
        Assert.AreEqual("ok", (await Invoke("request")).GetString("body"));
        Assert.AreEqual("https://api.example/reports", SkillUrlValue.Read(requests.Last()["url"], "web"));
        Assert.AreEqual("Bearer second", requests.Last().GetObject("headers").GetString("authorization"));
        foreach (var reflected in new[] { "Bearer second", "new", "%73econd", "c2Vjb25k", """{"value":"se\u0063ond"}""" })
        {
            answers.Enqueue((200, reflected));
            await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => Invoke("request"));
        }
        answers.Enqueue((200, ""));
        answers.Enqueue((200, ""));
        await Invoke("revoke");
        StringAssert.Contains(requests[^2].GetString("body"), "token=new");
        Assert.IsEmpty(vault);
    }
}
