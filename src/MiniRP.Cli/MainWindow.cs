using System.Collections.ObjectModel;
using System.Text.Json.Nodes;
using MiniRP.Protocol;
using Terminal.Gui.App;
using Terminal.Gui.ViewBase;
using Terminal.Gui.Views;

namespace MiniRP.Cli;

internal sealed partial class MainWindow : Runnable
{
    private readonly NativeCore core;
    private readonly PlatformHost platform;
    private readonly EnvironmentSettings settings;
    private readonly PluginFiles attachmentPicker;
    private readonly TracePane main = new("chat");
    private readonly Dictionary<string, TracePane> sidebars = new(StringComparer.Ordinal);
    private readonly Dictionary<string, TracePane> agentPanes = new(StringComparer.Ordinal);
    private JsonObject[] loadedBlocks = [];
    private const string Commands = "/attach  /web  /env  /preset-agent  /create-preset  /chats  /room-chats  /copilot  /answer  /join  /leave  /export-transcript  /config  /cot  /stop  /quit";
    private readonly Label footer = new() { Text = Commands, X = 1, Y = Pos.AnchorEnd(1), Width = Dim.Fill() };
    private readonly CancellationTokenSource lifetime = new();
    private JsonArray presetItems = new();
    private JsonArray providerTemplates = new();
    private string presetId = "";
    private bool cot;
    private string generating = "";
    private string chatId = "";
    private string ensembleChatId = "";
    private JsonArray? ensembleChats;
    private bool copilotEnabled;
    private bool copilotCamera;
    private JsonObject? copilotQuestion;
    private JsonObject? environmentQuestion;
    private JsonArray ensembleGroups = new();
    private JsonObject? roomLoading;
    private long roomLoadingStarted;
    private volatile bool showRoomLoading;
    private string pluginInstallPath = "";
    private readonly object settingsSaveGate = new();
    private Task pump = Task.CompletedTask;
    public bool OpenWeb { get; private set; }
    public JsonObject? Ready { get; private set; }
    public Task PumpCompletion => pump;
    public (string Preset, string Chat, string Conversation) Selection => (presetId, chatId, ensembleChatId);

    public MainWindow(NativeCore core, PlatformHost platform, EnvironmentSettings settings, PluginFiles attachmentPicker)
    {
        this.core = core;
        this.platform = platform;
        this.settings = settings;
        this.attachmentPicker = attachmentPicker;
        SetCot(settings.Desktop().GetObject("preferences").GetBoolean("thoughts"));
        Title = "MiniRP";
        main.X = 1;
        main.Y = 1;
        main.Width = Dim.Fill(1);
        main.Height = Dim.Fill(2);
        main.Submitted += text => Submit("chat", text);
        main.Download += (block, url) => DownloadAsset("chat", block, url);
        Add(main, footer);
        Initialized += (_, _) =>
        {
            main.FocusInput();
            pump = Task.Run(Pump);
        };
    }

    private async Task Pump()
    {
        var nextLoadingRefresh = 0L;
        while (!lifetime.IsCancellationRequested)
        {
            var batch = core.Poll();
            var updates = new List<JsonObject>();
            foreach (var node in batch)
            {
                var item = node!.AsObject();
                var request = item.GetString("request");
                if (request.StartsWith("asset:", StringComparison.Ordinal))
                {
                    if (!coreRequests.TryRemove(request, out var reader) || !reader.TrySetResult(item))
                        ReleaseAssetReply(item);
                    continue;
                }
                if (coreRequests.TryRemove(request, out var pending))
                {
                    pending.TrySetResult(item);
                    continue;
                }
                if (!platform.Handle(item))
                {
                    updates.Add(item);
                }
            }
            var now = Environment.TickCount64;
            var refreshLoading = showRoomLoading && now >= nextLoadingRefresh;
            if (refreshLoading) nextLoadingRefresh = now + 500;
            if (updates.Count > 0 || refreshLoading)
            {
                App?.Invoke(() =>
                {
                    foreach (var item in updates)
                    {
                        Receive(item);
                    }
                    if (refreshLoading) RefreshRoomLoading();
                    main.Flush();
                    foreach (var panel in sidebars.Values)
                    {
                        panel.Flush();
                    }
                });
            }
            await Task.Delay(30);
        }
    }

    private void Receive(JsonObject item)
    {
        var kind = item.GetString("kind");
        switch (kind)
        {
            case "ready":
                Ready = (JsonObject)item.DeepClone();
                presetId = item.GetString("preset");
                providerTemplates = item.GetArray("catalog");
                foreach (var template in providerTemplates.OfType<JsonObject>()) template["id"] = template.GetString("name");
                core.Send(new() { ["op"] = "list_presets" });
                core.Send(new() { ["op"] = "plugin_locale", ["locale"] = "zh-Hans" });
                break;
            case "presets":
                presetItems = item.GetArray("items");
                ShowPresets();
                break;
            case "chats":
                if (item.GetBoolean("setup_pending"))
                {
                    core.Send(new() { ["op"] = "home", ["preset"] = item.GetString("preset"), ["locale"] = "zh-Hans" });
                    break;
                }
                CloseSidebar("preset");
                presetId = item.GetString("preset");
                ShowChoices("对话", item.GetArray("items"), id => core.Send(new() { ["op"] = "select_chat", ["preset"] = presetId, ["id"] = id }), true);
                break;
            case "home":
                CloseSidebar("preset");
                presetId = item.GetString("preset");
                chatId = ensembleChatId = "";
                ensembleChats = null;
                copilotEnabled = copilotCamera = false;
                copilotQuestion = null;
                environmentQuestion = null;
                loadedBlocks = [];
                main.Load([]);
                foreach (var panel in agentPanes.Values) panel.Load([]);
                break;
            case "loaded":
                chatId = item.GetObject("chat").GetString("id");
                ensembleChatId = "";
                ensembleChats = item["ensemble_chats"] as JsonArray;
                copilotEnabled = item.GetBoolean("copilot_enabled");
                copilotCamera = false;
                copilotQuestion = null;
                environmentQuestion = null;
                ensembleGroups = item.GetArray("ensemble_groups");
                presetId = item.GetString("preset");
                Title = "MiniRP · " + item.GetObject("chat").GetString("name");
                var blocks = item.GetObject("chat").GetArray("blocks").OfType<JsonObject>().ToArray();
                loadedBlocks = blocks;
                main.Load(blocks.Where(block => Route(block.GetString("agent")) == "chat"));
                foreach (var panel in agentPanes)
                {
                    panel.Value.Load(blocks.Where(block => Route(block.GetString("agent")) == panel.Key));
                }
                main.FocusInput();
                if (copilotEnabled && ensembleChats is not null) ShowCopilot();
                else if (ensembleChats is not null) PickEnsembleChat();
                break;
            case "room_question":
                environmentQuestion = item["question"] as JsonObject;
                if (environmentQuestion is { } roomQuestion)
                    main.Notice(item.GetString("speaker") + " · " + roomQuestion.GetString("question") + " · " +
                        string.Join(" / ", roomQuestion.GetArray("options").Select((option, index) => $"{index + 1}. {option.GetString("label")}")));
                break;
            case "copilot_state":
                if (item.GetString("chat") != chatId) break;
                copilotEnabled = item.GetBoolean("enabled");
                var question = item["question"] as JsonObject;
                if (question is not null && question.GetString("id") != copilotQuestion.GetString("id"))
                {
                    main.Notice(question.GetString("question"));
                    var choices = question.GetArray("options");
                    for (var index = 0; index < choices.Count; index++)
                        main.Notice($"{index + 1}. {choices[index].GetString("label")}");
                }
                copilotQuestion = question;
                if (item.GetString("notice") is { Length: > 0 } notice) main.Notice(notice);
                break;
            case "ensemble_chats":
                if (item.GetString("chat") == chatId)
                {
                    ensembleChats = item.GetArray("items");
                    ensembleGroups = item.GetArray("groups");
                }
                break;
            case "room_loading":
                if (item.GetBoolean("value"))
                {
                    if (roomLoading is null) roomLoadingStarted = Environment.TickCount64;
                    roomLoading = item;
                    showRoomLoading = true;
                    RefreshRoomLoading();
                }
                else
                {
                    showRoomLoading = false;
                    roomLoading = null;
                    footer.Text = Commands;
                }
                break;
            case "ensemble_chat_loaded":
                if (item.GetString("chat") != chatId) break;
                ensembleChatId = item.GetString("conversation");
                copilotCamera = item.GetBoolean("copilot_camera");
                main.Load(item.GetArray("blocks").OfType<JsonObject>());
                main.FocusInput();
                break;
            case "ensemble_message":
                if (item.GetString("conversation") != ensembleChatId || item.GetString("chat") != chatId) break;
                var message = item.GetObject("item");
                var speaker = message.GetString("speaker");
                if (message.GetString("role") == "assistant")
                {
                    main.Receive(new() { ["kind"] = "ensemble_assistant", ["item"] = message });
                    break;
                }
                main.Receive(new() { ["kind"] = "user", ["block"] = message.GetString("id"),
                    ["speaker"] = speaker, ["text"] = message.GetString("content") });
                break;
            case "preset_opened":
                if (item.GetBoolean("created") || item.GetBoolean("selected"))
                {
                    presetId = item.GetString("preset");
                    chatId = ensembleChatId = "";
                    ensembleChats = null;
                    main.Load([]);
                }
                OpenSidebar("preset");
                GetAgentPane("preset").Load(item.GetArray("blocks").OfType<JsonObject>());
                break;
            case "generating":
                generating = item.GetBoolean("value") ? item.GetString("agent") : "";
                break;
            case "steer_queued":
                if (item.GetString("chat") != chatId || item.GetString("preset") != presetId) break;
                var queuedConversation = item.GetString("conversation");
                if (queuedConversation.Length > 0 && queuedConversation != ensembleChatId) break;
                var queued = item.GetObject("item");
                var queuedText = queued.GetString("content");
                if (queuedConversation.Length == 0 && queued.GetString("kind") == "system") queuedText = "System: " + queuedText;
                GetAgentPane(Route(queued.GetString("agent"))).Receive(new() { ["kind"] = "user", ["block"] = queued.GetString("id"),
                    ["agent"] = queued.GetString("agent"), ["text"] = queuedText });
                break;
            case "system":
                GetAgentPane(Route(item.GetString("agent"))).Receive(new() { ["kind"] = "user", ["block"] = item.GetString("block"),
                    ["agent"] = item.GetString("agent"), ["speaker"] = item.GetString("speaker", "System"), ["text"] = item.GetString("text") });
                break;
            case "plugins":
                main.Notice(string.Join(", ", item.GetArray("items").Select(plugin => plugin.GetString("id"))));
                break;
            case "plugin":
                if (pluginInstallPath.Length > 0 && item.GetString("request") == "inspect-plugin")
                {
                    var plugin = item.GetObject("item");
                    var path = pluginInstallPath;
                    pluginInstallPath = "";
                    var description = string.Join(", ", plugin.GetArray("permissions").Concat(plugin.GetArray("network")).Select(value => JsonValues.GetText(value)));
                    if (MessageBox.Query(App!, "Install " + plugin.GetString("name"), description, "Install", "Cancel") == 0)
                        core.Send(new() { ["op"] = "plugin_install", ["path"] = path });
                }
                break;
            case "plugin_error":
                main.Notice(item.GetString("plugin") + ": " + item.GetString("message"));
                break;
            case "error":
                main.Notice(item.GetString("message"));
                break;
            case "archive_exported":
                main.Notice("文件已导出");
                break;
            case "archive_imported":
                main.Notice("文件已导入");
                break;
            case "busy":
                Title = item.GetBoolean("value") ? "MiniRP · 处理中" : "MiniRP";
                break;
            case "models":
                ShowChoices("模型", item.GetArray("items"), id => { settings["DEEPSEEK_MODEL"] = id; _ = SaveSettings(); });
                break;
            case "memory":
                main.Notice(JsonValues.Serialize(item["result"]));
                break;
            default:
                if (item.GetString("conversation") is { Length: > 0 } targetRoom && targetRoom != ensembleChatId) break;
                var role = Route(item.GetString("agent"));
                if (kind == "tool_trace_update" &&
                    (item.GetString("preset") is { Length: > 0 } tracePreset && tracePreset != presetId ||
                     role != "preset" && item.GetString("chat") is { Length: > 0 } traceRoom && traceRoom != chatId)) break;
                if (role != "chat")
                {
                    GetAgentPane(role).Receive(item);
                }
                else
                {
                    main.Receive(item);
                }
                break;
        }
    }

    private static string Route(string agent) => agent is "env" or "EnvAgent" ? "env" : agent is "preset" or "PresetAgent" or "PluginAgent" ? "preset" : "chat";

    private void RefreshRoomLoading()
    {
        if (roomLoading is not { } loading) return;
        var messages = loading.GetArray("messages");
        var index = messages.Count == 0 ? 0 : (int)((Environment.TickCount64 - roomLoadingStarted) / 3000 % messages.Count);
        var status = loading.GetBoolean("creating") ? "房间创建中" : "正在打开房间";
        var text = messages.Count == 0 ? status : $"{status} · {JsonValues.GetText(messages[index])}";
        var percent = loading["progress"]?.GetValue<double>() ?? 0;
        footer.Text = $"[{loading.GetInt32("ready")}/{loading.GetInt32("total")} · {percent:P0}] /stop  {text}";
    }

    private void Submit(string role, string text)
    {
        var parts = text.Split(' ', 2);
        if (roomLoading is not null && parts[0] is not ("/stop" or "/quit")) return;
        var argument = parts.Length > 1 ? parts[1] : "";
        switch (parts[0])
        {
            case "/quit":
                App?.RequestStop();
                break;
            case "/web":
                if (generating.Length > 0)
                {
                    main.Notice("请等待或停止当前回复，再打开 Web 界面。");
                    break;
                }
                OpenWeb = true;
                App?.RequestStop();
                break;
            case "/close" when role != "chat":
                CloseSidebar(role);
                break;
            case "/env":
                OpenSidebar("env");
                break;
            case "/preset-agent":
                OpenSidebar("preset");
                break;
            case "/create-preset":
                core.Send(new() { ["op"] = "create_preset", ["open"] = true,
                    ["name"] = argument.Length > 0 ? argument : "新预设", ["locale"] = "zh-Hans" });
                break;
            case "/attach":
                AttachToAgent(role, argument);
                break;
            case "/copilot":
                if (copilotEnabled && ensembleChats is not null) ShowCopilot();
                break;
            case "/answer" when role == "chat" && (environmentQuestion ?? copilotQuestion) is { } question:
                var answer = argument.Split(' ', 2, StringSplitOptions.TrimEntries);
                if (int.TryParse(answer[0], out var option) && option > 0 && option <= question.GetArray("options").Count)
                {
                    if (answer.Length == 1) SendQuestionAnswer("", option - 1);
                    else if (answer[1] == "/attach") AttachToAgent(role, "", option: option - 1);
                }
                break;
            case "/room-chats":
                PickEnsembleChat();
                break;
            case "/canon":
                OpenSidebar("env");
                if (argument.Length > 0)
                {
                    Send("env", argument);
                }

                break;
            case "/presets":
                core.Send(new()
                {
                    ["op"] = "list_presets"
                });
                break;
            case "/chats":
                core.Send(new()
                {
                    ["op"] = "list_chats",
                    ["preset"] = presetId
                });
                break;
            case "/new":
                core.Send(new()
                {
                    ["op"] = "select_chat",
                    ["preset"] = presetId
                });
                break;
            case "/save":
                if (argument.Length > 0)
                {
                    core.Send(new() { ["op"] = "rename", ["name"] = argument });
                }

                core.Send(new()
                {
                    ["op"] = "save"
                });
                break;
            case "/stop":
                core.Send(new()
                {
                    ["op"] = "cancel"
                });
                break;
            case "/join" or "/leave":
                if (ensembleChats?.Any(chat => chat.GetString("id") == ensembleChatId && chat.GetBoolean("singleThreaded")) == true)
                    core.Send(new() { ["op"] = "set_ensemble_presence", ["preset"] = presetId, ["chat"] = chatId,
                        ["conversation"] = ensembleChatId, ["join"] = parts[0] == "/join", ["note"] = argument });
                else main.Notice("请先选择需要加入的群聊。");
                break;
            case "/system" when argument == "/attach" || argument.StartsWith("/attach ", StringComparison.Ordinal):
                AttachToAgent(role, argument["/attach".Length..].TrimStart(), system: true);
                break;
            case "/system" when argument.Length > 0:
                Send(role, argument, system: true);
                break;
            case "/plugin-install" when argument.Length > 0:
                pluginInstallPath = Path.GetFullPath(argument.Trim('"'));
                core.Send(new() { ["op"] = "plugin_inspect", ["path"] = pluginInstallPath, ["request"] = "inspect-plugin" });
                break;
            case "/export-room" or "/export-preset" or "/export-save":
                TransferArchive("export", parts[0]["/export-".Length..], argument);
                break;
            case "/export-transcript":
                TransferArchive("export", "transcript", argument, agent: role);
                break;
            case "/import-preset" or "/import-save":
                TransferArchive("import", parts[0]["/import-".Length..], argument);
                break;
            case "/plugin-export":
                var archive = argument.Split(' ', 2, StringSplitOptions.RemoveEmptyEntries);
                if (archive.Length == 2) TransferArchive("export", "plugin", archive[1], archive[0]);
                else main.Notice("用法 /plugin-export <插件 ID> <文件>");
                break;
            case "/plugins":
                core.Send(new() { ["op"] = "plugins_list" });
                break;
            case "/plugin-run" when argument.Length > 0:
                core.Send(new() { ["op"] = "plugin_command", ["id"] = argument });
                break;
            case "/plugin-remove" when argument.Length > 0:
                core.Send(new() { ["op"] = "plugin_uninstall", ["id"] = argument });
                break;
            case "/cot":
                SetCot(argument.Length > 0 ? argument is "on" or "true" : !cot);
                break;
            case "/config":
                ShowSettings();
                break;
            case "/models":
                core.Send(new()
                {
                    ["op"] = "models",
                    ["provider"] = settings.Configure()["provider"]!.DeepClone()
                });
                break;
            case "/memory":
                core.Send(new()
                {
                    ["op"] = "memory",
                    ["agent"] = role,
                    ["tool"] = argument.Length > 0 ? "db_search" : "db_list",
                    ["arguments"] = new JsonObject { ["query"] = argument }
                });
                break;
            default:
                if (text.StartsWith("/", StringComparison.Ordinal))
                {
                    main.Notice("未知命令。请使用底部列出的命令。");
                }
                else
                {
                    Send(role, text);
                }

                break;
        }
    }

    private void Send(string role, string text, JsonArray? attachments = null, bool system = false)
    {
        if (role == "chat" && environmentQuestion is not null)
        {
            SendQuestionAnswer(text, null, attachments);
            return;
        }
        var debug = role == "chat" && !copilotCamera && ensembleChats?.Any(scene => scene.GetString("id") == ensembleChatId &&
            scene.GetString("private_participant").Length > 0) == true;
        if (role == "chat" && copilotEnabled && !debug)
        {
            if (system) main.Notice("Copilot 收取玩家消息。请使用 /attach。");
            else if (ensembleChats is null || copilotCamera) SendQuestionAnswer(text, null, attachments);
            else main.Notice("使用 /copilot 打开 Copilot。");
            return;
        }
        if (role == "chat" && ensembleChats is not null && ensembleChatId.Length == 0)
        {
            PickEnsembleChat();
            return;
        }
        var activeTurn = generating == role && (role != "chat" || ensembleChats is null);
        try { core.Send(new() { ["op"] = activeTurn ? "steer" : "message", ["agent"] = role,
            ["role"] = system || debug ? "system" : "user", ["chat"] = chatId, ["conversation"] = role == "chat" ? ensembleChatId : "",
            ["preset"] = presetId, ["text"] = text, ["locale"] = "zh-Hans", ["attachments"] = attachments?.DeepClone() }); }
        catch (InvalidOperationException error) { main.Notice(error.Message); }
    }

    private void ShowCopilot() => core.Send(new() { ["op"] = "show_copilot", ["preset"] = presetId, ["chat"] = chatId });

    private void SendQuestionAnswer(string text, int? option, JsonArray? attachments = null)
    {
        var command = new JsonObject { ["op"] = environmentQuestion is null ? "copilot_input" : "answer_room_question",
            ["preset"] = presetId, ["chat"] = chatId, ["question"] = (environmentQuestion ?? copilotQuestion).GetString("id"),
            ["text"] = text, ["attachments"] = attachments?.DeepClone() };
        if (option is int index) command["option"] = index;
        core.Send(command);
    }

    private void TransferArchive(string action, string type, string path, string plugin = "", string agent = "")
    {
        path = path.Trim().Trim('"');
        if (path.Length == 0)
        {
            main.Notice("请输入文件路径");
            return;
        }
        try
        {
            var command = new JsonObject { ["op"] = "archive_" + action, ["type"] = type,
                ["path"] = Path.GetFullPath(path), ["preset"] = presetId, ["room"] = chatId, ["id"] = plugin };
            if (type == "transcript")
            {
                command["agent"] = agent;
                command["chat"] = chatId;
                command["conversation"] = agent == "chat" ? ensembleChatId : "";
                if (Path.GetExtension(path).Length == 0) command["path"] = command.GetString("path") + ".jsonl";
            }
            core.Send(command);
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or NotSupportedException or InvalidOperationException)
        {
            main.Notice(ex.Message);
        }
    }

    private void PickEnsembleChat()
    {
        if (ensembleChats is null) return;
        var choices = new JsonArray(ensembleChats.Select(chat =>
        {
            var group = ensembleGroups.FirstOrDefault(item => item.GetString("id") == chat.GetString("group")).GetString("name");
            var name = chat.GetString("name");
            var label = group.Length == 0 || chat.GetString("group") == "default" ? name : group + " · " + name;
            if (chat.GetBoolean("singleThreaded") && chat.GetBoolean("player_joined")) label += "（你在这里）";
            return (JsonNode?)new JsonObject { ["id"] = chat.GetString("id"), ["name"] = label };
        }).ToArray());
        ShowChoices("聊天", choices, room => core.Send(new() { ["op"] = "select_ensemble_chat", ["chat"] = chatId, ["conversation"] = room }));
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
        footer.Text = sidebars.Count > 0 ? "/close  " + Commands : Commands;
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
            panel = new(role) { DefaultExpanded = cot, Y = 1, Height = Dim.Fill(2) };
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
            main.Notice("还没有预设。使用 /create-preset 创建，或使用 /import-preset 导入。");
        else
            ShowChoices("选择预设", presetItems, id => core.Send(new() { ["op"] = "list_chats", ["preset"] = id }));
        main.FocusInput();
    }

    private void ShowChoices(string title, JsonArray items, Action<string> choose, bool allowNew = false,
        string cancelLabel = "取消", string selectLabel = "打开", string? selectedId = null)
    {
        using var dialog = new Dialog { Title = title, Width = Dim.Percent(65), Height = Dim.Percent(60) };
        var list = new ListView { Width = Dim.Fill(), Height = Dim.Fill(2) };
        var names = new ObservableCollection<string>(items.Select(item => string.IsNullOrWhiteSpace(item.GetString("name")) ? "新对话" : item.GetString("name")));
        if (allowNew)
        {
            names.Insert(0, "新建对话");
        }

        list.SetSource(names);
        var initial = 0;
        if (selectedId is not null)
        {
            for (var index = 0; index < items.Count; index++)
                if (items[index].GetString("id") == selectedId)
                {
                    initial = index + (allowNew ? 1 : 0);
                    break;
                }
        }
        list.SelectedItem = names.Count > 0 ? initial : null;
        var cancel = new Button { Text = cancelLabel };
        cancel.Accepted += (_, _) => App!.RequestStop();
        var confirm = new Button { Text = selectLabel };
        var chosen = false;
        void SelectItem()
        {
            if (chosen)
            {
                return;
            }
            var selected = list.SelectedItem;
            if (selected is null || selected < 0 || selected >= names.Count)
            {
                return;
            }

            var index = selected.Value - (allowNew ? 1 : 0);
            var id = index < 0 ? "" : items[index].GetString("id");
            chosen = true;
            App!.RequestStop();
            choose(id);
        }
        confirm.Accepted += (_, _) => SelectItem();
        list.Accepted += (_, _) => SelectItem();
        dialog.Add(list);
        dialog.AddButton(cancel);
        dialog.AddButton(confirm);
        App!.Run(dialog);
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
                core.Send(settings.Configure());
            }
        }
        catch (Exception error) { App?.Invoke(() => main.Notice(error.Message)); }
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
