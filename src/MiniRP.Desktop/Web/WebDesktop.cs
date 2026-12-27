using System.Diagnostics;
using System.Net;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.StaticFiles;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Net.Http.Headers;
using MiniRP.Protocol;

namespace MiniRP.Desktop;

internal static partial class WebDesktop
{
    private static readonly FileExtensionContentTypeProvider Types = new()
    {
        Mappings = { [".heic"] = "image/heic", [".heif"] = "image/heif" }
    };
    private static readonly HashSet<string> Operations = new(StringComparer.Ordinal)
    {
        "home", "list_presets", "list_chats", "library_page", "select_chat", "start_chat", "search_chats", "create_preset", "open_preset",
        "resume_preset_interview", "show_copilot", "copilot_input", "copilot_history", "answer_room_question", "set_room_paused", "room_reading_speed", "select_ensemble_chat", "set_ensemble_presence", "open_ensemble_dm", "ensemble_member_trace", "rename_ensemble_chat", "set_chat_avatar", "message", "system_message", "steer",
        "retry_storage_migration", "retry_room_network", "retry_copilot_readiness", "resume_run", "agent_foreground",
        "cancel", "branch", "rename", "delete_chat", "delete_preset",
        "model_help_send", "model_help_stop", "model_help_close",
        "memory", "models", "model_effort_levels", "plugins_list", "plugin_locale", "plugin_settings", "plugin_page",
        "plugin_setting", "plugin_secret_configure", "plugin_action", "plugin_enabled", "plugin_scope", "plugin_uninstall", "plugin_command", "plugin_permission",
        "plugin_projects", "plugin_project_list", "plugin_project_create", "plugin_project_select", "plugin_project_open", "open_plugin_project"
    };
    private static readonly HashSet<string> Queries = new(StringComparer.Ordinal)
        { "set_chat_avatar", "plugin_secret_configure", "library_page", "search_chats", "memory", "models", "model_effort_levels", "plugin_page", "open_ensemble_dm", "ensemble_member_trace", "set_ensemble_presence", "message", "system_message", "steer", "show_copilot", "copilot_input", "copilot_history", "answer_room_question", "set_room_paused",
        "plugin_projects", "plugin_project_list", "plugin_project_create", "plugin_project_select", "plugin_project_open", "open_plugin_project" };

    public static string ContentType(string name) =>
        Types.TryGetContentType(name, out var type) ? type : "application/octet-stream";

    public static async Task Run(WebSession session, DesktopLaunchMode mode, BrowserHost browser, CancellationToken token,
        Func<string, CancellationToken, Task>? nativeWindow = null)
    {
        if (!File.Exists(Path.Combine(WebSession.StaticRoot, "index.html")))
            throw new FileNotFoundException("Build the bundled Web UI with the desktop build script.");
        var secret = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));
        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions
        {
            ContentRootPath = AppContext.BaseDirectory, WebRootPath = WebSession.StaticRoot
        });
        builder.WebHost.UseKestrel(options =>
        {
            options.AddServerHeader = false;
            options.Listen(IPAddress.Loopback, 0);
        });
        builder.Host.UseConsoleLifetime();
        builder.WebHost.ConfigureKestrel(options => options.Limits.MaxRequestBodySize = 17_000_000);
        builder.Logging.ClearProviders();
        await using var app = builder.Build();
        var access = new WebDesktopAccess(secret);
        app.Use(access.Invoke);

        app.UseDefaultFiles();
        app.UseStaticFiles();
        MapTranscriptEndpoints(app, session);
        MapSettingsEndpoints(app, session);
        MapCommandEndpoints(app, session);
        MapFileEndpoints(app, session);
        await app.StartAsync(token);
        var address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single();
        access.Bind(new Uri(address));
        var url = address + "/connect/" + secret;
        // The native macOS window receives its one-time link within this process.
        if (nativeWindow is null && (mode != DesktopLaunchMode.Window || !OperatingSystem.IsMacOS()))
            Console.WriteLine("MiniRP WebUI: " + url);
        if (mode == DesktopLaunchMode.Window)
        {
            using var stopping = CancellationTokenSource.CreateLinkedTokenSource(token, app.Lifetime.ApplicationStopping);
            try
            {
                if (nativeWindow is not null) await nativeWindow(url, stopping.Token);
                else await browser.RunWindow(url, BrowserSetupUi.Desktop, stopping.Token);
            }
            finally
            {
                app.Lifetime.StopApplication();
                await app.StopAsync();
            }
            return;
        }
        Console.WriteLine("Press Ctrl+C to stop MiniRP.");
        if (mode == DesktopLaunchMode.Browser) OpenBrowser(url);
        await app.WaitForShutdownAsync(token);
    }

    private static async Task Events(WebSession session, HttpContext context, CancellationToken stopping)
    {
        context.Response.ContentType = "text/event-stream";
        context.Features.Get<IHttpResponseBodyFeature>()?.DisableBuffering();
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(stopping, context.RequestAborted);
        var client = Guid.TryParseExact(context.Request.Query["client"].ToString(), "D", out var id) ? id.ToString("D") : "";
        var surface = context.Request.Query["surface"] == "1" ? session.OpenSurface(client) : null;
        try
        {
            if (surface is not null)
            {
                await context.Response.WriteAsync("event: surface\ndata: " + surface + "\n\n", lifetime.Token);
                await context.Response.Body.FlushAsync(lifetime.Token);
            }
            await foreach (var batch in session.Listen(lifetime.Token))
            {
                var data = string.Join(',', batch.Where(item => !item.ContainsKey("web_locale") || item.GetString("web_client") == client)
                    .Select(JsonValues.Serialize));
                await context.Response.WriteAsync("data: [" + data + "]\n\n", lifetime.Token);
                await context.Response.Body.FlushAsync(lifetime.Token);
            }
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        finally { if (surface is not null) session.CloseSurface(surface); }
    }

    private static async Task Import(WebSession session, HttpContext context, string type)
    {
        if (type is not ("preset" or "save" or "room" or "plugin")) throw new ArgumentException("Choose a supported archive type.");
        var id = Guid.NewGuid().ToString("N");
        var path = session.StagingPath(id + "." + type);
        using var limit = Timeout(context, 300);
        var keep = false;
        try
        {
            await UploadArchive(context, path, limit.Token);
            var request = new JsonObject { ["op"] = type == "plugin" ? "plugin_inspect" : "archive_import",
                ["path"] = path, ["type"] = type };
            AddWebClient(context, request);
            var result = (JsonObject)(await session.Query(request, limit.Token)).DeepClone();
            if (type == "plugin")
            {
                result["install"] = id;
                keep = true;
            }
            await WriteJson(context, result);
        }
        catch (Exception error) when (type != "plugin" &&
            error is ArgumentException or InvalidOperationException or IOException or System.Text.Json.JsonException)
        {
            context.Response.StatusCode = 400;
            await WriteJson(context, new() { ["code"] = "workspace_import_failed" });
        }
        finally { if (!keep) File.Delete(path); }
    }

    private static MultipartReader ReadUpload(HttpContext context, string invalidUploadMessage, long? requestLimit = null)
    {
        if (context.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } limit)
            limit.MaxRequestBodySize = requestLimit;
        if (!MediaTypeHeaderValue.TryParse(context.Request.ContentType, out var contentType) ||
            contentType.MediaType != "multipart/form-data" ||
            HeaderUtilities.RemoveQuotes(contentType.Boundary).Value is not { Length: > 0 and <= 128 } boundary)
            throw new ArgumentException(invalidUploadMessage);
        return new MultipartReader(boundary, context.Request.Body);
    }

    private static async Task UploadArchive(HttpContext context, string path, CancellationToken ct)
    {
        // The workspace format permits up to 8 GiB of expanded data. Leave room for ZIP and multipart headers.
        const long archiveSize = 8L * 1024 * 1024 * 1024 + 64 * 1024 * 1024;
        var multipart = ReadUpload(context, "Choose an archive.", archiveSize + 1024 * 1024);
        multipart.BodyLengthLimit = archiveSize;
        var section = await multipart.ReadNextSectionAsync(ct);
        if (section is null || !ContentDispositionHeaderValue.TryParse(section.ContentDisposition, out var disposition) ||
            !disposition.IsFileDisposition())
            throw new ArgumentException("Choose an archive.");
        await using (var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, true))
            await section.Body.CopyToAsync(output, ct);
        if (await multipart.ReadNextSectionAsync(ct) is not null) throw new ArgumentException("Choose one archive.");
    }

    private static async Task Install(WebSession session, HttpContext context, string id)
    {
        if (!Guid.TryParseExact(id, "N", out _)) throw new ArgumentException("Choose a plugin package.");
        var path = session.StagingPath(id + ".plugin");
        if (!File.Exists(path)) throw new ArgumentException("This plugin package is unavailable.");
        using var limit = Timeout(context, 60);
        try
        {
            await WriteJson(context, await session.Query(new() { ["op"] = "plugin_install", ["path"] = path }, limit.Token));
            session.Send(new() { ["op"] = "plugins_list" });
            session.Send(new() { ["op"] = "plugin_settings" });
        }
        finally { File.Delete(path); }
    }

    private static async Task Export(WebSession session, HttpContext context)
    {
        var request = await ReadJson(context);
        var extension = request.GetString("type") switch
        {
            "room" => ".minirp-room", "preset" => ".minirp-preset", "save" => ".minirp-save", "plugin" => ".plugin",
            "transcript" => ".jsonl", _ => throw new ArgumentException("Choose a supported export type.")
        };
        var name = SafeName(request.GetString("name"), "MiniRP") + extension;
        var path = session.StagingPath(Guid.NewGuid().ToString("N") + extension);
        using var limit = Timeout(context, 300);
        try
        {
            var command = new JsonObject { ["op"] = "archive_export", ["path"] = path };
            foreach (var key in new[] { "type", "preset", "room", "chat", "conversation", "id", "agent", "run" })
                if (request[key] is { } value) command[key] = value.DeepClone();
            await session.Query(command, limit.Token);
            await Results.File(path, "application/octet-stream", name).ExecuteAsync(context);
        }
        finally { File.Delete(path); }
    }

    private static async Task Asset(WebSession session, HttpContext context)
    {
        var query = context.Request.Query;
        var mode = query["mode"].ToString();
        var command = new JsonObject { ["op"] = mode switch
        {
            "background" => "preset_background_open", "avatar" => "preset_avatar_open", "chat_avatar" => "chat_avatar_open", "display" => "display_asset_open", _ => "asset_open"
        } };
        command["url"] = AssetUrl.Parse(query["url"].ToString())?.ToJson() ?? throw new BadHttpRequestException("Expected an Asset URL.");
        foreach (var key in new[] { "agent", "preset", "room", "conversation", "block" })
            command[key] = query[key].ToString();
        if (mode == "background") command["frame"] = query["frame"].ToString();
        if (mode == "chat_avatar") command["chat"] = query["chat"].ToString();
        if (mode == "avatar") command["participant"] = query["participant"].ToString();
        if (query["attachment"] is { Count: > 0 } attachment) command["attachment"] = JsonValues.ParseObject(attachment.ToString());
        using var limit = Timeout(context, 300);
        var info = (await session.Query(command, limit.Token)).GetObject("result");
        var handle = info.GetString("handle");
        try
        {
            var type = info.GetString("mimeType");
            var inline = query["inline"] == "1" && IsMedia(type);
            var first = (await session.Query(new() { ["op"] = "asset_pull", ["handle"] = handle }, limit.Token)).GetObject("result");
            context.Response.ContentType = inline ? type : "application/octet-stream";
            if (!inline)
            {
                var header = new ContentDispositionHeaderValue("attachment");
                header.SetHttpFileName(SafeName(info.GetString("name"), "asset"));
                context.Response.Headers.ContentDisposition = header.ToString();
            }
            var chunk = first;
            while (!chunk.GetBoolean("done"))
            {
                await context.Response.Body.WriteAsync(session.TakeBinary(chunk.GetString("transfer")), limit.Token);
                chunk = (await session.Query(new() { ["op"] = "asset_pull", ["handle"] = handle }, limit.Token)).GetObject("result");
            }
        }
        finally { if (handle.Length > 0) session.Send(new() { ["op"] = "asset_close", ["handle"] = handle }); }
    }

    private static async Task Attachment(WebSession session, HttpContext context, string id)
    {
        if (!(id.Length == 12 && id.All(Uri.IsHexDigit)) && !Guid.TryParseExact(id, "D", out _))
        {
            await Results.NotFound().ExecuteAsync(context);
            return;
        }
        var name = SafeName(context.Request.Query["name"].ToString(), "attachment");
        var type = ContentType(name);
        if (type == "application/octet-stream" && context.Request.Query["mime"] is { Count: 1 } hint)
            type = hint.ToString();
        var path = Path.Combine(session.Root, "attachments", id);
        if (!File.Exists(path))
        {
            await Results.NotFound().ExecuteAsync(context);
            return;
        }
        if (context.Request.Query["inline"] == "1")
        {
            if (type is "image/heic" or "image/heif")
            {
                var preview = Path.Combine(Path.GetDirectoryName(path)!, "asset-sample-" + JsonValues.NewId());
                try
                {
                    await AgentMediaSampler.PreviewHeif(path, preview, context.RequestAborted);
                    await Results.File(preview, "image/jpeg").ExecuteAsync(context);
                }
                catch (IOException) when (!context.Response.HasStarted)
                {
                    context.Response.StatusCode = StatusCodes.Status422UnprocessableEntity;
                }
                finally { File.Delete(preview); }
                return;
            }
            if (type == "application/pdf" || IsMedia(type))
            {
                await Results.File(path, type, enableRangeProcessing: true).ExecuteAsync(context);
                return;
            }
            if (type.StartsWith("text/", StringComparison.Ordinal) || type is "application/json" or "application/xml")
            {
                await Results.File(path, "text/plain; charset=utf-8", enableRangeProcessing: true).ExecuteAsync(context);
                return;
            }
        }
        await Results.File(path, "application/octet-stream", name).ExecuteAsync(context);
    }

    private static bool IsMedia(string mime) => mime is "image/png" or "image/jpeg" or "image/gif" or "image/webp" or "image/avif" or "image/bmp" or "image/x-icon" or "image/vnd.microsoft.icon" ||
        (mime.StartsWith("audio/", StringComparison.Ordinal) || mime.StartsWith("video/", StringComparison.Ordinal)) &&
        mime.AsSpan(mime.IndexOf('/') + 1).IndexOfAnyExcept("abcdefghijklmnopqrstuvwxyz0123456789.+-") < 0;

    private static string SafeName(string name, string fallback)
    {
        var cleaned = new string(name.Where(c => !char.IsControl(c) && !"<>:\"/\\|?*".Contains(c)).Take(120).ToArray()).Trim('.', ' ');
        return cleaned.Length == 0 ? fallback : cleaned;
    }

    private static void ValidateSettings(JsonObject settings)
    {
        var ids = new HashSet<string>(StringComparer.Ordinal) { "environment" };
        foreach (var provider in settings.GetArray("providers"))
        {
            if (provider is not JsonObject || provider.GetString("id") is not { Length: > 0 } id || !ids.Add(id) ||
                provider["url"] is { } endpoint && ProviderEndpoint.Read(endpoint) is null)
                throw new ArgumentException("Each provider needs a unique ID and an HTTP or HTTPS base URL.");
        }
        foreach (var agent in settings.GetObject("agents"))
            if (!(agent.Value is null && agent.Key is ("tier:image_description" or "tier:audio_description")) &&
                !ids.Contains(agent.Value.GetString("provider")))
                throw new ArgumentException("Choose an existing provider for each model.");
    }

    private static void AddWebClient(HttpContext context, JsonObject command)
    {
        if (Guid.TryParseExact(context.Request.Headers["X-MiniRP-Client"].ToString(), "D", out var client))
            command["_web_client"] = client.ToString("D");
    }

    internal static Task WriteJson(HttpContext context, JsonObject json)
    {
        context.Response.ContentType = "application/json; charset=utf-8";
        return context.Response.WriteAsync(JsonValues.Serialize(json), context.RequestAborted);
    }

    private static async Task<JsonObject> ReadJson(HttpContext context) =>
        await JsonNode.ParseAsync(context.Request.Body, cancellationToken: context.RequestAborted) as JsonObject
        ?? throw new ArgumentException("Expected a JSON object.");

    private static CancellationTokenSource Timeout(HttpContext context, int seconds)
    {
        var result = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted);
        result.CancelAfter(TimeSpan.FromSeconds(seconds));
        return result;
    }

    private static void OpenBrowser(string url)
    {
        try
        {
            if (OperatingSystem.IsLinux() && Environment.GetEnvironmentVariable("WSL_DISTRO_NAME") is not null)
            {
                var launch = new ProcessStartInfo("cmd.exe") { UseShellExecute = false, CreateNoWindow = true };
                foreach (var argument in new[] { "/c", "start", "", url }) launch.ArgumentList.Add(argument);
                using var process = Process.Start(launch);
            }
            else
            {
                using var process = Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
            }
        }
        catch (System.ComponentModel.Win32Exception) { Console.WriteLine("Open the WebUI URL in your browser."); }
    }
}
