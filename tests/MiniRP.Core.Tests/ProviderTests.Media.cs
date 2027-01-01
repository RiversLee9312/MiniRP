using System.Text;
using System.Text.Json.Nodes;
using MiniRP.Desktop;
using MiniRP.Core;

namespace MiniRP.Core.Tests;

public sealed partial class ProviderTests
{
    [TestMethod]
    public void LargeFilesPassAttachmentValidationAndReachInlineMediaRequests()
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            JsonObject Attachment(string name, long length)
            {
                using var file = File.Create(Path.Combine(directory.FullName, name));
                file.SetLength(length);
                return new() { ["id"] = name, ["name"] = name + ".pdf", ["mime"] = "application/pdf" };
            }

            var large = Attachment("large", 129L * 1024 * 1024);
            var attachments = new MessageAttachments(directory.FullName);
            attachments.ValidateAssets(new JsonArray(large));

            const int inlineSize = 17_000_000;
            var files = new JsonArray(Attachment("inline", inlineSize));
            var provider = new Provider("fixture", "Fixture", "gemini", ProviderEndpoint.Parse("https://fixture.invalid/v1")!, "", "fixture");
            attachments.Validate(files, provider);
            var messages = new JsonArray(new JsonObject { ["role"] = "user", ["content"] = "Inspect the PDF.",
                ["_harness_asset"] = true, ["attachments"] = files });
            var (_, body) = ModelRequestEncoder.Build(directory.FullName, provider, messages, [], includeMediaData: true);
            var parts = body.GetArray("contents")[0].GetArray("parts");
            Assert.AreEqual(2, parts.Count);
            Assert.AreEqual((inlineSize + 2) / 3 * 4, parts[1].GetObject("inlineData").GetString("data").Length);
            files.Add(large.DeepClone());
            Assert.ThrowsExactly<InvalidOperationException>(() => attachments.Resolve(messages, provider));
        }
        finally { directory.Delete(recursive: true); }
    }

    [TestMethod]
    [DataRow("openai")]
    [DataRow("responses")]
    [DataRow("anthropic")]
    [DataRow("gemini")]
    [DataRow("ollama")]
    public void MediaSamplesHonorCatalogMimeTypesAndUseEachProtocolsImageFormat(string protocol)
    {
        var provider = Provider.From(new() { ["protocol"] = protocol, ["url"] = WebUrl.Parse("https://fixture.invalid/v1")!.ToJson(), ["model"] = "fixture",
            ["modalities"] = new JsonObject { ["input"] = new JsonArray("text", "image/PNG") } });
        Assert.IsTrue(MessageAttachments.Supports(provider, "image/png"));
        Assert.IsFalse(MessageAttachments.Supports(provider, "image/jpeg"));
        Assert.IsFalse(MessageAttachments.Supports(provider with { InputModalities = ["text"] }, "image/png"));
        Assert.IsTrue(MessageAttachments.Supports(provider with { InputModalities = ["image"] }, "image/png"));
        if (protocol != "ollama")
            Assert.IsTrue(MessageAttachments.Supports(provider with { InputModalities = ["file"] }, "application/pdf"));

        var directory = Directory.CreateTempSubdirectory();
        try
        {
            const string png = "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+a1ioAAAAASUVORK5CYII=";
            File.WriteAllBytes(Path.Combine(directory.FullName, "sample"), Convert.FromBase64String(png));
            var messages = new JsonArray(new JsonObject { ["role"] = "user", ["content"] = "Inspect the sample.",
                ["_harness_asset"] = true, ["attachments"] = new JsonArray(new JsonObject { ["id"] = "sample", ["mime"] = "image/png", ["name"] = "sample.png" }) });
            var model = new ModelClient(new HostPort(_ => { }), () => provider, directory.FullName);
            var body = JsonValues.ParseObject(model.Request(provider, messages, null).GetString("body"));
            var content = protocol switch
            {
                "responses" => body.GetArray("input")[0].GetArray("content")[1],
                "gemini" => body.GetArray("contents")[0].GetArray("parts")[1],
                "ollama" => body.GetArray("messages")[0].GetArray("images")[0],
                _ => body.GetArray("messages")[0].GetArray("content")[1]
            };
            var actual = protocol switch
            {
                "openai" => content.GetObject("image_url").GetString("url"),
                "responses" => content.GetString("image_url"),
                "anthropic" => content.GetObject("source").GetString("data"),
                "gemini" => content.GetObject("inlineData").GetString("data"),
                _ => content?.GetValue<string>()
            };
            Assert.AreEqual(protocol is "openai" or "responses" ? "data:image/png;base64," + png : png, actual);
        }
        finally { directory.Delete(recursive: true); }
    }

    [TestMethod]
    [DataRow("openai")]
    [DataRow("responses")]
    [DataRow("anthropic")]
    [DataRow("gemini")]
    [DataRow("ollama")]
    public void SystemMessagesKeepAttachmentReferencesInTheProviderRequest(string protocol)
    {
        var provider = new Provider("fixture", "Fixture", protocol, ProviderEndpoint.Parse("https://fixture.invalid/v1")!, "", "fixture");
        var model = new ModelClient(new HostPort(_ => { }), () => provider);
        var instructionsUrl = MessageAttachments.AssetPrefix + JsonValues.NewId();
        var diagnosticUrl = MessageAttachments.AssetPrefix + JsonValues.NewId();
        JsonObject SystemMessage(string text, string name, string url) => new()
        {
            ["role"] = "system", ["content"] = text,
            ["attachments"] = new JsonArray(new JsonObject { ["url"] = AssetUrlValue.Write(url), ["name"] = name, ["mime"] = "image/png" }),
        };
        var messages = new JsonArray(SystemMessage("Session guidance.", "instructions.png", instructionsUrl),
            new JsonObject { ["role"] = "user", ["content"] = "Start the session." },
            SystemMessage("", "character-diagnostic.png", diagnosticUrl));
        var body = JsonValues.ParseObject(model.Request(provider, messages, null).GetString("body"));
        var (instructions, diagnostic) = protocol switch
        {
            "responses" => (body.GetString("instructions"), body.GetArray("input")[1].GetString("content")),
            "anthropic" => (body.GetString("system"), body.GetString("system")),
            "gemini" => (body.GetObject("systemInstruction").GetArray("parts")[0].GetString("text"),
                body.GetObject("systemInstruction").GetArray("parts")[0].GetString("text")),
            _ => (body.GetArray("messages")[0].GetString("content"), body.GetArray("messages")[2].GetString("content")),
        };
        StringAssert.Contains(instructions, "Session guidance.");
        StringAssert.Contains(instructions, instructionsUrl);
        StringAssert.Contains(instructions, "instructions.png");
        StringAssert.Contains(diagnostic, diagnosticUrl);
        StringAssert.Contains(diagnostic, "character-diagnostic.png");
        Assert.IsFalse(JsonValues.Serialize(body).Contains("data:image/", StringComparison.Ordinal));
    }
}
