using System.Text.Json.Nodes;
using MiniRP.Protocol;

namespace MiniRP.Desktop;

internal static partial class WebDesktop
{
    private static void MapTranscriptEndpoints(WebApplication app, WebSession session)
    {
        app.MapGet("/api/events", (HttpContext context) => Events(session, context, app.Lifetime.ApplicationStopping));
        async Task Transcript(HttpContext context, string operation)
        {
            if (operation == "conversation_details" && !session.Settings.ProfessionalMode)
            {
                context.Response.StatusCode = StatusCodes.Status403Forbidden;
                return;
            }
            var command = new JsonObject { ["op"] = operation };
            foreach (var key in new[] { "agent", "preset", "room", "conversation", "before", "after", "run", "participant", "owner", "block" })
                command[key] = context.Request.Query[key].ToString();
            var locale = context.Request.Query["locale"].ToString();
            if (locale.Length > 128 || locale.Any(character => !char.IsAsciiLetterOrDigit(character) && character != '-'))
                throw new ArgumentException("Choose a display language.");
            if (locale.Length > 0) command["locale"] = locale;
            using var limit = Timeout(context, 30);
            var page = await session.Query(command, limit.Token);
            if (operation == "conversation_details" && !session.Settings.ProfessionalMode)
            {
                context.Response.StatusCode = StatusCodes.Status403Forbidden;
                return;
            }
            page.Remove("kind");
            page.Remove("request");
            await WriteJson(context, page);
        }
        app.MapGet("/api/conversation/details", (HttpContext context) => Transcript(context, "conversation_details"));
        app.MapGet("/api/transcript", (HttpContext context) => Transcript(context, "transcript_page"));
        app.MapGet("/api/preset/activity", (HttpContext context) => Transcript(context, "preset_activity"));
        app.MapGet("/api/ensemble/archive", (HttpContext context) => Transcript(context, "ensemble_archive"));
    }

    private static void MapSettingsEndpoints(WebApplication app, WebSession session)
    {
        app.MapGet("/api/settings", (HttpContext context) => WriteJson(context, session.Settings.DesktopForSettings()));
        app.MapPost("/api/settings", async (HttpContext context) =>
        {
            var settings = await ReadJson(context);
            ValidateSettings(settings);
            session.Settings.SaveDesktop(settings);
            session.Send(session.Settings.Configure());
            await WriteJson(context, new() { ["ok"] = true, ["settings"] = session.Settings.DesktopForSettings() });
        });
        app.MapPost("/api/preferences", async (HttpContext context) =>
        {
            var input = await ReadJson(context);
            var theme = input.GetString("theme");
            if (theme is not ("system_default" or "light" or "dark"))
                throw new ArgumentException("Choose a display theme.");
            var locale = input.GetString("locale");
            if (locale.Length > 20 || locale.Any(c => !char.IsAsciiLetterOrDigit(c) && c != '-'))
                throw new ArgumentException("Choose a display language.");
            var preferences = new JsonObject
            {
                ["locale"] = locale, ["theme"] = theme, ["thoughts"] = input.GetBoolean("thoughts"),
                ["professionalMode"] = input.GetBoolean("professionalMode"),
                ["readingSpeed"] = Math.Clamp(input.GetInt32("readingSpeed", 16), 4, 80)
            };
            if (input.ContainsKey("ensembleReadingAnimation"))
                preferences["ensembleReadingAnimation"] = input.GetBoolean("ensembleReadingAnimation", true);
            session.Settings.SavePreferences(preferences);
            session.ApplyReadingSettings();
            await WriteJson(context, new() { ["ok"] = true });
        });
        app.MapPost("/api/preferences/copilot-minimize-hint", (HttpContext context) =>
            WriteJson(context, new() { ["show"] = session.Settings.TryMarkCopilotMinimizeHintSeen() }));
    }

    private static void MapCommandEndpoints(WebApplication app, WebSession session)
    {
        app.MapPost("/api/command", async (HttpContext context) =>
        {
            var command = await ReadJson(context);
            var operation = command.GetString("op");
            if (!Operations.Contains(operation) || command.Any(pair => pair.Key.StartsWith('_') || pair.Key == "path"))
                throw new ArgumentException("That workspace operation is unavailable.");
            AddWebClient(context, command);
            if (operation == "plugin_locale" && command.GetString("_web_client") is { Length: > 0 } client && !session.HasSurface(client))
            {
                await WriteJson(context, new() { ["ok"] = true });
                return;
            }
            if (operation is "models" or "model_effort_levels" && command["provider"] is JsonObject provider)
                session.Settings.ApplySavedProviderKey(provider);
            if (Queries.Contains(operation) || operation == "create_preset" && command.GetBoolean("open"))
            {
                using var limit = Timeout(context, operation == "models" ? 90 : 30);
                await WriteJson(context, await session.Query(command, limit.Token));
            }
            else
            {
                if (operation == "agent_foreground")
                    session.SetSurfaceVisibility(command.GetString("surface"), command.GetInt32("revision"), command.GetBoolean("visible"));
                else session.Send(command);
                await WriteJson(context, new() { ["ok"] = true });
            }
        });
    }

    private static void MapFileEndpoints(WebApplication app, WebSession session)
    {
        app.MapPost("/api/attachments", async (HttpContext context) =>
            await WriteJson(context, await session.StageAttachments(ReadUpload(context, "Choose files to attach."), context.RequestAborted)));
        app.MapPost("/api/picker/{id}", async (HttpContext context, string id) =>
        {
            var picker = session.Picker(id) ?? throw new InvalidOperationException("This file request has expired.");
            var result = await session.StageAttachments(ReadUpload(context, "Choose files to attach."), context.RequestAborted, picker,
                result => session.CompleteInteraction(id, result));
            await WriteJson(context, result);
        });
        app.MapPost("/api/interactions/{id}", async (HttpContext context, string id) =>
        {
            if (!session.CompleteInteraction(id, await ReadJson(context)))
                throw new InvalidOperationException("This request has expired.");
            await WriteJson(context, new() { ["ok"] = true });
        });
        app.MapPost("/api/import/{type}", (HttpContext context, string type) => Import(session, context, type));
        app.MapPost("/api/plugin-install/{id}", (HttpContext context, string id) => Install(session, context, id));
        app.MapPost("/api/export", (HttpContext context) => Export(session, context));
        app.MapGet("/api/asset", (HttpContext context) => Asset(session, context));
        app.MapGet("/api/attachment/{id}", (HttpContext context, string id) => Attachment(session, context, id));
    }
}
