using Microsoft.AspNetCore.Http;
using System.Text.Json.Nodes;
using MiniRP.Protocol;

namespace MiniRP.Cli;

internal sealed class WebDesktopAccess(string secret)
{
    private string host = "";
    private string sessionCookie = "";

    public void Bind(Uri address)
    {
        host = address.Authority;
        sessionCookie = "MiniRP-" + address.Port;
    }

    public async Task Invoke(HttpContext context, RequestDelegate next)
    {
        var card = context.Request.Path.StartsWithSegments("/openui");
        var cardResource = HttpMethods.IsGet(context.Request.Method) &&
            (card || context.Request.Path.StartsWithSegments("/fonts"));
        if (context.Request.Host.Value != host ||
            context.Request.Headers.Origin is { Count: > 0 } origin && origin.ToString() != "http://" + host &&
            !(cardResource && origin.ToString() == "null") ||
            context.Request.Path.StartsWithSegments("/api") && context.Request.Headers["Sec-Fetch-Site"] == "cross-site")
        {
            context.Response.StatusCode = 403;
            return;
        }
        context.Response.Headers.CacheControl = "no-store";
        context.Response.Headers["X-Content-Type-Options"] = "nosniff";
        context.Response.Headers["Referrer-Policy"] = "no-referrer";
        context.Response.Headers["Content-Security-Policy"] = card
            ? "sandbox allow-scripts; frame-ancestors 'self'" + (context.Request.Path == "/openui/preview.html"
                ? $"; connect-src http://{host}/openui/ http://{host}/fonts/" : "")
            : "default-src 'self'; script-src 'self'; style-src 'self' 'unsafe-inline'; img-src 'self' data: blob: https:; media-src 'self' blob:; object-src 'none'; base-uri 'none'; frame-ancestors 'none'; form-action 'self'";
        if (cardResource) context.Response.Headers.AccessControlAllowOrigin = "*";
        if (HttpMethods.IsGet(context.Request.Method) && context.Request.Path.Value == "/connect/" + secret)
        {
            context.Response.Cookies.Append(sessionCookie, secret,
                new CookieOptions { HttpOnly = true, SameSite = Microsoft.AspNetCore.Http.SameSiteMode.Strict, Path = "/" });
            context.Response.Redirect("/");
            return;
        }
        if (!cardResource && (!context.Request.Cookies.TryGetValue(sessionCookie, out var cookie) || cookie != secret))
        {
            context.Response.StatusCode = 401;
            await context.Response.WriteAsync("Open MiniRP using the URL printed in its terminal.");
            return;
        }
        try { await next(context); }
        catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested) { }
        catch (Exception error) when (!context.Response.HasStarted &&
            error is ArgumentException or InvalidOperationException or IOException or System.Text.Json.JsonException or OperationCanceledException)
        {
            context.Response.Clear();
            context.Response.StatusCode = error is OperationCanceledException ? 408 : 400;
            var failure = JsonValues.Error(error is OperationCanceledException ? "The request timed out." : error.Message);
            if (error is DesktopCommandException command)
                foreach (var key in new[] { "message_key", "message_args" })
                    if (command.Error[key] is { } value) failure[key] = value.DeepClone();
            InterfaceError.Describe(failure, error, field: "error");
            await WebDesktop.WriteJson(context, failure);
        }
    }
}
