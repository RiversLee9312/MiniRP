using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;

namespace MiniRP.Protocol;

/// <summary>The immutable, trusted Code Mode load payload shared by the core and capable hosts.</summary>
public sealed record CodeModeBundle(string Bootstrap, string Source, string WebCrypto, string WebCryptoProvider)
{
    public const string Key = "code_mode_bundle";

    public static bool HasPayload(JsonObject request) =>
        request.ContainsKey("bootstrap") || request.ContainsKey("source") ||
        request.ContainsKey("web_crypto") || request.ContainsKey("web_crypto_provider");

    public static CodeModeBundle Read(JsonObject request)
    {
        string Field(string name) => request[name] is JsonValue value && value.TryGetValue<string>(out var text) && text is not null
            ? text : throw new InvalidOperationException("Incomplete Code Mode bundle.");
        return new(Field("bootstrap"), Field("source"), Field("web_crypto"), Field("web_crypto_provider"));
    }

    public void Write(JsonObject request)
    {
        request["bootstrap"] = Bootstrap;
        request["source"] = Source;
        request["web_crypto"] = WebCrypto;
        request["web_crypto_provider"] = WebCryptoProvider;
    }

    // Each field is prefixed with its UTF-16 character length. The resulting
    // versioned string is encoded as UTF-8 for the host's SHA-256 implementation.
    public byte[] FingerprintInput()
    {
        var input = new StringBuilder("MiniRP.CodeMode.bundle.v1\n");
        foreach (var field in new[] { Bootstrap, Source, WebCrypto, WebCryptoProvider })
            input.Append(field.Length.ToString(CultureInfo.InvariantCulture)).Append(':').Append(field);
        return Encoding.UTF8.GetBytes(input.ToString());
    }
}
