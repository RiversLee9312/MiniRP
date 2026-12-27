using System.Text.Json.Nodes;
using MiniRP.Protocol;

namespace MiniRP.Core;

// Model-free local page reader used only when the host provides an isolated
// browser profile. It performs fixed navigation and capture; no model clicks,
// scrolls, rewrites queries or drives search engines.
public sealed class LocalPageFetcher(HostPort port)
{
    internal async Task<JsonObject> Fetch(string url, CancellationToken ct)
    {
        var canonical = PageSource.ValidateUrl(url);
        ct.ThrowIfCancellationRequested();
        var job = "fetch-" + JsonValues.NewId();
        try
        {
            await port.Browser(job, "browser_navigate", new() { ["url"] = WebUrl.Parse(canonical)!.ToJson() }, ct);
            var page = await port.Browser(job, "capture_page", new(), ct);
            var content = page.GetString("content");
            if (string.IsNullOrWhiteSpace(content)) throw new IOException("The local browser returned no readable content.");
            var address = WebUrl.Read(page["url"]) ?? WebUrl.Parse(canonical)!;
            var errors = page["frame_errors"] as JsonArray;
            var readiness = page["readiness"] as JsonObject;
            var completeness = page.GetString("completeness");
            if (completeness.Length == 0)
                completeness = errors is { Count: > 0 } ? "partial" :
                    readiness is not null && readiness.GetBoolean("stable") && !readiness.GetBoolean("timed_out") ? "complete" : "unknown";
            if (errors is { Count: > 0 } && completeness != "partial") completeness = "partial";
            else if (readiness is not null && readiness.GetBoolean("timed_out") && completeness == "complete") completeness = "unknown";
            return new JsonObject
            {
                ["title"] = page.GetString("title"),
                ["url"] = address.ToJson(),
                ["content"] = content,
                ["completeness"] = completeness
            };
        }
        finally
        {
            using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(8));
            try { await port.Browser(job, "browser_close", new(), cleanup.Token); }
            catch (Exception) { }
        }
    }
}
