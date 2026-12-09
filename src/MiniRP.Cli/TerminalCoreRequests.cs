using System.Text.Json.Nodes;
using MiniRP.Protocol;

namespace MiniRP.Cli;

// The backend owns request routing. Terminal dialogs own only their deadline and how they present a reply.
internal sealed class TerminalCoreRequests(IDesktopBackend backend, TerminalLanguage language, CancellationToken stopping)
{
    public async Task CopyAsset(string handle, Stream output)
    {
        while (true)
        {
            var chunk = await OpenAsset(new() { ["op"] = "asset_pull", ["handle"] = handle });
            if (chunk.GetBoolean("done")) return;
            await output.WriteAsync(backend.TakeBinary(chunk.GetString("transfer")), stopping);
        }
    }

    public void CloseAsset(string handle)
    {
        if (handle.Length > 0 && !stopping.IsCancellationRequested)
            backend.Send(new() { ["op"] = "asset_close", ["handle"] = handle });
    }

    public async Task<JsonObject> OpenAsset(JsonObject request) => (await Query(request)).GetObject("result");

    public async Task<JsonObject> Query(JsonObject request)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(stopping);
        deadline.CancelAfter(TimeSpan.FromSeconds(30));
        request["locale"] = language.Locale;
        try { return await backend.Query(request, deadline.Token); }
        catch (DesktopCommandException error) { throw new IOException(language.Error(error.Error), error); }
        catch (OperationCanceledException) when (!stopping.IsCancellationRequested)
        {
            throw new TimeoutException(language.Text("terminal_timeout"));
        }
    }
}
