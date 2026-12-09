using System.Text.Json.Nodes;
using MiniRP.Protocol;
using Terminal.Gui.App;
using Terminal.Gui.ViewBase;
using Terminal.Gui.Views;

namespace MiniRP.Cli;

internal sealed partial class MainWindow : Runnable
{
    private readonly IDesktopBackend backend;
    private readonly TerminalCoreRequests requests;
    private readonly TerminalSettings settingsDialog;
    private readonly EnvironmentSettings settings;
    private readonly PluginFiles attachmentPicker;
    private readonly TerminalLanguage language;
    private readonly TracePane main;
    private readonly Dictionary<string, TracePane> sidebars = new(StringComparer.Ordinal);
    private readonly Dictionary<string, TracePane> agentPanes = new(StringComparer.Ordinal);
    private JsonObject[] loadedBlocks = [];
    private readonly Label footer = new() { Text = TerminalInput.Footer, X = 1, Y = Pos.AnchorEnd(1), Width = Dim.Fill() };
    private readonly CancellationTokenSource lifetime = new();
    private JsonArray presetItems = new();
    private JsonArray providerTemplates = new();
    private readonly TerminalRoom room = new();
    private bool cot;
    private readonly TerminalRoomLoading roomLoading;
    private readonly TerminalPluginInstall pluginInstall;
    private readonly object settingsSaveGate = new();
    private Task pump = Task.CompletedTask;
    public bool OpenWeb { get; private set; }
    public JsonObject? Ready { get; private set; }
    public Task PumpCompletion => pump;
    public (string Preset, string Chat, string Conversation) Selection => (room.Preset, room.Chat, room.Scene);

    public MainWindow(IDesktopBackend backend, EnvironmentSettings settings, PluginFiles attachmentPicker, TerminalLanguage language)
    {
        this.backend = backend;
        this.settings = settings;
        this.attachmentPicker = attachmentPicker;
        this.language = language;
        main = new("chat", language);
        requests = new(backend, language, lifetime.Token);
        pluginInstall = new(SendCommand, language);
        roomLoading = new(footer, TerminalInput.Footer, language);
        settingsDialog = new(settings, requests, language, ApplyLanguage, lifetime.Token, () => providerTemplates, () => cot, SetCot, SaveSettings, main.Notice);
        SetCot(settings.Desktop().GetObject("preferences").GetBoolean("thoughts"));
        Title = "MiniRP";
        main.X = 1;
        main.Y = 1;
        main.Width = Dim.Fill(1);
        main.Height = Dim.Fill(2);
        main.Submitted += text => Submit("chat", text);
        main.Download += (block, url) => DownloadAsset("chat", block, url);
        Add(main, footer);
        footer.TextAlignment = language.TextAlignment;
        Initialized += (_, _) =>
        {
            main.FocusInput();
            pump = Task.Run(Pump);
        };
    }

    private async Task Pump()
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(250));
        var refresh = RefreshLoading(timer);
        try
        {
            await foreach (var events in backend.Listen(lifetime.Token))
            {
                App?.Invoke(() =>
                {
                    foreach (var item in events) Receive(item);
                    main.Flush();
                    foreach (var panel in sidebars.Values) panel.Flush();
                });
            }
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        finally
        {
            timer.Dispose();
            await refresh;
        }
    }

    private async Task RefreshLoading(PeriodicTimer timer)
    {
        try
        {
            while (await timer.WaitForNextTickAsync(lifetime.Token))
                if (roomLoading.NeedsRefresh()) App?.Invoke(roomLoading.Refresh);
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
    }

    private void Send(string role, string text, JsonArray? attachments = null, bool system = false)
    {
        switch (room.PlanInput(role, system))
        {
            case TerminalRoom.Submission.Answer:
                SendQuestionAnswer(text, null, attachments);
                break;
            case TerminalRoom.Submission.ChooseScene:
                PickEnsembleChat();
                break;
            case TerminalRoom.Submission.AttachInCopilot:
                main.Notice(language.Text("terminal_copilot_attach", "/attach"));
                break;
            case TerminalRoom.Submission.OpenCopilot:
                main.Notice(language.Text("terminal_open_copilot", "/copilot"));
                break;
            default:
                SendCommand(room.Message(role, text, attachments, system));
                break;
        }
    }

    private void ShowCopilot() => SendCommand(new() { ["op"] = "show_copilot", ["preset"] = room.Preset, ["chat"] = room.Chat });

    private void SendQuestionAnswer(string text, int? option, JsonArray? attachments = null) =>
        SendCommand(room.Answer(text, option, attachments));

    private void TransferArchive(string action, string type, string path, string plugin = "", string agent = "")
    {
        path = path.Trim().Trim('"');
        if (path.Length == 0)
        {
            main.Notice(language.Text("terminal_file_path"));
            return;
        }
        try
        {
            var command = new JsonObject { ["op"] = "archive_" + action, ["type"] = type,
                ["path"] = Path.GetFullPath(path), ["preset"] = room.Preset, ["room"] = room.Chat, ["id"] = plugin };
            if (type == "transcript")
            {
                command["agent"] = agent;
                command["chat"] = room.Chat;
                command["conversation"] = agent == "chat" ? room.Scene : "";
                if (Path.GetExtension(path).Length == 0) command["path"] = command.GetString("path") + ".jsonl";
            }
            SendCommand(command);
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or NotSupportedException or InvalidOperationException)
        {
            main.Notice(ErrorMessage(ex));
        }
    }

    private void PickEnsembleChat()
    {
        if (!room.Ensemble) return;
        var choices = room.SceneChoices(language.Text("ensemble_present_here"));
        ShowChoices(language.Text("conversations"), choices,
            scene => SendCommand(new() { ["op"] = "select_ensemble_chat", ["chat"] = room.Chat, ["conversation"] = scene }));
    }

    private void OpenSidebar(string role)
    {
        if (!sidebars.TryGetValue(role, out var panel))
        {
            panel = GetAgentPane(role);
            sidebars[role] = panel;
            Add(panel);
            Arrange();
        }
        panel.FocusInput();
    }

    private void CloseSidebar(string role)
    {
        if (sidebars.Remove(role, out var panel))
        {
            Remove(panel);
            Arrange();
            main.FocusInput();
        }
    }

    private void Arrange()
    {
        footer.Text = sidebars.Count > 0 ? "/close  " + TerminalInput.Footer : TerminalInput.Footer;
        var count = sidebars.Count + 1;
        main.Width = count == 1 ? Dim.Fill(1) : Dim.Percent(100 / count);
        View previous = main;
        foreach (var panel in sidebars.Values)
        {
            panel.X = Pos.Right(previous) + 1;
            panel.Width = Dim.Percent(100 / count) - 1;
            previous = panel;
        }
    }

    private TracePane GetAgentPane(string role)
    {
        if (role == "chat") return main;
        if (!agentPanes.TryGetValue(role, out var panel))
        {
            panel = new(role, language) { DefaultExpanded = cot, Y = 1, Height = Dim.Fill(2) };
            panel.Submitted += text => Submit(role, text);
            panel.Download += (block, url) => DownloadAsset(role, block, url);
            panel.Load(loadedBlocks.Where(block => Route(block.GetString("agent")) == role));
            agentPanes[role] = panel;
        }
        return panel;
    }

    private void ShowPresets()
    {
        if (presetItems.Count == 0)
            main.Notice(language.LabelValue(language.Text("no_presets_yet"), "/create-preset  /import-preset"));
        else
            ShowChoices(language.Text("choose_preset"), presetItems, id => SendCommand(new() { ["op"] = "list_chats", ["preset"] = id }));
        main.FocusInput();
    }

    private void ShowChoices(string title, JsonArray items, Action<string> choose, bool allowNew = false) =>
        TerminalChoiceDialog.Show(App!, language, title, items, choose, allowNew);

    private void SendCommand(JsonObject command)
    {
        command["locale"] = language.Locale;
        backend.Send(command);
    }

    private string ErrorMessage(Exception error) => error is DesktopCommandException native
        ? language.Error(native.Error) : error.Message;

    private void ApplyLanguage(string selected)
    {
        language.Select(selected);
        Terminal.Gui.Resources.Strings.Culture = language.Culture;
        UpdateTitle();
        footer.TextAlignment = language.TextAlignment;
        roomLoading.Refresh();
        main.LanguageChanged();
        foreach (var pane in agentPanes.Values) pane.LanguageChanged();
        SendCommand(new() { ["op"] = "plugin_locale" });
    }

    private void SetCot(bool expanded)
    {
        cot = expanded;
        main.DefaultExpanded = expanded;
        foreach (var panel in agentPanes.Values) panel.DefaultExpanded = expanded;
    }

    private Task SaveSettings() => Task.Run(() =>
    {
        try
        {
            lock (settingsSaveGate)
            {
                settings.Save();
                SendCommand(settings.Configure());
            }
        }
        catch (Exception error) { App?.Invoke(() => main.Notice(ErrorMessage(error))); }
    });

    protected override void Dispose(bool disposing)
    {
        lifetime.Cancel();
        foreach (var panel in agentPanes)
        {
            if (!sidebars.ContainsKey(panel.Key))
            {
                panel.Value.Dispose();
            }
        }
        base.Dispose(disposing);
    }
}
