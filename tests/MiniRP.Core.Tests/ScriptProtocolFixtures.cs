using System.Text;
using System.Text.Json.Nodes;

namespace MiniRP.Core.Tests;

internal static class ScriptProtocolFixtures
{
    // Test hosts inspect the decoded payload through the real staged-transfer
    // protocol, then normalize it back to the legacy inline field so the
    // production platform step retains a single authoritative read.
    internal static JsonObject InlinePayload(HostPort port, JsonObject item)
    {
        if (item["payloadTransfer"] is not JsonValue value || !value.TryGetValue<string>(out var transfer)) return item;
        var expected = item["payloadBytes"] is JsonValue bytesValue && bytesValue.TryGetValue<long>(out var length) ? length : 0;
        if (transfer.Length == 0 || expected <= 0) throw new InvalidDataException("Invalid staged request payload.");
        using var buffer = new MemoryStream();
        long total = 0;
        while (total < expected)
        {
            var chunk = port.TakeBinary(transfer) ?? throw new IOException("Incomplete staged request payload.");
            buffer.Write(chunk, 0, chunk.Length);
            total += chunk.Length;
            if (total > expected) throw new IOException("Staged request payload exceeded its declared length.");
        }
        item["payload"] = Encoding.UTF8.GetString(buffer.GetBuffer(), 0, (int)buffer.Length);
        item.Remove("payloadTransfer");
        item.Remove("payloadBytes");
        return item;
    }
}
