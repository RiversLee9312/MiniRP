using System.Text.Json.Nodes;
using MiniRP.Protocol;

namespace MiniRP.Cli;

internal interface IDesktopBackend
{
    void Send(JsonObject command);
    Task<JsonObject> Query(JsonObject command, CancellationToken cancellation);
    IAsyncEnumerable<JsonObject[]> Listen(CancellationToken cancellation);
    byte[] TakeBinary(string transfer);
}

internal sealed class DesktopCommandException(JsonObject error) : InvalidOperationException(error.GetString("message", error.GetString("error")))
{
    public JsonObject Error { get; } = error;
}
