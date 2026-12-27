using System.Collections.Concurrent;
using System.Text.Json.Nodes;
using System.Threading.Channels;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Net.Http.Headers;
using MiniRP.Protocol;

namespace MiniRP.Desktop;

internal sealed class WebSession : IAsyncDisposable
{
    private readonly DesktopBackend backend;
    private readonly CancellationTokenSource stop = new();
    private readonly ConcurrentDictionary<string, TaskCompletionSource<JsonObject>> interactions = new();
    private readonly ConcurrentDictionary<string, JsonObject> interactionEvents = new();
    private readonly object publication = new();
    private readonly object visibility = new();
    private readonly Dictionary<string, (long Revision, bool Visible, string Client)> surfaces = new();
    private bool foreground;
    private bool restoreInitial = true;
    private JsonObject savedSelection;

    private readonly List<Channel<JsonObject[]>> listeners = [];
    private readonly WebReplayJournal journal;
    private Task pump = Task.CompletedTask;
    public readonly EnvironmentSettings Settings;
    public readonly string Root;
    private readonly DirectoryInfo staging = Directory.CreateTempSubdirectory("minirp-web-");

    public string StagingPath(string filename)
    {
        // A temporary directory can be reclaimed while the window remains open.
        staging.Create();
        return Path.Combine(staging.FullName, filename);
    }
    public static string StaticRoot => Path.Combine(AppContext.BaseDirectory, "wwwroot");

    public WebSession(DesktopBackend backend, EnvironmentSettings settings, string root)
    {
        this.backend = backend;
        Settings = settings;
        Root = root;
        Send(new() { ["op"] = "agent_foreground", ["visible"] = false });
        journal = new(() => Send(new() { ["op"] = "_transcript_checkpoint" }));
        ApplyReadingSettings();
        Send(new() { ["op"] = "list_presets" });
        Send(new() { ["op"] = "plugins_list" });
        Send(new() { ["op"] = "plugin_settings" });
        savedSelection = settings.Desktop().GetObject("preferences").GetObject("webSelection");
    }

    internal void ApplyReadingSettings()
    {
        var preferences = Settings.Desktop().GetObject("preferences");
        Send(new() { ["op"] = "room_reading_speed", ["characters_per_second"] = preferences.GetInt32("readingSpeed", 16),
            ["animation_enabled"] = preferences.GetBoolean("ensembleReadingAnimation", true) });
    }

    internal void Start() => pump = Pump();

    public void Send(JsonObject command) => backend.Send(command);
    internal string OpenSurface(string client)
    {
        var id = Guid.NewGuid().ToString("N");
        lock (visibility) surfaces.Add(id, (0, false, client));
        return id;
    }

    internal bool HasSurface(string client)
    {
        lock (visibility) return surfaces.Values.Any(surface => surface.Client == client);
    }

    internal void SetSurfaceVisibility(string id, long revision, bool visible)
    {
        lock (visibility)
        {
            if (!surfaces.TryGetValue(id, out var current) || current.Revision >= revision) return;
            surfaces[id] = (revision, visible, current.Client);
            UpdateForeground();
        }
    }

    internal void CloseSurface(string id)
    {
        lock (visibility)
        {
            if (surfaces.Remove(id, out var closing) && closing.Client.Length > 0 &&
                !surfaces.Values.Any(surface => surface.Client == closing.Client))
                Send(new() { ["op"] = "_web_client_closed", ["client"] = closing.Client });
            UpdateForeground();
        }
    }

    private void UpdateForeground()
    {
        var any = surfaces.Values.Any(surface => surface.Visible);
        if (foreground == any) return;
        foreground = any;
        Send(new() { ["op"] = "agent_foreground", ["visible"] = any, ["protected_run"] = true });
    }
    public byte[] TakeBinary(string transfer) => backend.TakeBinary(transfer);

    public Task<JsonObject> Query(JsonObject command, CancellationToken ct) => backend.Query(command, ct);

    public async IAsyncEnumerable<JsonObject[]> Listen(
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
    {
        var channel = Channel.CreateBounded<JsonObject[]>(128);
        JsonObject[] initial;
        lock (publication)
        {
            initial = [.. journal.Snapshot(), .. interactionEvents.Values];
            listeners.Add(channel);
        }
        try
        {
            yield return initial;
            await foreach (var batch in channel.Reader.ReadAllAsync(ct)) yield return batch;
        }
        finally
        {
            lock (publication) listeners.Remove(channel);
        }
    }

    public bool CompleteInteraction(string id, JsonObject result) =>
        interactions.TryGetValue(id, out var pending) && pending.TrySetResult(result);

    public async Task<JsonObject> StageAttachments(MultipartReader upload, CancellationToken ct, JsonObject? picker = null,
        Func<JsonObject, bool>? deliver = null)
    {
        var directory = Path.Combine(Root, "attachments");
        Directory.CreateDirectory(directory);
        var stored = new List<string>();
        var items = new JsonArray();
        try
        {
            var count = 0;
            while (await upload.ReadNextSectionAsync(ct) is { } section)
            {
                if (!ContentDispositionHeaderValue.TryParse(section.ContentDisposition, out var disposition) ||
                    !disposition.IsFileDisposition()) continue;
                if (++count > 20) throw new InterfaceError("core_error_attachment_limit", "Choose up to 20 files.");
                var file = new FileMultipartSection(section, disposition);
                var name = Path.GetFileName(file.FileName.Replace('\\', '/'));
                var mime = WebDesktop.ContentType(name);
                if (picker is not null && !PickerAccepts(picker, mime)) continue;
                var id = JsonValues.NewId();
                var path = Path.Combine(directory, id);
                await using var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, true);
                stored.Add(path);
                await section.Body.CopyToAsync(output, ct);
                items.AddNode(new JsonObject { ["id"] = id, ["name"] = name, ["mime"] = mime, ["size"] = output.Length });
            }
            var result = new JsonObject { ["files"] = items };
            if (deliver?.Invoke(result) == false) throw new InvalidOperationException("This file request has expired.");
            return result;
        }
        catch
        {
            foreach (var path in stored) File.Delete(path);
            throw;
        }
    }

    public JsonObject? Picker(string id) =>
        interactionEvents.TryGetValue(id, out var item) && item.GetString("kind") == "web_picker" ? item : null;

    private static bool PickerAccepts(JsonObject picker, string mime)
    {
        var arguments = picker.GetObject("arguments");
        if (picker.GetString("picker") == "media")
        {
            var category = arguments.GetString("type");
            if (category is "image" or "video")
            {
                if (!mime.StartsWith(category + "/", StringComparison.Ordinal)) return false;
            }
            else if (!mime.StartsWith("image/", StringComparison.Ordinal) && !mime.StartsWith("video/", StringComparison.Ordinal))
                return false;
        }
        var filters = arguments.GetArray("mimeTypes");
        return filters.Count == 0 || filters.Any(item =>
        {
            var filter = JsonValues.GetText(item);
            return filter == mime || filter == "*/*" ||
                filter.EndsWith("/*", StringComparison.Ordinal) && mime.StartsWith(filter[..^1], StringComparison.Ordinal);
        });
    }

    internal async Task<JsonObject> AskBrowser(JsonObject request, CancellationToken ct)
    {
        var id = Guid.NewGuid().ToString("N");
        var item = (JsonObject)request.DeepClone();
        item["kind"] = request.GetString("kind") switch
        {
            "plugin_picker" => "web_picker",
            "web_browser_setup" => "web_browser_setup",
            _ => "web_preview"
        };
        var result = BeginInteraction(id, item);
        try { return await result.WaitAsync(ct); }
        finally { EndInteraction(id); }
    }

    public async Task<string> InstallBrowser(CefRuntimeRelease release,
        Func<Action<CefInstallProgress>, CancellationToken, Task<string>> install, CancellationToken token)
    {
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(token, stop.Token);
        var ct = lifetime.Token;
        var accepted = await AskBrowser(new() { ["kind"] = "web_browser_setup", ["phase"] = "offer",
            ["total"] = release.DownloadBytes }, ct);
        if (!accepted.GetBoolean("accept")) throw new BrowserSetupDeferredException();

        var id = Guid.NewGuid().ToString("N");
        var cancellation = BeginInteraction(id, new() { ["kind"] = "web_browser_setup", ["phase"] = "downloading",
            ["total"] = release.DownloadBytes, ["received"] = 0 });
        var download = install(value =>
        {
            lock (publication)
            {
                if (!interactions.ContainsKey(id)) return;
                UpdateInteraction(id, new() { ["kind"] = "web_browser_setup", ["phase"] = value.Phase,
                    ["total"] = value.TotalBytes, ["received"] = value.BytesReceived });
            }
        }, ct);
        try
        {
            if (await Task.WhenAny(cancellation, download) == cancellation && !download.IsCompleted)
                await lifetime.CancelAsync();
            return await download;
        }
        finally { EndInteraction(id); }
    }

    private Task<JsonObject> BeginInteraction(string id, JsonObject item)
    {
        var result = new TaskCompletionSource<JsonObject>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (publication)
        {
            interactions[id] = result;
            UpdateInteraction(id, item);
        }
        return result.Task;
    }

    private void UpdateInteraction(string id, JsonObject item)
    {
        item["id"] = id;
        interactionEvents[id] = item;
        Publish([item]);
    }

    private void EndInteraction(string id)
    {
        lock (publication)
        {
            interactions.TryRemove(id, out _);
            interactionEvents.TryRemove(id, out _);
            Publish([new() { ["kind"] = "web_interaction_closed", ["id"] = id }]);
        }
    }

    internal async Task<JsonObject> OpenUi(JsonObject request, CancellationToken ct)
    {
        var catalog = Path.Combine(StaticRoot, "openui", "card-prompt.txt");
        if (!File.Exists(catalog))
            return new() { ["available"] = false, ["reason"] = "OpenUI assets are missing from this build." };
        if (request.GetString("kind") == "open_ui_preview") return await AskBrowser(request, ct);
        var text = await File.ReadAllTextAsync(catalog, ct);
        var start = Math.Clamp(request.GetInt32("offset"), 0, text.Length);
        var query = request.GetString("query").Trim();
        if (query.Length > 0)
        {
            var match = text.IndexOf(query, start, StringComparison.OrdinalIgnoreCase);
            if (match < 0) return new() { ["available"] = true, ["found"] = false };
            start = Math.Max(start, match - 80);
        }
        if (start < text.Length && char.IsLowSurrogate(text[start])) start--;
        var end = Math.Min(start + Math.Clamp(request.GetInt32("length", 4000), 1, 8000), text.Length);
        if (end < text.Length && char.IsHighSurrogate(text[end - 1])) end++;
        return new() { ["available"] = true, ["text"] = text[start..end], ["offset"] = start,
            ["next_offset"] = end == text.Length ? null : JsonValue.Create(end) };
    }

    private async Task Pump()
    {
        try
        {
            await foreach (var batch in backend.Listen(stop.Token))
            {
                foreach (var item in batch) Observe(item);
                lock (publication)
                {
                    foreach (var item in batch) journal.Record(item);
                    var live = batch.Where(item => item.GetString("kind") != "transcript_checkpoint").ToArray();
                    if (live.Length > 0) Publish(live);
                }
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
    }

    private void Observe(JsonObject item)
    {
        var kind = item.GetString("kind");
        if (kind == "ready" && restoreInitial)
        {
            restoreInitial = false;
            var preset = savedSelection.GetString("preset", item.GetString("preset"));
            var chat = savedSelection.GetString("chat");
            var scene = savedSelection.GetString("conversation");
            if (chat.Length > 0 && RoomFiles.Exists(Path.Combine(Root, "conversations", preset, chat + ".json")))
            {
                Send(new() { ["op"] = "select_chat", ["preset"] = preset, ["id"] = chat, ["restore"] = true });
                if (scene.Length > 0) Send(new() { ["op"] = "select_ensemble_chat",
                    ["preset"] = preset, ["chat"] = chat, ["conversation"] = scene });
            }
            else if (preset.Length > 0)
            {
                if (!File.Exists(Path.Combine(Root, "presets", preset + ".library")) &&
                    !File.Exists(Path.Combine(Root, "presets", preset + ".json"))) preset = item.GetString("preset");
                Send(new() { ["op"] = "home", ["preset"] = preset });
            }
        }
        if (kind is "home" or "loaded" or "ensemble_chat_loaded" || kind == "preset_opened" &&
            (item.GetBoolean("selected") || item.GetBoolean("created")))
            SaveSelection(item, kind);
        if (kind is "home" or "loaded" or "preset_opened")
        {
            Send(new() { ["op"] = "list_chats", ["preset"] = item.GetString("preset") });
            Send(new() { ["op"] = "plugin_settings" });
            Send(new() { ["op"] = "plugin_projects", ["preset"] = item.GetString("preset") });
        }
        if (kind == "library_changed")
        {
            Send(new() { ["op"] = "list_presets" });
            if (item.GetString("preset") is { Length: > 0 } preset)
                Send(new() { ["op"] = "list_chats", ["preset"] = preset });
        }
    }

    private void SaveSelection(JsonObject item, string kind)
    {
        var preset = item.GetString("preset", savedSelection.GetString("preset"));
        var chat = kind == "loaded" ? item["chat"].GetString("id") : kind == "ensemble_chat_loaded" ? item.GetString("chat") : "";
        var conversation = kind == "ensemble_chat_loaded" ? item.GetString("conversation") : "";
        var next = new JsonObject { ["preset"] = preset, ["chat"] = chat, ["conversation"] = conversation };
        if (JsonNode.DeepEquals(savedSelection, next)) return;
        try
        {
            Settings.SavePreferences(new() { ["webSelection"] = next });
            savedSelection = next;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }

    private void Publish(JsonObject[] batch)
    {
        for (var index = listeners.Count - 1; index >= 0; index--)
        {
            var listener = listeners[index];
            if (listener.Writer.TryWrite(batch)) continue;
            listener.Writer.TryComplete();
            listeners.RemoveAt(index);
        }
    }

    public async ValueTask DisposeAsync()
    {
        stop.Cancel();
        foreach (var item in interactions.Values) item.TrySetCanceled();
        await pump;
        stop.Dispose();
        try { staging.Delete(recursive: true); }
        catch (DirectoryNotFoundException) { }
    }
}
