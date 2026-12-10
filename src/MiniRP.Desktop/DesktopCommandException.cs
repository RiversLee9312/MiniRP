using System.Text.Json.Nodes;
using MiniRP.Protocol;

namespace MiniRP.Desktop;

internal sealed class DesktopCommandException(JsonObject error) : InvalidOperationException(error.GetString("message", error.GetString("error")))
{
    public JsonObject Error { get; } = error;
}
